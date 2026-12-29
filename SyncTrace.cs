using System;
using System.Diagnostics;

namespace SansCloud.Media;

internal sealed class SyncTrace
{
#if DEBUG
    private readonly long _runStartTs = Stopwatch.GetTimestamp();
    private long _totalGetFileInfoCount;
    private TimeSpan _totalGetFileInfoTime;
    private long _totalDownloadCount;
    private long _totalDownloadBytes;
    private TimeSpan _totalDownloadTime;
    private TimeSpan _totalLocalIndexTime;
#endif

    internal sealed class FolderMetrics
    {
#if DEBUG
        private readonly long _folderStartTs = Stopwatch.GetTimestamp();
        private long _localIndexTimeTicks;
        private int _localFileCount;
        private int _seenCount;
        private int _filter1Skipped;
        private int _filter2Skipped;
        private int _getFileInfoCount;
        private TimeSpan _getFileInfoTime;
        private int _downloadCount;
        private long _downloadBytes;
        private TimeSpan _downloadTime;
#endif

        [Conditional("DEBUG")]
        public void RecordLocalIndex(long startTs, int localFileCount)
        {
#if DEBUG
            _localIndexTimeTicks = Stopwatch.GetTimestamp() - startTs;
            _localFileCount = localFileCount;
#endif
        }

        [Conditional("DEBUG")]
        public void IncrementSeen()
        {
#if DEBUG
            _seenCount++;
#endif
        }

        [Conditional("DEBUG")]
        public void IncrementFilter1Skipped()
        {
#if DEBUG
            _filter1Skipped++;
#endif
        }

        [Conditional("DEBUG")]
        public void IncrementFilter2Skipped()
        {
#if DEBUG
            _filter2Skipped++;
#endif
        }

        [Conditional("DEBUG")]
        public void RecordGetFileInfo(long startTs)
        {
#if DEBUG
            _getFileInfoCount++;
            _getFileInfoTime += Stopwatch.GetElapsedTime(startTs);
#endif
        }

        [Conditional("DEBUG")]
        public void RecordDownload(long startTs, long bytes)
        {
#if DEBUG
            _downloadCount++;
            _downloadBytes += bytes;
            _downloadTime += Stopwatch.GetElapsedTime(startTs);
#endif
        }

#if DEBUG
        internal void AccumulateAndPrint(SyncTrace owner, string folder, Action<string, ConsoleColor> writeColored)
        {
            TimeSpan localIndexTime = Stopwatch.GetElapsedTime(0, _localIndexTimeTicks);
            TimeSpan folderElapsed = Stopwatch.GetElapsedTime(_folderStartTs);

            owner._totalLocalIndexTime += localIndexTime;
            owner._totalGetFileInfoCount += _getFileInfoCount;
            owner._totalGetFileInfoTime += _getFileInfoTime;
            owner._totalDownloadCount += _downloadCount;
            owner._totalDownloadBytes += _downloadBytes;
            owner._totalDownloadTime += _downloadTime;

            double mb = _downloadBytes / (1024.0 * 1024.0);
            writeColored(
                $"[TRACE] '{folder}' | tot={folderElapsed.TotalMilliseconds:F0}ms | " +
                $"idx={_localFileCount} ({localIndexTime.TotalMilliseconds:F0}ms) | " +
                $"seen={_seenCount} f1={_filter1Skipped} f2={_filter2Skipped} | " +
                $"getInfo={_getFileInfoCount} ({_getFileInfoTime.TotalMilliseconds:F0}ms) | " +
                $"dl={_downloadCount} ({mb:F1} MB, {_downloadTime.TotalMilliseconds:F0}ms)",
                ConsoleColor.DarkGray);
        }
#endif
    }

    public FolderMetrics StartFolder() => new();

    [Conditional("DEBUG")]
    public void FinishFolder(FolderMetrics metrics, string folder, Action<string, ConsoleColor> writeColored)
    {
#if DEBUG
        metrics.AccumulateAndPrint(this, folder, writeColored);
#endif
    }

    [Conditional("DEBUG")]
    public void PrintSummary(Action<string, ConsoleColor> writeColored)
    {
#if DEBUG
        TimeSpan totalElapsed = Stopwatch.GetElapsedTime(_runStartTs);
        double totalMb = _totalDownloadBytes / (1024.0 * 1024.0);
        writeColored(
            $"[TRACE] TOTALE | elapsed={totalElapsed.TotalSeconds:F2}s | " +
            $"localIdx={_totalLocalIndexTime.TotalMilliseconds:F0}ms | " +
            $"getInfo={_totalGetFileInfoCount} ({_totalGetFileInfoTime.TotalMilliseconds:F0}ms) | " +
            $"dl={_totalDownloadCount} ({totalMb:F1} MB, {_totalDownloadTime.TotalMilliseconds:F0}ms)",
            ConsoleColor.DarkGray);
#endif
    }

    public static long StartTimer()
    {
#if DEBUG
        return Stopwatch.GetTimestamp();
#else
        return 0;
#endif
    }
}
