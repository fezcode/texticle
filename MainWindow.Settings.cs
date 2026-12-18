using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace Texticle;

public sealed partial class MainWindow
{
    private Color accent = Color.FromArgb(255, 159, 142, 239);
    private string fontName = EditorOptions.DefaultFont;
    private bool spellCheck;
    private bool showLineNumbers;


    private async Task ShowSettings()
    {
        var options = new EditorOptions(Root.RequestedTheme, accent, glassAmount, fontName, fontSize, wrap, spellCheck, showLineNumbers,
            indentWidth, autoIndent, autoSave, restoreSession, previewWanted, hisashiMenus, fontWeight, lineHeight, scrollSync, hideMenusForHisashi);
        var dialog = new SettingsDialog(options, acrylic != null, ApplySettings) { XamlRoot = Root.XamlRoot, RequestedTheme = options.Theme };
        await dialog.ShowAsync();
        SavePreferences();
        FocusEditor();
    }

    private void ApplySettings(EditorOptions settings)
    {
        if (Root.RequestedTheme != settings.Theme) Root.RequestedTheme = settings.Theme;
        bool recolor = accent != settings.Accent;
        if (recolor)
        {
            accent = settings.Accent;
            ApplyPalette();
        }
        glassAmount = settings.Glass;
        UpdateGlass();
        darkItem.IsChecked = Root.ActualTheme == ElementTheme.Dark;
        indentWidth = settings.Indent; autoIndent = settings.AutoIndent; restoreSession = settings.RestoreSession;
        autoSave = settings.AutoSave;
        if (previewWanted != settings.Preview) { previewItem.IsChecked = previewWanted = settings.Preview; UpdatePreviewLayout(); }
        if (hisashiMenus != settings.Hisashi) { hisashiMenus = settings.Hisashi; hoswl?.SetEnabled(hisashiMenus); }
        hideMenusForHisashi = settings.HideMenus;
        scrollSync = settings.ScrollSync;
        UpdateMenuBar();
        if (!autoSave) autoSaveTimer.Stop();
        else if (documents.Any(d => d.IsDirty && d.FilePath != null)) autoSaveTimer.Start();
        if (showLineNumbers != settings.LineNumbers)
        {
            lineNumbersItem.IsChecked = showLineNumbers = settings.LineNumbers;
            UpdateGutter();
        }
        UpdateTitle();
        if (!recolor && fontName == settings.Family && fontSize == settings.Size && wrap == settings.Wrap && spellCheck == settings.SpellCheck &&
            fontWeight == settings.Weight && lineHeight == settings.LineHeight) return;
        fontWeight = settings.Weight; lineHeight = settings.LineHeight;
        fontName = settings.Family; fontSize = settings.Size;
        wrapItem.IsChecked = wrap = settings.Wrap;
        spellCheck = settings.SpellCheck;
        ApplyEditorOptions();
    }

    // Blend with a neutral surface so very bright and very dark custom colors both stay legible.
    private static Color Shade(Color color, byte neutral, double strength, byte alpha = 255)
    {
        byte Channel(byte value) => (byte)Math.Round(neutral + (value - neutral) * strength);
        return Color.FromArgb(alpha, Channel(color.R), Channel(color.G), Channel(color.B));
    }

    private void ApplyPalette()
    {
        void UpdateTheme(string key, bool dark)
        {
            var resources = (ResourceDictionary)Root.Resources.ThemeDictionaries[key];
            void Paint(string brush, Color color) => ((SolidColorBrush)resources[brush]).Color = color;
            byte baseTone = dark ? (byte)27 : (byte)252;
            Paint("AccentInk", Shade(accent, dark ? (byte)255 : (byte)0, dark ? 0.59 : 0.52));
            Paint("KeyFill", Shade(accent, dark ? (byte)208 : (byte)65, 0.8, dark ? (byte)62 : (byte)52));
            Paint("SelectedTabFill", Shade(accent, dark ? (byte)218 : (byte)50, 0.55, dark ? (byte)103 : (byte)79));
            Paint("SideGlass", Shade(accent, baseTone, 0.30, 118));
            Paint("PagePaper", Shade(accent, baseTone, dark ? 0.075 : 0.025, dark ? (byte)146 : (byte)186));
            Paint("ToolbarPaper", Shade(accent, baseTone, 0.27, 110));
            Paint("MutedInk", Shade(accent, dark ? (byte)202 : (byte)70, 0.14));
            Paint("PageInk", Shade(accent, dark ? (byte)248 : (byte)27, 0.04));
        }
        UpdateTheme("Default", true);
        UpdateTheme("Light", false);
        SetWash(Shade(accent, 0, 1, 68), Shade(accent, 225, 0.55, 36));
        PaperLight.Color = Shade(accent, 255, 0.5, 240);
        PaperShade.Color = Shade(accent, 25, 0.70, 220);
    }
}
