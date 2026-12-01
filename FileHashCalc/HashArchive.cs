using System.IO;
using System.Text.Json;

namespace FileHashCalc;

/// <summary>
/// Remembers every hash ever calculated, independent of the visible list.
/// Clearing the list keeps the archive; a file that has not changed since
/// (same size and modification time) gets its known hash without recalculation.
/// </summary>
/// <remarks>Used from the UI thread only.</remarks>
public static class HashArchive
{
    private static readonly string StorePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FileHashCalc", "archive.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    private static Dictionary<string, HashResult>? _entries;
    private static bool _dirty;

    private static Dictionary<string, HashResult> Entries => _entries ??= Load();

    public static int Count => Entries.Count;

    /// <summary>True if no archive file existed yet when the archive was first loaded.</summary>
    public static bool IsNew { get; private set; }

    /// <summary>Returns the archived result for a file and algorithm, or null.</summary>
    public static HashResult? Find(string filePath, string algorithm) =>
        Entries.TryGetValue(Key(filePath, algorithm), out var entry) ? entry.Clone() : null;

    public static void Add(HashResult result)
    {
        var entry = result.Clone();
        entry.FromArchive = false;
        Entries[Key(entry.FilePath, entry.Algorithm)] = entry;
        _dirty = true;
    }

    public static void Remove(string filePath, string algorithm) =>
        _dirty |= Entries.Remove(Key(filePath, algorithm));

    public static void Clear()
    {
        Entries.Clear();
        _dirty = true;
        Save();
    }

    /// <summary>Removes entries of local files that no longer exist. Remote entries are kept.</summary>
    public static int RemoveMissingLocalFiles()
    {
        var missing = Entries
            .Where(e => !RemotePath.IsRemote(e.Value.FilePath) && !File.Exists(e.Value.FilePath))
            .Select(e => e.Key)
            .ToList();

        foreach (var key in missing)
            Entries.Remove(key);

        if (missing.Count > 0)
        {
            _dirty = true;
            Save();
        }

        return missing.Count;
    }

    /// <summary>Writes the archive to disk if it was changed.</summary>
    public static void Save()
    {
        if (!_dirty || _entries == null)
            return;

        var dir = Path.GetDirectoryName(StorePath)!;
        Directory.CreateDirectory(dir);

        // Write to a temp file first so a crash does not leave a truncated archive.
        var tempPath = StorePath + ".tmp";
        File.WriteAllText(tempPath, JsonSerializer.Serialize(_entries.Values, JsonOptions));
        File.Move(tempPath, StorePath, overwrite: true);
        _dirty = false;
    }

    /// <summary>
    /// Lookup key: algorithm plus path. Local Windows paths are case-insensitive,
    /// remote (Linux) paths are not.
    /// </summary>
    public static string Key(string filePath, string algorithm)
    {
        string path;
        if (RemotePath.IsRemote(filePath))
        {
            path = filePath;
        }
        else
        {
            try
            {
                path = Path.GetFullPath(filePath).ToUpperInvariant();
            }
            catch (Exception)
            {
                path = filePath.ToUpperInvariant();
            }
        }

        return algorithm + "\n" + path;
    }

    private static Dictionary<string, HashResult> Load()
    {
        var entries = new Dictionary<string, HashResult>();
        IsNew = !File.Exists(StorePath);
        if (IsNew)
            return entries;

        try
        {
            var list = JsonSerializer.Deserialize<List<HashResult>>(File.ReadAllText(StorePath), JsonOptions) ?? [];
            foreach (var entry in list)
                entries[Key(entry.FilePath, entry.Algorithm)] = entry;
        }
        catch (Exception)
        {
            // Keep a corrupt archive for inspection instead of overwriting it silently.
            try
            {
                File.Copy(StorePath, StorePath + ".corrupt", overwrite: true);
            }
            catch (Exception)
            {
            }
        }

        return entries;
    }
}
