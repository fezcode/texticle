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
    private ToggleMenuFlyoutItem wrapItem = null!, darkItem = null!, lineNumbersItem = null!, topItem = null!;
    private readonly Dictionary<(VirtualKey Key, VirtualKeyModifiers Modifiers), Action> editorShortcuts = [];
    private readonly DispatcherTimer noteTimer = new() { Interval = TimeSpan.FromSeconds(4) };
    private int currentLine;

    public MainWindow()
    {
        InitializeComponent();
        ConfigureChrome();
        InstallPressMotion();
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1180, 770));
        DocumentsList.ItemsSource = documents;
        ConfigureMenus();
        ConfigureStatusBar();
        LoadPreferences();
        ConfigureAtmosphere();
        BuildToolbar();
        ConfigureSound();
        ConfigureHoswl();
        previewTimer.Tick += (_, _) => RenderPreview();
        noteTimer.Tick += (_, _) => { noteTimer.Stop(); NoteLabel.Text = ""; };
        analysisTimer.Tick += (_, _) => { analysisTimer.Stop(); Analyze(); };
        Root.SizeChanged += (_, e) =>
        {
            if ((e.PreviousSize.Width >= 800) != (e.NewSize.Width >= 800) || e.PreviousSize.Width == 0)
            {
                sidebarWanted = e.NewSize.Width >= 800;
                LayoutMode(false);
            }
            Page.Padding = e.NewSize.Width < 660 ? new Thickness(8, 8, 0, 2) : new Thickness(14, 8, 0, 2);
            UpdatePreviewLayout();
            UpdateStatusButtons();
            StatsLabel.Visibility = e.NewSize.Width < 700 ? Visibility.Collapsed : Visibility.Visible;
        };
        Root.ActualThemeChanged += (_, _) =>
        {
            darkItem.IsChecked = Root.ActualTheme == ElementTheme.Dark;
            UpdateGlass();
            PageChanged();
            RefreshToolbar();
        };
        AppWindow.Closing += WindowClosing;
        Activated += (_, e) => { if (e.WindowActivationState != WindowActivationState.Deactivated) _ = SyncWithDisk(); };
        Closed += (_, _) => { analysisTimer.Stop(); autoSaveTimer.Stop(); noteTimer.Stop(); previewTimer.Stop(); StopWatcher(); SavePreferences(); hoswl?.SetEnabled(false); };
        NewDocument(startSurface: true);
        Root.Loaded += async (_, _) =>
        {
            UpdateGlass();
            ShowWeather();
            EnterWindow();
            await Run(async () =>
            {
                await SetWorkspace(Directory.Exists(workspacePath) ? workspacePath : null);
                await RestoreSession();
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
            string message = ex switch
            {
                System.Text.DecoderFallbackException => "This file uses an unsupported encoding. Open a UTF-8 file or a UTF-16 or UTF-32 file with a byte-order mark.",
                System.Text.EncoderFallbackException => "This document has characters its encoding can’t store. Choose UTF-8 from the encoding button in the status bar, then save again.",
                _ => ex.Message
            };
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
        static IList<MenuFlyoutItemBase> Sub(IList<MenuFlyoutItemBase> menu, string title)
        {
            var item = new MenuFlyoutSubItem { Text = title };
            menu.Add(item);
            return item.Items;
        }
        static void Rule(IList<MenuFlyoutItemBase> menu) => menu.Add(new MenuFlyoutSeparator());
        // A window command: works wherever the focus is.
        void Command(IList<MenuFlyoutItemBase> menu, string label, Func<Task> action, VirtualKey key = VirtualKey.None,
            VirtualKeyModifiers mods = VirtualKeyModifiers.Control, string shortcut = "")
        {
            var item = new MenuFlyoutItem { Text = label, KeyboardAcceleratorTextOverride = shortcut };
            item.Click += async (_, _) => await Run(action);
            menu.Add(item);
            menuActions[item] = action;
            if (key != VirtualKey.None) Bind(key, mods, action);
        }
        // A text command: its shortcut only fires while the caret is in the document.
        void Text(IList<MenuFlyoutItemBase> menu, string label, Action action, VirtualKey key = VirtualKey.None,
            VirtualKeyModifiers mods = VirtualKeyModifiers.Control, string shortcut = "")
        {
            void Act() { if (displayed is { ShowStartSurface: true }) BeginWriting(); action(); FocusEditor(); }
            var item = new MenuFlyoutItem { Text = label, KeyboardAcceleratorTextOverride = shortcut };
            item.Click += async (_, _) => await Run(Sync(Act));
            menu.Add(item);
            menuActions[item] = Sync(Act);
            if (key != VirtualKey.None) editorShortcuts[(key, mods)] = Act;
        }
        static Func<Task> Sync(Action action) => () => { action(); return Task.CompletedTask; };
        const VirtualKeyModifiers ctrl = VirtualKeyModifiers.Control, shift = VirtualKeyModifiers.Shift, alt = VirtualKeyModifiers.Menu, none = VirtualKeyModifiers.None;
        const VirtualKeyModifiers ctrlShift = ctrl | shift;

        var file = Menu("File").Items;
        Command(file, "New document", Sync(() => NewDocument()), VirtualKey.N, shortcut: "Ctrl+N");
        Command(file, "New rich text document", Sync(NewRichDocument));
        Command(file, "New window", Sync(NewWindow), VirtualKey.N, ctrlShift, "Ctrl+Shift+N");
        Command(file, "Open file…", PickFiles, VirtualKey.O, shortcut: "Ctrl+O");
        recentMenu = new MenuFlyoutSubItem { Text = "Open recent" };
        file.Add(recentMenu);
        Command(file, "Reopen closed document", ReopenClosed, VirtualKey.T, ctrlShift, "Ctrl+Shift+T");
        Command(file, "Open workspace…", PickWorkspace, VirtualKey.O, ctrlShift, "Ctrl+Shift+O");
        Command(file, "Quick open…", QuickOpen, VirtualKey.P, shortcut: "Ctrl+P");
        Rule(file);
        Command(file, "Save", () => Save(ActiveDocument), VirtualKey.S, shortcut: "Ctrl+S");
        Command(file, "Save as…", () => Save(ActiveDocument, true), VirtualKey.S, ctrlShift, "Ctrl+Shift+S");
        Command(file, "Save all", SaveAll);
        Command(file, "Reload from disk", Revert);
        Rule(file);
        Command(file, "Copy file path", Sync(() => CopyPath(ActiveDocument)));
        Command(file, "Show in File Explorer", Sync(() => Reveal(ActiveDocument.FilePath)));
        Rule(file);
        Command(file, "Close document", CloseCurrent, VirtualKey.W, shortcut: "Ctrl+W");
        Command(file, "Close other documents", () => CloseDocuments(documents.Where(d => d != ActiveDocument).ToArray()));
        Command(file, "Close all documents", () => CloseDocuments(documents.ToArray()), VirtualKey.W, ctrlShift, "Ctrl+Shift+W");
        Command(file, "Exit", Sync(RequestWindowClose));

        var edit = Menu("Edit").Items;
        Text(edit, "Undo", () => { if (Editor.CanUndo) Editor.Undo(); }, shortcut: "Ctrl+Z");
        Text(edit, "Redo", () => { if (Editor.CanRedo) Editor.Redo(); }, shortcut: "Ctrl+Y");
        Rule(edit);
        Text(edit, "Cut", () => Editor.Cut(), shortcut: "Ctrl+X");
        Text(edit, "Copy", () => Editor.Copy(), shortcut: "Ctrl+C");
        Text(edit, "Paste", () => Editor.Paste(), shortcut: "Ctrl+V");
        Text(edit, "Select all", () => Editor.SelectAll(), shortcut: "Ctrl+A");
        Text(edit, "Select line", SelectLines, VirtualKey.L, shortcut: "Ctrl+L");
        Text(edit, "Select word", SelectWord, VirtualKey.W, alt, "Alt+W");
        Rule(edit);
        Command(edit, "Find…", Sync(() => ShowSearch(false)), VirtualKey.F, shortcut: "Ctrl+F");
        Command(edit, "Replace…", Sync(() => ShowSearch(true)), VirtualKey.H, shortcut: "Ctrl+H");
        Command(edit, "Find next", Sync(() => FindMatch(false)), VirtualKey.F3, none, "F3");
        Command(edit, "Find previous", Sync(() => FindMatch(true)), VirtualKey.F3, shift, "Shift+F3");
        Command(edit, "Find selection", Sync(FindSelection), VirtualKey.F3, ctrl, "Ctrl+F3");
        Command(edit, "Go to line…", GoToLine, VirtualKey.G, shortcut: "Ctrl+G");
        Text(edit, "Go to matching bracket", GoToBracket, (VirtualKey)220, ctrlShift, "Ctrl+Shift+\\");
        Rule(edit);
        var insert = Sub(edit, "Insert");
        Text(insert, "Date and time", () => InsertText(DateTime.Now.ToString("g")), VirtualKey.F5, none, "F5");
        Text(insert, "Date", () => InsertText(DateTime.Now.ToString("d")));
        Text(insert, "Long date", () => InsertText(DateTime.Now.ToString("D")));
        Text(insert, "Time", () => InsertText(DateTime.Now.ToString("t")));
        Text(insert, "ISO 8601 timestamp", () => InsertText(DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:sszzz")));
        Rule(insert);
        Text(insert, "File name", () => InsertText(ActiveDocument.Name));
        Text(insert, "File path", () => InsertText(ActiveDocument.FilePath ?? ActiveDocument.Name));
        Text(insert, "New GUID", () => InsertText(Guid.NewGuid().ToString()));
        Text(insert, "Separator line", () => InsertText(new string('-', 60)));
        Text(insert, "Lorem ipsum", () => InsertText(TextTools.Lorem));

        var lines = Menu("Lines").Items;
        Text(lines, "Duplicate", Duplicate, VirtualKey.D, shortcut: "Ctrl+D");
        Text(lines, "Move up", () => MoveLines(-1), VirtualKey.Up, alt, "Alt+Up");
        Text(lines, "Move down", () => MoveLines(1), VirtualKey.Down, alt, "Alt+Down");
        Text(lines, "Delete", DeleteLines, VirtualKey.K, ctrlShift, "Ctrl+Shift+K");
        Text(lines, "Join", JoinLines, VirtualKey.J, shortcut: "Ctrl+J");
        Text(lines, "Insert line below", () => InsertLine(false), VirtualKey.Enter, ctrl, "Ctrl+Enter");
        Text(lines, "Insert line above", () => InsertLine(true), VirtualKey.Enter, ctrlShift, "Ctrl+Shift+Enter");
        Rule(lines);
        Text(lines, "Indent", IndentLines, (VirtualKey)221, shortcut: "Ctrl+]");
        Text(lines, "Outdent", OutdentLines, (VirtualKey)219, shortcut: "Ctrl+[");
        Text(lines, "Toggle comment", ToggleComment, (VirtualKey)191, shortcut: "Ctrl+/");
        Rule(lines);
        var sort = Sub(lines, "Sort");
        Text(sort, "A to Z", () => Lines(t => TextTools.Sort(t, SortMode.Ascending), "Sorted"));
        Text(sort, "Z to A", () => Lines(t => TextTools.Sort(t, SortMode.Descending), "Sorted"));
        Text(sort, "Natural order (file2 before file10)", () => Lines(t => TextTools.Sort(t, SortMode.Natural), "Sorted"));
        Text(sort, "By length", () => Lines(t => TextTools.Sort(t, SortMode.Length), "Sorted"));
        Rule(sort);
        Text(sort, "Reverse order", () => Lines(t => TextTools.Sort(t, SortMode.Reverse), "Reversed"));
        Text(sort, "Shuffle", () => Lines(t => TextTools.Sort(t, SortMode.Shuffle), "Shuffled"));
        Text(lines, "Remove duplicate lines", () => Lines(TextTools.RemoveDuplicateLines, "Checked"));
        Text(lines, "Remove blank lines", () => Lines(TextTools.RemoveBlankLines, "Checked"));
        Text(lines, "Collapse repeated blank lines", () => Lines(TextTools.CollapseBlankLines, "Checked"));
        Text(lines, "Number lines", () => Lines(TextTools.NumberLines, "Numbered"));
        Rule(lines);
        var space = Sub(lines, "Whitespace");
        Text(space, "Trim trailing spaces", () => Lines(TextTools.TrimTrailing, "Trimmed"));
        Text(space, "Trim leading spaces", () => Lines(TextTools.TrimLeading, "Trimmed"));
        Text(space, "Trim both ends", () => Lines(TextTools.TrimBoth, "Trimmed"));
        Text(space, "Collapse repeated spaces", () => Lines(TextTools.CollapseSpaces, "Cleaned"));
        Rule(space);
        Text(space, "Tabs to spaces", () => Lines(t => TextTools.TabsToSpaces(t, TabWidth), "Converted"));
        Text(space, "Leading spaces to tabs", () => Lines(t => TextTools.SpacesToTabs(t, TabWidth), "Converted"));
        var wrapping = Sub(lines, "Paragraphs");
        Text(wrapping, "Wrap at 80 columns", () => Lines(t => TextTools.HardWrap(t, 80), "Wrapped"));
        Text(wrapping, "Wrap at 100 columns", () => Lines(t => TextTools.HardWrap(t, 100), "Wrapped"));
        Text(wrapping, "Wrap at 120 columns", () => Lines(t => TextTools.HardWrap(t, 120), "Wrapped"));
        Text(wrapping, "Unwrap into single lines", () => Lines(TextTools.Unwrap, "Unwrapped"));

        var text = Menu("Text").Items;
        var cases = Sub(text, "Change case");
        Text(cases, "UPPERCASE", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Upper), Fallback.Word), VirtualKey.U, ctrlShift, "Ctrl+Shift+U");
        Text(cases, "lowercase", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Lower), Fallback.Word), VirtualKey.U, shortcut: "Ctrl+U");
        Text(cases, "Title Case", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Title), Fallback.Word));
        Text(cases, "Sentence case", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Sentence), Fallback.Word));
        Text(cases, "iNVERT cASE", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Invert), Fallback.Word));
        Rule(cases);
        Text(cases, "camelCase", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Camel), Fallback.Word));
        Text(cases, "PascalCase", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Pascal), Fallback.Word));
        Text(cases, "snake_case", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Snake), Fallback.Word));
        Text(cases, "kebab-case", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Kebab), Fallback.Word));
        Text(cases, "CONSTANT_CASE", () => Selection(t => TextTools.ChangeCase(t, CaseMode.Constant), Fallback.Word));
        var convert = Sub(text, "Convert");
        Text(convert, "Format JSON", () => Selection(t => TextTools.Json(t, true), Fallback.Document));
        Text(convert, "Minify JSON", () => Selection(t => TextTools.Json(t, false), Fallback.Document));
        Rule(convert);
        Text(convert, "Base64 encode", () => Selection(TextTools.Base64Encode, Fallback.Document));
        Text(convert, "Base64 decode", () => Selection(TextTools.Base64Decode, Fallback.Document));
        Text(convert, "URL encode", () => Selection(TextTools.UrlEncode, Fallback.Document));
        Text(convert, "URL decode", () => Selection(TextTools.UrlDecode, Fallback.Document));
        Text(convert, "Escape HTML", () => Selection(TextTools.HtmlEncode, Fallback.Document));
        Text(convert, "Unescape HTML", () => Selection(TextTools.HtmlDecode, Fallback.Document));
        Rule(convert);
        Text(convert, "ROT13", () => Selection(TextTools.Rot13, Fallback.Document));
        Text(convert, "Reverse characters", () => Selection(TextTools.ReverseText, Fallback.Word));
        Rule(text);
        var markdown = Sub(text, "Markdown");
        Text(markdown, "Bold", () => ToggleWrap("**", "**"), VirtualKey.B, ctrlShift, "Ctrl+Shift+B");
        Text(markdown, "Italic", () => ToggleWrap("*", "*"), VirtualKey.I, shortcut: "Ctrl+I");
        Text(markdown, "Strikethrough", () => ToggleWrap("~~", "~~"));
        Text(markdown, "Inline code", () => ToggleWrap("`", "`"), (VirtualKey)192, shortcut: "Ctrl+`");
        Text(markdown, "Link", InsertLink, VirtualKey.K, shortcut: "Ctrl+K");
        Text(markdown, "Code block", CodeBlock);
        Rule(markdown);
        Text(markdown, "Heading 1", () => LinesInPlace(t => TextTools.SetHeading(t, 1)), VirtualKey.Number1, shortcut: "Ctrl+1");
        Text(markdown, "Heading 2", () => LinesInPlace(t => TextTools.SetHeading(t, 2)), VirtualKey.Number2, shortcut: "Ctrl+2");
        Text(markdown, "Heading 3", () => LinesInPlace(t => TextTools.SetHeading(t, 3)), VirtualKey.Number3, shortcut: "Ctrl+3");
        Text(markdown, "Remove heading", () => LinesInPlace(t => TextTools.SetHeading(t, 0)));
        Rule(markdown);
        Text(markdown, "Bulleted list", () => LinesInPlace(t => TextTools.ToggleList(t, ListKind.Bullet)));
        Text(markdown, "Numbered list", () => LinesInPlace(t => TextTools.ToggleList(t, ListKind.Numbered)));
        Text(markdown, "Task list", () => LinesInPlace(t => TextTools.ToggleList(t, ListKind.Task)));
        Text(markdown, "Check or uncheck task", () => LinesInPlace(TextTools.ToggleTaskDone));
        Text(markdown, "Quote", () => LinesInPlace(t => TextTools.ToggleList(t, ListKind.Quote)));
        var wrapWith = Sub(text, "Surround with");
        foreach (var (label, open, close) in new[] { ("( )", "(", ")"), ("[ ]", "[", "]"), ("{ }", "{", "}"), ("< >", "<", ">"),
            ("\" \"", "\"", "\""), ("' '", "'", "'"), ("“ ”", "“", "”") })
            Text(wrapWith, label, () => ToggleWrap(open, close));
        Rule(text);
        Command(text, "Document statistics…", ShowStatistics);

        ConfigureRich([lines, convert, markdown]);

        var view = Menu("View").Items;
        Command(view, "Toggle sidebar", Sync(ToggleSidebar), VirtualKey.B, shortcut: "Ctrl+B");
        Command(view, "Focus mode", Sync(ToggleFocus), VirtualKey.F11, none, "F11");
        // A checkable item: clicking it here flips the tick first, a click from Hisashi's bar has to flip it itself.
        ToggleMenuFlyoutItem Check(string label, Action apply, string shortcut = "")
        {
            var item = new ToggleMenuFlyoutItem { Text = label, KeyboardAcceleratorTextOverride = shortcut };
            item.Click += (_, _) => apply();
            menuActions[item] = Sync(() => { item.IsChecked = !item.IsChecked; apply(); });
            view.Add(item);
            return item;
        }
        wrapItem = Check("Word wrap", () => { wrap = wrapItem.IsChecked; ApplyEditorOptions(); SavePreferences(); }, "Alt+Z");
        wrapItem.IsChecked = wrap;
        Bind(VirtualKey.Z, alt, Sync(() => { wrapItem.IsChecked = wrap = !wrap; ApplyEditorOptions(); SavePreferences(); }));
        lineNumbersItem = Check("Line numbers", () => { showLineNumbers = lineNumbersItem.IsChecked; UpdateGutter(); SavePreferences(); });
        previewItem = Check("Markdown preview", () => SetPreview(previewItem.IsChecked), "Ctrl+Shift+V");
        Bind(VirtualKey.V, ctrlShift, Sync(() => SetPreview(!previewWanted)));
        darkItem = Check("Dark page", () => { Root.RequestedTheme = darkItem.IsChecked ? ElementTheme.Dark : ElementTheme.Light; SavePreferences(); });
        notepadItem = Check("Notepad paper", () => SetNotepad(notepadItem.IsChecked));
        rainItem = Check("Rain", () => SetSky(rainItem.IsChecked ? Sky.Rain : Sky.Clear));
        snowItem = Check("Snow", () => SetSky(snowItem.IsChecked ? Sky.Snow : Sky.Clear));
        soundItem = Check("Ambient sound", () => _ = ToggleSound());
        topItem = Check("Always on top", () => { Frame.IsAlwaysOnTop = topItem.IsChecked; PublishMenus(); });
        Rule(view);
        Command(view, "Increase text size", Sync(() => Zoom(1)), VirtualKey.Add, shortcut: "Ctrl++");
        Command(view, "Decrease text size", Sync(() => Zoom(-1)), VirtualKey.Subtract, shortcut: "Ctrl+−");
        Command(view, "Reset text size", Sync(() => Zoom(0)), VirtualKey.Number0, shortcut: "Ctrl+0");
        Rule(view);
        Command(view, "Next document", Sync(() => Cycle(1)), VirtualKey.Tab, ctrl, "Ctrl+Tab");
        Command(view, "Previous document", Sync(() => Cycle(-1)), VirtualKey.Tab, ctrlShift, "Ctrl+Shift+Tab");
        Rule(view);
        Command(view, "Settings…", ShowSettings, (VirtualKey)188, shortcut: "Ctrl+,");
        Bind((VirtualKey)187, ctrl, Sync(() => Zoom(1)));
        Bind((VirtualKey)189, ctrl, Sync(() => Zoom(-1)));
        Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Escape && !busy && (SearchPanel.Visibility == Visibility.Visible || focusMode))
            {
                if (SearchPanel.Visibility == Visibility.Visible) HideSearch(); else ToggleFocus();
                e.Handled = true;
            }
        }), true);
    }

    private void ConfigureStatusBar()
    {
        void Item(MenuFlyout menu, string label, Action action)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) => await Run(() => { action(); FocusEditor(); return Task.CompletedTask; });
            menu.Items.Add(item);
        }
        var encodings = new MenuFlyout();
        foreach (var (label, encoding) in DocumentText.Choices)
            Item(encodings, "Save with " + label, () => SetFormat(ActiveDocument, encoding, ActiveDocument.EndOfLine));
        EncodingButton.Flyout = encodings;
        var endings = new MenuFlyout();
        foreach (var (label, ending) in new[] { ("CRLF (Windows)", "\r\n"), ("LF (Unix, macOS)", "\n"), ("CR (classic Mac)", "\r") })
            Item(endings, label, () => SetFormat(ActiveDocument, ActiveDocument.Encoding, ending));
        EolButton.Flyout = endings;
        var indents = new MenuFlyout();
        foreach (int width in new[] { 0, 2, 4, 8 })
            Item(indents, width == 0 ? "Indent with a tab" : $"Indent with {width} spaces", () => { indentWidth = width; UpdateTitle(); SavePreferences(); });
        indents.Items.Add(new MenuFlyoutSeparator());
        Item(indents, "Convert tabs to spaces", () => Lines(t => TextTools.TabsToSpaces(t, TabWidth), "Converted"));
        Item(indents, "Convert leading spaces to tabs", () => Lines(t => TextTools.SpacesToTabs(t, TabWidth), "Converted"));
        IndentButton.Flyout = indents;
    }

    private void SetFormat(EditorDocument doc, System.Text.Encoding encoding, string endOfLine)
    {
        if (DocumentText.Label(doc.Encoding) == DocumentText.Label(encoding) && doc.EndOfLine == endOfLine) return;
        doc.Encoding = encoding; doc.EndOfLine = endOfLine;
        doc.FormatChanged = true;
        doc.Notify(); UpdateTitle();
    }

    private void Note(string message)
    {
        NoteLabel.Text = message;
        noteTimer.Stop(); noteTimer.Start();
    }

    private static VirtualKeyModifiers HeldModifiers()
    {
        static bool Down(VirtualKey key) => Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(key)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var held = VirtualKeyModifiers.None;
        if (Down(VirtualKey.Control)) held |= VirtualKeyModifiers.Control;
        if (Down(VirtualKey.Shift)) held |= VirtualKeyModifiers.Shift;
        if (Down(VirtualKey.Menu)) held |= VirtualKeyModifiers.Menu;
        return held;
    }

    private void Bind(VirtualKey key, VirtualKeyModifiers modifiers, Func<Task> action)
    {
        windowCommands[(key, modifiers)] = action;
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += async (_, e) => { e.Handled = true; await Run(action); };
        Root.KeyboardAccelerators.Add(accelerator);
    }

    private EditorDocument NewDocument(string? path = null, DiskText? disk = null, bool startSurface = false)
    {
        var doc = new EditorDocument(path == null ? $"Untitled {++untitled}" : "") { FilePath = path, ShowStartSurface = startSurface };
        if (disk != null) Fill(doc, disk);
        else Attach(doc, CreatePlain(doc));
        documents.Add(doc);
        DocumentsList.SelectedItem = doc;
        return doc;
    }

    /// <summary>Puts a file's content into a document, changing the kind of editor when the content calls for it.</summary>
    private void Fill(EditorDocument doc, DiskText disk)
    {
        doc.Hash = disk.Fingerprint;
        doc.Encoding = disk.Encoding;
        doc.FormatChanged = false;
        if (disk.Rtf is { } rtf)
        {
            doc.Losses = RtfFile.Losses(rtf);
            doc.SavedByHand = false;
            Attach(doc, CreateRich(doc, rtf));
            return;
        }
        doc.Original = disk.Content; doc.EndOfLine = DocumentText.LineEnding(disk.Content);
        if (doc.Editor is not PlainSurface) Attach(doc, CreatePlain(doc));
        var editor = (PlainSurface)doc.Editor;
        editor.Load(DocumentText.Shield(DocumentText.EditorText(disk.Content)));
        doc.Baseline = editor.Text;
    }

    private void Attach(EditorDocument doc, TextSurface surface)
    {
        if (displayed == doc) ClearMatch();
        bool focused = displayed == doc && doc.Editor.Input.FocusState != FocusState.Unfocused;
        doc.Editor = surface;
        AutomationProperties.SetName(surface.Input, doc.Name + " editor");
        ApplyEditorOptions(surface);
        surface.Input.PreviewKeyDown += async (_, e) =>
        {
            if (displayed != doc) return;
            var held = HeldModifiers();
            if (doc.Rich != null && richShortcuts.TryGetValue((e.Key, held), out var format))
            {
                e.Handled = true;
                await Run(format);
            }
            else if (doc.Editor is PlainSurface && RichEditFormatting.Contains((e.Key, held)) && !editorShortcuts.ContainsKey((e.Key, held)))
            {
                // The control would format plain text with these; a window command on the same keys still runs.
                e.Handled = true;
                if (windowCommands.TryGetValue((e.Key, held), out var windowCommand)) await Run(windowCommand);
            }
            else if (doc.Editor is PlainSurface plainEditor && e.Key == VirtualKey.Enter && held == VirtualKeyModifiers.Shift)
            {
                // Shift+Enter would start a line inside the paragraph, which a text file cannot hold.
                e.Handled = true;
                if (!(autoIndent && SmartEnter(doc))) plainEditor.Type("\r");
            }
            else if (editorShortcuts.TryGetValue((e.Key, held), out var command))
            {
                e.Handled = true;
                if (doc.Rich != null && plainShortcuts.Contains((e.Key, held))) return;
                await Run(() => { command(); return Task.CompletedTask; });
            }
            else if (e.Key == VirtualKey.Tab && (held & ~VirtualKeyModifiers.Shift) == VirtualKeyModifiers.Control)
            {
                // The text box would type a tab before the window's own shortcut is reached.
                e.Handled = true;
                await Run(() => { Cycle(held == VirtualKeyModifiers.Control ? 1 : -1); return Task.CompletedTask; });
            }
            else if (e.Key == VirtualKey.Tab && (held & ~VirtualKeyModifiers.Shift) == 0)
            {
                e.Handled = true;
                TabKey(held == VirtualKeyModifiers.Shift);
            }
            else if (e.Key == VirtualKey.Enter && held == VirtualKeyModifiers.None && autoIndent && doc.Rich == null) e.Handled = SmartEnter(doc);
        };
        if (displayed == doc) ShowEditor(doc);
        if (focused) FocusEditor();
    }

    private PlainSurface CreatePlain(EditorDocument doc)
    {
        var surface = new PlainSurface();
        var editor = surface.Box;
        bool Shown() => displayed == doc && doc.Editor == surface;
        editor.Loaded += (_, _) => { if (Shown()) UpdateGutter(); };
        editor.TextChanging += (_, _) => { if (Shown()) indexedLength = -1; };
        editor.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, _) =>
        {
            if (Shown() && doc.ShowStartSurface) BeginWriting();
        }), true);
        surface.Changed += () =>
        {
            if (doc.Editor != surface) return;
            if (Shown()) indexedLength = -1;
            if (doc.ShowStartSurface && surface.Text.Length > 0)
            {
                doc.ShowStartSurface = false;
                if (displayed == doc) SetPanel(StartSurface, false);
            }
            DocumentChanged(doc);
        };
        editor.SelectionChanged += (_, _) => { if (Shown()) CaretMoved(surface); };
        return surface;
    }

    private void DocumentChanged(EditorDocument doc)
    {
        doc.Notify();
        if (displayed != doc) return;
        UpdateTitle();
        if (!analysisTimer.IsEnabled) analysisTimer.Start();
        if (autoSave) { autoSaveTimer.Stop(); autoSaveTimer.Start(); }
    }

    private void CaretMoved(TextSurface editor)
    {
        if (matchEditor == editor && (editor.SelectionStart != matchStart || editor.SelectionLength != matchLength))
        {
            ClearMatch();
            UpdateMatches();
        }
        UpdatePosition();
    }

    private void DocumentSelected(object sender, SelectionChangedEventArgs e)
    {
        if (DocumentsList.SelectedItem is not EditorDocument doc) return;
        ClearMatch();
        displayed = doc;
        ShowEditor(doc);
        SetPanel(StartSurface, doc.ShowStartSurface);
        RevealDocument();
        FocusEditor();
        PreviewMatch();
    }

    private void ShowEditor(EditorDocument doc)
    {
        SetGutterScroll(null);
        EditorSlot.Children.Clear();
        EditorSlot.Children.Add(doc.Editor.View);
        ShowRichCommands(doc.Rich);
        UpdateTitle(); Analyze();
    }

    private void FocusEditor() => displayed?.Editor.Focus(FocusState.Programmatic);

    private void UpdateTitle()
    {
        if (displayed is not { } doc) return;
        Title = $"{(doc.IsDirty ? "● " : "")}{doc.Name} — Texticle";
        ChromeTitle.Text = workspacePath == null ? doc.Name : new DirectoryInfo(workspacePath).Name;
        ToolTipService.SetToolTip(ChromeTitle, doc.FilePath ?? doc.Name);
        EncodingButton.Content = DocumentText.Label(doc.Encoding);
        EolButton.Content = doc.EndOfLine == "\r\n" ? "CRLF" : doc.EndOfLine == "\n" ? "LF" : "CR";
        IndentButton.Content = indentWidth == 0 ? "Tab" : $"{indentWidth} spaces";
        UpdatePreviewLayout();
    }

    private void Analyze()
    {
        if (displayed is not { } doc) return;
        var text = doc.Editor.Text;
        var result = DocumentText.Analyze(text);
        int characters = text.Length;
        if (doc.Rich is { } rich)
        {
            string visible = rich.VisibleText;
            characters = visible.Length;
            result = (DocumentText.Analyze(visible).Words, result.Lines, []);
        }
        lines = result.Lines;
        indexedLength = text.Length;
        StatsLabel.Text = $"{lines.Count:N0} {(lines.Count == 1 ? "line" : "lines")} · {result.Words:N0} {(result.Words == 1 ? "word" : "words")} · {characters:N0} {(characters == 1 ? "character" : "characters")}";
        UpdateGutter();
        QueuePreview();
        OutlineList.Items.Clear();
        foreach (var h in result.Headings)
            OutlineList.Items.Add(new TextBlock { Text = h.Title, Tag = h, FontSize = 12.5,
                Margin = new Thickness((h.Depth - 1) * 9, 0, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        SetPanel(OutlineArea, result.Headings.Count > 0);
        UpdatePosition(); UpdateMatches();
    }

    private int LineAt(int offset)
    {
        int at = lines.BinarySearch(offset);
        return Math.Max(0, at < 0 ? ~at - 1 : at);
    }

    private void UpdatePosition()
    {
        if (displayed is not { } doc) return;
        int caret = doc.Editor.SelectionStart, length = doc.Editor.SelectionLength;
        int at = LineAt(caret);
        PositionLabel.Text = $"Ln {at + 1:N0}, Col {caret - lines[at] + 1:N0}";
        int span = length == 0 ? 0 : LineAt(caret + length - 1) - at + 1;
        SelectionLabel.Text = length == 0 ? "" : span > 1 ? $"{length:N0} selected · {span:N0} lines" : $"{length:N0} selected";
        if (currentLine != at) { currentLine = at; QueueGutterDraw(); }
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
        var input = new TextBox { Header = $"Line, or line:column (1–{lines.Count:N0})", Text = (LineAt(ActiveDocument.Editor.SelectionStart) + 1).ToString() };
        var dialog = Dialog("Go to line", input, "Go");
        dialog.DefaultButton = ContentDialogButton.Primary;
        (int Line, int Column)? Parse()
        {
            var parts = input.Text.Split(':', ',');
            if (parts.Length is < 1 or > 2 || !int.TryParse(parts[0].Trim(), out int line) || line < 1 || line > lines.Count) return null;
            int column = 1;
            if (parts.Length == 2 && (!int.TryParse(parts[1].Trim(), out column) || column < 1)) return null;
            return (line, column);
        }
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = Parse() != null;
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || Parse() is not { } target) return;
        int start = lines[target.Line - 1];
        int end = target.Line < lines.Count ? lines[target.Line] - 1 : ActiveDocument.Editor.Text.Length;
        SelectText(Math.Min(start + target.Column - 1, end), 0);
        RevealRange(ActiveDocument.Editor, ActiveDocument.Editor.SelectionStart, 0);
    }

    private async Task ShowStatistics()
    {
        var doc = ActiveDocument;
        string text = doc.Rich?.VisibleText ?? doc.Editor.Text, selected = doc.Editor.SelectedText;
        if (doc.Rich != null) selected = RichSurface.Visible(selected);
        var grid = new Grid { ColumnSpacing = 28, RowSpacing = 5, MinWidth = 300 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        void Cell(int row, int column, string value, bool strong = false)
        {
            var block = new TextBlock { Text = value, FontSize = 13, HorizontalAlignment = column == 0 ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                FontWeight = strong ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal };
            Grid.SetRow(block, row); Grid.SetColumn(block, column);
            grid.Children.Add(block);
        }
        static string ReadingTime(int words) => words < 120 ? "under 1 min" : $"{Math.Round(words / 230.0):N0} min";
        var all = TextTools.Count(text);
        var part = selected.Length > 0 ? TextTools.Count(selected) : null;
        string content = DocumentText.Unshield(DocumentText.EditorText(text)).Replace("\r", doc.EndOfLine);
        long bytes;
        try { bytes = doc.Rich is { } rich ? rich.Save().Length : doc.Encoding.GetByteCount(content) + doc.Encoding.GetPreamble().Length; }
        catch (System.Text.EncoderFallbackException) { bytes = -1; }
        var rows = new (string Label, string Document, string? Selection)[]
        {
            ("Characters", all.Characters.ToString("N0"), part?.Characters.ToString("N0")),
            ("Characters without spaces", all.NonSpace.ToString("N0"), part?.NonSpace.ToString("N0")),
            ("Words", all.Words.ToString("N0"), part?.Words.ToString("N0")),
            ("Lines", all.Lines.ToString("N0"), part?.Lines.ToString("N0")),
            ("Paragraphs", all.Paragraphs.ToString("N0"), part?.Paragraphs.ToString("N0")),
            ("Sentences", all.Sentences.ToString("N0"), part?.Sentences.ToString("N0")),
            ("Reading time", ReadingTime(all.Words), part == null ? null : ReadingTime(part.Words)),
            ("Size on disk", bytes < 0 ? "—" : $"{bytes:N0} bytes", null),
            doc.Rich != null ? ("Format", "Rich text", null) : ("Encoding", DocumentText.Label(doc.Encoding), null)
        };
        for (int i = 0; i <= rows.Length; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Cell(0, 1, "Document", true);
        if (part != null) Cell(0, 2, "Selection", true);
        for (int i = 0; i < rows.Length; i++)
        {
            Cell(i + 1, 0, rows[i].Label);
            Cell(i + 1, 1, rows[i].Document);
            if (rows[i].Selection is { } value) Cell(i + 1, 2, value);
        }
        await Dialog(doc.Name, grid, close: "Close").ShowAsync();
        FocusEditor();
    }

    private void Cycle(int delta) => DocumentsList.SelectedIndex = (DocumentsList.SelectedIndex + documents.Count + delta) % documents.Count;
    private void Zoom(int delta)
    {
        // Rich text carries its own sizes, so only the view of it grows.
        if (displayed?.Rich is { } rich)
        {
            rich.Zoom = delta == 0 ? 1 : Math.Round(rich.Zoom + delta * 0.1, 1);
            Note($"Zoom {rich.Zoom:P0}");
            return;
        }
        if (delta == 0) fontSize = 17;
        fontSize = Math.Clamp(fontSize + delta, EditorOptions.MinSize, EditorOptions.MaxSize);
        ApplyEditorOptions(); SavePreferences();
    }
    private void ApplyEditorOptions()
    {
        foreach (var document in documents) ApplyEditorOptions(document.Editor);
        UpdateGutter();
    }
    private void ApplyEditorOptions(TextSurface surface)
    {
        if (matchEditor == surface) ApplyMatchBrush(surface); else ApplySelectionBrush(surface);
        if (surface is RichSurface rich) { rich.Box.IsSpellCheckEnabled = spellCheck; return; }
        var plain = (PlainSurface)surface;
        var editor = plain.Box;
        plain.Style(EditorOptions.Typeface(fontName), fontSize, new Windows.UI.Text.FontWeight { Weight = (ushort)fontWeight }, lineHeight, PageInk());
        editor.IsSpellCheckEnabled = spellCheck;
        editor.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
        // Keep the text clear of the scroll bars, which draw over the edge of the text area.
        editor.Padding = new Thickness(0, 3, 18, wrap ? 0 : 16);
        ScrollViewer.SetHorizontalScrollBarVisibility(editor, wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
    }

    private void BeginWriting() { ActiveDocument.ShowStartSurface = false; SetPanel(StartSurface, false); UpdateGutter(); UpdatePreviewLayout(); FocusEditor(); }
    private void StartWritingClick(object sender, RoutedEventArgs e) => BeginWriting();
    private async void QuickOpenClick(object sender, RoutedEventArgs e) => await Run(QuickOpen);
    private async void TabCloseClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: EditorDocument doc }) await Run(() => CloseDocuments([doc]));
    }
    private async void TabPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: EditorDocument doc } tab && e.GetCurrentPoint(tab).Properties.IsMiddleButtonPressed)
        {
            e.Handled = true;
            await Run(() => CloseDocuments([doc]));
        }
    }
    private void TabRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: EditorDocument doc } tab) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        void Item(string label, Func<Task> action, bool enabled = true)
        {
            var item = new MenuFlyoutItem { Text = label, IsEnabled = enabled };
            item.Click += async (_, _) => await Run(action);
            menu.Items.Add(item);
        }
        int index = documents.IndexOf(doc);
        Item("Close", () => CloseDocuments([doc]));
        Item("Close others", () => CloseDocuments(documents.Where(d => d != doc).ToArray()), documents.Count > 1);
        Item("Close to the right", () => CloseDocuments(documents.Skip(index + 1).ToArray()), index < documents.Count - 1);
        Item("Close all", () => CloseDocuments(documents.ToArray()));
        menu.Items.Add(new MenuFlyoutSeparator());
        Item("Save", () => Save(doc), doc.IsDirty || doc.FilePath == null);
        Item("Copy file path", () => { CopyPath(doc); return Task.CompletedTask; }, doc.FilePath != null);
        Item("Show in File Explorer", () => { Reveal(doc.FilePath); return Task.CompletedTask; }, doc.FilePath != null);
        menu.ShowAt(tab, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(tab) });
    }
    private void TreeItemRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: TreeViewNode { Content: WorkspaceEntry entry } } row) return;
        e.Handled = true;
        var menu = new MenuFlyout();
        void Item(string label, Func<Task> action)
        {
            var item = new MenuFlyoutItem { Text = label };
            item.Click += async (_, _) => await Run(action);
            menu.Items.Add(item);
        }
        if (!entry.Directory) Item("Open", () => OpenPath(entry.Path));
        Item("Copy path", () => { CopyText(entry.Path); return Task.CompletedTask; });
        Item("Show in File Explorer", () => { Reveal(entry.Path); return Task.CompletedTask; });
        menu.ShowAt(row, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = e.GetPosition(row) });
    }
    private async void OpenClick(object sender, RoutedEventArgs e) => await Run(PickFiles);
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
