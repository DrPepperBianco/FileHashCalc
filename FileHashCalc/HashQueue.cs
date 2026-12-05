using System.IO;

namespace FileHashCalc;

/// <summary>
/// A file waiting for or undergoing hash calculation.
/// </summary>
public sealed class HashJob
{
    private long _bytesDone;

    public HashJob(string filePath, string algorithm, long size, DateTime? lastWriteTimeUtc,
        string driveKey, bool force, RemotePath? remote)
    {
        FilePath = filePath;
        Algorithm = algorithm;
        Size = size;
        LastWriteTimeUtc = lastWriteTimeUtc;
        DriveKey = driveKey;
        Force = force;
        Remote = remote;
    }

    public string FilePath { get; }
    public string FileName => Remote?.FileName ?? Path.GetFileName(FilePath);
    public string Algorithm { get; }

    /// <summary>File size; 0 for remote files, whose size is only known after hashing.</summary>
    public long Size { get; }

    public DateTime? LastWriteTimeUtc { get; }

    /// <summary>Drive root for local files, "user@host" for remote files.</summary>
    public string DriveKey { get; }

    /// <summary>Recalculate even if the archive has a hash for the unchanged file.</summary>
    public bool Force { get; }

    public RemotePath? Remote { get; }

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
/// so a single disk is not slowed down by concurrent reads. Remote files are hashed in parallel
/// per host. Unchanged files known to the <see cref="HashArchive"/> are not hashed again.
/// </summary>
/// <remarks>
/// All members must be used from the UI thread. Only the hashing itself runs on the thread pool.
/// </remarks>
public sealed class HashQueue
{
    // One ordered list for all drives: the position is the priority. Each drive worker takes the
    // first waiting job of its drive, so reordering works across drives.
    private readonly List<HashJob> _pending = [];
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

    /// <summary>Files waiting to be hashed, in the order they will be processed.</summary>
    public IReadOnlyList<HashJob> Pending => _pending;

    /// <summary>Moves a waiting file one position up (earlier).</summary>
    public void MoveUp(HashJob job) => Move(job, -1);

    /// <summary>Moves a waiting file one position down (later).</summary>
    public void MoveDown(HashJob job) => Move(job, +1);

    /// <summary>Moves waiting files to the front of the queue, keeping their order.</summary>
    public void MoveToFront(IReadOnlyList<HashJob> jobs)
    {
        var selected = _pending.Where(jobs.Contains).ToList();
        _pending.RemoveAll(selected.Contains);
        _pending.InsertRange(0, selected);
    }

    /// <summary>Moves waiting files to the end of the queue, keeping their order.</summary>
    public void MoveToEnd(IReadOnlyList<HashJob> jobs)
    {
        var selected = _pending.Where(jobs.Contains).ToList();
        _pending.RemoveAll(selected.Contains);
        _pending.AddRange(selected);
    }

    /// <summary>Removes waiting files from the queue. Files already being hashed are not affected.</summary>
    public int Remove(IReadOnlyList<HashJob> jobs)
    {
        int removed = 0;
        foreach (var job in jobs)
        {
            if (_pending.Remove(job))
            {
                TotalCount--;
                TotalBytes -= job.Size;
                removed++;
            }
        }
        return removed;
    }

    private void Move(HashJob job, int offset)
    {
        var index = _pending.IndexOf(job);
        var target = index + offset;
        if (index < 0 || target < 0 || target >= _pending.Count)
            return;

        _pending.RemoveAt(index);
        _pending.Insert(target, job);
    }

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

    /// <summary>
    /// Appends files to the queue and starts hashing them. Folders are added with all files in them,
    /// <c>user@host:/path</c> entries are hashed on that machine via SSH.
    /// Returns the number of files added.
    /// </summary>
    /// <param name="force">Recalculate even if the archive knows the unchanged file.</param>
    public int Enqueue(IEnumerable<string> paths, string algorithm, bool force = false)
    {
        int added = 0;

        foreach (var path in ExpandPaths(paths))
        {
            HashJob job;
            if (RemotePath.TryParse(path, out var remote))
            {
                job = new HashJob(remote.ToString(), algorithm, 0, null, remote.Target, force, remote);
            }
            else
            {
                long size = 0;
                DateTime? lastWrite = null;
                try
                {
                    var info = new FileInfo(path);
                    size = info.Length;
                    lastWrite = info.LastWriteTimeUtc;
                }
                catch (Exception)
                {
                }

                job = new HashJob(path, algorithm, size, lastWrite, GetDriveKey(path), force, null);
            }

            _pending.Add(job);
            TotalCount++;
            TotalBytes += job.Size;
            added++;
        }

        StartWorkers();
        return added;
    }

    private void StartWorkers()
    {
        foreach (var driveKey in _pending.Select(j => j.DriveKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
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
            while (true)
            {
                var index = _pending.FindIndex(j => string.Equals(j.DriveKey, driveKey, StringComparison.OrdinalIgnoreCase));
                if (index < 0)
                    break;

                var job = _pending[index];
                _pending.RemoveAt(index);

                _running.Add(job);
                try
                {
                    var result = await ComputeAsync(job);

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

    private static async Task<HashResult> ComputeAsync(HashJob job)
    {
        var known = job.Force ? null : HashArchive.Find(job.FilePath, job.Algorithm);

        if (job.Remote != null)
            return await RemoteHashService.ComputeHashAsync(job.Remote, job.Algorithm, known);

        if (known != null && known.FileSize == job.Size && known.LastWriteTimeUtc == job.LastWriteTimeUtc)
        {
            known.FromArchive = true;
            job.ReportFraction(1);
            return known;
        }

        var progress = new DirectProgress(job.ReportFraction);
        var result = await Task.Run(() =>
            HashService.ComputeHashAsync(job.FilePath, job.Algorithm, progress));
        result.LastWriteTimeUtc = job.LastWriteTimeUtc;
        return result;
    }

    /// <summary>Resolves folders to the files in them (including subfolders) and drops paths that do not exist.</summary>
    private static IEnumerable<string> ExpandPaths(IEnumerable<string> paths)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };

        foreach (var raw in paths)
        {
            var path = raw.Trim().Trim('"');
            if (path.Length == 0)
                continue;

            if (RemotePath.IsRemote(path) || File.Exists(path))
            {
                yield return path;
            }
            else if (Directory.Exists(path))
            {
                foreach (var file in Directory.EnumerateFiles(path, "*", options))
                    yield return file;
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
