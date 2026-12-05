using System.IO;
using System.IO.Pipes;

namespace FileHashCalc;

public sealed class SingleInstance : IDisposable
{
    private const string MutexName = "FileHashCalc_SingleInstance";
    private const string PipeName = "FileHashCalc_Pipe";

    private readonly Mutex _mutex;
    private readonly bool _isFirst;
    private bool _ownsMutex;
    private bool _disposed;
    private CancellationTokenSource? _cts;

    public event Action<string[]>? FilesReceived;

    public SingleInstance()
    {
        // Only the first instance owns the mutex; later instances must not release it.
        _mutex = new Mutex(true, MutexName, out _isFirst);
        _ownsMutex = _isFirst;
    }

    public bool IsFirstInstance => _isFirst;

    public void SendToRunningInstance(string[] args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(3000);
            using var writer = new StreamWriter(client) { AutoFlush = true };
            writer.WriteLine(string.Join("|", args));
        }
        catch
        {
            // Running instance not reachable — ignore
        }
    }

    public void StartListening()
    {
        _cts = new CancellationTokenSource();
        Task.Run(() => ListenLoop(_cts.Token));
    }

    private async Task ListenLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server);

                var line = await reader.ReadLineAsync(ct);
                if (!string.IsNullOrEmpty(line))
                {
                    var files = line.Split('|', StringSplitOptions.RemoveEmptyEntries);
                    if (files.Length > 0)
                        FilesReceived?.Invoke(files);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch
            {
                // Pipe error — retry
            }
        }
    }

    /// <summary>
    /// Stops listening and releases the mutex if this instance owns it.
    /// Safe to call more than once (a second instance disposes in OnStartup and again in OnExit).
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts?.Cancel();
        _cts?.Dispose();

        if (_ownsMutex)
        {
            _ownsMutex = false;
            try
            {
                _mutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Called from a thread that does not own the mutex; it is freed when the process exits.
            }
        }

        _mutex.Dispose();
    }
}
