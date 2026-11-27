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

    private async Task OpenPath(string path)
    {
        var existing = documents.FirstOrDefault(d => string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase));
        if (existing != null) { DocumentsList.SelectedItem = existing; FocusEditor(); return; }
        var text = await DocumentText.ReadAsync(path);
        var blank = documents.Count == 1 && ActiveDocument.FilePath == null && !ActiveDocument.IsDirty ? ActiveDocument : null;
        NewDocument(path, text);
        if (blank != null) documents.Remove(blank);
    }

    private async Task<bool> Save(EditorDocument doc, bool saveAs = false)
    {
        string? path = doc.FilePath;
        if (path is null || saveAs)
        {
            var picker = new FileSavePicker { SuggestedFileName = doc.Name };
            string extension = Path.GetExtension(doc.Name);
            if (extension.Length > 1 && !new[]{ ".md", ".txt" }.Contains(extension, StringComparer.OrdinalIgnoreCase))
                picker.FileTypeChoices.Add("Current format", new List<string> { extension });
            if (extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
                picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
            picker.FileTypeChoices.Add("Text document", new List<string> { ".txt" });
            if (!extension.Equals(".md", StringComparison.OrdinalIgnoreCase))
                picker.FileTypeChoices.Add("Markdown", new List<string> { ".md" });
            OwnPicker(picker);
            var target = await picker.PickSaveFileAsync();
            if (target == null) return false;
            path = target.Path;
        }
        if (documents.Any(d => d != doc && string.Equals(d.FilePath, path, StringComparison.OrdinalIgnoreCase)))
            throw new IOException("This file is already open in another document. Choose another name.");
        var expectedHash = await DocumentText.FingerprintAsync(path);
        if (string.Equals(path, doc.FilePath, StringComparison.OrdinalIgnoreCase) && expectedHash != doc.Hash)
        {
            var result = await Dialog("File changed on disk", $"{doc.Name} was changed or removed outside Texticle. You can save a separate copy or replace the version on disk.",
                "Save a copy", "Overwrite").ShowAsync();
            if (result == ContentDialogResult.Primary) return await Save(doc, true);
            if (result != ContentDialogResult.Secondary) return false;
        }
        string snapshot = doc.Editor.Text;
        string content = snapshot == doc.Baseline ? doc.Original : DocumentText.EditorText(snapshot).Replace("\r", doc.EndOfLine);
        string fingerprint = await DocumentText.WriteAsync(path, content, doc.Encoding, expectedHash);
        doc.FilePath = path; doc.Hash = fingerprint; doc.Original = content; doc.Baseline = snapshot;
        doc.Notify(); UpdateTitle();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(doc.Editor, doc.Name + " editor");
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

    private async Task CloseCurrent()
    {
        var doc = ActiveDocument;
        if (!await CanClose(doc)) return;
        if (documents.Count == 1) NewDocument();
        else DocumentsList.SelectedItem = documents[documents.IndexOf(doc) == 0 ? 1 : documents.IndexOf(doc) - 1];
        documents.Remove(doc);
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
