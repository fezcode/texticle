using System.ComponentModel;
using System.Text;

namespace Texticle;

public sealed class EditorDocument(string untitledName) : INotifyPropertyChanged
{
    /// <summary>Replaced when the document changes between plain and rich text, or when a rich page changes theme.</summary>
    public TextSurface Editor { get; internal set; } = null!;
    internal RichSurface? Rich => Editor as RichSurface;
    public string? FilePath { get; set; }
    public string Name => FilePath is null ? untitledName : Path.GetFileName(FilePath);
    public string Tip => FilePath ?? untitledName;
    public string Original { get; set; } = "";
    public string Baseline { get; set; } = "";
    public string? Hash { get; set; }
    public string EndOfLine { get; set; } = "\r\n";
    public Encoding Encoding { get; set; } = DocumentText.Utf8;
    /// <summary>The encoding or line ending was changed since the last save, so the same text must still be rewritten.</summary>
    internal bool FormatChanged { get; set; }
    /// <summary>What the RTF file on disk holds that the editor would drop. Empty once the editor has written it.</summary>
    internal List<string> Losses { get; set; } = [];
    /// <summary>An RTF file is saved automatically only after it has been saved on purpose once.</summary>
    internal bool SavedByHand { get; set; }
    public bool IsDirty => FormatChanged || (Rich is { } rich ? rich.IsDirty : Editor.Text != Baseline);
    internal bool ShowStartSurface { get; set; }
    public string DirtyMark => IsDirty ? "●" : "";
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
}
