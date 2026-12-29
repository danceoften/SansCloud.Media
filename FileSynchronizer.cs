using MediaDevices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace SansCloud.Media;

public sealed record class DestinationReady(string Path);
public sealed record class DestinationError(string Message);

public union DestinationCheckResult(DestinationReady, DestinationError);

public partial class FileSynchronizer
{
    private const long DirectToDiskThresholdBytes = 50L * 1024 * 1024; // 50 MB: streaming diretto su disco
    private const int WriteChannelCapacity = 16;
    private const int DiskBufferSize = 128 * 1024; // 128 KB

    private static readonly object ConsoleLock = new();

    private readonly AppConfig _config;
    private readonly MediaDevice _device;
    private readonly ConcurrentDictionary<string, byte> _createdDirs = new(StringComparer.OrdinalIgnoreCase);

    public FileSynchronizer(AppConfig config, MediaDevice device)
    {
        _config = config;
        _device = device;
    }

    public static DestinationCheckResult EnsureDestinationReady(string baseDestinationPath)
    {
        if (string.IsNullOrWhiteSpace(baseDestinationPath))
            return new DestinationError("Percorso di destinazione vuoto o non valido.");

        try
        {
            string fullPath = Path.GetFullPath(baseDestinationPath);
            string? root = Path.GetPathRoot(fullPath);

            if (!string.IsNullOrEmpty(root) && !Directory.Exists(root))
            {
                return new DestinationError(
                    $"Unità o radice di destinazione non trovata: '{root}'. Verificare che il disco sia collegato.");
            }

            if (!Directory.Exists(fullPath))
            {
                Directory.CreateDirectory(fullPath);
                WriteColored($"[INFO] Cartella di destinazione creata: {fullPath}", ConsoleColor.Cyan);
            }

            return new DestinationReady(fullPath);
        }
        catch (Exception ex)
        {
            return new DestinationError(
                $"Impossibile accedere o creare la cartella di destinazione '{baseDestinationPath}': {ex.Message}");
        }
    }

    public async Task<SyncResult> Run(SyncState syncState, string stateFilePath, DateTime syncStartTime)
    {
        var result = new SyncResult();
        var trace = new SyncTrace();
        string baseDestinationPath = Path.GetFullPath(_config.BaseDestinationPath);
        // Normalizza: rimuove eventuale slash finale per rendere Substring deterministico
        string deviceRootPath = _config.DeviceRootPath.TrimEnd('\\');

        foreach (var folder in _config.ImportantFolders)
        {
            if (!folder.StartsWith(deviceRootPath, StringComparison.OrdinalIgnoreCase) ||
                (folder.Length > deviceRootPath.Length && folder[deviceRootPath.Length] != '\\'))
            {
                WriteColored(
                    $"[ERROR] Cartella '{folder}' non valida: deve iniziare con DeviceRootPath '{deviceRootPath}'.",
                    ConsoleColor.Red);
                result.IncrementError();
                continue;
            }

            DateTime folderLastSync = StateManager.GetFolderLastSync(syncState, folder);
            DateTime folderLastSyncLocal = folderLastSync == DateTime.MinValue
                ? DateTime.MinValue
                : folderLastSync.ToLocalTime();

            string label = folderLastSync == DateTime.MinValue
                ? "da zero (nuova cartella)"
                : $"da {folderLastSyncLocal}";
            Console.WriteLine($"\n--- Scansione cartella: {folder} ({label}) ---");
            var folderTrace = trace.StartFolder();

            var channel = Channel.CreateBounded<WriteWorkItem>(new BoundedChannelOptions(WriteChannelCapacity)
            {
                SingleWriter = true,
                SingleReader = true,
                FullMode = BoundedChannelFullMode.Wait
            });

            int folderErrors = 0;
            bool deviceDisconnected = false;
            int fatalWriteFlag = 0;
            using var folderCts = new CancellationTokenSource();

            Task writerTask = ProcessWriteChannelAsync(
                channel.Reader,
                result,
                () => Interlocked.Increment(ref folderErrors),
                () =>
                {
                    if (Interlocked.Exchange(ref fatalWriteFlag, 1) == 0)
                        folderCts.Cancel();
                });

            try
            {
                string localFolderPath = GetDestinationPath(folder, deviceRootPath, baseDestinationPath);
                long idxStart = SyncTrace.StartTimer();
                Dictionary<string, long> localFiles = BuildLocalFileIndex(localFolderPath);
                folderTrace.RecordLocalIndex(idxStart, localFiles.Count);

                // Enumera solo path stringa: nessun metadato MTP, massima velocità
                var filePaths = _device.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories);

                foreach (var filePath in filePaths)
                {
                    if (folderCts.IsCancellationRequested)
                        break;

                    folderTrace.IncrementSeen();
                    string relativePath = string.Empty;
                    try
                    {
                        // Salta path invalidi (es. directory restituite come file da MTP dopo disconnessione)
                        if (string.IsNullOrEmpty(Path.GetFileName(filePath)))
                            continue;

                        relativePath = GetRelativePath(filePath, deviceRootPath);
                        string destinationFilePath = Path.Combine(baseDestinationPath, relativePath);

                        // FILTRO 1 (solo nome, zero MTP): data nel nome in ora locale (coerente con Android/EXIF).
                        // Se ha ora confronta in UTC; altrimenti confronta solo .Date locale per non perdere file dello stesso giorno.
                        var parsedNameTime = GetTimeFromFileName(filePath);
                        if (parsedNameTime.HasValue)
                        {
                            bool isOlder = parsedNameTime.Value.HasTime
                                ? parsedNameTime.Value.Time.ToUniversalTime() < folderLastSync
                                : parsedNameTime.Value.Time.Date < folderLastSyncLocal.Date;
                            if (isOlder)
                            {
                                folderTrace.IncrementFilter1Skipped();
                                continue;
                            }
                        }

                        // FILTRO 2 (indice locale in memoria): file già presente senza data nel nome → scarta silenziosamente
                        bool existsLocally = localFiles.TryGetValue(destinationFilePath, out long localLength);
                        if (!parsedNameTime.HasValue && existsLocally)
                        {
                            folderTrace.IncrementFilter2Skipped();
                            continue;
                        }

                        // Da qui in poi serve GetFileInfo: recupera metadati MTP solo per i file candidati
                        long infoStart = SyncTrace.StartTimer();
                        var file = _device.GetFileInfo(filePath);
                        folderTrace.RecordGetFileInfo(infoStart);

                        // REGOLA 1 fallback: nessuna data nel nome → usa LastWriteTime
                        if (!parsedNameTime.HasValue && file.LastWriteTime.HasValue)
                        {
                            DateTime lwt = DateTime.SpecifyKind(file.LastWriteTime.Value, DateTimeKind.Utc);
                            if (lwt < folderLastSync)
                                continue;
                        }

                        long remoteLength = (long)file.Length;
                        bool isOverwrite = existsLocally;

                        // REGOLA 2: file esiste con stessa dimensione → skip
                        if (isOverwrite && localLength == remoteLength)
                        {
                            result.IncrementSkipped();
                            continue;
                        }

                        DateTime? targetTime = parsedNameTime?.Time;
                        bool targetHasTime = parsedNameTime?.HasTime ?? false;

                        // File grandi (>= 50 MB): streaming diretto su file temporaneo senza passare per la RAM
                        if (remoteLength >= DirectToDiskThresholdBytes)
                        {
                            try
                            {
                                long dlStart = SyncTrace.StartTimer();
                                var (finalRelativePath, metaSuffix) = DownloadDirectlyToDisk(
                                    filePath,
                                    destinationFilePath,
                                    relativePath,
                                    targetTime,
                                    targetHasTime);
                                folderTrace.RecordDownload(dlStart, remoteLength);
                                if (isOverwrite)
                                {
                                    WriteColored($"[OVERWRITE] {finalRelativePath}{metaSuffix}", ConsoleColor.Yellow);
                                    result.IncrementOverwrite();
                                }
                                else
                                {
                                    WriteColored($"[DOWNLOAD] {finalRelativePath}{metaSuffix}", ConsoleColor.Green);
                                    result.IncrementDownloaded();
                                }
                            }
                            catch (Exception writeEx) when (IsFatalWriteError(writeEx))
                            {
                                WriteColored(
                                    $"[FATAL] Errore critico di scrittura su '{destinationFilePath}': {writeEx.Message}. Interruzione.",
                                    ConsoleColor.Red);
                                result.IncrementError();
                                Interlocked.Increment(ref folderErrors);
                                Interlocked.Exchange(ref fatalWriteFlag, 1);
                                folderCts.Cancel();
                                break;
                            }
                            continue;
                        }

                        // File piccoli/medi: lettura MTP pre-allocata sul thread principale (MTP non è thread-safe)
                        int initialCapacity = remoteLength > 0 && remoteLength <= int.MaxValue
                            ? (int)remoteLength
                            : 0;
                        var memoryStream = new MemoryStream(initialCapacity);
                        try
                        {
                            long dlStart = SyncTrace.StartTimer();
                            _device.DownloadFile(filePath, memoryStream);
                            folderTrace.RecordDownload(dlStart, remoteLength);
                            memoryStream.Position = 0;

                            var item = new WriteWorkItem(
                                destinationFilePath,
                                relativePath,
                                memoryStream,
                                targetTime,
                                targetHasTime,
                                isOverwrite);

                            await channel.Writer.WriteAsync(item, folderCts.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            memoryStream.Dispose();
                            break;
                        }
                        catch
                        {
                            memoryStream.Dispose();
                            throw;
                        }
                    }
                    catch (Exception fileEx)
                    {
                        if (IsDeviceDisconnected(fileEx))
                        {
                            WriteColored("[FATAL] Dispositivo disconnesso durante il trasferimento. Interruzione.", ConsoleColor.Red);
                            result.IncrementError();
                            Interlocked.Increment(ref folderErrors);
                            deviceDisconnected = true;
                            break;
                        }
                        WriteColored($"[ERROR] Fallimento durante la gestione del file {relativePath}. Errore: {fileEx.Message}", ConsoleColor.Red);
                        result.IncrementError();
                        Interlocked.Increment(ref folderErrors);
                    }
                }
            }
            catch (Exception ex)
            {
                if (IsDeviceDisconnected(ex))
                {
                    WriteColored("[FATAL] Dispositivo disconnesso. Interruzione.", ConsoleColor.Red);
                    result.IncrementError();
                    Interlocked.Increment(ref folderErrors);
                    deviceDisconnected = true;
                }
                else
                {
                    WriteColored($"[ERROR] Impossibile accedere alla cartella '{folder}'. Errore: {ex.Message}", ConsoleColor.Red);
                    result.IncrementError();
                    Interlocked.Increment(ref folderErrors);
                }
            }
            finally
            {
                // Flush garantito di tutti i file già scaricati per questa cartella, anche su disconnessione USB
                channel.Writer.TryComplete();
                await writerTask;
            }

            bool fatalWriteError = Volatile.Read(ref fatalWriteFlag) != 0;
            trace.FinishFolder(folderTrace, folder, WriteColored);

            // Checkpoint per cartella: salva subito su disco se completata senza errori
            if (!deviceDisconnected && !fatalWriteError && Volatile.Read(ref folderErrors) == 0)
            {
                syncState.LastSyncByFolder[folder] = syncStartTime;
                StateManager.WriteState(stateFilePath, syncState);
                Console.WriteLine($"[INFO] Checkpoint aggiornato per '{folder}': {syncStartTime.ToLocalTime()}");
            }
            else if (Volatile.Read(ref folderErrors) > 0)
            {
                WriteColored($"[WARN] Errori in '{folder}': checkpoint NON aggiornato.", ConsoleColor.Yellow);
            }

            if (deviceDisconnected || fatalWriteError)
            {
                trace.PrintSummary(WriteColored);
                return result;
            }
        }

        trace.PrintSummary(WriteColored);
        return result;
    }

    private async Task ProcessWriteChannelAsync(
        ChannelReader<WriteWorkItem> reader,
        SyncResult result,
        Action onError,
        Action onFatalWriteError)
    {
        await foreach (var item in reader.ReadAllAsync())
        {
            try
            {
                WriteStreamToDiskAtomic(item.DestinationPath, item.Stream);
                var (finalRelativePath, metaSuffix) = FinalizeMediaFile(
                    item.DestinationPath,
                    item.RelativePath,
                    item.TargetTime,
                    item.TargetHasTime);

                if (item.IsOverwrite)
                {
                    WriteColored($"[OVERWRITE] {finalRelativePath}{metaSuffix}", ConsoleColor.Yellow);
                    result.IncrementOverwrite();
                }
                else
                {
                    WriteColored($"[DOWNLOAD] {finalRelativePath}{metaSuffix}", ConsoleColor.Green);
                    result.IncrementDownloaded();
                }
            }
            catch (Exception writeEx)
            {
                if (IsFatalWriteError(writeEx))
                {
                    WriteColored(
                        $"[FATAL] Errore critico di scrittura per {item.DestinationPath}: {writeEx.Message}. Interruzione.",
                        ConsoleColor.Red);
                    result.IncrementError();
                    onError();
                    onFatalWriteError();
                }
                else
                {
                    WriteColored($"[ERROR] Scrittura fallita per {item.DestinationPath}: {writeEx.Message}", ConsoleColor.Red);
                    result.IncrementError();
                    onError();
                }
            }
            finally
            {
                item.Stream.Dispose();
            }
        }
    }

    private (string FinalRelativePath, string MetadataSuffix) DownloadDirectlyToDisk(
        string deviceFilePath,
        string destinationPath,
        string relativePath,
        DateTime? targetTime,
        bool targetHasTime)
    {
        EnsureParentDirectory(destinationPath);
        string tempPath = destinationPath + ".tmp";

        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, DiskBufferSize))
            {
                _device.DownloadFile(deviceFilePath, fs);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
            return FinalizeMediaFile(destinationPath, relativePath, targetTime, targetHasTime);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private void WriteStreamToDiskAtomic(string filePath, MemoryStream memoryStream)
    {
        EnsureParentDirectory(filePath);
        string tempPath = filePath + ".tmp";

        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, DiskBufferSize))
            {
                memoryStream.CopyTo(fs, DiskBufferSize);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private void EnsureParentDirectory(string filePath)
    {
        string? dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(dir))
            return;

        if (!_createdDirs.ContainsKey(dir))
        {
            Directory.CreateDirectory(dir);
            _createdDirs.TryAdd(dir, 0);
        }
    }

    private (string FinalRelativePath, string MetadataSuffix) FinalizeMediaFile(
        string filePath,
        string relativePath,
        DateTime? fallbackTime,
        bool fallbackHasTime)
    {
        // Unica lettura metadati per file: data di scatto EXIF/QuickTime + modello fotocamera + GPS
        MediaMetadata metadata = MediaMetadataHelper.ReadMetadata(filePath);
        DateTime? effectiveTime = metadata.CaptureDate ?? fallbackTime;
        string finalRelativePath = relativePath;

        if (_config.EnableSmartRenaming)
        {
            DateTime? renameTime = metadata.CaptureDate ?? (fallbackHasTime ? fallbackTime : null);
            if (renameTime.HasValue)
            {
                string renamedPath = ApplySmartRename(filePath, renameTime.Value);
                if (!string.Equals(renamedPath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    string? relDir = Path.GetDirectoryName(relativePath);
                    string newName = Path.GetFileName(renamedPath);
                    finalRelativePath = string.IsNullOrEmpty(relDir)
                        ? newName
                        : Path.Combine(relDir, newName);
                    filePath = renamedPath;
                }
            }
        }

        if (effectiveTime.HasValue)
        {
            File.SetLastWriteTime(filePath, effectiveTime.Value);
            File.SetCreationTime(filePath, effectiveTime.Value);
        }

        return (finalRelativePath, metadata.FormatLogSuffix());
    }

    private static readonly HashSet<string> PreservedModeTags =
        [with(StringComparer.OrdinalIgnoreCase), "HDR", "PORTRAIT", "NIGHT", "PANO"];

    private static string? ExtractPreservedTag(string currentPath)
    {
        string nameWithoutExt = Path.GetFileNameWithoutExtension(currentPath);
        foreach (string token in nameWithoutExt.Split(['_', '-', ' '], StringSplitOptions.RemoveEmptyEntries))
        {
            if (PreservedModeTags.Contains(token))
                return token.ToUpperInvariant();
        }
        return null;
    }

    private static string ApplySmartRename(string currentPath, DateTime captureTime)
    {
        string? dir = Path.GetDirectoryName(currentPath);
        if (string.IsNullOrEmpty(dir))
            return currentPath;

        string ext = Path.GetExtension(currentPath).ToLowerInvariant();
        string? tag = ExtractPreservedTag(currentPath);
        string tagSuffix = tag is null ? string.Empty : $"_{tag}";
        string baseName = $"{captureTime.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture)}{tagSuffix}";
        string candidate = Path.Combine(dir, $"{baseName}{ext}");

        if (string.Equals(candidate, currentPath, StringComparison.OrdinalIgnoreCase))
            return currentPath;

        long currentLength = new FileInfo(currentPath).Length;
        int suffix = 1;
        while (File.Exists(candidate))
        {
            if (new FileInfo(candidate).Length == currentLength)
            {
                // Stessa dimensione di un file già rinominato: evita duplicati
                TryDeleteFile(currentPath);
                return candidate;
            }

            candidate = Path.Combine(dir, $"{baseName}_{suffix}{ext}");
            suffix++;
        }

        File.Move(currentPath, candidate);
        return candidate;
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Ignora errori secondari di pulizia del file temporaneo
        }
    }

    private static string GetRelativePath(string deviceFilePath, string deviceRootPath)
    {
        string relativePath = deviceFilePath;
        if (relativePath.StartsWith(deviceRootPath, StringComparison.OrdinalIgnoreCase))
            relativePath = relativePath.Substring(deviceRootPath.Length);
        return relativePath.TrimStart('\\');
    }

    private static string GetDestinationPath(string deviceFolderPath, string deviceRootPath, string baseDestinationPath)
    {
        return Path.Combine(baseDestinationPath, GetRelativePath(deviceFolderPath, deviceRootPath));
    }

    private static Dictionary<string, long> BuildLocalFileIndex(string localFolderPath)
    {
        var index = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var dirInfo = new DirectoryInfo(localFolderPath);
        if (!dirInfo.Exists)
            return index;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        };

        foreach (var file in dirInfo.EnumerateFiles("*", options))
        {
            try
            {
                index[file.FullName] = file.Length;
            }
            catch
            {
                // Se un file locale non è leggibile, verrà gestito durante il ciclo principale
            }
        }

        return index;
    }

    private static bool IsDeviceDisconnected(Exception ex)
    {
        if (ex is System.Runtime.InteropServices.COMException com)
            return com.HResult == unchecked((int)0x8007001F)  // ERROR_GEN_FAILURE: disconnessione fisica
                || com.HResult == unchecked((int)0x80070141)  // ERROR_DEVICE_NOT_CONNECTED
                || com.HResult == unchecked((int)0x802A0006); // MTP_DEVICE_ERROR: stato interno corrotto
        return false;
    }

    private static bool IsFatalWriteError(Exception ex)
    {
        if (ex is DirectoryNotFoundException)
            return true;

        if (ex is IOException io)
        {
            return io.HResult == unchecked((int)0x80070070)  // ERROR_DISK_FULL
                || io.HResult == unchecked((int)0x80070027)  // ERROR_HANDLE_DISK_FULL
                || io.HResult == unchecked((int)0x80070003)  // ERROR_PATH_NOT_FOUND
                || io.HResult == unchecked((int)0x80070015)  // ERROR_NOT_READY
                || io.HResult == unchecked((int)0x80070037); // ERROR_DEV_NOT_EXIST
        }

        return false;
    }

    private static (DateTime Time, bool HasTime)? GetTimeFromFileName(string filePath)
    {
        // Opera su nameWithoutExt per evitare che l'estensione sposti gli indici
        string nameWithoutExt = Path.GetFileNameWithoutExtension(filePath);

        var dateMatch = DateRegex().Match(nameWithoutExt);
        if (!dateMatch.Success)
            return null;

        string dateString = dateMatch.Groups[1].Value;
        DateTime parsedDate = DateTime.ParseExact(
            dateString,
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeLocal);

        // Cerca HHMMSS adiacente alla data (opzionale '_' o '-', supporta millisecondi finali come 181419167)
        ReadOnlySpan<char> rest = nameWithoutExt.AsSpan(dateMatch.Index + dateMatch.Length);
        if (!rest.IsEmpty && (rest[0] == '_' || rest[0] == '-'))
            rest = rest[1..];

        if (rest.Length >= 6 &&
            TimeSpan.TryParseExact(rest[..6], "HHmmss", CultureInfo.InvariantCulture, out TimeSpan parsedTime))
        {
            return (parsedDate.Add(parsedTime), true);
        }

        return (parsedDate, false);
    }

    private static void WriteColored(string message, ConsoleColor color)
    {
        lock (ConsoleLock)
        {
            Console.ForegroundColor = color;
            Console.WriteLine(message);
            Console.ResetColor();
        }
    }

    [GeneratedRegex(@"(20\d{2}(?:0[1-9]|1[0-2])(?:0[1-9]|[12]\d|3[01]))")]
    private static partial Regex DateRegex();

    private sealed record WriteWorkItem(
        string DestinationPath,
        string RelativePath,
        MemoryStream Stream,
        DateTime? TargetTime,
        bool TargetHasTime,
        bool IsOverwrite);
}
