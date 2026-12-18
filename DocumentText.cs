using System.Security.Cryptography;
using System.Text;

namespace Texticle;

/// <summary>A file as read. Rtf holds the bytes of a rich text file, which has no plain content.</summary>
internal sealed record DiskText(string Content, Encoding Encoding, string Fingerprint, byte[]? Rtf = null);
internal sealed record Heading(int Offset, int Depth, string Title);

internal static class DocumentText
{
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    internal static readonly Encoding Ansi = CreateAnsi();
    private static Encoding CreateAnsi()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
    }

    internal static readonly (string Label, Encoding Encoding)[] Choices =
    [
        ("UTF-8", Utf8), ("UTF-8 BOM", new UTF8Encoding(true, true)),
        ("UTF-16 LE", new UnicodeEncoding(false, true, true)), ("UTF-16 BE", new UnicodeEncoding(true, true, true)),
        ("Windows-1252", Ansi)
    ];

    internal static string Label(Encoding encoding) => encoding.CodePage switch
    {
        65001 => encoding.GetPreamble().Length > 0 ? "UTF-8 BOM" : "UTF-8",
        1200 => "UTF-16 LE", 1201 => "UTF-16 BE", 12000 => "UTF-32 LE", 12001 => "UTF-32 BE", 1252 => "Windows-1252",
        _ => encoding.WebName.ToUpperInvariant()
    };

    private static readonly Encoding[] MarkedEncodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true),
        new UnicodeEncoding(true, true, true)
    ];

    internal static async Task<DiskText> ReadAsync(string path)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path);
        if (await Task.Run(() => RtfFile.Accepts(path, bytes))) return new("", Ansi, Convert.ToHexString(SHA256.HashData(bytes)), bytes);
        var encoding = MarkedEncodings.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.GetPreamble())) ?? Utf8;
        var skip = encoding.GetPreamble().Length;
        string text;
        try { text = encoding.GetString(bytes, skip, bytes.Length - skip); }
        catch (DecoderFallbackException) when (encoding == Utf8)
        {
            // Not UTF-8 and no byte-order mark: read it as a single-byte Windows text file.
            if (bytes.AsSpan().Contains((byte)0)) throw new InvalidDataException("This file contains binary data. Open a plain-text file instead.");
            encoding = Ansi;
            text = encoding.GetString(bytes);
        }
        if (text.Contains('\0')) throw new InvalidDataException("This file contains binary data. Open a plain-text file instead.");
        if (HasStandIn(text)) throw new InvalidDataException("This file contains characters Texticle reserves for its own use, so it can’t be edited without changing them.");
        return new(text, encoding, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal static async Task<string?> FingerprintAsync(string path)
    {
        try
        {
            await using var stream = File.OpenRead(path);
            return Convert.ToHexString(await SHA256.HashDataAsync(stream));
        }
        catch (FileNotFoundException) { return null; }
    }

    internal static Task<string> WriteAsync(string path, string content, Encoding encoding, string? expectedHash) =>
        WriteAsync(path, [..encoding.GetPreamble(), ..encoding.GetBytes(content)], expectedHash);

    internal static async Task<string> WriteAsync(string path, byte[] content, string? expectedHash)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".texticle-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await file.WriteAsync(content);
                file.Flush(true);
            }
            string hash = (await FingerprintAsync(temporary))!;
            if (await FingerprintAsync(path) != expectedHash)
                throw new IOException("The destination changed during the save. Review it and try saving again.");
            if (expectedHash is null) File.Move(temporary, path);
            else File.Replace(temporary, path, null);
            return hash;
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    internal static string EditorText(string text) => text.Replace("\r\n", "\r").Replace('\n', '\r');

    // The editor changes these characters into spaces or line breaks. They are held as private-use stand-ins while editing.
    private static readonly char[] Fragile = ['\a', '\u2028', '\u2029', ..Enumerable.Range(0xFDD0, 32).Select(c => (char)c),
        '\uFFF9', '\uFFFA', '\uFFFB', '\uFFFC', '\uFFFE', '\uFFFF'];
    private const int StandIn = 0x10FC00;

    private static bool HasStandIn(string text)
    {
        for (int i = 0; i + 1 < text.Length; i++)
            if (char.IsSurrogatePair(text[i], text[i + 1]) && char.ConvertToUtf32(text[i], text[i + 1]) is >= StandIn and < StandIn + 64) return true;
        return false;
    }

    /// <summary>The text as the editor can hold it without changing it.</summary>
    internal static string Shield(string text)
    {
        if (text.AsSpan().IndexOfAny(Fragile) < 0) return text;
        var output = new StringBuilder(text.Length + 16);
        foreach (char c in text)
        {
            int at = Array.IndexOf(Fragile, c);
            if (at < 0) output.Append(c); else output.Append(char.ConvertFromUtf32(StandIn + at));
        }
        return output.ToString();
    }

    /// <summary>Puts back the characters <see cref="Shield"/> stood in for.</summary>
    internal static string Unshield(string text)
    {
        if (!HasStandIn(text)) return text;
        var output = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            if (i + 1 < text.Length && char.IsSurrogatePair(text[i], text[i + 1]) && char.ConvertToUtf32(text[i], text[i + 1]) - StandIn is >= 0 and < 64 and var at && at < Fragile.Length)
            { output.Append(Fragile[at]); i++; }
            else output.Append(text[i]);
        }
        return output.ToString();
    }

    internal static string LineEnding(string text)
    {
        int crlf = 0, lf = 0, cr = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n') lf++;
            else if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n') { crlf++; i++; }
                else cr++;
            }
        }
        return crlf >= lf && crlf >= cr ? "\r\n" : lf >= cr ? "\n" : "\r";
    }

    internal static (int Words, List<int> Lines, List<Heading> Headings) Analyze(string text)
    {
        int words = 0;
        bool inWord = false;
        var lines = new List<int> { 0 };
        var headings = new List<Heading>();
        char fence = '\0';
        int fenceLength = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            if (i == text.Length || text[i] is '\r' or '\n')
            {
                int start = lines[^1];
                var line = text.AsSpan(start, i - start);
                var trimmed = line.TrimStart(' ');
                if (line.Length - trimmed.Length <= 3 && trimmed.Length > 0)
                {
                    char marker = trimmed[0];
                    int count = 1;
                    while (count < trimmed.Length && trimmed[count] == marker) count++;
                    if (marker is '`' or '~' && count >= 3)
                    {
                        if (fence == '\0') { fence = marker; fenceLength = count; }
                        else if (marker == fence && count >= fenceLength && trimmed[count..].Trim().IsEmpty) fence = '\0';
                    }
                    else if (fence == '\0' && marker == '#' && count <= 6 && count < trimmed.Length && char.IsWhiteSpace(trimmed[count]))
                    {
                        var title = trimmed[count..].Trim();
                        if (!title.IsEmpty) headings.Add(new(start, count, title.ToString()));
                    }
                }
                if (i == text.Length) break;
                if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                lines.Add(i + 1);
                inWord = false;
                continue;
            }
            bool current = !char.IsWhiteSpace(text[i]);
            if (current && !inWord) words++;
            inWord = current;
        }
        return (words, lines, headings);
    }
}
