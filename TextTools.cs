using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Texticle;

internal enum SortMode { Ascending, Descending, Natural, Length, Reverse, Shuffle }
internal enum CaseMode { Upper, Lower, Title, Sentence, Invert, Camel, Pascal, Snake, Kebab, Constant }
internal enum ListKind { Bullet, Numbered, Task, Quote }

/// <summary>Text transforms. Every function takes and returns editor text, where lines end in '\r'.</summary>
internal static partial class TextTools
{
    private const char NL = '\r';
    internal const string Lorem = "Lorem ipsum dolor sit amet, consectetur adipiscing elit, sed do eiusmod tempor incididunt ut labore et dolore magna aliqua. " +
        "Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo consequat. " +
        "Duis aute irure dolor in reprehenderit in voluptate velit esse cillum dolore eu fugiat nulla pariatur. " +
        "Excepteur sint occaecat cupidatat non proident, sunt in culpa qui officia deserunt mollit anim id est laborum.";

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int StrCmpLogicalW(string a, string b);

    internal static string[] Lines(string text) => text.Split(NL);
    internal static string Join(IEnumerable<string> lines) => string.Join(NL, lines);
    internal static string MapLines(string text, Func<string, string> change) => Join(Lines(text).Select(change));
    internal static string Normalize(string text) => text.Replace("\r\n", "\r").Replace('\n', NL);

    // ---- Lines ----

    internal static string Sort(string text, SortMode mode)
    {
        var lines = Lines(text);
        var culture = StringComparer.CurrentCulture;
        IEnumerable<string> sorted = mode switch
        {
            SortMode.Ascending => lines.OrderBy(l => l, StringComparer.CurrentCultureIgnoreCase).ThenBy(l => l, culture),
            SortMode.Descending => lines.OrderByDescending(l => l, StringComparer.CurrentCultureIgnoreCase).ThenByDescending(l => l, culture),
            SortMode.Natural => lines.OrderBy(l => l, Comparer<string>.Create(StrCmpLogicalW)),
            SortMode.Length => lines.OrderBy(l => l.Length).ThenBy(l => l, culture),
            SortMode.Reverse => lines.Reverse(),
            _ => lines.OrderBy(_ => Random.Shared.Next())
        };
        return Join(sorted);
    }

    internal static string RemoveDuplicateLines(string text)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return Join(Lines(text).Where(seen.Add));
    }

    internal static string RemoveBlankLines(string text) => Join(Lines(text).Where(l => !string.IsNullOrWhiteSpace(l)));

    internal static string CollapseBlankLines(string text)
    {
        var kept = new List<string>();
        bool blank = false;
        foreach (string line in Lines(text))
        {
            bool empty = string.IsNullOrWhiteSpace(line);
            if (!(empty && blank)) kept.Add(line);
            blank = empty;
        }
        return Join(kept);
    }

    internal static string NumberLines(string text)
    {
        var lines = Lines(text);
        int width = lines.Length.ToString().Length;
        return Join(lines.Select((l, i) => (i + 1).ToString().PadLeft(width) + ". " + l));
    }

    internal static string JoinLines(string text) => Regex.Replace(text, @"[ \t]*\r[ \t]*", " ");

    // ---- Whitespace ----

    internal static string TrimTrailing(string text) => MapLines(text, l => l.TrimEnd(' ', '\t'));
    internal static string TrimLeading(string text) => MapLines(text, l => l.TrimStart(' ', '\t'));
    internal static string TrimBoth(string text) => MapLines(text, l => l.Trim(' ', '\t'));

    internal static string CollapseSpaces(string text) => MapLines(text, line =>
    {
        int indent = IndentLength(line);
        return line[..indent] + Regex.Replace(line[indent..], @"[ \t]{2,}", " ");
    });

    internal static int IndentLength(string line)
    {
        int i = 0;
        while (i < line.Length && line[i] is ' ' or '\t') i++;
        return i;
    }

    internal static string TabsToSpaces(string text, int width) => MapLines(text, line =>
    {
        if (!line.Contains('\t')) return line;
        var result = new StringBuilder(line.Length + 8);
        foreach (char c in line)
        {
            if (c == '\t') result.Append(' ', width - result.Length % width);
            else result.Append(c);
        }
        return result.ToString();
    });

    internal static string SpacesToTabs(string text, int width) => MapLines(text, line =>
    {
        int indent = IndentLength(line), columns = 0;
        foreach (char c in line.AsSpan(0, indent)) columns = c == '\t' ? columns + width - columns % width : columns + 1;
        return new string('\t', columns / width) + new string(' ', columns % width) + line[indent..];
    });

    internal static string Indent(string text, string unit) => MapLines(text, l => l.Length == 0 ? l : unit + l);

    internal static string Outdent(string text, int width) => MapLines(text, line =>
    {
        if (line.StartsWith('\t')) return line[1..];
        int spaces = 0;
        while (spaces < width && spaces < line.Length && line[spaces] == ' ') spaces++;
        return line[spaces..];
    });

    // ---- Case ----

    [GeneratedRegex(@"\p{Lu}+(?!\p{Ll})|\p{Lu}?\p{Ll}+|\p{Lo}+|\p{Nd}+")]
    private static partial Regex WordParts();

    internal static string ChangeCase(string text, CaseMode mode)
    {
        var culture = CultureInfo.CurrentCulture;
        string Capital(string word) => word.Length == 0 ? word : char.ToUpper(word[0], culture) + word[1..].ToLower(culture);
        string Identifier(string line, Func<string[], string> build)
        {
            int indent = IndentLength(line);
            string body = line[indent..].TrimEnd();
            var words = WordParts().Matches(body).Select(m => m.Value).ToArray();
            return words.Length == 0 ? line : line[..indent] + build(words) + line[(indent + body.Length)..];
        }
        switch (mode)
        {
            case CaseMode.Upper: return text.ToUpper(culture);
            case CaseMode.Lower: return text.ToLower(culture);
            case CaseMode.Title: return culture.TextInfo.ToTitleCase(text.ToLower(culture));
            case CaseMode.Invert:
                return string.Create(text.Length, text, (span, source) =>
                {
                    for (int i = 0; i < span.Length; i++)
                        span[i] = char.IsUpper(source[i]) ? char.ToLower(source[i]) : char.ToUpper(source[i]);
                });
            case CaseMode.Sentence:
            {
                var result = new StringBuilder(text.ToLower(culture));
                bool start = true;
                for (int i = 0; i < result.Length; i++)
                {
                    char c = result[i];
                    if (start && char.IsLetter(c)) { result[i] = char.ToUpper(c, culture); start = false; }
                    else if (c is '.' or '!' or '?' or NL) start = true;
                    else if (start && !char.IsWhiteSpace(c) && !char.IsPunctuation(c)) start = false;
                }
                return result.ToString();
            }
            case CaseMode.Camel:
                return MapLines(text, l => Identifier(l, w => w[0].ToLower(culture) + string.Concat(w.Skip(1).Select(Capital))));
            case CaseMode.Pascal: return MapLines(text, l => Identifier(l, w => string.Concat(w.Select(Capital))));
            case CaseMode.Snake: return MapLines(text, l => Identifier(l, w => string.Join('_', w).ToLower(culture)));
            case CaseMode.Kebab: return MapLines(text, l => Identifier(l, w => string.Join('-', w).ToLower(culture)));
            default: return MapLines(text, l => Identifier(l, w => string.Join('_', w).ToUpper(culture)));
        }
    }

    // ---- Convert ----

    internal static string Base64Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text.Replace("\r", "\n")));

    internal static string Base64Decode(string text)
    {
        try
        {
            string compact = Regex.Replace(text, @"\s+", "").Replace('-', '+').Replace('_', '/');
            compact = compact.PadRight(compact.Length + (4 - compact.Length % 4) % 4, '=');
            return Normalize(new UTF8Encoding(false, true).GetString(Convert.FromBase64String(compact)));
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException)
        { throw new InvalidOperationException("The selection is not Base64-encoded text."); }
    }

    internal static string UrlEncode(string text) => Uri.EscapeDataString(text.Replace("\r", "\n"));
    internal static string UrlDecode(string text) => Normalize(Uri.UnescapeDataString(text.Replace('+', ' ')));
    internal static string HtmlEncode(string text) => WebUtility.HtmlEncode(text);
    internal static string HtmlDecode(string text) => WebUtility.HtmlDecode(text);

    internal static string Json(string text, bool indented)
    {
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
                document.WriteTo(writer);
            return Normalize(Encoding.UTF8.GetString(stream.ToArray()));
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"This isn’t valid JSON (line {ex.LineNumber + 1}, position {ex.BytePositionInLine + 1}).");
        }
    }

    internal static string Rot13(string text) => string.Create(text.Length, text, (span, source) =>
    {
        for (int i = 0; i < span.Length; i++)
        {
            char c = source[i];
            span[i] = c is >= 'a' and <= 'z' ? (char)('a' + (c - 'a' + 13) % 26) :
                c is >= 'A' and <= 'Z' ? (char)('A' + (c - 'A' + 13) % 26) : c;
        }
    });

    internal static string ReverseText(string text)
    {
        var elements = new List<string>();
        var walker = StringInfo.GetTextElementEnumerator(text);
        while (walker.MoveNext()) elements.Add((string)walker.Current);
        elements.Reverse();
        return string.Concat(elements);
    }

    // ---- Paragraphs ----

    internal static string HardWrap(string text, int column)
    {
        var output = new List<string>();
        var paragraph = new List<string>();
        void Flush()
        {
            if (paragraph.Count == 0) return;
            string indent = paragraph[0][..IndentLength(paragraph[0])];
            var line = new StringBuilder(indent);
            foreach (string word in paragraph.SelectMany(l => l.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)))
            {
                if (line.Length > indent.Length && line.Length + 1 + word.Length > column)
                {
                    output.Add(line.ToString());
                    line.Clear().Append(indent);
                }
                if (line.Length > indent.Length) line.Append(' ');
                line.Append(word);
            }
            output.Add(line.ToString());
            paragraph.Clear();
        }
        foreach (string line in Lines(text))
        {
            if (string.IsNullOrWhiteSpace(line)) { Flush(); output.Add(""); }
            else paragraph.Add(line);
        }
        Flush();
        return Join(output);
    }

    internal static string Unwrap(string text)
    {
        var output = new List<string>();
        var paragraph = new List<string>();
        void Flush()
        {
            if (paragraph.Count == 0) return;
            output.Add(paragraph[0].TrimEnd() + string.Concat(paragraph.Skip(1).Select(l => " " + l.Trim())));
            paragraph.Clear();
        }
        foreach (string line in Lines(text))
        {
            if (string.IsNullOrWhiteSpace(line)) { Flush(); output.Add(""); }
            else paragraph.Add(line);
        }
        Flush();
        return Join(output);
    }

    // ---- Comments ----

    internal static (string Open, string Close) CommentMarks(string? fileName) => Path.GetExtension(fileName ?? "").ToLowerInvariant() switch
    {
        ".cs" or ".js" or ".jsx" or ".ts" or ".tsx" or ".java" or ".c" or ".h" or ".cpp" or ".hpp" or ".cc" or ".go" or ".rs" or ".swift"
            or ".kt" or ".kts" or ".scala" or ".dart" or ".php" or ".jsonc" or ".json5" or ".scss" or ".less" or ".glsl" or ".hlsl" or ".zig" => ("//", ""),
        ".sql" or ".lua" or ".hs" or ".ada" or ".elm" => ("--", ""),
        ".ini" or ".asm" or ".lisp" or ".clj" or ".el" or ".scm" => (";", ""),
        ".bat" or ".cmd" => ("::", ""),
        ".tex" or ".m" or ".erl" => ("%", ""),
        ".vb" or ".vbs" => ("'", ""),
        ".md" or ".markdown" or ".html" or ".htm" or ".xml" or ".xaml" or ".svg" or ".csproj" or ".props" or ".targets" => ("<!--", "-->"),
        ".css" => ("/*", "*/"),
        _ => ("#", "")
    };

    internal static string ToggleComment(string text, string open, string close)
    {
        var lines = Lines(text);
        var content = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        if (content.Length == 0) return text;
        bool Commented(string line)
        {
            string body = line.Trim();
            return body.StartsWith(open, StringComparison.Ordinal) && (close.Length == 0 || body.EndsWith(close, StringComparison.Ordinal) && body.Length >= open.Length + close.Length);
        }
        if (content.All(Commented))
            return Join(lines.Select(line =>
            {
                if (string.IsNullOrWhiteSpace(line)) return line;
                int indent = IndentLength(line);
                string body = line[(indent + open.Length)..];
                if (close.Length > 0)
                {
                    body = body.TrimEnd();
                    body = body[..^close.Length];
                    if (body.EndsWith(' ')) body = body[..^1];
                }
                if (body.StartsWith(' ')) body = body[1..];
                return line[..indent] + body;
            }));
        int column = content.Min(IndentLength);
        return Join(lines.Select(line => string.IsNullOrWhiteSpace(line) ? line :
            line[..column] + open + " " + line[column..] + (close.Length > 0 ? " " + close : "")));
    }

    // ---- Markdown ----

    [GeneratedRegex(@"^([ \t]*)(?:[-*+] \[[ xX]\] |[-*+] |\d+[.)] |> ?)")]
    private static partial Regex ListPrefix();
    [GeneratedRegex(@"^([ \t]*)(#{1,6})[ \t]+")]
    private static partial Regex HeadingPrefix();
    [GeneratedRegex(@"^([ \t]*[-*+] \[)([ xX])(\] )")]
    private static partial Regex TaskPrefix();
    [GeneratedRegex(@"^([ \t]*)(?:([-*+]) \[[ xX]\] |([-*+]) |(\d+)([.)]) |(>) ?)(.*)$")]
    private static partial Regex ListLine();

    internal static string ToggleList(string text, ListKind kind)
    {
        var lines = Lines(text);
        bool Has(string line)
        {
            string body = line.TrimStart(' ', '\t');
            return kind switch
            {
                ListKind.Task => TaskPrefix().IsMatch(line),
                ListKind.Bullet => !TaskPrefix().IsMatch(line) && body.Length > 1 && body[0] is '-' or '*' or '+' && body[1] == ' ',
                ListKind.Numbered => Regex.IsMatch(body, @"^\d+[.)] "),
                _ => body.StartsWith('>')
            };
        }
        var content = lines.Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        bool remove = content.Length > 0 && content.All(Has);
        int number = 0;
        return Join(lines.Select(line =>
        {
            if (string.IsNullOrWhiteSpace(line) && lines.Length > 1) return line;
            int indent = IndentLength(line);
            string body = ListPrefix().Replace(line, "$1")[indent..];
            if (remove) return line[..indent] + body;
            string mark = kind switch { ListKind.Bullet => "- ", ListKind.Numbered => $"{++number}. ", ListKind.Task => "- [ ] ", _ => "> " };
            return line[..indent] + mark + body;
        }));
    }

    internal static string ToggleTaskDone(string text) => MapLines(text, line =>
        TaskPrefix().Replace(line, m => m.Groups[1].Value + (m.Groups[2].Value == " " ? "x" : " ") + m.Groups[3].Value));

    internal static string SetHeading(string text, int level) => MapLines(text, line =>
    {
        if (string.IsNullOrWhiteSpace(line) && text.Contains(NL)) return line;
        var match = HeadingPrefix().Match(line);
        string body = match.Success ? line[match.Length..] : line.TrimStart(' ', '\t');
        string indent = match.Success ? match.Groups[1].Value : line[..IndentLength(line)];
        bool same = match.Success && match.Groups[2].Length == level;
        return level == 0 || same ? indent + body : indent + new string('#', level) + " " + body;
    });

    /// <summary>What Enter should insert after a list line: the next marker, or null to end the list.</summary>
    internal static (bool IsList, string? Next) ContinueList(string lineBeforeCaret)
    {
        var match = ListLine().Match(lineBeforeCaret);
        if (!match.Success) return (false, null);
        if (string.IsNullOrWhiteSpace(match.Groups[7].Value)) return (true, null);
        string indent = match.Groups[1].Value;
        if (match.Groups[2].Success) return (true, $"{indent}{match.Groups[2].Value} [ ] ");
        if (match.Groups[3].Success) return (true, $"{indent}{match.Groups[3].Value} ");
        if (match.Groups[4].Success && long.TryParse(match.Groups[4].Value, out long n)) return (true, $"{indent}{n + 1}{match.Groups[5].Value} ");
        return (true, indent + "> ");
    }

    // ---- Navigation ----

    internal static int MatchingBracket(string text, int caret)
    {
        const string open = "([{", close = ")]}";
        foreach (int at in new[] { caret, caret - 1 })
        {
            if (at < 0 || at >= text.Length) continue;
            int kind = open.IndexOf(text[at]);
            int step = 1;
            if (kind < 0) { kind = close.IndexOf(text[at]); step = -1; }
            if (kind < 0) continue;
            char same = step > 0 ? open[kind] : close[kind], other = step > 0 ? close[kind] : open[kind];
            int depth = 0;
            for (int i = at; i >= 0 && i < text.Length; i += step)
            {
                if (text[i] == same) depth++;
                else if (text[i] == other && --depth == 0) return i;
            }
        }
        return -1;
    }

    internal static (int Start, int End) WordAt(string text, int caret)
    {
        static bool Part(char c) => char.IsLetterOrDigit(c) || c == '_';
        int start = Math.Clamp(caret, 0, text.Length), end = start;
        while (start > 0 && Part(text[start - 1])) start--;
        while (end < text.Length && Part(text[end])) end++;
        return (start, end);
    }

    // ---- Statistics ----

    internal sealed record Counts(int Characters, int NonSpace, int Words, int Lines, int Paragraphs, int Sentences);

    internal static Counts Count(string text)
    {
        int nonSpace = 0, words = 0, lines = 1, paragraphs = 0, sentences = 0;
        bool inWord = false, lineHasText = false, inParagraph = false, sentenceOpen = false;
        foreach (char c in text)
        {
            if (c == NL)
            {
                lines++;
                if (!lineHasText) inParagraph = false;
                lineHasText = false; inWord = false;
                continue;
            }
            if (char.IsWhiteSpace(c)) { inWord = false; continue; }
            nonSpace++; lineHasText = true;
            if (!inParagraph) { paragraphs++; inParagraph = true; }
            if (!inWord) { words++; inWord = true; }
            if (c is '.' or '!' or '?') { if (sentenceOpen) sentences++; sentenceOpen = false; }
            else if (char.IsLetterOrDigit(c)) sentenceOpen = true;
        }
        if (sentenceOpen) sentences++;
        return new(text.Length, nonSpace, words, lines, paragraphs, sentences);
    }
}
