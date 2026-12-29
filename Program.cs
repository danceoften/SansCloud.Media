using System;
using System.IO;
using System.Threading.Tasks;

namespace SansCloud.Media;

internal class Program
{
    private const string ConfigFileName = "config.json";
    private const string StateFileName = "sync_state.json";

    private static async Task<int> Main(string[] args)
    {
        Console.WriteLine("SansCloud.Media — Your Media. Your Machine.");
        Console.WriteLine();

        string baseDir = ResolveAppDirectory();
        string configFilePath = Path.Combine(baseDir, ConfigFileName);
        string stateFilePath = Path.Combine(baseDir, StateFileName);

        AppConfig? config;
        if (File.Exists(configFilePath))
        {
            var loadResult = ConfigurationLoader.Load(configFilePath);
            config = loadResult switch
            {
                AppConfig cfg => cfg,
                ConfigError err => PrintFatal<AppConfig>(err.Message),
                null => PrintFatal<AppConfig>("Configurazione vuota o non valida.")
            };
        }
        else
        {
            var created = ConfigWizard.Run(configFilePath);
            if (created == null)
                return 1;

            config = ConfigurationLoader.Validate(created) switch
            {
                AppConfig cfg => cfg,
                ConfigError err => PrintFatal<AppConfig>(err.Message),
                null => PrintFatal<AppConfig>("Configurazione vuota o non valida.")
            };
        }

        if (config == null)
            return 1;

        var destCheck = FileSynchronizer.EnsureDestinationReady(config.BaseDestinationPath);
        string? resolvedDestination = destCheck switch
        {
            DestinationReady ready => ready.Path,
            DestinationError err => PrintFatal<string>(err.Message),
            null => PrintFatal<string>("Errore durante la verifica della destinazione.")
        };

        if (resolvedDestination == null)
            return 1;

        config.BaseDestinationPath = resolvedDestination;

        SyncState syncState = StateManager.ReadState(stateFilePath);
        DateTime syncStartTime = DateTime.UtcNow;

        var device = DeviceConnector.FindDevice(config.DeviceName);
        if (device == null)
            return 1;

        using (device)
        {
            device.Connect();
            Console.WriteLine($"[INFO] Connesso a: {device.FriendlyName}");

            var synchronizer = new FileSynchronizer(config, device);
            var syncResult = await synchronizer.Run(syncState, stateFilePath, syncStartTime);

            Console.WriteLine("\n--- Riepilogo Sincronizzazione ---");
            Console.WriteLine($"File scaricati:   {syncResult.DownloadedCount}");
            Console.WriteLine($"File sovrascritti:{syncResult.OverwriteCount}");
            Console.WriteLine($"File saltati:     {syncResult.SkippedCount}");
            Console.WriteLine($"Errori:           {syncResult.ErrorCount}");
            Console.WriteLine("------------------------------------");

            if (syncResult.ErrorCount > 0)
            {
                Console.WriteLine("[WARN] Esecuzione completata con errori: i checkpoint delle cartelle in errore non sono stati aggiornati.");
                Console.WriteLine("[INFO] Disconnesso dal dispositivo.");
                return 1;
            }

            Console.WriteLine("[INFO] Disconnesso dal dispositivo.");
            return 0;
        }
    }

    private static string ResolveAppDirectory()
    {
        string cwdConfig = Path.Combine(Environment.CurrentDirectory, ConfigFileName);
        if (File.Exists(cwdConfig))
            return Environment.CurrentDirectory;

        string exeDirConfig = Path.Combine(AppContext.BaseDirectory, ConfigFileName);
        if (File.Exists(exeDirConfig))
            return AppContext.BaseDirectory;

        return Environment.CurrentDirectory;
    }

    private static T? PrintFatal<T>(string message) where T : class
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.WriteLine($"[FATAL] {message}");
        Console.ResetColor();
        return null;
    }
}
