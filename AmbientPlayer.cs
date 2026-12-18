using NAudio.Wave;

namespace Texticle;

/// <summary>
/// Plays an <see cref="AmbientSynth"/> through Windows' default output, following it when the default device
/// changes. A pause fades out, then <see cref="Release"/> lets go of the device so an idle player never keeps an
/// audio stream open (an open stream can stop Windows from sleeping). Use it from the UI thread only.
/// </summary>
internal sealed class AmbientPlayer(Action<Action> onUiThread) : IDisposable
{
    private sealed class Source(AmbientSynth synth) : ISampleProvider
    {
        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(synth.SampleRate, 2);

        public int Read(Span<float> buffer)
        {
            if (synth.Finished) buffer.Clear();
            else synth.Render(buffer);
            return buffer.Length;
        }
    }

    private readonly float[] levels = new float[4];
    private float volume = 0.7f;
    private AmbientSynth? synth;
    private WasapiPlayer? output;
    private bool starting;
    private int generation;
    private long pausedAt;

    public bool Playing { get; private set; }
    /// <summary>True while the device is held, including the fade after a pause.</summary>
    public bool Open => output != null;
    /// <summary>Raised on the UI thread when sound could not start or the device failed while playing.</summary>
    public event Action<string>? Failed;

    public void SetLevel(Ambient sound, double level)
    {
        levels[(int)sound] = (float)level;
        synth?.SetLevel(sound, (float)level);
    }

    public void SetVolume(double level)
    {
        volume = (float)level;
        synth?.SetVolume(volume);
    }

    public async Task Play()
    {
        Playing = true;
        if (output != null) { synth!.Play(); return; }
        if (starting) return;
        starting = true;
        int attempt = ++generation;
        WasapiPlayer? player = null;
        try
        {
            player = await new WasapiPlayerBuilder().WithSharedMode().WithDefaultDeviceStreamRouting().WithLatency(150).BuildAsync();
            int rate = player.DeviceMixFormat?.SampleRate is > 0 and var mix ? mix : 48000;
            if (synth == null || synth.SampleRate != rate)
            {
                synth = new AmbientSynth(rate);
                foreach (var sound in Enum.GetValues<Ambient>()) synth.SetLevel(sound, levels[(int)sound]);
                synth.SetVolume(volume);
            }
            player.PlaybackStopped += Stopped;
            player.Init(new NAudio.Wave.SampleProviders.SampleToWaveProvider(new Source(synth)));
            // Paused or disposed while the device was opening: give it back unused.
            if (!Playing || attempt != generation) { Close(player); return; }
            synth.Play();
            player.Play();
            output = player;
        }
        catch (Exception ex)
        {
            if (player != null) Close(player);
            Playing = false;
            Failed?.Invoke(ex.Message);
        }
        finally { starting = false; }
    }

    public void Pause()
    {
        Playing = false;
        pausedAt = Environment.TickCount64;
        synth?.Pause();
    }

    /// <summary>Closes the device once a pause has faded out. Call it a little after <see cref="Pause"/>.</summary>
    public void Release()
    {
        // Normally the fade has finished; after a few seconds let go anyway, in case the stream stalled.
        if (Playing || output == null) return;
        if (synth is not { Finished: true } && Environment.TickCount64 - pausedAt < 3000) return;
        Close(output);
        output = null;
    }

    private void Close(WasapiPlayer player)
    {
        player.PlaybackStopped -= Stopped;
        try { player.Dispose(); } catch (Exception) { }
    }

    private void Stopped(object? sender, StoppedEventArgs e) => onUiThread(() =>
    {
        if (sender != output) return;
        Close(output!);
        output = null;
        if (!Playing) return;
        Playing = false;
        Failed?.Invoke(e.Exception?.Message ?? "The sound device stopped.");
    });

    public void Dispose()
    {
        generation++;
        Playing = false;
        if (output != null) { Close(output); output = null; }
    }
}
