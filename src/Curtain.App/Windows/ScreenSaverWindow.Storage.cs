using System.Globalization;
using Curtain.App.Localization;
using Curtain.Core.Storage;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace Curtain.App.Windows;

// The details drawer has two tabs: token activity and the storage used by the selected client's data folder.
// Storage is measured in the background while the drawer is open, at most every ten minutes or on Refresh.
// Nothing here changes or deletes files.
public sealed partial class ScreenSaverWindow
{
    private sealed record StorageClient(string Name, string Variable, string Folder, string Conversations, int GroupDepth,
        string BreakdownKey, string GroupsKey, string GroupCountKey, bool NamedProjects, StorageRule[] Rules)
    {
        internal string Root => ClientRoot(Variable, Folder);
    }

    // Codex categories match the Codex app's own storage page; Claude Code keeps file checkpoints in file-history.
    private static readonly StorageClient CodexStorage = new("Codex", "CODEX_HOME", ".codex", "sessions", 2,
        "StorageBreakdownByMonth", "SaverStorageMonths", "SaverMonthCount", false,
        [new("chats", "sessions", "archived_sessions", "thread_history*"), new("worktrees", "worktrees"),
         new("visuals", "visualizations"), new("plugins", "plugins", "skills")]);
    private static readonly StorageClient ClaudeStorage = new("Claude Code", "CLAUDE_CONFIG_DIR", ".claude", "projects", 1,
        "StorageBreakdownByProject", "SaverStorageProjects", "SaverProjectCount", true,
        [new("chats", "projects", "sessions", "history.jsonl"), new("snapshots", "file-history"), new("plugins", "plugins", "skills")]);
    private static readonly Dictionary<string, (string Label, Color Color)> StorageCategories = new()
    {
        ["chats"] = ("StorageCategoryChats", Color.FromArgb(255, 240, 174, 0)),
        ["worktrees"] = ("StorageCategoryWorktrees", Color.FromArgb(255, 22, 163, 74)),
        ["snapshots"] = ("StorageCategorySnapshots", Color.FromArgb(255, 22, 163, 74)),
        ["visuals"] = ("StorageCategoryVisuals", Color.FromArgb(255, 47, 124, 246)),
        ["plugins"] = ("StorageCategoryPlugins", Color.FromArgb(255, 139, 92, 246)),
        [ClientStorage.Other] = ("StorageCategoryOther", Color.FromArgb(255, 170, 170, 174))
    };
    // Shared by every display, like the other readings.
    private static readonly Dictionary<StorageClient, (StorageReport? Report, DateTime At)> _storage = [];
    private static readonly Dictionary<StorageClient, Task<StorageReport?>> _storageTasks = [];
    private readonly Dictionary<FrameworkElement, Storyboard> _tabMotion = [];
    private bool _storageTab;
    private string _storageShown = "", _storageDrawn = "", _drawerRange = "";

    private static StorageClient CurrentStorage => _showClaude ? ClaudeStorage : CodexStorage;
    private static bool AnimationsEnabled => new global::Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    private void ChooseActivityTab(object sender, RoutedEventArgs args) => ShowDrawerTab(storage: false, animate: true);
    private void ChooseStorageTab(object sender, RoutedEventArgs args) => ShowDrawerTab(storage: true, animate: true);

    private void ShowDrawerTab(bool storage, bool animate)
    {
        bool changed = _storageTab != storage;
        _storageTab = storage;
        Segment(ShowActivityTab, !storage);
        Segment(ShowStorageTab, storage);
        ShowDepth.IsEnabled = ShowGrid.IsEnabled = !storage;
        StorageRefresh.IsEnabled = storage && !_storageTasks.ContainsKey(CurrentStorage);
        Present(ActivityPanel, !storage, animate && changed);
        Present(StoragePanel, storage, animate && changed);
        DrawerHeading();
        if (!storage) return;
        _storageShown = "";
        UpdateStorage(CultureInfo.GetCultureInfo(LocalizationService.EffectiveLanguage));
    }

    private void DrawerHeading()
    {
        var client = CurrentStorage;
        DrawerTitle.Text = _storageTab ? L("SaverStorageTitle", client.Name) : L(_showClaude ? "SaverClaudeActivity" : "SaverActivity");
        DrawerRange.Text = _storageTab ? client.Root : _drawerRange;
    }

    // The chosen tab fades and settles in. The other one hides at once but keeps its place, so the drawer's scale holds.
    private void Present(FrameworkElement panel, bool shown, bool animate)
    {
        if (_tabMotion.Remove(panel, out var running)) running.Stop();
        panel.IsHitTestVisible = shown;
        panel.Opacity = shown ? 1 : 0;
        if (!shown || !animate || !AnimationsEnabled) return;
        if (panel.RenderTransform is not TranslateTransform shift) panel.RenderTransform = shift = new();
        var board = new Storyboard();
        board.Children.Add(Ease(panel, "Opacity", 0, 1, 260));
        board.Children.Add(Ease(shift, "Y", 12, 0, 460));
        board.Begin();
        _tabMotion[panel] = board;
    }

    private static DoubleAnimation Ease(DependencyObject target, string property, double from, double to, double milliseconds)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds),
            EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 }
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        return animation;
    }

    private void RefreshStorage(object sender, RoutedEventArgs args)
    {
        MeasureStorage(CurrentStorage, force: true);
        UpdateStorage(CultureInfo.GetCultureInfo(LocalizationService.EffectiveLanguage));
    }

    private static void MeasureStorage(StorageClient client, bool force)
    {
        if (_storageTasks.ContainsKey(client)) return;
        if (!force && _storage.TryGetValue(client, out var last) && DateTime.Now - last.At < TimeSpan.FromMinutes(10)) return;
        string root = client.Root;
        _storageTasks[client] = Task.Run(() =>
        {
            try
            {
                var report = ClientStorage.Measure(root, client.Rules, client.Conversations, client.GroupDepth);
                if (report is null || !client.NamedProjects) return report;
                return report with { Conversations = report.Conversations.Select(group => group with
                    { Label = ClientStorage.ProjectDirectory(Path.Combine(root, client.Conversations, group.Key)) }).ToList() };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        });
    }

    // Runs every second. While the drawer is open the selected client is measured ahead, so the tab is ready when chosen.
    private void UpdateStorage(CultureInfo culture)
    {
        foreach (var (done, task) in _storageTasks.Where(pair => pair.Value.IsCompleted).ToList())
        {
            _storageTasks.Remove(done);
            _storage[done] = (task.IsCompletedSuccessfully ? task.Result : null, DateTime.Now);
        }
        if (!Drawer.IsPaneOpen) return;
        var client = CurrentStorage;
        MeasureStorage(client, force: false);
        if (!_storageTab) return;
        bool busy = _storageTasks.ContainsKey(client);
        _storage.TryGetValue(client, out var entry);
        string shown = $"{client.Name}|{entry.At.Ticks}|{busy}|{culture.Name}";
        if (shown == _storageShown) return;
        _storageShown = shown;
        FillStorage(client, culture);
    }

    private void FillStorage(StorageClient client, CultureInfo culture)
    {
        bool busy = _storageTasks.ContainsKey(client);
        bool measured = _storage.TryGetValue(client, out var entry);
        var report = entry.Report;
        DrawerHeading();
        StorageBusy.IsActive = busy;
        StorageBusy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        StorageStatus.Text = busy || !measured ? L("StorageMeasuring") : L("StorageMeasuredAt", entry.At.ToString("t", culture));
        StorageRefresh.Content = L("StorageRefresh");
        StorageRefresh.IsEnabled = _storageTab && !busy;
        StorageShareTitle.Text = L("SaverStorageShare");
        StorageBreakdownTitle.Text = L(client.BreakdownKey);
        StorageReadOnly.Text = L("SaverStorageReadOnly");
        bool missing = measured && report is null;
        StorageMissingText.Text = L("StorageMissing", client.Name, client.Root, client.Variable);
        StorageMissingText.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        StorageStats.Visibility = StorageShareCard.Visibility = StorageBreakdownCard.Visibility =
            missing ? Visibility.Collapsed : Visibility.Visible;

        long chats = report?.Categories.FirstOrDefault(slice => slice.Key == "chats")?.Bytes ?? 0;
        int groups = report is null ? 0 : report.Conversations.Count + report.RemainderGroups;
        Stats(StorageStats, culture,
            (L("SaverStorageTotal"), report is null ? null : ClientStorage.Format(report.Total, culture), null),
            (L("StorageCategoryChats"), report is null ? null : ClientStorage.Format(chats, culture),
                report is { Total: > 0 } ? Percent(chats, report.Total, culture) : null),
            (L(client.GroupsKey), report is null ? null : L(client.GroupCountKey, groups), null));

        StorageBar.Children.Clear();
        StorageBar.ColumnDefinitions.Clear();
        StorageLegend.Children.Clear();
        StorageLegend.RowDefinitions.Clear();
        StorageRows.Children.Clear();
        if (report is null)
        {
            StorageRows.Children.Add(new TextBlock { Text = L("StorageMeasuring"), Style = (Style)Dashboard.Resources["Note"] });
            return;
        }

        // Tiny categories keep a sliver so every color in the legend can be found on the bar.
        var pieces = report.Categories.Where(slice => slice.Bytes > 0).ToList();
        for (int i = 0; i < pieces.Count; i++)
        {
            StorageBar.ColumnDefinitions.Add(new() { Width = new(Math.Max(pieces[i].Bytes, report.Total * .006), GridUnitType.Star) });
            var piece = new Border
            {
                Background = new SolidColorBrush(StorageCategories[pieces[i].Key].Color),
                CornerRadius = new(i == 0 ? 7 : 0, i == pieces.Count - 1 ? 7 : 0, i == pieces.Count - 1 ? 7 : 0, i == 0 ? 7 : 0)
            };
            ToolTipService.SetToolTip(piece, L(StorageCategories[pieces[i].Key].Label) + "  " + ClientStorage.Format(pieces[i].Bytes, culture));
            Grid.SetColumn(piece, i);
            StorageBar.Children.Add(piece);
        }
        // A new reading grows the bar from the left; a redraw of the same reading does not.
        string drawn = $"{client.Name}|{entry.At.Ticks}";
        if (drawn != _storageDrawn && AnimationsEnabled)
        {
            var grow = new ScaleTransform();
            StorageBar.RenderTransform = grow;
            var board = new Storyboard();
            board.Children.Add(Ease(grow, "ScaleX", 0, 1, 900));
            board.Begin();
        }
        _storageDrawn = drawn;

        var ink = (Brush)Dashboard.Resources["Ink"];
        var faint = (Brush)Dashboard.Resources["Faint"];
        for (int i = 0; i < report.Categories.Count; i++)
        {
            var slice = report.Categories[i];
            if (i % 3 == 0) StorageLegend.RowDefinitions.Add(new() { Height = GridLength.Auto });
            var name = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            name.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, VerticalAlignment = VerticalAlignment.Center,
                Fill = new SolidColorBrush(StorageCategories[slice.Key].Color) });
            name.Children.Add(new TextBlock { Text = L(StorageCategories[slice.Key].Label), Style = (Style)Dashboard.Resources["Caption"] });
            var size = new TextBlock { Margin = new(16, 4, 0, 0), FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = ink };
            size.Inlines.Add(new Run { Text = ClientStorage.Format(slice.Bytes, culture) });
            if (report.Total > 0)
                size.Inlines.Add(new Run { Text = "  " + Percent(slice.Bytes, report.Total, culture), FontSize = 12,
                    FontWeight = FontWeights.Normal, Foreground = faint });
            var item = new StackPanel();
            item.Children.Add(name);
            item.Children.Add(size);
            Grid.SetRow(item, i / 3);
            Grid.SetColumn(item, i % 3);
            StorageLegend.Children.Add(item);
        }

        long largest = Math.Max(1, report.Conversations.Select(slice => slice.Bytes).Append(report.RemainderBytes).Max());
        var names = GroupNames(report.Conversations);
        for (int i = 0; i < report.Conversations.Count; i++)
        {
            var group = report.Conversations[i];
            StorageRows.Children.Add(StorageRow(group.Key.Length == 0 ? L("StorageBreakdownRoot") : names[i], group.Label ?? group.Key,
                group.Bytes, largest, culture));
        }
        if (report.RemainderGroups > 0)
        {
            string rest = L("StorageBreakdownRest", report.RemainderGroups);
            StorageRows.Children.Add(StorageRow(rest, rest, report.RemainderBytes, largest, culture));
        }
        if (StorageRows.Children.Count == 0)
            StorageRows.Children.Add(new TextBlock { Text = L("StorageBreakdownEmpty"), Style = (Style)Dashboard.Resources["Note"] });
    }

    // A project shows its folder name, with the parent folder when two projects share a name.
    private static string[] GroupNames(IReadOnlyList<StorageSlice> groups)
    {
        static string Tail(string path, int parts)
        {
            var names = path.TrimEnd('\\', '/').Split('\\', '/');
            return names.Length <= parts ? path : string.Join(Path.DirectorySeparatorChar, names[^parts..]);
        }
        var leaves = groups.Select(group => group.Label is { } path ? Tail(path, 1) : group.Key).ToArray();
        return groups.Select((group, i) => group.Label is { } path &&
            leaves.Count(leaf => leaf.Equals(leaves[i], StringComparison.OrdinalIgnoreCase)) > 1 ? Tail(path, 2) : leaves[i]).ToArray();
    }

    private Grid StorageRow(string name, string detail, long bytes, long largest, CultureInfo culture)
    {
        var row = new Grid { ColumnSpacing = 14 };
        row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new(190) });
        row.ColumnDefinitions.Add(new() { Width = new(64) });
        var label = new TextBlock { Text = name, FontSize = 13, Foreground = (Brush)Dashboard.Resources["Ink"],
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        ToolTipService.SetToolTip(label, detail);
        var track = new Grid { Height = 6, CornerRadius = new(3), VerticalAlignment = VerticalAlignment.Center,
            Background = (Brush)Dashboard.Resources["Track"] };
        track.ColumnDefinitions.Add(new() { Width = new(Math.Min(bytes, largest), GridUnitType.Star) });
        track.ColumnDefinitions.Add(new() { Width = new(Math.Max(0, largest - bytes), GridUnitType.Star) });
        track.Children.Add(new Border { CornerRadius = new(3), Background = new SolidColorBrush(StorageCategories["chats"].Color) });
        var size = new TextBlock { Text = ClientStorage.Format(bytes, culture), Style = (Style)Dashboard.Resources["Caption"],
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(track, 1);
        Grid.SetColumn(size, 2);
        row.Children.Add(label);
        row.Children.Add(track);
        row.Children.Add(size);
        return row;
    }

    private static string Percent(long part, long total, CultureInfo culture)
    {
        double share = 100.0 * part / total;
        return share > 0 && share < 1 ? "<1%" : share.ToString("0", culture) + "%";
    }
}
