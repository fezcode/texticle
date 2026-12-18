using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using Windows.System;

namespace Texticle;

public sealed record WorkspaceEntry(string Path, bool Directory)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Glyph => Directory ? "\uE8B7" : "\uE8A5";
    public override string ToString() => Name;
}

public sealed partial class MainWindow
{
    private sealed record Preferences(string? Folder, bool Wrap, int FontSize, string Theme, int Glass = 65,
        string? FontFamily = null, uint AppColor = 0x9F8EEF, bool SpellCheck = false, bool LineNumbers = false,
        int IndentWidth = 0, bool AutoIndent = true, bool AutoSave = false, bool RestoreSession = true,
        string[]? Recent = null, string[]? Session = null, string? SessionActive = null,
        bool Preview = true, bool HisashiMenus = true, double SidebarWidth = 220,
        int FontWeight = 400, double LineHeight = 1.0, bool ScrollSync = true, bool HideMenusForHisashi = true, bool MenuBar = true,
        bool Notepad = false, string Sky = "Clear", double[]? Sound = null, bool SoundMixer = false);
    private static readonly string preferencesFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "fezcode", "Texticle", "preferences.json");
    private string? workspacePath;
    private FileSystemWatcher? watcher;
    private readonly DispatcherTimer treeTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private int treeGeneration;
    private readonly Dictionary<TreeViewNode, WorkspaceEntry> entries = [];

    private void LoadPreferences()
    {
        try
        {
            if (File.Exists(preferencesFile) && JsonSerializer.Deserialize<Preferences>(File.ReadAllText(preferencesFile)) is { } settings)
            {
                workspacePath = settings.Folder; wrap = settings.Wrap;
                fontSize = Math.Clamp(settings.FontSize, EditorOptions.MinSize, EditorOptions.MaxSize);
                fontName = string.IsNullOrWhiteSpace(settings.FontFamily) ? EditorOptions.DefaultFont : settings.FontFamily;
                spellCheck = settings.SpellCheck;
                showLineNumbers = settings.LineNumbers;
                indentWidth = settings.IndentWidth is 2 or 4 or 8 ? settings.IndentWidth : 0;
                autoIndent = settings.AutoIndent; autoSave = settings.AutoSave; restoreSession = settings.RestoreSession;
                recentFiles.AddRange((settings.Recent ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Take(RecentLimit));
                sessionFiles = (settings.Session ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
                sessionActive = settings.SessionActive;
                previewWanted = settings.Preview; hisashiMenus = settings.HisashiMenus;
                fontWeight = settings.FontWeight is 300 or 400 or 500 or 600 ? settings.FontWeight : 400;
                lineHeight = double.IsFinite(settings.LineHeight) ? Math.Round(Math.Clamp(settings.LineHeight, 1, 2.5), 1) : 1;
                scrollSync = settings.ScrollSync; hideMenusForHisashi = settings.HideMenusForHisashi; menuBarShown = settings.MenuBar;
                notepad = settings.Notepad;
                sky = Enum.TryParse<Sky>(settings.Sky, out var weatherChoice) ? weatherChoice : Sky.Clear;
                soundLevels = ReadSoundLevels(settings.Sound); soundMixerOpen = settings.SoundMixer;
                sidebarWidth = double.IsFinite(settings.SidebarWidth) ? Math.Clamp(settings.SidebarWidth, 150, 900) : DefaultSidebarWidth;
                uint rgb = settings.AppColor;
                accent = Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
                glassAmount = Math.Clamp(settings.Glass, 0, 100);
                if (Enum.TryParse<ElementTheme>(settings.Theme, out var theme)) Root.RequestedTheme = theme;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        ApplyPalette();
        wrapItem.IsChecked = wrap;
        lineNumbersItem.IsChecked = showLineNumbers;
        previewItem.IsChecked = previewWanted;
        rainItem.IsChecked = sky == Sky.Rain; snowItem.IsChecked = sky == Sky.Snow;
        UpdateMenuBar();
        if (notepad) SetNotepad(true);
        Sidebar.Width = sidebarWidth;
        darkItem.IsChecked = Root.ActualTheme == ElementTheme.Dark;
        RefreshRecentMenu();
        autoSaveTimer.Tick += AutoSaveTick;
        treeTimer.Tick += async (_, _) => { treeTimer.Stop(); await RefreshTree(); };
    }

    private void SavePreferences()
    {
        PublishMenus();
        string temporary = preferencesFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(preferencesFile)!);
            uint rgb = (uint)((accent.R << 16) | (accent.G << 8) | accent.B);
            if (ownsSession && sessionReady)
            {
                sessionFiles = documents.Where(d => d.FilePath != null).Select(d => d.FilePath!).ToList();
                sessionActive = displayed?.FilePath;
            }
            File.WriteAllText(temporary, JsonSerializer.Serialize(new Preferences(workspacePath, wrap, fontSize, Root.RequestedTheme.ToString(),
                glassAmount, fontName, rgb, spellCheck, showLineNumbers, indentWidth, autoIndent, autoSave, restoreSession,
                recentFiles.ToArray(), sessionFiles.ToArray(), sessionActive, previewWanted, hisashiMenus, sidebarWidth,
                fontWeight, lineHeight, scrollSync, hideMenusForHisashi, menuBarShown, notepad, sky.ToString(), soundLevels, soundMixerOpen)));
            File.Move(temporary, preferencesFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        finally { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    private async Task PickWorkspace()
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        OwnPicker(picker);
        var folder = await picker.PickSingleFolderAsync();
        if (folder != null) { sidebarWanted = true; focusMode = false; LayoutMode(true); await SetWorkspace(folder.Path); }
    }

    private async Task SetWorkspace(string? path)
    {
        StopWatcher();
        if (!string.Equals(workspacePath, path, StringComparison.OrdinalIgnoreCase)) expandedPaths.Clear();
        workspacePath = path;
        bool opened = path != null;
        WorkspaceButton.Flyout = opened ? WorkspaceMenu : null;
        WorkspaceName.Text = opened ? new DirectoryInfo(path!).Name : "Open workspace";
        ToolTipService.SetToolTip(WorkspaceButton, path ?? "Open a folder workspace");
        NewWorkspaceFile.IsEnabled = RefreshWorkspace.IsEnabled = RevealWorkspace.IsEnabled = LeaveWorkspace.IsEnabled = opened;
        UpdateTitle();
        SetPanel(TreeArea, opened);
        SavePreferences();
        if (opened)
        {
            try
            {
                watcher = new FileSystemWatcher(path!) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
                watcher.Created += WorkspaceChanged; watcher.Deleted += WorkspaceChanged; watcher.Renamed += WorkspaceChanged;
                watcher.Error += (_, _) => ScheduleTreeRefresh();
                watcher.EnableRaisingEvents = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { StopWatcher(); }
        }
        await RefreshTree();
    }

    private void WorkspaceChanged(object sender, FileSystemEventArgs args)
    {
        if (!Path.GetFileName(args.FullPath).StartsWith(".texticle-", StringComparison.Ordinal)) ScheduleTreeRefresh();
    }
    private void ScheduleTreeRefresh() => DispatcherQueue.TryEnqueue(() => { treeTimer.Stop(); treeTimer.Start(); });
    private void StopWatcher() { watcher?.Dispose(); watcher = null; treeTimer.Stop(); }

    private static readonly EnumerationOptions ListingOptions = new()
    {
        IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
    };
    private static List<WorkspaceEntry> ListFolder(string path) =>
        new DirectoryInfo(path).EnumerateFileSystemInfos("*", ListingOptions)
            .Where(info => !info.Name.StartsWith(".texticle-", StringComparison.Ordinal))
            .Select(info => new WorkspaceEntry(info.FullName, info is DirectoryInfo))
            .OrderByDescending(item => item.Directory).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();

    private TreeViewNode Node(WorkspaceEntry entry)
    {
        var node = new TreeViewNode { Content = entry, HasUnrealizedChildren = entry.Directory };
        entries.Add(node, entry);
        return node;
    }

    private HashSet<string> expandedPaths = new(StringComparer.OrdinalIgnoreCase);
    private async Task RefreshTree()
    {
        var generation = ++treeGeneration;
        string? path = workspacePath;
        if (path == null) { FileTree.RootNodes.Clear(); entries.Clear(); expandedPaths.Clear(); return; }
        try
        {
            var files = await Task.Run(() => ListFolder(path));
            if (generation != treeGeneration) return;
            var expanded = entries.Where(kv => kv.Key.IsExpanded).Select(kv => kv.Value.Path).ToArray();
            foreach (string old in expanded) expandedPaths.Add(old);
            FileTree.RootNodes.Clear(); entries.Clear();
            TreeHint.Text = files.Count == 0 ? "This folder is empty." : "";
            foreach (var entry in files)
            {
                var node = Node(entry);
                FileTree.RootNodes.Add(node);
                if (expandedPaths.Contains(entry.Path)) node.IsExpanded = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (generation == treeGeneration) { FileTree.RootNodes.Clear(); entries.Clear(); TreeHint.Text = "Folder unavailable. Refresh to try again."; }
        }
    }

    private async void FolderExpanding(TreeView sender, TreeViewExpandingEventArgs args)
    {
        var parent = args.Node;
        if (!entries.TryGetValue(parent, out var entry) || !parent.HasUnrealizedChildren) return;
        int generation = treeGeneration;
        try
        {
            var subset = await Task.Run(() => ListFolder(entry.Path));
            if (generation != treeGeneration || !parent.HasUnrealizedChildren) return;
            parent.HasUnrealizedChildren = false;
            foreach (var item in subset)
            {
                var node = Node(item);
                parent.Children.Add(node);
                if (expandedPaths.Contains(item.Path)) node.IsExpanded = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { if (generation == treeGeneration) TreeHint.Text = $"Couldn’t read {entry.Name}."; }
    }

    private void FolderCollapsed(TreeView sender, TreeViewCollapsedEventArgs args)
    {
        if (entries.TryGetValue(args.Node, out var entry)) expandedPaths.Remove(entry.Path);
    }

    private async void FileInvoked(TreeView sender, TreeViewItemInvokedEventArgs args)
    {
        if (args.InvokedItem is not TreeViewNode node || !entries.TryGetValue(node, out var entry)) return;
        if (entry.Directory) node.IsExpanded = !node.IsExpanded;
        else await Run(() => OpenPath(entry.Path));
    }

    private async Task CreateWorkspaceFile()
    {
        if (workspacePath == null) return;
        var name = new TextBox { Header = "File name", PlaceholderText = "notes.md" };
        var dialog = Dialog("New workspace file", name, "Create");
        dialog.DefaultButton = ContentDialogButton.Primary;
        dialog.IsPrimaryButtonEnabled = false;
        name.TextChanged += (_, _) =>
        {
            string value = name.Text.Trim();
            dialog.IsPrimaryButtonEnabled = value.Length > 0 && !value.EndsWith('.') && value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        };
        dialog.Opened += (_, _) => name.Focus(FocusState.Programmatic);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        string path = Path.Combine(workspacePath, name.Text.Trim());
        await DocumentText.WriteAsync(path, "", DocumentText.Utf8, null);
        await OpenPath(path);
        await RefreshTree();
    }

    private static List<string> IndexFiles(string root, CancellationToken token)
    {
        var remaining = new Stack<string>();
        var paths = new List<string>();
        remaining.Push(root);
        while (remaining.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", ListingOptions))
                {
                    token.ThrowIfCancellationRequested();
                    if (info is DirectoryInfo) remaining.Push(info.FullName);
                    else if (!info.Name.StartsWith(".texticle-", StringComparison.Ordinal)) paths.Add(Path.GetRelativePath(root, info.FullName));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return paths;
    }

    private async Task QuickOpen()
    {
        if (workspacePath == null) { await PickWorkspace(); if (workspacePath == null) return; }
        string root = workspacePath;
        using var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        var query = new TextBox { PlaceholderText = "Type a file name or path" };
        AutomationProperties.SetName(query, "Filter workspace files");
        var list = new ListView { Height = 260, IsItemClickEnabled = true };
        AutomationProperties.SetName(list, "Matching files");
        var status = new TextBlock { Text = "Reading workspace…", FontSize = 12 };
        var body = new StackPanel { Spacing = 8, MinWidth = 300, Children = { query, list, status } };
        var dialog = Dialog("Quick open", body, "Open");
        dialog.IsPrimaryButtonEnabled = false;
        string? chosen = null;
        IReadOnlyList<string> paths = [];
        int revision = 0;
        async Task Filter()
        {
            string term = query.Text.Trim();
            int current = ++revision;
            var source = paths;
            var matches = await Task.Run(() => source.Where(p => p.Contains(term, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => Path.GetFileName(p).StartsWith(term, StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => p.Length).ThenBy(p => p, StringComparer.OrdinalIgnoreCase).Take(81).ToList());
            if (current != revision || cancellation.IsCancellationRequested) return;
            list.ItemsSource = matches.Take(80).ToList();
            list.SelectedIndex = matches.Count > 0 ? 0 : -1;
            dialog.IsPrimaryButtonEnabled = matches.Count > 0;
            status.Text = matches.Count switch { 0 => "No matching files", > 80 => "Showing the first 80 matches", _ => $"{matches.Count} matching file{(matches.Count == 1 ? "" : "s")}" };
        }
        query.TextChanged += async (_, _) => await Filter();
        query.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Down && list.Items.Count > 0) { list.Focus(FocusState.Keyboard); e.Handled = true; }
            if (e.Key == VirtualKey.Enter && list.SelectedItem is string path) { chosen = path; e.Handled = true; dialog.Hide(); }
        };
        list.ItemClick += (_, e) => { chosen = (string)e.ClickedItem; dialog.Hide(); };
        dialog.Opened += async (_, _) =>
        {
            query.Focus(FocusState.Programmatic);
            try
            {
                paths = await Task.Run(() => IndexFiles(root, token));
                if (!cancellation.IsCancellationRequested) await Filter();
            }
            catch (OperationCanceledException) { }
        };
        var result = await dialog.ShowAsync();
        cancellation.Cancel();
        if (result == ContentDialogResult.Primary) chosen = list.SelectedItem as string;
        if (chosen != null) await OpenPath(Path.Combine(root, chosen));
    }

    private async void WorkspaceClick(object sender, RoutedEventArgs e) => await Run(PickWorkspace);
    private async void WorkspaceButtonClick(object sender, RoutedEventArgs e)
    {
        if (workspacePath == null) await Run(PickWorkspace);
    }
    private async void RefreshWorkspaceClick(object sender, RoutedEventArgs e) => await Run(RefreshTree);
    private async void NewWorkspaceFileClick(object sender, RoutedEventArgs e) => await Run(CreateWorkspaceFile);
    private async void LeaveWorkspaceClick(object sender, RoutedEventArgs e) => await Run(() => SetWorkspace(null));
}
