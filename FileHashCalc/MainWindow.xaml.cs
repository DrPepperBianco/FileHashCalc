using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FileHashCalc;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<HashResult> _results = [];
    private readonly HashQueue _queue = new();
    private QueueWindow? _queueWindow;
    private readonly List<string> _failures = [];
    private readonly DispatcherTimer _progressTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private Dictionary<string, Brush?> _colorMap = new(StringComparer.OrdinalIgnoreCase);

    // Material Design Icons (Apache 2.0) — viewBox 0 0 24 24
    private static readonly Geometry IconSun = Geometry.Parse(
        "M12,7A5,5 0 0,1 17,12A5,5 0 0,1 12,17A5,5 0 0,1 7,12A5,5 0 0,1 12,7M12,9A3,3 0 0,0 9,12A3,3 0 0,0 12,15A3,3 0 0,0 15,12A3,3 0 0,0 12,9M12,2L14.39,5.42C13.65,5.15 12.84,5 12,5C11.16,5 10.35,5.15 9.61,5.42L12,2M3.34,7L7.5,6.65C6.9,7.16 6.36,7.78 5.94,8.5C5.5,9.24 5.25,10 5.11,10.79L3.34,7M3.36,17L5.12,13.23C5.26,14 5.53,14.78 5.95,15.5C6.37,16.24 6.91,16.86 7.5,17.37L3.36,17M20.65,7L18.88,10.79C18.74,10 18.47,9.23 18.05,8.5C17.63,7.78 17.1,7.15 16.5,6.64L20.65,7M20.64,17L16.5,17.36C17.09,16.85 17.62,16.22 18.04,15.5C18.46,14.77 18.73,14 18.87,13.21L20.64,17M12,22L9.59,18.56C10.33,18.83 11.14,19 12,19C12.82,19 13.63,18.83 14.37,18.56L12,22Z");
    private static readonly Geometry IconMoon = Geometry.Parse(
        "M17.75,4.09L15.22,6.03L16.13,9.09L13.5,7.28L10.87,9.09L11.78,6.03L9.25,4.09L12.44,4L13.5,1L14.56,4L17.75,4.09M21.25,11L19.61,12.25L20.2,14.23L18.5,13.06L16.8,14.23L17.39,12.25L15.75,11L17.81,10.95L18.5,9L19.19,10.95L21.25,11M18.97,15.95C19.8,15.87 20.69,17.05 20.16,17.8C19.84,18.25 19.5,18.67 19.08,19.07C15.17,23 8.84,23 4.94,19.07C1.03,15.17 1.03,8.83 4.94,4.93C5.34,4.53 5.76,4.17 6.21,3.85C6.96,3.32 8.14,4.21 8.06,5.04C7.79,7.9 8.75,10.87 10.95,13.06C13.14,15.26 16.1,16.22 18.97,15.95M17.33,17.97C14.5,17.81 11.7,16.64 9.53,14.5C7.36,12.31 6.2,9.5 6.04,6.68C3.23,9.82 3.34,14.64 6.35,17.66C9.37,20.67 14.19,20.78 17.33,17.97Z");
    private static readonly Geometry IconSunMoon = Geometry.Parse(
        "M7.5,2C5.71,3.15 4.5,5.18 4.5,7.5C4.5,9.82 5.71,11.85 7.53,13C4.46,13 2,10.54 2,7.5A5.5,5.5 0 0,1 7.5,2M19.07,3.5L20.5,4.93L4.93,20.5L3.5,19.07L19.07,3.5M12.89,5.93L11.41,5L9.97,6L10.39,4.3L9,3.24L10.75,3.12L11.33,1.47L12,3.1L13.73,3.13L12.38,4.26L12.89,5.93M9.59,9.54L8.43,8.81L7.31,9.59L7.65,8.27L6.56,7.44L7.92,7.35L8.37,6.06L8.88,7.33L10.24,7.36L9.19,8.23L9.59,9.54M19,13.5A5.5,5.5 0 0,1 13.5,19C12.28,19 11.15,18.6 10.24,17.93L17.93,10.24C18.6,11.15 19,12.28 19,13.5M14.6,20.08L17.37,18.93L17.13,22.28L14.6,20.08M18.93,17.38L20.08,14.61L22.28,17.15L18.93,17.38M20.08,12.42L18.94,9.64L22.28,9.88L20.08,12.42M9.63,18.93L12.4,20.08L9.87,22.27L9.63,18.93Z");

    public MainWindow()
    {
        InitializeComponent();

        ThemeManager.Init();
        ThemeManager.ThemeChanged += () => RefreshColors();
        ThemeManager.ThemeChanged += UpdateThemeButton;
        UpdateThemeButton();

        var settings = SettingsStore.Load();
        AlgorithmCombo.ItemsSource = HashService.SupportedAlgorithms;
        AlgorithmCombo.SelectedItem = settings.DefaultAlgorithm;

        _results = new ObservableCollection<HashResult>(ResultStore.Load());

        // First start with archive: take over the hashes already in the list.
        // (Count loads the archive, which sets IsNew.)
        if (HashArchive.Count == 0 && HashArchive.IsNew)
        {
            foreach (var result in _results)
            {
                if (HashArchive.Find(result.FilePath, result.Algorithm) == null)
                    HashArchive.Add(result);
            }
            HashArchive.Save();
        }
        _results.CollectionChanged += Results_CollectionChanged;
        ResultsGrid.ItemsSource = _results;
        RefreshColors();

        _queue.FileCompleted += Queue_FileCompleted;
        _queue.FileFailed += Queue_FileFailed;
        _queue.Drained += Queue_Drained;
        _progressTimer.Tick += (_, _) => UpdateProgress();
    }

    private void Results_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshColors();
    }

    private void RefreshColors()
    {
        _colorMap = HashColorService.BuildColorMap(_results);

        // Group duplicates together, ordered by newest timestamp per group
        var sorted = _results
            .GroupBy(r => r.Hash, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Max(r => r.Timestamp))
            .SelectMany(g => g.OrderByDescending(r => r.Timestamp))
            .ToList();

        if (!_results.SequenceEqual(sorted))
        {
            _results.CollectionChanged -= Results_CollectionChanged;
            _results.Clear();
            foreach (var item in sorted)
                _results.Add(item);
            _results.CollectionChanged += Results_CollectionChanged;
        }

        ResultsGrid.Items.Refresh();
    }

    private void ResultsGrid_LoadingRow(object? sender, DataGridRowEventArgs e)
    {
        if (e.Row.DataContext is HashResult result &&
            _colorMap.TryGetValue(result.Hash, out var brush) && brush != null)
        {
            e.Row.Background = brush;
        }
        else
        {
            e.Row.ClearValue(DataGridRow.BackgroundProperty);
        }
    }

    /// <summary>Appends files to the central hash queue. Can be called while a calculation is running.</summary>
    /// <param name="filePaths">Files, folders or <c>user@host:/path</c> entries.</param>
    /// <param name="force">Recalculate even if the archive knows the unchanged file.</param>
    /// <param name="algorithm">Algorithm to use; defaults to the one selected in the window.</param>
    /// <returns>Number of files added to the queue.</returns>
    public int EnqueueFiles(IEnumerable<string> filePaths, bool force = false, string? algorithm = null)
    {
        algorithm ??= (string)AlgorithmCombo.SelectedItem;
        var added = _queue.Enqueue(filePaths, algorithm, force);
        if (added == 0)
            return 0;

        if (!_progressTimer.IsEnabled)
        {
            ProgressBar.Value = 0;
            ProgressBar.Visibility = Visibility.Visible;
            StatusArea.Cursor = Cursors.Hand;
            _progressTimer.Start();
        }

        UpdateProgress();
        return added;
    }

    private void UpdateProgress()
    {
        if (!_queue.IsBusy)
            return;

        ProgressBar.Value = _queue.Progress * 100;

        var running = _queue.Running;
        var names = running.Count switch
        {
            0 => "",
            1 => running[0].FileName,
            2 => $"{running[0].FileName}, {running[1].FileName}",
            _ => $"{running[0].FileName} und {running.Count - 1} weitere",
        };
        var current = Math.Min(_queue.DoneCount + Math.Max(running.Count, 1), _queue.TotalCount);
        StatusText.Text = $"Berechne {names} ({current}/{_queue.TotalCount}) – Klick für Details";
    }

    private void StatusArea_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_queue.IsBusy)
            return;

        if (_queueWindow == null)
        {
            _queueWindow = new QueueWindow(_queue) { Owner = this };
            _queueWindow.Closed += (_, _) => _queueWindow = null;
            _queueWindow.Show();
        }
        else
        {
            if (_queueWindow.WindowState == WindowState.Minimized)
                _queueWindow.WindowState = WindowState.Normal;
            _queueWindow.Activate();
        }
    }

    private void StatusArea_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (!_queue.IsBusy)
        {
            e.Handled = true;   // no tooltip while idle
            return;
        }

        var lines = _queue.Running.Select(j => $"▶ {j.FileName}  ({j.DriveKey})").ToList();
        const int maxPending = 5;
        lines.AddRange(_queue.Pending.Take(maxPending).Select(j => $"   {j.FileName}"));
        if (_queue.Pending.Count > maxPending)
            lines.Add($"   … und {_queue.Pending.Count - maxPending} weitere");
        lines.Add("");
        lines.Add("Klicken öffnet die Warteschlange");
        StatusArea.ToolTip = string.Join(Environment.NewLine, lines);
    }

    private void Queue_FileCompleted(HashResult result)
    {
        if (!result.FromArchive)
            HashArchive.Add(result);

        // A file appears only once per algorithm in the list; the new result replaces the old row.
        var key = HashArchive.Key(result.FilePath, result.Algorithm);
        foreach (var existing in _results.Where(r => HashArchive.Key(r.FilePath, r.Algorithm) == key).ToList())
            _results.Remove(existing);

        _results.Insert(0, result);
    }

    private void Queue_FileFailed(string filePath, Exception exc) =>
        _failures.Add($"{Path.GetFileName(filePath)}: {exc.Message}");

    private void Queue_Drained(HashQueueSummary summary)
    {
        _progressTimer.Stop();
        ProgressBar.Visibility = Visibility.Collapsed;
        StatusArea.Cursor = null;
        SaveResults();
        SaveArchive();

        StatusText.Text = summary.Failed == 0
            ? $"{summary.Completed} Datei(en) berechnet"
            : $"{summary.Completed} Datei(en) berechnet, {summary.Failed} fehlgeschlagen";

        if (_failures.Count > 0)
        {
            const int maxListed = 10;
            var text = string.Join(Environment.NewLine, _failures.Take(maxListed));
            if (_failures.Count > maxListed)
                text += $"{Environment.NewLine}... und {_failures.Count - maxListed} weitere";
            _failures.Clear();
            MessageBox.Show(text, "Fehler bei Berechnung", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnSelectFiles_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Multiselect = true,
            Title = "Dateien für Hash-Berechnung auswählen",
            Filter = "Alle Dateien (*.*)|*.*",
        };

        if (dialog.ShowDialog() == true)
        {
            EnqueueFiles(dialog.FileNames);
        }
    }

    private void BtnAddPath_Click(object sender, RoutedEventArgs e) => AddPathFromInput();

    private void PathInput_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            AddPathFromInput();
            e.Handled = true;
        }
    }

    private void AddPathFromInput()
    {
        // Accepts the path as copied from Explorer ("Als Pfad kopieren" adds quotes).
        var path = PathInput.Text.Trim().Trim('"').Trim();
        if (path.Length == 0)
            return;

        if (EnqueueFiles([path]) > 0)
        {
            PathInput.Clear();
        }
        else if (Directory.Exists(path))
        {
            StatusText.Text = "Der Ordner enthält keine Dateien";
        }
        else
        {
            StatusText.Text = $"Nicht gefunden: {path}";
        }
    }

    private void BtnClearHistory_Click(object sender, RoutedEventArgs e)
    {
        // Only clears the visible list; the hashes stay in the archive.
        _results.Clear();
        SaveResults();
        StatusText.Text = "Liste geleert – die Hashes bleiben im Archiv gespeichert";
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            EnqueueFiles(files);
        }
    }

    private void CopyHash_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is HashResult result)
        {
            Clipboard.SetText(result.Hash);
            StatusText.Text = "Hash kopiert";
        }
    }

    private void CopyRow_Click(object sender, RoutedEventArgs e)
    {
        if (ResultsGrid.SelectedItem is HashResult result)
        {
            Clipboard.SetText($"{result.FilePath}\t{result.Hash}\t{result.Algorithm}\t{result.Timestamp:dd.MM.yyyy HH:mm:ss}");
            StatusText.Text = "Zeile kopiert";
        }
    }

    private void RemoveEntry_Click(object sender, RoutedEventArgs e)
    {
        var selected = ResultsGrid.SelectedItems.Cast<HashResult>().ToList();
        foreach (var item in selected)
            _results.Remove(item);
        SaveResults();
    }

    private void ForgetHash_Click(object sender, RoutedEventArgs e)
    {
        var selected = ResultsGrid.SelectedItems.Cast<HashResult>().ToList();
        if (selected.Count == 0)
            return;

        var question = (selected.Count == 1
                ? $"Hash von „{selected[0].FileName}“ vergessen?"
                : $"{selected.Count} Hashes vergessen?")
            + "\n\nDer Eintrag wird aus Liste und Archiv entfernt. Die Datei selbst bleibt erhalten.";
        if (MessageBox.Show(question, "Hash vergessen",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        foreach (var item in selected)
        {
            _results.Remove(item);
            HashArchive.Remove(item.FilePath, item.Algorithm);
        }
        SaveResults();
        SaveArchive();
        StatusText.Text = $"{selected.Count} Hash(es) vergessen";
    }

    private void ResultsGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e) =>
        MenuDeletePermanently.Visibility = Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void DeleteFiles_Click(object sender, RoutedEventArgs e) => DeleteSelectedFiles(permanently: false);

    private void DeleteFilesPermanently_Click(object sender, RoutedEventArgs e) => DeleteSelectedFiles(permanently: true);

    private void DeleteSelectedFiles(bool permanently)
    {
        var selected = ResultsGrid.SelectedItems.Cast<HashResult>().ToList();
        if (selected.Count == 0)
            return;

        var remote = selected.Where(r => RemotePath.IsRemote(r.FilePath)).ToList();
        var local = selected.Except(remote)
            .GroupBy(r => HashArchive.Key(r.FilePath, ""))   // one entry per file, even with several algorithms
            .Select(g => g.First())
            .Where(r => File.Exists(r.FilePath))
            .ToList();

        if (local.Count == 0)
        {
            MessageBox.Show(remote.Count > 0
                    ? "Dateien auf anderen Rechnern (SSH) können hier nicht gelöscht werden."
                    : "Die markierten Dateien existieren nicht mehr.",
                "Datei löschen", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var deletePaths = new HashSet<string>(local.Select(r => HashArchive.Key(r.FilePath, "")));
        bool WillBeDeleted(HashResult r) => deletePaths.Contains(HashArchive.Key(r.FilePath, ""));

        // Safety net for duplicates: warn if no other copy of a content remains in the list.
        var lastCopies = local
            .Where(r => !_results.Any(o =>
                !WillBeDeleted(o) &&
                string.Equals(o.Algorithm, r.Algorithm, StringComparison.Ordinal) &&
                string.Equals(o.Hash, r.Hash, StringComparison.OrdinalIgnoreCase) &&
                (RemotePath.IsRemote(o.FilePath) || File.Exists(o.FilePath))))
            .ToList();

        const int maxListed = 10;
        var message = new System.Text.StringBuilder();
        if (permanently)
            message.AppendLine(local.Count == 1
                ? "Diese Datei ENDGÜLTIG löschen (ohne Papierkorb)?"
                : $"Diese {local.Count} Dateien ENDGÜLTIG löschen (ohne Papierkorb)?");
        else
            message.AppendLine(local.Count == 1
                ? "Diese Datei in den Papierkorb verschieben?"
                : $"Diese {local.Count} Dateien in den Papierkorb verschieben?");
        message.AppendLine();
        foreach (var r in local.Take(maxListed))
            message.AppendLine("• " + r.FilePath);
        if (local.Count > maxListed)
            message.AppendLine($"• … und {local.Count - maxListed} weitere");

        if (lastCopies.Count > 0)
        {
            message.AppendLine();
            message.AppendLine(lastCopies.Count == local.Count
                ? "⚠ Achtung: Von keiner dieser Dateien bleibt eine Kopie mit gleichem Hash in der Liste übrig!"
                : $"⚠ Achtung: Von {lastCopies.Count} dieser Dateien bleibt keine Kopie mit gleichem Hash in der Liste übrig:");
            if (lastCopies.Count != local.Count)
            {
                foreach (var r in lastCopies.Take(maxListed))
                    message.AppendLine("   " + r.FileName);
            }
        }

        if (remote.Count > 0)
        {
            message.AppendLine();
            message.AppendLine($"({remote.Count} Datei(en) auf anderen Rechnern werden übersprungen.)");
        }

        if (permanently)
        {
            message.AppendLine();
            message.AppendLine("Das kann nicht rückgängig gemacht werden.");
        }

        if (MessageBox.Show(message.ToString(), permanently ? "Datei endgültig löschen" : "Datei löschen",
                MessageBoxButton.YesNo,
                permanently || lastCopies.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        bool completed;
        var errors = new List<string>();
        if (permanently)
        {
            foreach (var r in local)
            {
                try
                {
                    File.Delete(r.FilePath);
                }
                catch (Exception exc)
                {
                    errors.Add($"{r.FileName}: {exc.Message}");
                }
            }
            completed = errors.Count == 0;
        }
        else
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            completed = RecycleBin.MoveToRecycleBin(local.Select(r => r.FilePath), handle);
        }

        // Remove list and archive entries of all files that are gone now (all algorithms).
        var gone = deletePaths.Where(key => !local.Any(r => HashArchive.Key(r.FilePath, "") == key && File.Exists(r.FilePath))).ToHashSet();
        var removedEntries = _results.Where(r => !RemotePath.IsRemote(r.FilePath) && gone.Contains(HashArchive.Key(r.FilePath, ""))).ToList();
        foreach (var entry in removedEntries)
        {
            _results.Remove(entry);
            HashArchive.Remove(entry.FilePath, entry.Algorithm);
        }
        foreach (var r in local.Where(r => gone.Contains(HashArchive.Key(r.FilePath, ""))))
        {
            foreach (var algorithm in HashService.SupportedAlgorithms)
                HashArchive.Remove(r.FilePath, algorithm);
        }
        SaveResults();
        SaveArchive();

        StatusText.Text = completed
            ? (permanently ? $"{gone.Count} Datei(en) endgültig gelöscht" : $"{gone.Count} Datei(en) in den Papierkorb verschoben")
            : $"{gone.Count} von {local.Count} Datei(en) gelöscht – Vorgang abgebrochen oder fehlgeschlagen";

        if (errors.Count > 0)
            MessageBox.Show(string.Join(Environment.NewLine, errors.Take(maxListed)),
                "Nicht gelöscht", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private void Recalculate_Click(object sender, RoutedEventArgs e)
    {
        var selected = ResultsGrid.SelectedItems.Cast<HashResult>().ToList();
        foreach (var group in selected.GroupBy(r => r.Algorithm))
            EnqueueFiles(group.Select(r => r.FilePath), force: true, algorithm: group.Key);
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        var entries = ResultsGrid.SelectedItems.Count > 1
            ? ResultsGrid.SelectedItems.Cast<HashResult>().ToList()
            : _results.ToList();

        ChecksumExport export;
        try
        {
            export = ChecksumExport.Create(entries);
        }
        catch (InvalidOperationException exc)
        {
            MessageBox.Show(exc.Message, "Export", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Prüfsummendatei speichern",
            FileName = export.SuggestedFileName,
            DefaultExt = export.Extension,
            Filter = $"Prüfsummendatei (*{export.Extension})|*{export.Extension}|Alle Dateien (*.*)|*.*",
        };
        if (export.LocalBaseDirectory != null && Directory.Exists(export.LocalBaseDirectory))
            dialog.InitialDirectory = export.LocalBaseDirectory;

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            export.Save(dialog.FileName);
            StatusText.Text = $"{export.Count} Prüfsumme(n) exportiert – prüfen mit: {export.Tool} -c {Path.GetFileName(dialog.FileName)}";
        }
        catch (Exception exc)
        {
            MessageBox.Show(exc.Message, "Fehler", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnThemeCycle_Click(object sender, RoutedEventArgs e)
    {
        var next = (ThemeMode)(((int)ThemeManager.Mode + 1) % 3);
        ThemeManager.SetMode(next);
    }

    private void UpdateThemeButton()
    {
        var (icon, tooltip) = ThemeManager.Mode switch
        {
            ThemeMode.Light => (IconSun, "Light Mode — Klicken für Dark"),
            ThemeMode.Dark => (IconMoon, "Dark Mode — Klicken für System"),
            _ => (IconSunMoon, "System — Klicken für Light"),
        };
        ThemeIcon.Data = icon;
        BtnThemeCycle.ToolTip = tooltip;
    }

    private void BtnSettings_Click(object sender, RoutedEventArgs e)
    {
        var settingsWindow = new SettingsWindow { Owner = this };
        settingsWindow.ShowDialog();
    }

    private void SaveResults() => ResultStore.Save([.. _results]);

    private void SaveArchive()
    {
        try
        {
            HashArchive.Save();
        }
        catch (Exception exc)
        {
            StatusText.Text = $"Archiv konnte nicht gespeichert werden: {exc.Message}";
        }
    }
}
