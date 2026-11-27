using System.Runtime.InteropServices;

namespace Texticle;

internal static class InstalledFonts
{
    internal static readonly Lazy<string[]> Families = new(Enumerate);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct LogFont
    {
        public int Height, Width, Escapement, Orientation, Weight;
        public byte Italic, Underline, StrikeOut, CharacterSet, OutPrecision, ClipPrecision, Quality, PitchAndFamily;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FaceName;
    }

    private delegate int FontCallback(ref LogFont font, nint metrics, uint kind, nint context);
    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    private static extern int EnumFontFamiliesExW(nint dc, ref LogFont filter, FontCallback callback, nint context, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);

    private static string[] Enumerate()
    {
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        nint dc = CreateCompatibleDC(0);
        if (dc != 0)
        {
            try
            {
                var filter = new LogFont { CharacterSet = 1, FaceName = "" };
                EnumFontFamiliesExW(dc, ref filter, (ref LogFont font, nint metrics, uint kind, nint context) =>
                {
                    if (!string.IsNullOrWhiteSpace(font.FaceName) && !font.FaceName.StartsWith('@')) names.Add(font.FaceName);
                    return 1;
                }, 0, 0);
            }
            finally { DeleteDC(dc); }
        }
        return [EditorOptions.DefaultFont, ..names];
    }
}
