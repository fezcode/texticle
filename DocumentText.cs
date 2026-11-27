using System.Security.Cryptography;
using System.Text;

namespace Texticle;

internal sealed record DiskText(string Content, Encoding Encoding, string Fingerprint);
internal sealed record Heading(int Offset, int Depth, string Title);

internal static class DocumentText
{
    internal static readonly Encoding Utf8 = new UTF8Encoding(false, true);
    private static readonly Encoding[] MarkedEncodings =
    [
        new UTF32Encoding(false, true, true), new UTF32Encoding(true, true, true),
        new UTF8Encoding(true, true), new UnicodeEncoding(false, true, true),
        new UnicodeEncoding(true, true, true)
    ];

    internal static async Task<DiskText> ReadAsync(string path)
    {
        byte[] bytes = await File.ReadAllBytesAsync(path);
        var encoding = MarkedEncodings.FirstOrDefault(e => bytes.AsSpan().StartsWith(e.GetPreamble())) ?? Utf8;
        var skip = encoding.GetPreamble().Length;
        var text = encoding.GetString(bytes, skip, bytes.Length - skip);
        if (text.Contains('\0')) throw new InvalidDataException("This file contains binary data. Open a plain-text file instead.");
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

    internal static async Task<string> WriteAsync(string path, string content, Encoding encoding, string? expectedHash)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, $".texticle-{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await using var writer = new StreamWriter(file, encoding, 65536, leaveOpen: true);
                await writer.WriteAsync(content);
                await writer.FlushAsync();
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
