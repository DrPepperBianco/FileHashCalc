using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace FileHashCalc;

/// <summary>
/// Hashes a file on another machine through the OpenSSH client (ssh.exe, built into Windows 10/11)
/// using the standard coreutils tools on the server (sha256sum etc.). Nothing has to be installed there.
/// </summary>
/// <remarks>
/// Requires key-based login (ssh-agent or a key without passphrase), because no password prompt can be shown.
/// </remarks>
public static class RemoteHashService
{
    private static readonly Dictionary<string, string> Tools = new()
    {
        ["MD5"] = "md5sum",
        ["SHA-1"] = "sha1sum",
        ["SHA-256"] = "sha256sum",
        ["SHA-384"] = "sha384sum",
        ["SHA-512"] = "sha512sum",
    };

    /// <summary>
    /// Returns the hash of a remote file. If <paramref name="known"/> is given and size and
    /// modification time on the server still match, the known result is returned without hashing.
    /// </summary>
    public static async Task<HashResult> ComputeHashAsync(
        RemotePath remote, string algorithm, HashResult? known, CancellationToken cancellationToken = default)
    {
        if (!Tools.TryGetValue(algorithm, out var tool))
            throw new ArgumentException($"Unbekannter Algorithmus: {algorithm}");

        var knownState = known is { LastWriteTimeUtc: { } knownTime }
            ? $"{known.FileSize} {new DateTimeOffset(DateTime.SpecifyKind(knownTime, DateTimeKind.Utc)).ToUnixTimeSeconds()}"
            : string.Empty;

        // Sent to "sh -s" via stdin, so it works regardless of the user's login shell.
        var script = new StringBuilder()
            .Append("p=").Append(ShellPath(remote.Path)).Append('\n')
            .Append("s=$(stat -L -c '%s %Y' -- \"$p\") || exit 1\n")
            .Append("echo \"$s\"\n")
            .Append("[ \"$s\" = ").Append(ShellQuote(knownState)).Append(" ] && exit 0\n")
            .Append(tool).Append(" -b -- \"$p\"\n")
            .ToString();

        var (exitCode, output, error) = await RunSshAsync(remote.Target, script, cancellationToken);
        if (exitCode != 0)
        {
            var message = string.IsNullOrWhiteSpace(error) ? $"ssh beendet mit Code {exitCode}" : error.Trim();
            throw new InvalidOperationException(message);
        }

        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
            throw new InvalidOperationException("Keine Antwort vom Server");

        var state = lines[0].Split(' ');
        if (state.Length != 2 ||
            !long.TryParse(state[0], NumberStyles.None, CultureInfo.InvariantCulture, out var size) ||
            !long.TryParse(state[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var mtime))
            throw new InvalidOperationException($"Unerwartete Antwort vom Server: {lines[0]}");

        if (lines.Length == 1)
        {
            if (known == null)
                throw new InvalidOperationException("Server hat keinen Hash geliefert");

            var cached = known.Clone();
            cached.FromArchive = true;
            return cached;
        }

        // Output: "<hash> *<name>"; names with special characters get a leading backslash.
        var hash = lines[1].TrimStart('\\').Split(' ', 2)[0].ToLowerInvariant();
        if (hash.Length == 0 || !hash.All(Uri.IsHexDigit))
            throw new InvalidOperationException($"Unerwartete Antwort vom Server: {lines[1]}");

        return new HashResult
        {
            FilePath = remote.ToString(),
            FileName = remote.FileName,
            Hash = hash,
            Algorithm = algorithm,
            Timestamp = DateTime.Now,
            FileSize = size,
            LastWriteTimeUtc = DateTimeOffset.FromUnixTimeSeconds(mtime).UtcDateTime,
        };
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunSshAsync(
        string target, string script, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("ssh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add("BatchMode=yes");
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add("ConnectTimeout=15");
        startInfo.ArgumentList.Add("--");
        startInfo.ArgumentList.Add(target);
        startInfo.ArgumentList.Add("sh -s");

        Process process;
        try
        {
            process = Process.Start(startInfo) ?? throw new InvalidOperationException("ssh konnte nicht gestartet werden");
        }
        catch (Win32Exception)
        {
            throw new InvalidOperationException(
                "ssh wurde nicht gefunden. Bitte den OpenSSH-Client installieren (Windows-Einstellungen → Optionale Features).");
        }

        using (process)
        {
            var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);

            // Unix line endings, otherwise the remote shell sees "\r" as part of the commands.
            await process.StandardInput.WriteAsync(script.Replace("\r\n", "\n").AsMemory(), cancellationToken);
            process.StandardInput.Close();

            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await outputTask, await errorTask);
        }
    }

    /// <summary>Quotes a path for sh; a leading "~/" stays expandable.</summary>
    private static string ShellPath(string path)
    {
        if (path == "~")
            return "\"$HOME\"";
        if (path.StartsWith("~/", StringComparison.Ordinal))
            return "\"$HOME\"/" + ShellQuote(path[2..]);
        return ShellQuote(path);
    }

    private static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
