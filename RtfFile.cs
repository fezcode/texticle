using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Texticle;

/// <summary>
/// Reads and repairs RTF source around the rich editor, which keeps the text and its look but drops document-level parts.
/// Source is handled as Latin-1 so every byte maps to one character and back.
/// </summary>
internal static partial class RtfFile
{
    private enum Kind { Open, Close, Word }
    private readonly record struct Token(Kind Kind, int Start, int End, int Depth, string Name, int Value);

    private static readonly string[] PageWords = ["paperw", "paperh", "margl", "margr", "margt", "margb", "landscape"];

    [GeneratedRegex(@"\{\\colortbl\s*;(?<entries>[^{}]*)\}")] private static partial Regex ColourTable();
    [GeneratedRegex(@"\\red(\d+)\\green(\d+)\\blue(\d+);")] private static partial Regex ColourEntry();
    [GeneratedRegex(@"\\\\|\\cf(\d+)")] private static partial Regex TextColour();

    internal static bool HasExtension(string? path) => string.Equals(Path.GetExtension(path), ".rtf", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for a complete RTF file. A damaged one is better shown as source than half loaded.</summary>
    internal static bool Accepts(string path, byte[] bytes)
    {
        if (!HasExtension(path) || !bytes.AsSpan().StartsWith("{\\rtf"u8)) return false;
        int open = 0;
        foreach (var token in Tokens(Encoding.Latin1.GetString(bytes)))
        {
            if (token.Kind == Kind.Open) open++;
            else if (token.Kind == Kind.Close && --open == 0) return true;
        }
        return false;
    }

    private static IEnumerable<Token> Tokens(string source)
    {
        int depth = 0;
        for (int i = 0; i < source.Length;)
        {
            int start = i;
            char c = source[i++];
            if (c == '{') { yield return new(Kind.Open, start, i, ++depth, "", 0); continue; }
            if (c == '}') { yield return new(Kind.Close, start, i, depth--, "", 0); continue; }
            if (c != '\\' || i >= source.Length) continue;
            if (!char.IsAsciiLetter(source[i])) { i++; continue; }
            int name = i;
            while (i < source.Length && char.IsAsciiLetter(source[i])) i++;
            string word = source[name..i];
            int number = i;
            if (i + 1 < source.Length && source[i] == '-' && char.IsAsciiDigit(source[i + 1])) i++;
            while (i < source.Length && char.IsAsciiDigit(source[i])) i++;
            int value = i > number && int.TryParse(source.AsSpan(number, i - number), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int parsed) ? parsed : 0;
            int end = i;
            if (i < source.Length && source[i] == ' ') i++;
            yield return new(Kind.Word, start, end, depth, word, value);
            // Raw bytes may contain braces and backslashes.
            if (word == "bin" && value > 0) i = (int)Math.Min(source.Length, (long)i + value);
        }
    }

    /// <summary>What the rich editor cannot keep, in words for the person saving.</summary>
    internal static List<string> Losses(byte[] bytes)
    {
        string source = Encoding.Latin1.GetString(bytes);
        var found = new SortedSet<int>();
        string[] labels = ["headers or footers", "footnotes", "comments", "tracked changes", "embedded objects", "drawn shapes",
            "fields such as page numbers", "equations", "bookmarks", "named styles", "document properties"];
        foreach (var token in Tokens(source))
        {
            if (token.Kind != Kind.Word) continue;
            int at = token.Name switch
            {
                "header" or "headerl" or "headerr" or "headerf" or "footer" or "footerl" or "footerr" or "footerf" => 0,
                "footnote" => 1,
                "annotation" => 2,
                "revised" or "deleted" => 3,
                "object" => 4,
                "shp" or "do" => 5,
                "fldinst" => IsLink(source, token.End) ? -1 : 6,
                "mmath" => 7,
                "bkmkstart" => 8,
                "stylesheet" => 9,
                _ => -1
            };
            if (at >= 0) found.Add(at);
        }
        if (Information(source) is { Length: > 0 } info && !Portable(info)) found.Add(10);
        return found.Select(i => labels[i]).ToList();
    }

    private static bool IsLink(string source, int from) =>
        source.AsSpan(from, Math.Min(200, source.Length - from)).Contains("HYPERLINK", StringComparison.OrdinalIgnoreCase);

    internal static int Pictures(string source)
    {
        int count = 0, skip = int.MaxValue;
        foreach (var token in Tokens(source))
        {
            if (token.Kind == Kind.Close && token.Depth <= skip) skip = int.MaxValue;
            // Word writes a second copy of each picture for old readers.
            else if (token is { Kind: Kind.Word, Name: "nonshppict" } && skip == int.MaxValue) skip = token.Depth;
            else if (token is { Kind: Kind.Word, Name: "pict" } && skip == int.MaxValue) count++;
        }
        return count;
    }

    private static string Information(string source)
    {
        int open = -1, start = -1;
        foreach (var token in Tokens(source))
        {
            if (start >= 0) { if (token.Kind == Kind.Close && token.Depth == 2) return source[start..token.End]; }
            else if (token is { Kind: Kind.Open, Depth: 2 }) open = token.Start;
            else if (token is { Kind: Kind.Word, Depth: 2, Name: "info" } && open >= 0 && token.Start == open + 1) start = open;
        }
        return "";
    }

    // Bytes outside ASCII depend on the original file's code page, which the saved file may not share.
    private static bool Portable(string group) => !group.Contains("\\'", StringComparison.Ordinal) && group.All(char.IsAscii);

    /// <summary>Puts page size, margins and document properties back into what the editor wrote.</summary>
    private static string RestoreSetup(string output, string original)
    {
        var setup = new StringBuilder();
        string info = Information(original);
        if (info.Length > 0 && Portable(info)) setup.Append(info);
        var seen = new HashSet<string>();
        foreach (var token in Tokens(original))
            if (token is { Kind: Kind.Word, Depth: 1 } && PageWords.Contains(token.Name) && seen.Add(token.Name))
                setup.Append(original, token.Start, token.End - token.Start);
        if (setup.Length == 0) return output;
        int at = output.IndexOf("\\viewkind", StringComparison.Ordinal);
        return at < 0 ? output : output.Insert(at, setup.ToString());
    }

    /// <summary>
    /// Turns the editor's output into the file: display colours become the document's own again, the colour standing in
    /// for automatic text becomes automatic, and the page setup returns.
    /// </summary>
    internal static string Finish(string output, string original, IReadOnlyDictionary<int, int> originals, int? ink)
    {
        var table = ColourTable().Match(output);
        if (table.Success && (originals.Count > 0 || ink != null))
        {
            int index = 0, inkIndex = -1;
            string entries = ColourEntry().Replace(table.Groups["entries"].Value, entry =>
            {
                index++;
                int shown = int.Parse(entry.Groups[1].Value) << 16 | int.Parse(entry.Groups[2].Value) << 8 | int.Parse(entry.Groups[3].Value);
                if (shown == ink) { inkIndex = index; return "\\red0\\green0\\blue0;"; }
                return originals.TryGetValue(shown, out int own) ? $"\\red{own >> 16 & 255}\\green{own >> 8 & 255}\\blue{own & 255};" : entry.Value;
            });
            var group = table.Groups["entries"];
            string tail = output[(group.Index + group.Length)..];
            if (inkIndex > 0)
                tail = TextColour().Replace(tail, m => m.Groups[1].Success && int.Parse(m.Groups[1].Value) == inkIndex ? "\\cf0" : m.Value);
            output = output[..group.Index] + entries + tail;
        }
        return RestoreSetup(output.TrimEnd('\0', '\r', '\n', ' ') + "\r\n", original);
    }

    /// <summary>
    /// The same document with display colours. Highlights get entries of their own, since a colour is shown differently
    /// behind text, and text without a colour gets <paramref name="ink"/>.
    /// </summary>
    internal static string Recolour(string source, Func<int, int> text, Func<int, int> fill, int ink)
    {
        static string Entry(int c) => $"\\red{c >> 16 & 255}\\green{c >> 8 & 255}\\blue{c & 255};";
        var tokens = Tokens(source).ToList();
        int table = tokens.FindIndex(t => t is { Kind: Kind.Word, Name: "colortbl" });
        int close = table < 0 ? -1 : tokens.FindIndex(table, t => t.Kind == Kind.Close && t.Depth == tokens[table].Depth);
        var colours = new List<int?>();
        // Reading the font table resets the text colour, so the default is set after it.
        int fonts = tokens.FindIndex(t => t is { Kind: Kind.Word, Name: "fonttbl" });
        int fontsEnd = fonts < 0 ? 0 : tokens.Find(t => t.Kind == Kind.Close && t.Depth == tokens[fonts].Depth && t.Start > tokens[fonts].Start).End;
        int from, to;
        if (close > 0)
        {
            from = tokens[table].End; to = tokens[close].Start;
            foreach (string entry in source[from..to].Split(';')[..^1])
            {
                int Part(string name) => Regex.Match(entry, name + @"(\d{1,3})") is { Success: true } m ? Math.Min(255, int.Parse(m.Groups[1].Value)) : 0;
                colours.Add(entry.Contains("\\red", StringComparison.Ordinal) ? Part(@"\\red") << 16 | Part(@"\\green") << 8 | Part(@"\\blue") : null);
            }
            to = tokens[close].End;
        }
        else from = to = Math.Max(fontsEnd, tokens.First(t => t.Kind == Kind.Word).End);
        if (colours.Count == 0) colours.Add(null);
        int count = colours.Count, inkIndex = count * 2;
        var entries = new StringBuilder(close > 0 ? "" : "{\\colortbl");
        // Entry 0 is the automatic colour unless the file defines it.
        entries.Append(colours[0] is { } zero ? Entry(text(zero)) : ";");
        foreach (var c in colours.Skip(1)) entries.Append(Entry(c is { } own ? text(own) : ink));
        foreach (var c in colours) entries.Append(Entry(c is { } own ? fill(own) : ink));
        entries.Append(Entry(ink)).Append('}').Append("\\cf").Append(inkIndex).Append(' ');

        var output = new StringBuilder(source.Length + entries.Length + 1000);
        int copied = 0;
        void Put(int start, int end, string replacement) { output.Append(source, copied, start - copied).Append(replacement); copied = end; }
        bool placed = false;
        foreach (var token in tokens)
        {
            if (!placed && token.Start >= from) { Put(from, to, entries.ToString()); placed = true; }
            if (placed && fontsEnd > to && token.Start >= fontsEnd) { Put(fontsEnd, fontsEnd, $"\\cf{inkIndex} "); fontsEnd = 0; }
            if (token.Kind != Kind.Word || token.Start < copied) continue;
            bool known = token.Value > 0 && token.Value < count && colours[token.Value] != null;
            if (token.Name == "cf" && !known && colours[0] == null) Put(token.Start, token.End, $"\\cf{inkIndex}");
            else if (token.Name is "highlight" or "cb" or "chcbpat" or "clcbpat" && known) Put(token.Start, token.End, $"\\{token.Name}{count + token.Value}");
            else if (token.Name == "plain") Put(token.End, token.End, $"\\cf{inkIndex}");
        }
        return output.Append(source, copied, source.Length - copied).ToString();
    }

    internal static byte[] FromPlain(string text, string font, double points)
    {
        var rtf = new StringBuilder(text.Length + 200);
        rtf.Append("{\\rtf1\\ansi\\ansicpg1252\\deff0{\\fonttbl{\\f0\\fnil ");
        Escape(rtf, font.Replace(";", ""));
        rtf.Append(CultureInfo.InvariantCulture, $";}}}}\\uc1\\pard\\f0\\fs{Math.Max(2, (int)Math.Round(points * 2))} ");
        Escape(rtf, text.Replace("\r\n", "\r").Replace('\n', '\r'));
        return Encoding.ASCII.GetBytes(rtf.Append("\\par}").ToString());
    }

    private static void Escape(StringBuilder rtf, string text)
    {
        foreach (char c in text)
        {
            if (c is '\\' or '{' or '}') rtf.Append('\\').Append(c);
            else if (c == '\r') rtf.Append("\\par\r\n");
            else if (c == '\t') rtf.Append("\\tab ");
            else if (c == '\v') rtf.Append("\\line ");
            else if (c >= 128) rtf.Append(CultureInfo.InvariantCulture, $"\\u{(short)c}?");
            else if (c >= 32) rtf.Append(c);
        }
    }
}
