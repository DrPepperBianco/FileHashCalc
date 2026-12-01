using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace FileHashCalc;

/// <summary>
/// A file on another machine reachable via SSH, written as <c>user@host:/path</c> or <c>host:/path</c>
/// (the same notation as scp and rsync).
/// </summary>
public sealed partial record RemotePath(string Target, string Path)
{
    // Host needs at least two characters so that Windows drive letters ("C:/...") are not mistaken for hosts.
    [GeneratedRegex(@"^(?<target>(?:[A-Za-z0-9._][A-Za-z0-9._-]*@)?[A-Za-z0-9][A-Za-z0-9._-]+):(?<path>[/~].*)$")]
    private static partial Regex Pattern();

    public string FileName
    {
        get
        {
            var trimmed = Path.TrimEnd('/');
            var index = trimmed.LastIndexOf('/');
            return index >= 0 ? trimmed[(index + 1)..] : trimmed;
        }
    }

    public string Directory
    {
        get
        {
            var index = Path.TrimEnd('/').LastIndexOf('/');
            return $"{Target}:{(index > 0 ? Path[..index] : "/")}";
        }
    }

    public override string ToString() => $"{Target}:{Path}";

    public static bool TryParse(string? text, [NotNullWhen(true)] out RemotePath? remote)
    {
        remote = null;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var match = Pattern().Match(text.Trim());
        if (!match.Success)
            return false;

        remote = new RemotePath(match.Groups["target"].Value, match.Groups["path"].Value);
        return true;
    }

    public static bool IsRemote(string path) => TryParse(path, out _);
}
