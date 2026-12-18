using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Texticle;

public sealed partial class MainWindow
{
    private void OwnPicker(object picker) => InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

    private async Task PickFiles()
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        OwnPicker(picker);
        foreach (var file in await picker.PickMultipleFilesAsync()) await OpenPath(file.Path);
    }

    private async Task OpenPath(string path, bool remember = true)
    {
        var existing = documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { DocumentsList.SelectedItem = existing; FocusEditor(); return; }
        var text = await DocumentText.ReadAsync(path);
        var blank = documents.Count == 1 && ActiveDocument.FilePath == null && !ActiveDocument.IsDirty ? ActiveDocument : null;
        NewDocument(path, text);
        if (blank != null) documents.Remove(blank);
        if (remember) AddRecent(path);
    }

    private async Task<bool> Save(EditorDocument doc, bool saveAs = false)
    {
        string? path = doc.FilePath;
        if (path is null || saveAs)
        {
            var picker = new FileSavePicker { SuggestedFileName = doc.Name };
            string extension = Path.GetExtension(doc.Name);
            if (doc.Rich != null) picker.FileTypeChoices.Add("Rich text document", new List<string> { ".rtf" });
            else if (extension.Length > 1 && !new[]{ ".md", ".txt" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
                picker.FileTypeChoices.Add("Current format", new List<string> { extension });
            if (extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
                picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
            picker.FileTypeChoices.Add("Text document", new List<string> { ".txt" });
            if (!extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
                picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
            if (doc.Rich == null && !RtfFile.HasExtension(extension)) picker.FileTypeChoices.Add("Rich text document", new List<string> { ".rtf" });
            OwnPicker(picker);
            var target = await picker.PickSaveFileAsync();
            if (target == null) return false;
            path = target.Path;
        }
        if (documents.Any(d => d != doc && string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("This file is already open in another document. Choose another name.");
        bool samePath = SamePath(path, doc.FilePath);
        var expectedHash = await DocumentText.FingerprintAsync(path);
        if (samePath && expectedHash != doc.Hash)
        {
            var result = await Dialog("File changed on disk", $"{doc.Name} was changed or removed outside Texticle. You can save a separate copy or replace the version on disk.",
                "Save a copy", "Overwrite").ShowAsync();
            if (result == ContentDialogResult.Primary) return await Save(doc, true);
            if (result != ContentDialogResult.Secondary) return false;
        }
        if (doc.Rich is { } rich) return await SaveRich(doc, rich, path, samePath, expectedHash);
        string snapshot = doc.Editor.Text;
        if (!samePath && RtfFile.HasExtension(path) && !snapshot.StartsWith("{\\rtf", StringComparison.Ordinal))
        {
            byte[] rtf = NewRtf(DocumentText.Unshield(snapshot));
            string hash = await DocumentText.WriteAsync(path, rtf, expectedHash);
            doc.FilePath = path;
            Fill(doc, new DiskText("", DocumentText.Ansi, hash, rtf));
            doc.SavedByHand = true;
            FinishSave(doc, path);
            FocusEditor();
            return true;
        }
        string content = snapshot == doc.Baseline && !doc.FormatChanged ? doc.Original : DocumentText.Unshield(DocumentText.EditorText(snapshot)).Replace("\r", doc.EndOfLine);
        string fingerprint = await DocumentText.WriteAsync(path, content, doc.Encoding, expectedHash);
        doc.FilePath = path; doc.Hash = fingerprint; doc.Original = content; doc.Baseline = snapshot;
        doc.FormatChanged = false;
        FinishSave(doc, path);
        return true;
    }

    private void FinishSave(EditorDocument doc, string path)
    {
        doc.Notify(); UpdateTitle();
        AddRecent(path);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(doc.Editor.Input, doc.Name + " editor");
    }

    private async Task<bool> SaveRich(EditorDocument doc, RichSurface rich, string path, bool samePath, string? expectedHash)
    {
        if (!RtfFile.HasExtension(path))
        {
            var dialog = Dialog("Save without formatting?", $"{Path.GetFileName(path)} will hold the text only. Fonts, colors, links, and pictures are left out.", "Save as text");
            if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
            string content = rich.PlainText.Replace("\r", "\r\n");
            string hash = await DocumentText.WriteAsync(path, content, DocumentText.Utf8, expectedHash);
            doc.FilePath = path;
            Fill(doc, new DiskText(content, DocumentText.Utf8, hash));
            FinishSave(doc, path);
            FocusEditor();
            return true;
        }
        if (samePath && rich.IsDirty && doc.Losses.Count > 0)
        {
            string list = string.Join("\n", doc.Losses.Select(l => "•  " + l));
            var result = await Dialog("Some content may be lost", $"{doc.Name} contains things Texticle can’t edit. Saving here removes them from the file:\n\n{list}",
                "Save a copy", "Overwrite").ShowAsync();
            if (result == ContentDialogResult.Primary) return await Save(doc, true);
            if (result != ContentDialogResult.Secondary) return false;
        }
        bool changed = rich.IsDirty;
        int version = rich.Version;
        doc.Hash = await DocumentText.WriteAsync(path, rich.Save(), expectedHash);
        doc.FilePath = path;
        rich.MarkSaved(version);
        if (changed) doc.Losses = [];
        doc.SavedByHand = true;
        FinishSave(doc, path);
        return true;
    }

    private async Task<bool> CanClose(EditorDocument doc)
    {
        if (!doc.IsDirty) return true;
        DocumentsList.SelectedItem = doc;
        var dialog = Dialog("Save changes?", $"Save your changes to {doc.Name} before closing it?", "Save", "Discard");
        dialog.DefaultButton = ContentDialogButton.Primary;
        return await dialog.ShowAsync() switch
        {
            ContentDialogResult.Primary => await Save(doc) && !doc.IsDirty,
            ContentDialogResult.Secondary => true,
            _ => false
        };
    }

    private Task CloseCurrent() => CloseDocuments([ActiveDocument]);

    private async Task CloseDocuments(IReadOnlyList<EditorDocument> targets)
    {
        foreach (var doc in targets)
        {
            if (!documents.Contains(doc)) continue;
            if (!await CanClose(doc)) break;
            if (doc.FilePath != null)
            {
                closedPaths.Add(doc.FilePath);
                if (closedPaths.Count > 20) closedPaths.RemoveAt(0);
            }
            if (documents.Count == 1) NewDocument();
            else if (ReferenceEquals(DocumentsList.SelectedItem, doc))
            {
                int index = documents.IndexOf(doc);
                DocumentsList.SelectedItem = documents[index == 0 ? 1 : index - 1];
            }
            documents.Remove(doc);
        }
        FocusEditor();
    }

    private async void WindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (allowClose) return;
        if (!busy && !documents.Any(d => d.IsDirty)) return;
        args.Cancel = true;
        await Run(async () =>
        {
            foreach (var doc in documents.ToArray())
                if (!await CanClose(doc)) return;
            allowClose = true;
            DispatcherQueue.TryEnqueue(Close);
        });
    }
}
