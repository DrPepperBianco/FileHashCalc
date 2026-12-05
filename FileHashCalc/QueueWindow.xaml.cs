using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace FileHashCalc;

/// <summary>
/// Shows the files currently being hashed and the ones still waiting, and lets the user
/// reorder or remove waiting files.
/// </summary>
public partial class QueueWindow : Window
{
    private readonly HashQueue _queue;
    private readonly ObservableCollection<QueueItem> _running = [];
    private readonly ObservableCollection<QueueItem> _pending = [];
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };

    public QueueWindow(HashQueue queue)
    {
        InitializeComponent();
        _queue = queue;

        RunningGrid.ItemsSource = _running;
        PendingGrid.ItemsSource = _pending;

        _timer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
    }

    private void Refresh()
    {
        Sync(_running, _queue.Running);
        foreach (var item in _running)
            item.Update();

        if (Sync(_pending, _queue.Pending))
        {
            for (int i = 0; i < _pending.Count; i++)
                _pending[i].Position = i + 1;
        }

        SummaryText.Text = _queue.IsBusy
            ? $"{_queue.DoneCount} von {_queue.TotalCount} Dateien erledigt – {_queue.Progress:P0}"
            : "Keine Berechnungen aktiv";
        PendingHeader.Text = _pending.Count == 0
            ? "Keine wartenden Dateien"
            : $"Wartend: {_pending.Count} Datei(en) – Reihenfolge = Priorität";

        UpdateButtons();
    }

    /// <summary>
    /// Brings the view collection in line with the queue, reusing items (and so the selection)
    /// of jobs that are still there. Returns true if anything changed.
    /// </summary>
    private static bool Sync(ObservableCollection<QueueItem> items, IReadOnlyList<HashJob> jobs)
    {
        if (items.Count == jobs.Count && items.Select(i => i.Job).SequenceEqual(jobs))
            return false;

        var existing = items.ToDictionary(i => i.Job);
        for (int i = 0; i < jobs.Count; i++)
        {
            var item = existing.TryGetValue(jobs[i], out var found) ? found : new QueueItem(jobs[i]);
            var current = items.IndexOf(item);
            if (current == i)
                continue;
            if (current >= 0)
                items.Move(current, i);
            else
                items.Insert(i, item);
        }

        while (items.Count > jobs.Count)
            items.RemoveAt(items.Count - 1);

        return true;
    }

    private List<HashJob> SelectedJobs() =>
        PendingGrid.SelectedItems.Cast<QueueItem>().Select(i => i.Job).ToList();

    private void UpdateButtons()
    {
        var hasSelection = PendingGrid.SelectedItems.Count > 0;
        BtnToFront.IsEnabled = BtnUp.IsEnabled = BtnDown.IsEnabled =
            BtnToEnd.IsEnabled = BtnRemove.IsEnabled = hasSelection;
    }

    private void PendingGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void BtnToFront_Click(object sender, RoutedEventArgs e) => Apply(() => _queue.MoveToFront(SelectedJobs()));

    private void BtnToEnd_Click(object sender, RoutedEventArgs e) => Apply(() => _queue.MoveToEnd(SelectedJobs()));

    private void BtnUp_Click(object sender, RoutedEventArgs e) => MoveSelected(up: true);

    private void BtnDown_Click(object sender, RoutedEventArgs e) => MoveSelected(up: false);

    private void BtnRemove_Click(object sender, RoutedEventArgs e) => Apply(() => _queue.Remove(SelectedJobs()));

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void MoveSelected(bool up)
    {
        var selected = SelectedJobs();
        // Move a block of selected items without them overtaking each other.
        var ordered = _queue.Pending.Where(selected.Contains).ToList();
        if (!up)
            ordered.Reverse();

        Apply(() =>
        {
            foreach (var job in ordered)
            {
                var index = _queue.Pending.ToList().IndexOf(job);
                var neighbour = up ? index - 1 : index + 1;
                if (neighbour < 0 || neighbour >= _queue.Pending.Count || selected.Contains(_queue.Pending[neighbour]))
                    continue;
                if (up)
                    _queue.MoveUp(job);
                else
                    _queue.MoveDown(job);
            }
        });
    }

    private void Apply(Action action)
    {
        var selected = SelectedJobs();
        action();
        Refresh();

        // Keep the moved items selected and visible.
        PendingGrid.SelectedItems.Clear();
        foreach (var item in _pending.Where(i => selected.Contains(i.Job)))
            PendingGrid.SelectedItems.Add(item);
        if (PendingGrid.SelectedItems.Count > 0)
            PendingGrid.ScrollIntoView(PendingGrid.SelectedItems[0]);
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (!PendingGrid.IsKeyboardFocusWithin)
            return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Delete)
        {
            BtnRemove_Click(sender, e);
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Alt && key is Key.Up or Key.Down)
        {
            MoveSelected(up: key == Key.Up);
            e.Handled = true;
        }
    }

    /// <summary>Row of the running or pending list.</summary>
    private sealed class QueueItem(HashJob job) : INotifyPropertyChanged
    {
        private double _percent;
        private int _position;

        public event PropertyChangedEventHandler? PropertyChanged;

        public HashJob Job { get; } = job;
        public string FileName => Job.FileName;
        public string FilePath => Job.FilePath;
        public string Algorithm => Job.Algorithm;
        public string Location => Job.DriveKey;
        public string SizeText => Job.Remote != null ? "–" : FormatSize(Job.Size);

        /// <summary>Remote files report no progress until they are done.</summary>
        public bool IsIndeterminate => Job.Remote != null;

        public double Percent => _percent;
        public string PercentText => IsIndeterminate ? "per SSH" : $"{_percent:0}%";

        public int Position
        {
            get => _position;
            set
            {
                if (_position == value) return;
                _position = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Position)));
            }
        }

        public void Update()
        {
            var percent = Job.Size > 0 ? Math.Min(100.0, Job.BytesDone * 100.0 / Job.Size) : 0;
            if (Math.Abs(percent - _percent) < 0.1) return;
            _percent = percent;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Percent)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PercentText)));
        }

        private static string FormatSize(long bytes)
        {
            string[] units = ["B", "KB", "MB", "GB", "TB"];
            double size = bytes;
            int unit = 0;
            while (size >= 1024 && unit < units.Length - 1)
            {
                size /= 1024;
                unit++;
            }
            return unit == 0 ? $"{bytes} B" : $"{size:0.#} {units[unit]}";
        }
    }
}
