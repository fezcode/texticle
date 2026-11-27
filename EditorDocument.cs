using System.ComponentModel;
using System.Text;
using Microsoft.UI.Xaml.Controls;

namespace Texticle;

public sealed class EditorDocument(TextBox editor, string untitledName) : INotifyPropertyChanged
{
    public TextBox Editor { get; } = editor;
    public string? FilePath { get; set; }
    public string Name => FilePath is null ? untitledName : Path.GetFileName(FilePath);
    public string Original { get; set; } = "";
    public string Baseline { get; set; } = "";
    public string? Hash { get; set; }
    public string EndOfLine { get; set; } = "\r\n";
    public Encoding Encoding { get; set; } = DocumentText.Utf8;
    public bool IsDirty => Editor.Text != Baseline;
    internal bool ShowStartSurface { get; set; }
    public string DirtyMark => IsDirty ? "●" : "";
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
