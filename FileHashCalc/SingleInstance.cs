using System.IO;
using System.IO.Pipes;

namespace FileHashCalc;

public sealed class SingleInstance : IDisposable
{
    // Older versions created a Mutex under this name; see constructor.
    private const string InstanceName = "FileHashCalc_SingleInstance";
    private const string PipeName = "FileHashCalc_Pipe";

    private readonly Semaphore? _instanceMarker;
    private readonly bool _isFirst;
    private bool _disposed;
    private CancellationTokenSource? _cts;

    /// <summary>Raised on a background thread; the array is empty if the app was started again without files.</summary>
    public event Action<string[]>? FilesReceived;

    public SingleInstance()
    {
        // The named semaphore only marks that an instance is running: whoever creates it is the first
        // instance. It is never waited on or released, so (unlike a mutex) there is no thread affinity;
        // it disappears when the last handle is closed, at the latest when the process exits.
        try
        {
            _instanceMarker = new Semaphore(0, 1, InstanceName, out _isFirst);
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            // An older version holds a Mutex with this name, so an instance is already running.
            _isFirst = false;
        }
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

                // An empty line means: started again without files (just bring the window to the front).
                var line = await reader.ReadLineAsync(ct);
                if (line != null)
                    FilesReceived?.Invoke(line.Split('|', StringSplitOptions.RemoveEmptyEntries));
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
    /// Stops listening and closes the instance marker. Can be called from any thread and more than once
    /// (a second instance disposes in OnStartup and again in OnExit).
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts?.Cancel();
        _cts?.Dispose();
        _instanceMarker?.Dispose();
    }
}
