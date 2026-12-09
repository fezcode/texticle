using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Texticle;

public sealed partial class MainWindow
{
    private const int RecentLimit = 12;
    private MenuFlyoutSubItem recentMenu = null!;
    private readonly List<string> recentFiles = [];
    private readonly List<string> closedPaths = [];
    private readonly DispatcherTimer autoSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private List<string> sessionFiles = [];
    private string? sessionActive;
    private bool autoSave, restoreSession = true, sessionReady, syncing;
    // A window started to open a specific file leaves the saved session alone.
    private readonly bool ownsSession = Environment.GetCommandLineArgs().Length <= 1;

    private static bool SamePath(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // ---- Recent files ----

    private void AddRecent(string path)
    {
        recentFiles.RemoveAll(p => SamePath(p, path));
        recentFiles.Insert(0, path);
        if (recentFiles.Count > RecentLimit) recentFiles.RemoveRange(RecentLimit, recentFiles.Count - RecentLimit);
        DispatcherQueue.TryEnqueue(RefreshRecentMenu);
        SavePreferences();
    }

    private void RefreshRecentMenu()
    {
        foreach (var old in recentMenu.Items) menuActions.Remove(old);
        recentMenu.Items.Clear();
        foreach (string path in recentFiles)
        {
            var item = new MenuFlyoutItem { Text = path };
            Func<Task> open = async () =>
            {
                if (!File.Exists(path))
                {
                    recentFiles.RemoveAll(p => SamePath(p, path));
                    DispatcherQueue.TryEnqueue(RefreshRecentMenu);
                    SavePreferences();
                    throw new FileNotFoundException($"{Path.GetFileName(path)} is no longer at {Path.GetDirectoryName(path)}.");
                }
                await OpenPath(path);
            };
            item.Click += async (_, _) => await Run(open);
            menuActions[item] = open;
            recentMenu.Items.Add(item);
        }
        if (recentFiles.Count == 0) recentMenu.Items.Add(new MenuFlyoutItem { Text = "No recent files", IsEnabled = false });
        else
        {
            recentMenu.Items.Add(new MenuFlyoutSeparator());
            var clear = new MenuFlyoutItem { Text = "Clear recent files" };
            Func<Task> forget = () => { recentFiles.Clear(); DispatcherQueue.TryEnqueue(RefreshRecentMenu); SavePreferences(); return Task.CompletedTask; };
            clear.Click += async (_, _) => await Run(forget);
            menuActions[clear] = forget;
            recentMenu.Items.Add(clear);
        }
        PublishMenus();
    }

    private async Task ReopenClosed()
    {
        while (closedPaths.Count > 0)
        {
            string path = closedPaths[^1];
            closedPaths.RemoveAt(closedPaths.Count - 1);
            if (!File.Exists(path)) continue;
            await OpenPath(path);
            return;
        }
        Note("No closed document to reopen");
    }

    // ---- Session ----

    private async Task RestoreSession()
    {
        if (ownsSession && restoreSession)
        {
            foreach (string path in sessionFiles.ToArray())
            {
                if (!File.Exists(path)) continue;
                try { await OpenPath(path, remember: false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.DecoderFallbackException) { }
            }
            if (documents.FirstOrDefault(d => SamePath(d.FilePath, sessionActive)) is { } active) DocumentsList.SelectedItem = active;
        }
        sessionReady = true;
    }

    // ---- Keeping in step with the disk ----

    private static async Task<string?> DiskFingerprint(string path)
    {
        try { return await DocumentText.FingerprintAsync(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private void LoadInto(EditorDocument doc, DiskText disk)
    {
        var editor = doc.Editor;
        int caret = editor.SelectionStart;
        doc.Original = disk.Content; doc.EndOfLine = DocumentText.LineEnding(disk.Content);
        doc.Encoding = disk.Encoding; doc.Hash = disk.Fingerprint;
        doc.FormatChanged = false;
        editor.Text = DocumentText.EditorText(disk.Content);
        doc.Baseline = editor.Text;
        editor.ClearUndoRedoHistory();
        editor.Select(Math.Min(caret, editor.Text.Length), 0);
        doc.Notify();
        if (displayed == doc) { UpdateTitle(); Analyze(); }
    }

    /// <summary>Picks up files another program changed, as long as this window has no unsaved edits to them.</summary>
    private async Task SyncWithDisk()
    {
        if (busy || syncing) return;
        syncing = true;
        try
        {
            foreach (var doc in documents.ToArray())
            {
                if (doc.FilePath is not { } path || doc.IsDirty) continue;
                string? hash = await DiskFingerprint(path);
                if (hash == null || hash == doc.Hash || busy || !documents.Contains(doc) || doc.IsDirty) continue;
                try
                {
                    var disk = await DocumentText.ReadAsync(path);
                    if (busy || !documents.Contains(doc) || doc.IsDirty) continue;
                    LoadInto(doc, disk);
                    Note($"Reloaded {doc.Name} from disk");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.DecoderFallbackException) { }
            }
        }
        finally { syncing = false; }
    }

    private async Task Revert()
    {
        var doc = ActiveDocument;
        if (doc.FilePath is not { } path) { Note("This document has not been saved yet"); return; }
        if (doc.IsDirty)
        {
            var dialog = Dialog("Reload from disk?", $"Your unsaved changes to {doc.Name} will be lost.", "Reload");
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        }
        LoadInto(doc, await DocumentText.ReadAsync(path));
        Note($"Reloaded {doc.Name} from disk");
        FocusEditor();
    }

    private async void AutoSaveTick(object? sender, object e)
    {
        autoSaveTimer.Stop();
        if (!autoSave) return;
        if (busy) { autoSaveTimer.Start(); return; }
        await Run(async () =>
        {
            int saved = 0;
            foreach (var doc in documents.ToArray())
            {
                if (doc.FilePath is not { } path || !doc.IsDirty) continue;
                // A file that changed underneath us needs the person's decision, so leave it for a manual save.
                if (await DiskFingerprint(path) != doc.Hash) continue;
                if (await Save(doc)) saved++;
            }
            if (saved > 0) Note("Saved automatically");
        });
    }

    private async Task SaveAll()
    {
        int saved = 0;
        foreach (var doc in documents.ToArray())
        {
            if (!doc.IsDirty) continue;
            if (doc.FilePath == null) DocumentsList.SelectedItem = doc;
            if (!await Save(doc)) break;
            saved++;
        }
        Note(saved == 0 ? "Nothing to save" : $"Saved {saved:N0} {(saved == 1 ? "document" : "documents")}");
    }

    // ---- Shell ----

    private void NewWindow()
    {
        if (Environment.ProcessPath is { } program) Process.Start(new ProcessStartInfo(program, "--new-window") { UseShellExecute = false });
    }

    private void CopyPath(EditorDocument doc)
    {
        if (doc.FilePath == null) { Note("This document has not been saved yet"); return; }
        CopyText(doc.FilePath);
        Note("Path copied");
    }

    private void Reveal(string? path)
    {
        if (path == null) { Note("This document has not been saved yet"); return; }
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = false });
    }

    private void RevealWorkspaceClick(object sender, RoutedEventArgs e)
    {
        if (workspacePath != null) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{workspacePath}\"") { UseShellExecute = false });
    }
}
