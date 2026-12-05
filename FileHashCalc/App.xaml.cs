using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FileHashCalc;

public partial class App : Application
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    private const int SW_RESTORE = 9;
    private SingleInstance? _singleInstance;

    private static readonly string ErrorLogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "FileHashCalc", "error.log");

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += App_DispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            LogError("Unbehandelte Ausnahme", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            LogError("Unbeobachtete Task-Ausnahme", args.Exception);
            args.SetObserved();
        };

        _singleInstance = new SingleInstance();

        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.SendToRunningInstance(e.Args);
            _singleInstance.Dispose();
            Shutdown();
            return;
        }

        var mainWindow = new MainWindow();

        _singleInstance.FilesReceived += files =>
        {
            mainWindow.Dispatcher.Invoke(() =>
            {
                // Started again without files: the user wants the window. With files: as configured.
                if (files.Length == 0 || SettingsStore.Load().BringToFront)
                    BringToFront(mainWindow);
                if (files.Length > 0)
                    mainWindow.EnqueueFiles(files);
            });
        };

        _singleInstance.StartListening();
        mainWindow.Show();

        if (e.Args.Length > 0)
        {
            mainWindow.EnqueueFiles(e.Args);
        }
    }

    private static void BringToFront(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (IsIconic(hwnd))
            ShowWindow(hwnd, SW_RESTORE);
        SetForegroundWindow(hwnd);
        window.Activate();
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        LogError("Unerwarteter Fehler", e.Exception);
        MessageBox.Show(
            $"Unerwarteter Fehler: {e.Exception.Message}\n\nDetails stehen in:\n{ErrorLogPath}",
            "FileHashCalc", MessageBoxButton.OK, MessageBoxImage.Error);

        // Keep the app running instead of a crash dialog; results and archive are saved separately.
        e.Handled = true;
    }

    private static void LogError(string context, Exception? exception)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ErrorLogPath)!);
            File.AppendAllText(ErrorLogPath,
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {context}{Environment.NewLine}{exception}{Environment.NewLine}{Environment.NewLine}");
        }
        catch
        {
            // Logging must never cause another error.
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ThemeManager.Shutdown();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }
}
