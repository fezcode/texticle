using System.Collections.ObjectModel;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Texticle;

public sealed partial class MainWindow : Window
{
    private readonly ObservableCollection<EditorDocument> documents = [];
    private EditorDocument ActiveDocument => (EditorDocument)DocumentsList.SelectedItem;
    private readonly DispatcherTimer analysisTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private List<int> lines = [0];
    private int untitled, fontSize = 17;
    private bool busy, allowClose, wrap = true, focusMode, sidebarWanted = true;
    private EditorDocument? displayed;
    private ToggleMenuFlyoutItem wrapItem = null!, darkItem = null!;

    public MainWindow()
    {
        InitializeComponent();
        ConfigureChrome();
        InstallPressMotion();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1180, 770));
        DocumentsList.ItemsSource = documents;
        ConfigureMenus();
        LoadPreferences();
        analysisTimer.Tick += (_, _) => { analysisTimer.Stop(); Analyze(); };
        Root.SizeChanged += (_, e) =>
        {
            if ((e.PreviousSize.Width >= 800) != (e.NewSize.Width >= 800) || e.PreviousSize.Width == 0)
            {
                sidebarWanted = e.NewSize.Width >= 800;
                LayoutMode(false);
            }
            Page.Padding = e.NewSize.Width < 660 ? new Thickness(15, 12, 15, 10) : new Thickness(25, 17, 25, 15);
            FormatLabel.Visibility = e.NewSize.Width < 520 ? Visibility.Collapsed : Visibility.Visible;
        };
        Root.ActualThemeChanged += (_, _) =>
        {
            darkItem.IsChecked = Root.ActualTheme == ElementTheme.Dark;
            UpdateGlass();
            if (matchEditor != null) ApplyMatchBrush(matchEditor);
        };
        AppWindow.Closing += WindowClosing;
        Closed += (_, _) => { analysisTimer.Stop(); StopWatcher(); };
        NewDocument(startSurface: true);
        Root.Loaded += async (_, _) =>
        {
            UpdateGlass();
            EnterWindow();
            await Run(async () =>
            {
                await SetWorkspace(Directory.Exists(workspacePath) ? workspacePath : null);
                foreach (var path in Environment.GetCommandLineArgs().Skip(1))
                {
                    if (Directory.Exists(path)) await SetWorkspace(Path.GetFullPath(path));
                    else if (File.Exists(path)) await OpenPath(Path.GetFullPath(path));
                }
            });
            FocusEditor();
        };
    }

    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        try { await action(); }
        catch (Exception ex)
        {
            string message = ex is System.Text.DecoderFallbackException
                ? "This file uses an unsupported encoding. Open a UTF-8 file or a UTF-16 or UTF-32 file with a byte-order mark." : ex.Message;
            await Dialog("Couldn’t complete the action", message, close: "OK").ShowAsync();
        }
        finally { busy = false; }
    }

    private ContentDialog Dialog(string title, object body, string primary = "", string secondary = "", string close = "Cancel") =>
        new() { XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme, Title = title, Content = body,
            PrimaryButtonText = primary, SecondaryButtonText = secondary, CloseButtonText = close };

    private void ConfigureMenus()
    {
        MenuBarItem Menu(string title)
        {
            var item = new MenuBarItem { Title = title };
            Menus.Items.Add(item);
            return item;
        }
        void Command(MenuBarItem menu, string label, Func<Task> action, VirtualKey key = VirtualKey.None,
            VirtualKeyModifiers mods = VirtualKeyModifiers.Control, string shortcut = "")
        {
            var item = new MenuFlyoutItem { Text = label, KeyboardAcceleratorTextOverride = shortcut };
            item.Click += async (_, _) => await Run(action);
            menu.Items.Add(item);
            if (key != VirtualKey.None) Bind(key, mods, action);
        }
        static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
        var ctrlShift = VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift;
        var file = Menu("File");
        Command(file,"New document", Sync(() => NewDocument()), VirtualKey.N, shortcut:"Ctrl+N");
        Command(file,"Open file…", PickFiles, VirtualKey.O, shortcut:"Ctrl+O");
        Command(file,"Open workspace…", PickWorkspace, VirtualKey.O, ctrlShift, "Ctrl+Shift+O");
        Command(file,"Quick open…", QuickOpen, VirtualKey.P, shortcut:"Ctrl+P");
        file.Items.Add(new MenuFlyoutSeparator());
        Command(file,"Save", () => Save(ActiveDocument), VirtualKey.S, shortcut:"Ctrl+S");
        Command(file,"Save as…", () => Save(ActiveDocument, true), VirtualKey.S, ctrlShift, "Ctrl+Shift+S");
        Command(file,"Close document", CloseCurrent, VirtualKey.W, shortcut:"Ctrl+W");
        var edit = Menu("Edit");
        Command(edit,"Undo", Sync(() => { FocusEditor(); if (ActiveDocument.Editor.CanUndo) ActiveDocument.Editor.Undo(); }), shortcut:"Ctrl+Z");
        Command(edit,"Redo", Sync(() => { FocusEditor(); if (ActiveDocument.Editor.CanRedo) ActiveDocument.Editor.Redo(); }), shortcut:"Ctrl+Y");
        edit.Items.Add(new MenuFlyoutSeparator());
        Command(edit,"Find…", Sync(() => ShowSearch(false)), VirtualKey.F, shortcut:"Ctrl+F");
        Command(edit,"Replace…", Sync(() => ShowSearch(true)), VirtualKey.H, shortcut:"Ctrl+H");
        Command(edit,"Go to line…", GoToLine, VirtualKey.G, shortcut:"Ctrl+G");
        var view = Menu("View");
        Command(view,"Toggle sidebar", Sync(ToggleSidebar), VirtualKey.B, shortcut:"Ctrl+B");
        Command(view,"Focus mode", Sync(ToggleFocus), VirtualKey.F11, VirtualKeyModifiers.None, "F11");
        wrapItem = new() { Text = "Word wrap", IsChecked = wrap };
        wrapItem.Click += (_, _) => { wrap = wrapItem.IsChecked; ApplyEditorOptions(); SavePreferences(); };
        darkItem = new() { Text = "Dark page" };
        darkItem.Click += (_, _) => { Root.RequestedTheme = darkItem.IsChecked ? ElementTheme.Dark : ElementTheme.Light; SavePreferences(); };
        view.Items.Add(wrapItem); view.Items.Add(darkItem);
        Command(view,"Settings…", ShowSettings, (VirtualKey)188, shortcut:"Ctrl+,");
        view.Items.Add(new MenuFlyoutSeparator());
        Command(view,"Increase text size", Sync(() => Zoom(1)), VirtualKey.Add, shortcut:"Ctrl++");
        Command(view,"Decrease text size", Sync(() => Zoom(-1)), VirtualKey.Subtract, shortcut:"Ctrl+−");
        Bind((VirtualKey)187, VirtualKeyModifiers.Control, Sync(() => Zoom(1)));
        Bind((VirtualKey)189, VirtualKeyModifiers.Control, Sync(() => Zoom(-1)));
        Bind(VirtualKey.Number0, VirtualKeyModifiers.Control, Sync(() => { fontSize = 17; ApplyEditorOptions(); SavePreferences(); }));
        Bind(VirtualKey.F3, VirtualKeyModifiers.None, Sync(() => FindMatch(false)));
        Bind(VirtualKey.F3, VirtualKeyModifiers.Shift, Sync(() => FindMatch(true)));
        Bind(VirtualKey.Tab, VirtualKeyModifiers.Control, Sync(() => Cycle(1)));
        Bind(VirtualKey.Tab, ctrlShift, Sync(() => Cycle(-1)));
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Escape && !busy && (SearchPanel.Visibility == Visibility.Visible || focusMode))
            {
                if (SearchPanel.Visibility == Visibility.Visible) HideSearch(); else ToggleFocus();
                e.Handled = true;
            }
        }), true);
    }

    private void Bind(VirtualKey key, VirtualKeyModifiers modifiers, Func<Task> action)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += async (_, e) => { e.Handled = true; await Run(action); };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private EditorDocument NewDocument(string? path = null, DiskText? disk = null, bool startSurface = false)
    {
        var editor = new TextBox
        {
            AcceptsReturn = true, IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
            BorderThickness = new Thickness(0), Padding = new Thickness(0, 3, 0, 0),
            VerticalContentAlignment = VerticalAlignment.Top, PlaceholderText = "",
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch
        };
        var transparent = new SolidColorBrush(Colors.Transparent);
        foreach (string key in new[] { "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused",
            "TextControlBorderBrush", "TextControlBorderBrushPointerOver", "TextControlBorderBrushFocused" })
            editor.Resources[key] = transparent;
        editor.Background = editor.BorderBrush = transparent;
        ScrollViewer.SetVerticalScrollBarVisibility(editor, ScrollBarVisibility.Auto);
        var doc = new EditorDocument(editor, path == null ? $"Untitled {++untitled}" : "") { FilePath = path, ShowStartSurface = startSurface };
        if (disk != null)
        {
            doc.Original = disk.Content; doc.EndOfLine = DocumentText.LineEnding(disk.Content);
            doc.Encoding = disk.Encoding; doc.Hash = disk.Fingerprint;
            editor.Text = DocumentText.EditorText(disk.Content);
            doc.Baseline = editor.Text;
            editor.ClearUndoRedoHistory();
        }
        AutomationProperties.SetName(editor, doc.Name + " editor");
        ApplyEditorOptions(editor);
        editor.Loaded += (_, _) => { if (displayed == doc) UpdateGutter(); };
        editor.TextChanging += (_, _) => { if (displayed == doc) indexedLength = -1; };
        editor.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            if (displayed == doc && doc.ShowStartSurface) BeginWriting();
        }), true);
        editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Tab) return;
            static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
                .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
            if (Down(VirtualKey.Shift) || Down(VirtualKey.Control) || Down(VirtualKey.Menu)) return;
            int start = editor.SelectionStart;
            editor.SelectedText = "\t";
            editor.Select(start + 1, 0);
            e.Handled = true;
        };
        editor.TextChanged += (_, _) =>
        {
            if (doc.ShowStartSurface && editor.Text.Length > 0)
            {
                doc.ShowStartSurface = false;
                if (displayed == doc) SetPanel(StartSurface, false);
            }
            doc.Notify();
            if (displayed != doc) return;
            UpdateTitle();
            if (!analysisTimer.IsEnabled) analysisTimer.Start();
        };
        editor.SelectionChanged += (_, _) =>
        {
            if (displayed != doc) return;
            if (matchEditor == editor && (editor.SelectionStart != matchStart || editor.SelectionLength != matchLength))
            {
                ClearMatch();
                UpdateMatches();
            }
            UpdatePosition();
        };
        documents.Add(doc);
        DocumentsList.SelectedItem = doc;
        return doc;
    }

    private void DocumentSelected(object sender, SelectionChangedEventArgs e)
    {
        if (DocumentsList.SelectedItem is not EditorDocument doc) return;
        ClearMatch();
        displayed = doc;
        SetGutterScroll(null);
        EditorSlot.Children.Clear();
        EditorSlot.Children.Add(doc.Editor);
        SetPanel(StartSurface, doc.ShowStartSurface);
        UpdateTitle(); Analyze(); RevealDocument();
        FocusEditor();
        PreviewMatch();
    }

    private void FocusEditor() => displayed?.Editor.Focus(FocusState.Programmatic);

    private void UpdateTitle()
    {
        if (displayed is not { } doc) return;
        Title = $"{(doc.IsDirty ? "● " : "")}{doc.Name} — Texticle";
        ChromeTitle.Text = workspacePath == null ? doc.Name : new DirectoryInfo(workspacePath).Name;
        ToolTipService.SetToolTip(ChromeTitle, doc.FilePath ?? doc.Name);
        string encoding = doc.Encoding.CodePage == 65001 && doc.Encoding.GetPreamble().Length > 0 ? "UTF-8 BOM" : doc.Encoding.WebName.ToUpperInvariant();
        FormatLabel.Text = encoding + "   " + (doc.EndOfLine == "\r\n" ? "CRLF" : doc.EndOfLine == "\n" ? "LF" : "CR");
    }

    private void Analyze()
    {
        if (displayed is not { } doc) return;
        var text = doc.Editor.Text;
        var result = DocumentText.Analyze(text);
        lines = result.Lines;
        indexedLength = text.Length;
        StatsLabel.Text = $"{lines.Count:N0} {(lines.Count == 1 ? "line" : "lines")} · {result.Words:N0} {(result.Words == 1 ? "word" : "words")}";
        UpdateGutter();
        OutlineList.Items.Clear();
        foreach (var h in result.Headings)
            OutlineList.Items.Add(new TextBlock { Text = h.Title, Tag = h, FontSize = 13,
                Margin = new Thickness((h.Depth - 1) * 8, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        SetPanel(OutlineArea, result.Headings.Count > 0);
        UpdatePosition(); UpdateMatches();
    }

    private void UpdatePosition()
    {
        if (displayed is not { } doc) return;
        int caret = doc.Editor.SelectionStart;
        int at = lines.BinarySearch(caret);
        if (at < 0) at = ~at - 1;
        PositionLabel.Text = $"Ln {at + 1:N0}, Col {caret - lines[at] + 1:N0}";
    }

    private void OutlineClicked(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is TextBlock { Tag: Heading h }) SelectText(h.Offset, 0);
    }

    private void SelectText(int start, int length)
    {
        FocusEditor();
        var editor = ActiveDocument.Editor;
        int offset = Math.Clamp(start, 0, editor.Text.Length);
        editor.Select(offset, Math.Clamp(length, 0, editor.Text.Length - offset));
    }

    private async Task GoToLine()
    {
        Analyze();
        var input = new TextBox { Header = $"Line number (1–{lines.Count:N0})", Text = "1" };
        var dialog = Dialog("Go to line", input, "Go");
        dialog.DefaultButton = ContentDialogButton.Primary;
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = int.TryParse(input.Text, out int n) && n >= 1 && n <= lines.Count;
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) SelectText(lines[int.Parse(input.Text) - 1], 0);
    }

    private void Cycle(int delta) => DocumentsList.SelectedIndex = (DocumentsList.SelectedIndex + documents.Count + delta) % documents.Count;
    private void Zoom(int delta) { fontSize = Math.Clamp(fontSize + delta, EditorOptions.MinSize, EditorOptions.MaxSize); ApplyEditorOptions(); SavePreferences(); }
    private void ApplyEditorOptions()
    {
        foreach (var document in documents) ApplyEditorOptions(document.Editor);
        UpdateGutter();
    }
    private void ApplyEditorOptions(TextBox editor)
    {
        editor.FontSize = fontSize;
        editor.FontFamily = EditorOptions.Typeface(fontName);
        editor.IsSpellCheckEnabled = spellCheck;
        editor.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private void NewClick(object sender, RoutedEventArgs e) { if (!busy) NewDocument(); }
    private void BeginWriting() { ActiveDocument.ShowStartSurface = false; SetPanel(StartSurface, false); UpdateGutter(); FocusEditor(); }
    private void StartWritingClick(object sender, RoutedEventArgs e) => BeginWriting();
    private async void QuickOpenClick(object sender, RoutedEventArgs e) => await Run(QuickOpen);
    private async void TabCloseClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EditorDocument doc })
            await Run(async () => { DocumentsList.SelectedItem = doc; await CloseCurrent(); });
    }
    private async void OpenClick(object sender, RoutedEventArgs e) => await Run(PickFiles);
    private async void SaveClick(object sender, RoutedEventArgs e) => await Run(() => Save(ActiveDocument));
    private void FindClick(object sender, RoutedEventArgs e) => ShowSearch(false);
    private void SidebarClick(object sender, RoutedEventArgs e) => ToggleSidebar();
    private void FocusClick(object sender, RoutedEventArgs e) => ToggleFocus();

    private void DragOverFiles(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems)) e.AcceptedOperation = DataPackageOperation.Copy;
    }
    private async void DropFiles(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        await Run(async () =>
        {
            foreach (var item in await e.DataView.GetStorageItemsAsync())
                if (item is Windows.Storage.StorageFolder) await SetWorkspace(item.Path);
                else await OpenPath(item.Path);
        });
    }
}
