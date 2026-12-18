using System.IO.Pipes;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace Texticle;

/// <summary>
/// Client for hoswl, the Hisashi OS Window Layer: publishes the app's menus to Hisashi's menu bar over the
/// local named pipe \\.\pipe\hoswl and reports which item was chosen there. One JSON object per line.
/// Everything read from the pipe is treated as untrusted: lines are length-capped and only a "click"
/// carrying an id is acted on, and the caller maps that id to a command it already offers in its own menus.
/// </summary>
internal sealed class HoswlClient(Action<string> clicked)
{
    private const int LineLimit = 65536;
    private static readonly UTF8Encoding Utf8 = new(false);
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly object gate = new();
    private CancellationTokenSource? session;
    private NamedPipeClientStream? live;
    private string? menus;

    /// <summary>Raised from a background thread when Hisashi accepts this app, and when the connection ends.</summary>
    internal event Action<bool>? ConnectionChanged;

    internal void SetEnabled(bool on)
    {
        lock (gate)
        {
            if (on == (session != null)) return;
            if (on)
            {
                session = new CancellationTokenSource();
                var token = session.Token;
                _ = Task.Run(() => Serve(token));
            }
            else
            {
                session!.Cancel();
                session = null;
            }
        }
    }

    /// <summary>Replaces the published menu tree. <paramref name="json"/> is the array for the protocol's "menus" field.</summary>
    internal void SetMenus(string json)
    {
        NamedPipeClientStream? pipe;
        lock (gate)
        {
            if (menus == json) return;
            menus = json;
            pipe = live;
        }
        if (pipe != null) _ = Send(pipe, MenuLine(json));
    }

    private static string MenuLine(string json) => "{\"t\":\"menu\",\"menus\":" + json + "}";

    private async Task<bool> Send(NamedPipeClientStream pipe, string line)
    {
        byte[] bytes = Utf8.GetBytes(line + "\n");
        // Hisashi drops a client that sends a longer line, so keep the previous menus instead.
        if (bytes.Length > LineLimit) return false;
        await writing.WaitAsync();
        try
        {
            await pipe.WriteAsync(bytes);
            await pipe.FlushAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { return false; }
        finally { writing.Release(); }
    }

    private async Task Serve(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeClientStream(".", "hoswl", PipeDirection.InOut, PipeOptions.Asynchronous);
                await pipe.ConnectAsync(500, token);
                string version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
                string hello = JsonSerializer.Serialize(new { t = "hello", v = 1, app = "com.fezcode.texticle", name = "Texticle", ver = version, pid = Environment.ProcessId });
                if (await Send(pipe, hello))
                {
                    string? current;
                    lock (gate) { live = pipe; current = menus; }
                    ConnectionChanged?.Invoke(true);
                    if (current != null) await Send(pipe, MenuLine(current));
                    await Read(pipe, token);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException or ObjectDisposedException or InvalidOperationException) { }
            finally
            {
                bool was;
                lock (gate) { was = live != null; live = null; }
                if (was) ConnectionChanged?.Invoke(false);
            }
            try { await Task.Delay(3000, token); } catch (OperationCanceledException) { }
        }
    }

    private async Task Read(NamedPipeClientStream pipe, CancellationToken token)
    {
        byte[] buffer = new byte[4096];
        var line = new MemoryStream();
        while (true)
        {
            int count = await pipe.ReadAsync(buffer, token);
            if (count == 0) return;
            for (int i = 0; i < count; i++)
            {
                if (buffer[i] != (byte)'\n')
                {
                    // An over-long line means the other end is not speaking the protocol: hang up.
                    if (line.Length >= LineLimit) return;
                    line.WriteByte(buffer[i]);
                    continue;
                }
                Handle(line.GetBuffer().AsSpan(0, (int)line.Length));
                line.SetLength(0);
            }
        }
    }

    private void Handle(ReadOnlySpan<byte> line)
    {
        try
        {
            var reader = new Utf8JsonReader(line, new JsonReaderOptions { MaxDepth = 4 });
            if (!JsonDocument.TryParseValue(ref reader, out var document)) return;
            using (document)
            {
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                if (!root.TryGetProperty("t", out var kind) || kind.ValueKind != JsonValueKind.String || kind.GetString() != "click") return;
                if (root.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 and <= 1024 } value)
                    clicked(value);
            }
        }
        catch (JsonException) { }
    }
}
