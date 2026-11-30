using System.IO;

namespace FileHashCalc;

/// <summary>
/// A file waiting for or undergoing hash calculation.
/// </summary>
public sealed class HashJob
{
    private long _bytesDone;

    public HashJob(string filePath, string algorithm, long size, string driveKey)
    {
        FilePath = filePath;
        Algorithm = algorithm;
        Size = size;
        DriveKey = driveKey;
    }

    public string FilePath { get; }
    public string FileName => Path.GetFileName(FilePath);
    public string Algorithm { get; }
    public long Size { get; }
    public string DriveKey { get; }

    /// <summary>Bytes processed so far. Written by the worker thread, read by the UI.</summary>
    public long BytesDone => Interlocked.Read(ref _bytesDone);

    internal void ReportFraction(double fraction) =>
        Interlocked.Exchange(ref _bytesDone, (long)(fraction * Size));
}

/// <summary>Totals of a queue run, from the first enqueued file until the queue was empty again.</summary>
public sealed record HashQueueSummary(int Completed, int Failed);

/// <summary>
/// Central queue for all hash calculations.
/// New files are appended to the running queue instead of starting a separate run.
/// Files on different drives are hashed in parallel; files on the same drive one after another,
/// so a single disk is not slowed down by concurrent reads.
/// </summary>
/// <remarks>
/// All members must be used from the UI thread. Only the hashing itself runs on the thread pool.
/// </remarks>
public sealed class HashQueue
{
    private readonly Dictionary<string, Queue<HashJob>> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _activeDrives = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<HashJob> _running = [];

    private long _completedBytes;

    /// <summary>Raised on the UI thread for every successfully hashed file.</summary>
    public event Action<HashResult>? FileCompleted;

    /// <summary>Raised on the UI thread for every file that could not be hashed.</summary>
    public event Action<string, Exception>? FileFailed;

    /// <summary>Raised on the UI thread once the last file is done; the counters are reset afterwards.</summary>
    public event Action<HashQueueSummary>? Drained;

    public int TotalCount { get; private set; }
    public int CompletedCount { get; private set; }
    public int FailedCount { get; private set; }
    public int DoneCount => CompletedCount + FailedCount;
    public long TotalBytes { get; private set; }

    public bool IsBusy => _running.Count > 0 || _pending.Count > 0;

    /// <summary>Files currently being hashed (at most one per drive).</summary>
    public IReadOnlyList<HashJob> Running => _running;

    /// <summary>Overall progress of all queued files between 0 and 1, weighted by file size.</summary>
    public double Progress
    {
        get
        {
            if (TotalCount == 0)
                return 0;

            if (TotalBytes == 0)
                return (double)DoneCount / TotalCount;

            long done = _completedBytes;
            foreach (var job in _running)
                done += job.BytesDone;

            return Math.Clamp((double)done / TotalBytes, 0, 1);
        }
    }

    /// <summary>Appends files to the queue and starts hashing them. Returns the number of files added.</summary>
    public int Enqueue(IEnumerable<string> filePaths, string algorithm)
    {
        int added = 0;

        foreach (var path in filePaths)
        {
            if (!File.Exists(path))
                continue;

            long size;
            try
            {
                size = new FileInfo(path).Length;
            }
            catch (Exception)
            {
                size = 0;
            }

            var job = new HashJob(path, algorithm, size, GetDriveKey(path));

            if (!_pending.TryGetValue(job.DriveKey, out var queue))
                _pending[job.DriveKey] = queue = new Queue<HashJob>();

            queue.Enqueue(job);
            TotalCount++;
            TotalBytes += size;
            added++;
        }

        StartWorkers();
        return added;
    }

    private void StartWorkers()
    {
        foreach (var driveKey in _pending.Keys)
        {
            if (_activeDrives.Add(driveKey))
                _ = RunDriveAsync(driveKey);
        }
    }

    private async Task RunDriveAsync(string driveKey)
    {
        // Let the caller finish its loop over _pending before this worker modifies it.
        await Task.Yield();

        try
        {
            while (_pending.TryGetValue(driveKey, out var queue))
            {
                var job = queue.Dequeue();
                if (queue.Count == 0)
                    _pending.Remove(driveKey);

                _running.Add(job);
                try
                {
                    var progress = new DirectProgress(job.ReportFraction);
                    var result = await Task.Run(() =>
                        HashService.ComputeHashAsync(job.FilePath, job.Algorithm, progress));

                    CompletedCount++;
                    _completedBytes += job.Size;
                    _running.Remove(job);
                    FileCompleted?.Invoke(result);
                }
                catch (Exception exc)
                {
                    FailedCount++;
                    _completedBytes += job.Size;
                    _running.Remove(job);
                    FileFailed?.Invoke(job.FilePath, exc);
                }
            }
        }
        finally
        {
            _activeDrives.Remove(driveKey);

            if (!IsBusy)
            {
                var summary = new HashQueueSummary(CompletedCount, FailedCount);
                TotalCount = CompletedCount = FailedCount = 0;
                TotalBytes = _completedBytes = 0;
                Drained?.Invoke(summary);
            }
        }
    }

    /// <summary>Drive letter ("C:\") or UNC share ("\\server\share") of a path.</summary>
    private static string GetDriveKey(string path)
    {
        try
        {
            return Path.GetPathRoot(Path.GetFullPath(path)) ?? string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    /// <summary>
    /// Progress handler that runs on the reporting thread instead of posting to the UI thread,
    /// so frequent reports do not flood the dispatcher. The UI polls <see cref="Progress"/> instead.
    /// </summary>
    private sealed class DirectProgress(Action<double> handler) : IProgress<double>
    {
        public void Report(double value) => handler(value);
    }
}
