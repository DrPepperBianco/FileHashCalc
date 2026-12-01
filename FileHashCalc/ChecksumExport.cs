using System.IO;
using System.Text;

namespace FileHashCalc;

/// <summary>
/// Creates a checksum file in the format of the GNU coreutils (sha256sum etc.),
/// so a copy can be verified on Linux with e.g. <c>sha256sum -c dateien.sha256</c>.
/// Paths are written relative to the common folder of all files, with forward slashes.
/// </summary>
public sealed class ChecksumExport
{
    private static readonly Dictionary<string, (string Extension, string Tool)> Formats = new()
    {
        ["MD5"] = (".md5", "md5sum"),
        ["SHA-1"] = (".sha1", "sha1sum"),
        ["SHA-256"] = (".sha256", "sha256sum"),
        ["SHA-384"] = (".sha384", "sha384sum"),
        ["SHA-512"] = (".sha512", "sha512sum"),
    };

    private readonly string _content;

    private ChecksumExport(string content, int count, string extension, string tool,
        string suggestedFileName, string? localBaseDirectory)
    {
        _content = content;
        Count = count;
        Extension = extension;
        Tool = tool;
        SuggestedFileName = suggestedFileName;
        LocalBaseDirectory = localBaseDirectory;
    }

    public int Count { get; }
    public string Extension { get; }

    /// <summary>Linux tool to verify the file with, e.g. "sha256sum".</summary>
    public string Tool { get; }

    public string SuggestedFileName { get; }

    /// <summary>Common folder of local files (where the checksum file belongs), null for remote files.</summary>
    public string? LocalBaseDirectory { get; }

    /// <exception cref="InvalidOperationException">The entries cannot be written into one checksum file.</exception>
    public static ChecksumExport Create(IReadOnlyList<HashResult> entries)
    {
        if (entries.Count == 0)
            throw new InvalidOperationException("Die Liste ist leer.");

        var algorithms = entries.Select(e => e.Algorithm).Distinct().ToList();
        if (algorithms.Count > 1)
            throw new InvalidOperationException(
                $"Die Einträge verwenden verschiedene Algorithmen ({string.Join(", ", algorithms)}).\n" +
                "Bitte nur Einträge eines Algorithmus markieren.");

        if (!Formats.TryGetValue(algorithms[0], out var format))
            throw new InvalidOperationException($"Unbekannter Algorithmus: {algorithms[0]}");

        // Group by location: "" for local files, "user@host" for remote files.
        var files = entries.Select(e => RemotePath.TryParse(e.FilePath, out var remote)
                ? (Location: remote.Target, Segments: remote.Path.Split('/'), Entry: e)
                : (Location: string.Empty, Segments: Path.GetFullPath(e.FilePath).Split('\\', '/'), Entry: e))
            .ToList();

        if (files.Select(f => f.Location).Distinct().Count() > 1)
            throw new InvalidOperationException(
                "Die Einträge liegen auf verschiedenen Rechnern. Bitte nur Dateien eines Rechners markieren.");

        var isLocal = files[0].Location.Length == 0;
        var comparer = isLocal ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        // Longest common folder of all files (the last segment is the file name).
        var common = files[0].Segments[..^1];
        foreach (var file in files.Skip(1))
        {
            var folder = file.Segments[..^1];
            var length = 0;
            while (length < common.Length && length < folder.Length && comparer.Equals(common[length], folder[length]))
                length++;
            common = common[..length];
        }

        if (common.Length == 0)
            throw new InvalidOperationException(
                "Die Dateien haben keinen gemeinsamen Ordner (z. B. verschiedene Laufwerke).");

        var duplicates = files.GroupBy(f => string.Join('/', f.Segments), comparer).Where(g => g.Count() > 1).ToList();
        if (duplicates.Count > 0)
            throw new InvalidOperationException(
                $"„{duplicates[0].First().Entry.FileName}“ ist mehrfach enthalten.");

        var builder = new StringBuilder();
        foreach (var file in files.OrderBy(f => string.Join('/', f.Segments), comparer))
        {
            var relative = string.Join('/', file.Segments[common.Length..]);
            // Two spaces = text mode; Unix line endings so the Linux tools read the names correctly.
            builder.Append(file.Entry.Hash).Append("  ").Append(relative).Append('\n');
        }

        var folderName = common.LastOrDefault(s => s.Length > 0 && !s.EndsWith(':')) ?? "pruefsummen";
        var baseDirectory = isLocal ? string.Join('\\', common) + "\\" : null;

        return new ChecksumExport(builder.ToString(), files.Count, format.Extension, format.Tool,
            folderName + format.Extension, baseDirectory);
    }

    public void Save(string path) => File.WriteAllText(path, _content, new UTF8Encoding(false));
}
