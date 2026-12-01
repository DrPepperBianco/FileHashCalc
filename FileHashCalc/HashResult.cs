using System.IO;
using System.Text.Json.Serialization;

namespace FileHashCalc;

public class HashResult
{
    public string FilePath { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string Hash { get; set; } = string.Empty;
    public string Algorithm { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
    public long FileSize { get; set; }

    /// <summary>Last modification time of the file when it was hashed (null for entries from older versions).</summary>
    public DateTime? LastWriteTimeUtc { get; set; }

    /// <summary>True if the hash was taken from the archive instead of being calculated again.</summary>
    [JsonIgnore]
    public bool FromArchive { get; set; }

    [JsonIgnore]
    public string Source => FromArchive ? "Archiv" : string.Empty;

    [JsonIgnore]
    public string Directory => RemotePath.TryParse(FilePath, out var remote)
        ? remote.Directory
        : Path.GetDirectoryName(FilePath) ?? string.Empty;

    public HashResult Clone() => (HashResult)MemberwiseClone();
}
