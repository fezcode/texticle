namespace Texticle;

/// <summary>The four ambient sounds. Each is synthesized as it plays, so it never loops and ships no recordings.</summary>
public enum Ambient { Rain, Snow, Wind, City }

/// <summary>
/// Mixes the ambient layers into interleaved stereo floats. <see cref="Render"/> runs on the audio thread; the
/// level, volume and play setters are called from the UI thread and only write single floats.
/// </summary>
public sealed class AmbientSynth
{
    private const int Block = 256;
    // Brings every layer to roughly the same loudness at full level (measured offline, about -20 dBFS RMS each).
    private static readonly float[] Trim = [0.9f, 0.34f, 0.91f, 0.76f];

    public int SampleRate { get; }
    private readonly Layer[] layers;
    private readonly float[] levels = new float[4];
    private readonly float[] gains = new float[4];
    private float volume = 0.7f, volumeGain;
    private float fade, fadeTarget;
    private readonly float smoothing, fadeIn, fadeOut;
    private readonly float[] left = new float[Block], right = new float[Block], mixLeft = new float[Block], mixRight = new float[Block];

    public AmbientSynth(int sampleRate, uint seed = 0)
    {
        SampleRate = sampleRate;
        if (seed == 0) seed = (uint)Environment.TickCount | 1;
        layers = [new RainLayer(sampleRate, seed * 3 + 1), new SnowLayer(sampleRate, seed * 5 + 2), new WindLayer(sampleRate, seed * 7 + 3), new CityLayer(sampleRate, seed * 11 + 4)];
        smoothing = 1 - MathF.Exp(-1f / (0.06f * sampleRate));
        fadeIn = 1f / (1.4f * sampleRate);
        fadeOut = 1f / (0.7f * sampleRate);
    }

    /// <summary>A slider position from 0 to 1; it is squared so the slider feels even to the ear.</summary>
    public void SetLevel(Ambient sound, float level) => Volatile.Write(ref levels[(int)sound], Math.Clamp(level, 0, 1));
    public void SetVolume(float level) => Volatile.Write(ref volume, Math.Clamp(level, 0, 1));
    public void Play() => Volatile.Write(ref fadeTarget, 1);
    public void Pause() => Volatile.Write(ref fadeTarget, 0);
    /// <summary>True once a pause has faded all the way out.</summary>
    public bool Finished => Volatile.Read(ref fadeTarget) == 0 && Volatile.Read(ref fade) == 0;

    /// <summary>Fills <paramref name="output"/> with interleaved stereo frames.</summary>
    public void Render(Span<float> output)
    {
        int frames = output.Length / 2;
        int done = 0;
        while (done < frames)
        {
            int count = Math.Min(Block, frames - done);
            Array.Clear(mixLeft, 0, count);
            Array.Clear(mixRight, 0, count);
            for (int i = 0; i < layers.Length; i++)
            {
                float level = Volatile.Read(ref levels[i]);
                float target = level * level * Trim[i];
                float gain = gains[i];
                if (target == 0 && gain < 1e-5f) { gains[i] = 0; continue; }
                layers[i].Render(left, right, count);
                for (int s = 0; s < count; s++)
                {
                    gain += (target - gain) * smoothing;
                    mixLeft[s] += left[s] * gain;
                    mixRight[s] += right[s] * gain;
                }
                gains[i] = gain;
            }
            float volumeTarget = Volatile.Read(ref volume);
            volumeTarget *= volumeTarget;
            float wanted = Volatile.Read(ref fadeTarget);
            float f = fade;
            for (int s = 0; s < count; s++)
            {
                volumeGain += (volumeTarget - volumeGain) * smoothing;
                f = wanted > f ? MathF.Min(wanted, f + fadeIn) : MathF.Max(wanted, f - fadeOut);
                float shape = f * f * (3 - 2 * f);
                float g = volumeGain * shape;
                int at = 2 * (done + s);
                output[at] = MathF.Tanh(mixLeft[s] * g);
                output[at + 1] = MathF.Tanh(mixRight[s] * g);
            }
            Volatile.Write(ref fade, f);
            done += count;
        }
    }
}

#region Building blocks

/// <summary>Xorshift noise: fast, and good enough for sound.</summary>
internal struct Rng(uint seed)
{
    private uint state = seed == 0 ? 0x9E3779B9u : seed;
    /// <summary>White noise in [-1, 1).</summary>
    public float Next()
    {
        state ^= state << 13; state ^= state >> 17; state ^= state << 5;
        return state * (2f / 4294967296f) - 1f;
    }
    public float Unit() => (Next() + 1f) * 0.5f;
    public float Range(float low, float high) => low + (high - low) * Unit();
    public bool Chance(float probability) => Unit() < probability;
}

/// <summary>Paul Kellet's pink noise filter, about unit amplitude.</summary>
internal struct Pink
{
    private float b0, b1, b2, b3, b4, b5, b6;
    public float Next(float white)
    {
        b0 = 0.99886f * b0 + white * 0.0555179f;
        b1 = 0.99332f * b1 + white * 0.0750759f;
        b2 = 0.96900f * b2 + white * 0.1538520f;
        b3 = 0.86650f * b3 + white * 0.3104856f;
        b4 = 0.55000f * b4 + white * 0.5329522f;
        b5 = -0.7616f * b5 - white * 0.0168980f;
        float pink = b0 + b1 + b2 + b3 + b4 + b5 + b6 + white * 0.5362f;
        b6 = white * 0.115926f;
        return pink * 0.2f;
    }
}

/// <summary>Leaky integrated noise: a deep, soft rumble.</summary>
internal struct Brown
{
    private float y;
    public float Next(float white)
    {
        y = (y + 0.02f * white) / 1.02f;
        return y * 3.5f;
    }
}

/// <summary>An RBJ biquad in transposed direct form II.</summary>
internal struct Biquad
{
    private float b0, b1, b2, a1, a2, z1, z2;

    public float Run(float x)
    {
        float y = b0 * x + z1;
        z1 = b1 * x - a1 * y + z2;
        z2 = b2 * x - a2 * y;
        return y;
    }

    private void Set(float rate, float frequency, float q, int kind)
    {
        float w = 2 * MathF.PI * Math.Clamp(frequency, 10, rate * 0.45f) / rate;
        float cos = MathF.Cos(w), alpha = MathF.Sin(w) / (2 * q);
        float a0 = 1 + alpha;
        (float n0, float n1, float n2) = kind switch
        {
            0 => ((1 - cos) / 2, 1 - cos, (1 - cos) / 2),
            1 => ((1 + cos) / 2, -(1 + cos), (1 + cos) / 2),
            _ => (alpha, 0f, -alpha),
        };
        b0 = n0 / a0; b1 = n1 / a0; b2 = n2 / a0;
        a1 = -2 * cos / a0; a2 = (1 - alpha) / a0;
    }

    public void LowPass(float rate, float frequency, float q = 0.707f) => Set(rate, frequency, q, 0);
    public void HighPass(float rate, float frequency, float q = 0.707f) => Set(rate, frequency, q, 1);
    /// <summary>A band pass that peaks at 0 dB.</summary>
    public void BandPass(float rate, float frequency, float q) => Set(rate, frequency, q, 2);
}

/// <summary>A value that wanders smoothly between random targets, for slow changes such as gusts.</summary>
internal sealed class Drift(float low, float high, float shortest, float longest, float start)
{
    private float from = start, to = start, position = 1, length = 1;

    public float Advance(float seconds, ref Rng rng)
    {
        position += seconds / length;
        if (position >= 1)
        {
            from = to;
            to = rng.Range(low, high);
            length = rng.Range(shortest, longest);
            position = 0;
        }
        float eased = position * position * (3 - 2 * position);
        return from + (to - from) * eased;
    }
}

/// <summary>A small Freeverb-style room, used to place city sounds at a distance.</summary>
internal sealed class Room
{
    private sealed class Line(int length)
    {
        public readonly float[] Buffer = new float[Math.Max(1, length)];
        public int Index;
        public float Store;
    }

    private readonly Line[] combsLeft, combsRight, passesLeft, passesRight;
    private const float Feedback = 0.8f, Damp = 0.35f;

    public Room(int rate)
    {
        float scale = rate / 44100f;
        int[] combs = [1116, 1188, 1277, 1356], passes = [556, 441];
        combsLeft = combs.Select(n => new Line((int)(n * scale))).ToArray();
        combsRight = combs.Select(n => new Line((int)((n + 23) * scale))).ToArray();
        passesLeft = passes.Select(n => new Line((int)(n * scale))).ToArray();
        passesRight = passes.Select(n => new Line((int)((n + 23) * scale))).ToArray();
    }

    private static float Comb(Line line, float input)
    {
        float output = line.Buffer[line.Index];
        line.Store = output * (1 - Damp) + line.Store * Damp;
        line.Buffer[line.Index] = input + line.Store * Feedback;
        if (++line.Index == line.Buffer.Length) line.Index = 0;
        return output;
    }

    private static float Pass(Line line, float input)
    {
        float buffered = line.Buffer[line.Index];
        line.Buffer[line.Index] = input + buffered * 0.5f;
        if (++line.Index == line.Buffer.Length) line.Index = 0;
        return buffered - input;
    }

    public (float Left, float Right) Run(float input)
    {
        // A tiny offset keeps a fading tail out of denormal numbers, which are slow on x64.
        input = input * 0.12f + 1e-18f;
        float left = 0, right = 0;
        foreach (var comb in combsLeft) left += Comb(comb, input);
        foreach (var comb in combsRight) right += Comb(comb, input);
        foreach (var pass in passesLeft) left = Pass(pass, left);
        foreach (var pass in passesRight) right = Pass(pass, right);
        return (left, right);
    }
}

internal abstract class Layer(int rate, uint seed)
{
    protected readonly float Rate = rate;
    protected Rng Rng = new(seed);
    /// <summary>Writes <paramref name="count"/> samples of this sound at full level.</summary>
    public abstract void Render(float[] left, float[] right, int count);

    protected static (float Left, float Right) Pan(float position) => (MathF.Sqrt(1 - position), MathF.Sqrt(position));
}

#endregion

#region Rain

/// <summary>
/// A hiss of distant rain, a soft low wash, and hundreds of separate drops a second: most are short ticks, some
/// ring as tiny bubbles (their pitch rises as they close), and a few land close by.
/// </summary>
internal sealed class RainLayer : Layer
{
    private struct Drop
    {
        public int Delay;
        public float Tick, TickDecay, Brightness, Smooth;
        public float Tone, ToneDecay, Phase, Step, Glide;
        public float Left, Right;
        public bool Live;
    }

    private Pink pinkLeft, pinkRight;
    private Brown brownLeft, brownRight;
    private Biquad hissHighLeft, hissHighRight, hissLowLeft, hissLowRight, washLeft, washRight;
    private readonly Drift intensity = new(0.55f, 1f, 6, 18, 0.8f);
    private readonly Drop[] drops = new Drop[160];

    public RainLayer(int rate, uint seed) : base(rate, seed)
    {
        hissHighLeft.HighPass(rate, 500); hissHighRight.HighPass(rate, 500);
        hissLowLeft.LowPass(rate, 7000); hissLowRight.LowPass(rate, 7000);
        washLeft.LowPass(rate, 420); washRight.LowPass(rate, 420);
    }

    private void Spawn(int window, float level)
    {
        int slot = Array.FindIndex(drops, d => !d.Live);
        if (slot < 0) return;
        ref var drop = ref drops[slot];
        float kind = Rng.Unit();
        float size = Rng.Unit();
        drop = default;
        drop.Live = true;
        drop.Delay = (int)(Rng.Unit() * window);
        (drop.Left, drop.Right) = Pan(Rng.Range(0.05f, 0.95f));
        drop.Brightness = Rng.Range(0.25f, 0.8f);
        if (kind < 0.72f)
        {
            drop.Tick = (0.03f + 0.22f * size * size * size) * level;
            drop.TickDecay = MathF.Exp(-1 / (Rate * Rng.Range(0.0012f, 0.004f)));
        }
        else if (kind < 0.96f)
        {
            drop.Tick = 0.04f * level;
            drop.TickDecay = MathF.Exp(-1 / (Rate * 0.0015f));
            drop.Tone = Rng.Range(0.015f, 0.06f) * level;
            float seconds = Rng.Range(0.005f, 0.013f);
            drop.ToneDecay = MathF.Exp(-1 / (Rate * seconds));
            drop.Step = 2 * MathF.PI * Rng.Range(1700, 4200) / Rate;
            drop.Glide = MathF.Exp(MathF.Log(Rng.Range(1.2f, 1.6f)) / (Rate * seconds));
        }
        else
        {
            drop.Tick = Rng.Range(0.12f, 0.25f) * level;
            drop.TickDecay = MathF.Exp(-1 / (Rate * 0.003f));
            drop.Brightness = Rng.Range(0.15f, 0.35f);
            drop.Tone = Rng.Range(0.06f, 0.13f) * level;
            float seconds = Rng.Range(0.018f, 0.04f);
            drop.ToneDecay = MathF.Exp(-1 / (Rate * seconds));
            drop.Step = 2 * MathF.PI * Rng.Range(650, 1500) / Rate;
            drop.Glide = MathF.Exp(MathF.Log(Rng.Range(1.1f, 1.35f)) / (Rate * seconds));
        }
    }

    public override void Render(float[] left, float[] right, int count)
    {
        float level = intensity.Advance(count / Rate, ref Rng);
        float expected = 520 * level * count / Rate;
        int spawned = (int)expected + (Rng.Chance(expected - (int)expected) ? 1 : 0);
        for (int i = 0; i < spawned; i++) Spawn(count, level);

        float hiss = 0.55f * (0.55f + 0.45f * level), wash = 0.5f * level;
        for (int s = 0; s < count; s++)
        {
            float l = hissLowLeft.Run(hissHighLeft.Run(pinkLeft.Next(Rng.Next()))) * hiss + washLeft.Run(brownLeft.Next(Rng.Next())) * wash;
            float r = hissLowRight.Run(hissHighRight.Run(pinkRight.Next(Rng.Next()))) * hiss + washRight.Run(brownRight.Next(Rng.Next())) * wash;
            left[s] = l; right[s] = r;
        }

        for (int d = 0; d < drops.Length; d++)
        {
            ref var drop = ref drops[d];
            if (!drop.Live) continue;
            for (int s = 0; s < count; s++)
            {
                if (drop.Delay > 0) { drop.Delay--; continue; }
                drop.Smooth += (Rng.Next() - drop.Smooth) * drop.Brightness;
                float value = drop.Smooth * drop.Tick;
                drop.Tick *= drop.TickDecay;
                if (drop.Tone > 0)
                {
                    value += MathF.Sin(drop.Phase) * drop.Tone;
                    drop.Phase += drop.Step;
                    drop.Step *= drop.Glide;
                    drop.Tone *= drop.ToneDecay;
                    if (drop.Tone < 1e-4f) drop.Tone = 0;
                }
                left[s] += value * drop.Left;
                right[s] += value * drop.Right;
                if (drop.Tick < 1e-4f && drop.Tone == 0) { drop.Live = false; break; }
            }
        }
    }
}

#endregion

#region Snow

/// <summary>
/// The hush of a snowy street: dark, slowly breathing noise, a faint high air, flakes ticking softly on a hood,
/// and now and then a clump of snow sliding off a branch.
/// </summary>
internal sealed class SnowLayer : Layer
{
    private struct Flake
    {
        public int Delay;
        public float Amount, Decay, Brightness, Smooth, Left, Right;
        public bool Live;
    }

    private Pink pinkLeft, pinkRight;
    private Brown slide;
    private Biquad lowLeft, lowRight, lowerLeft, lowerRight, airLeft, airRight, slideFilter;
    private readonly Drift breath = new(0.45f, 1f, 7, 16, 0.7f);
    private readonly Drift sway = new(-0.25f, 0.25f, 4, 10, 0);
    private readonly Flake[] flakes = new Flake[48];
    private float slideTime = -1, slideLeft, slideRight, slideEnvelope;

    public SnowLayer(int rate, uint seed) : base(rate, seed)
    {
        lowLeft.LowPass(rate, 800, 0.6f); lowRight.LowPass(rate, 800, 0.6f);
        lowerLeft.LowPass(rate, 800, 0.6f); lowerRight.LowPass(rate, 800, 0.6f);
        airLeft.BandPass(rate, 2600, 0.5f); airRight.BandPass(rate, 2600, 0.5f);
        slideFilter.LowPass(rate, 520, 0.8f);
    }

    public override void Render(float[] left, float[] right, int count)
    {
        float seconds = count / Rate;
        float level = breath.Advance(seconds, ref Rng);
        float tilt = sway.Advance(seconds, ref Rng);

        float expected = 32 * level * seconds;
        if (Rng.Chance(expected))
        {
            int slot = Array.FindIndex(flakes, f => !f.Live);
            if (slot >= 0)
            {
                ref var flake = ref flakes[slot];
                flake = default;
                flake.Live = true;
                flake.Delay = (int)(Rng.Unit() * count);
                flake.Amount = Rng.Range(0.01f, 0.045f);
                flake.Decay = MathF.Exp(-1 / (Rate * Rng.Range(0.002f, 0.006f)));
                flake.Brightness = Rng.Range(0.12f, 0.3f);
                (flake.Left, flake.Right) = Pan(Rng.Range(0.1f, 0.9f));
            }
        }
        if (slideTime < 0 && Rng.Chance(seconds / 24))
        {
            slideTime = 0;
            (slideLeft, slideRight) = Pan(Rng.Range(0.15f, 0.85f));
        }

        float bed = 0.9f * level, air = 0.05f * level;
        for (int s = 0; s < count; s++)
        {
            float l = lowerLeft.Run(lowLeft.Run(pinkLeft.Next(Rng.Next()))) * bed * (1 - tilt) + airLeft.Run(Rng.Next()) * air;
            float r = lowerRight.Run(lowRight.Run(pinkRight.Next(Rng.Next()))) * bed * (1 + tilt) + airRight.Run(Rng.Next()) * air;
            if (slideTime >= 0)
            {
                // A quick swell, then a long soft fall.
                float target = slideTime < 0.05f ? 1 : MathF.Exp(-(slideTime - 0.05f) / 0.3f);
                slideEnvelope += (target - slideEnvelope) * 0.002f;
                float thump = slideFilter.Run(slide.Next(Rng.Next())) * slideEnvelope * 0.45f;
                l += thump * slideLeft; r += thump * slideRight;
                slideTime += 1 / Rate;
                if (slideTime > 2.5f) { slideTime = -1; slideEnvelope = 0; }
            }
            left[s] = l; right[s] = r;
        }

        for (int i = 0; i < flakes.Length; i++)
        {
            ref var flake = ref flakes[i];
            if (!flake.Live) continue;
            for (int s = 0; s < count; s++)
            {
                if (flake.Delay > 0) { flake.Delay--; continue; }
                flake.Smooth += (Rng.Next() - flake.Smooth) * flake.Brightness;
                float value = flake.Smooth * flake.Amount;
                flake.Amount *= flake.Decay;
                left[s] += value * flake.Left; right[s] += value * flake.Right;
                if (flake.Amount < 1e-4f) { flake.Live = false; break; }
            }
        }
    }
}

#endregion

#region Wind

/// <summary>
/// Gusting wind: a band of noise that rises in pitch and loudness with each gust, a low rumble under it, and a
/// thin whistle that only sings in the strongest gusts. The two ears gust slightly apart.
/// </summary>
internal sealed class WindLayer : Layer
{
    private Pink pinkLeft, pinkRight;
    private Brown brownLeft, brownRight;
    private Biquad bodyLeft, bodyRight, rumbleLeft, rumbleRight, whistleLeft, whistleRight;
    private readonly Drift gust = new(0.12f, 1f, 1.8f, 6, 0.4f);
    private readonly Drift offset = new(-0.12f, 0.12f, 2, 5, 0);
    private readonly Drift strength = new(0.55f, 1f, 15, 40, 0.8f);
    private readonly Drift whistlePitch = new(0f, 1f, 3, 9, 0.5f);
    private float gustLeft, gustRight;

    public WindLayer(int rate, uint seed) : base(rate, seed)
    {
        rumbleLeft.LowPass(rate, 95); rumbleRight.LowPass(rate, 95);
    }

    public override void Render(float[] left, float[] right, int count)
    {
        float seconds = count / Rate;
        float g = gust.Advance(seconds, ref Rng) * strength.Advance(seconds, ref Rng);
        float apart = offset.Advance(seconds, ref Rng);
        float pitch = whistlePitch.Advance(seconds, ref Rng);
        float targetLeft = Math.Clamp(g + apart, 0.05f, 1), targetRight = Math.Clamp(g - apart, 0.05f, 1);
        // Ease within the block so filter changes never step audibly.
        float startLeft = gustLeft, startRight = gustRight;
        gustLeft += (targetLeft - gustLeft) * 0.5f;
        gustRight += (targetRight - gustRight) * 0.5f;
        float midLeft = (startLeft + gustLeft) / 2, midRight = (startRight + gustRight) / 2;
        bodyLeft.BandPass(Rate, 140 + 620 * midLeft, 0.9f);
        bodyRight.BandPass(Rate, 150 + 600 * midRight, 0.9f);
        whistleLeft.BandPass(Rate, 520 + 700 * pitch + 500 * midLeft, 14);
        whistleRight.BandPass(Rate, 560 + 680 * pitch + 480 * midRight, 14);

        for (int s = 0; s < count; s++)
        {
            float t = (s + 1f) / count;
            float l = startLeft + (gustLeft - startLeft) * t, r = startRight + (gustRight - startRight) * t;
            float bodyL = bodyLeft.Run(pinkLeft.Next(Rng.Next())) * (0.35f + 1.3f * l);
            float bodyR = bodyRight.Run(pinkRight.Next(Rng.Next())) * (0.35f + 1.3f * r);
            float lowL = rumbleLeft.Run(brownLeft.Next(Rng.Next())) * 0.9f * l;
            float lowR = rumbleRight.Run(brownRight.Next(Rng.Next())) * 0.9f * r;
            float singL = l * l * l, singR = r * r * r;
            float whistleL = whistleLeft.Run(Rng.Next()) * 0.6f * singL;
            float whistleR = whistleRight.Run(Rng.Next()) * 0.6f * singR;
            left[s] = bodyL + lowL + whistleL;
            right[s] = bodyR + lowR + whistleR;
        }
    }
}

#endregion

#region City

/// <summary>
/// A street a block away: a constant low traffic rumble and tyre hiss, cars and the odd truck passing through the
/// stereo field with Doppler shift and distance muffling, and distant horns echoing off the buildings.
/// </summary>
internal sealed class CityLayer : Layer
{
    private sealed class Car
    {
        public bool Live;
        public float Time, Length, Speed, Distance, Direction, Engine, Phase, Loudness, Tyre;
        public Pink Pink;
        public Biquad Road, Air;
    }

    private sealed class Horn
    {
        public bool Live;
        public float Time, First, Gap, Second, Pitch, Phase1, Phase2, Envelope, Left, Right;
        public Biquad Tone;
    }

    private Brown brownLeft, brownRight;
    private Pink pinkLeft, pinkRight;
    private Biquad rumbleLeft, rumbleRight, hissLeft, hissRight;
    private readonly Drift traffic = new(0.65f, 1f, 8, 20, 0.8f);
    private readonly Car[] cars = [new(), new(), new(), new(), new(), new()];
    private readonly Horn horn = new();
    private readonly Room room;
    private readonly float[] wet;

    public CityLayer(int rate, uint seed) : base(rate, seed)
    {
        rumbleLeft.LowPass(rate, 170); rumbleRight.LowPass(rate, 170);
        hissLeft.BandPass(rate, 1100, 0.6f); hissRight.BandPass(rate, 1000, 0.6f);
        room = new Room(rate);
        wet = new float[1024];
    }

    private void Launch(Car car)
    {
        bool truck = Rng.Chance(0.15f);
        car.Live = true;
        car.Time = 0;
        car.Speed = truck ? Rng.Range(8, 12) : Rng.Range(9, 17);
        car.Distance = Rng.Range(7, 38);
        car.Length = 110 / car.Speed;
        car.Direction = Rng.Chance(0.5f) ? 1 : -1;
        car.Engine = truck ? Rng.Range(20, 30) : Rng.Range(32, 58);
        car.Loudness = truck ? 0.75f : Rng.Range(0.35f, 0.55f);
        car.Tyre = truck ? 480 : Rng.Range(600, 850);
        car.Phase = 0;
    }

    public override void Render(float[] left, float[] right, int count)
    {
        float seconds = count / Rate;
        float level = traffic.Advance(seconds, ref Rng);

        if (Rng.Chance(seconds / 3.2f * level) && Array.Find(cars, c => !c.Live) is { } free) Launch(free);
        if (!horn.Live && Rng.Chance(seconds / 26))
        {
            horn.Live = true;
            horn.Time = 0;
            horn.First = Rng.Range(0.16f, 0.5f);
            horn.Gap = Rng.Chance(0.4f) ? Rng.Range(0.1f, 0.18f) : 0;
            horn.Second = horn.Gap > 0 ? Rng.Range(0.12f, 0.35f) : 0;
            horn.Pitch = Rng.Range(330, 470);
            (horn.Left, horn.Right) = Pan(Rng.Range(0.1f, 0.9f));
            horn.Tone.LowPass(Rate, Rng.Range(1100, 1900), 0.8f);
        }

        float rumble = 1.1f * level, hiss = 0.16f * level;
        for (int s = 0; s < count; s++)
        {
            left[s] = rumbleLeft.Run(brownLeft.Next(Rng.Next())) * rumble + hissLeft.Run(pinkLeft.Next(Rng.Next())) * hiss;
            right[s] = rumbleRight.Run(brownRight.Next(Rng.Next())) * rumble + hissRight.Run(pinkRight.Next(Rng.Next())) * hiss;
            wet[s] = 0;
        }

        foreach (var car in cars)
        {
            if (!car.Live) continue;
            float middle = car.Time + seconds / 2;
            float x = car.Speed * (middle - car.Length / 2) * car.Direction;
            float distance = MathF.Sqrt(x * x + car.Distance * car.Distance);
            float approach = car.Speed * x / distance * car.Direction;   // positive while it moves away
            float doppler = 343 / (343 + approach);
            float near = MathF.Min(1, 9 / distance);
            float edge = MathF.Min(1, MathF.Min(middle, car.Length - middle) / 1.5f);
            edge = MathF.Max(0, edge);
            float loud = car.Loudness * near * edge * edge;
            car.Road.BandPass(Rate, car.Tyre * doppler, 0.75f);
            car.Air.LowPass(Rate, 700 + 7500 * near * near, 0.7f);
            (float panLeft, float panRight) = Pan(0.5f + 0.42f * x / distance);
            float step = 2 * MathF.PI * car.Engine * doppler / Rate;
            for (int s = 0; s < count; s++)
            {
                float engine = MathF.Sin(car.Phase) + 0.5f * MathF.Sin(2 * car.Phase) + 0.3f * MathF.Sin(3 * car.Phase) + 0.15f * MathF.Sin(4 * car.Phase);
                car.Phase += step;
                if (car.Phase > 2 * MathF.PI) car.Phase -= 2 * MathF.PI;
                float sound = car.Air.Run(car.Road.Run(car.Pink.Next(Rng.Next())) * 2.2f + engine * 0.22f) * loud;
                left[s] += sound * panLeft;
                right[s] += sound * panRight;
                wet[s] += sound * 0.35f;
            }
            car.Time += seconds;
            if (car.Time >= car.Length) car.Live = false;
        }

        if (horn.Live)
        {
            float step1 = 2 * MathF.PI * horn.Pitch / Rate, step2 = step1 * 1.26f;
            for (int s = 0; s < count; s++)
            {
                float t = horn.Time;
                bool on = t < horn.First || (horn.Second > 0 && t > horn.First + horn.Gap && t < horn.First + horn.Gap + horn.Second);
                horn.Envelope += ((on ? 1 : 0) - horn.Envelope) * (on ? 0.004f : 0.0015f);
                float tone = 0;
                for (int k = 1; k <= 5; k++) tone += (MathF.Sin(horn.Phase1 * k) + MathF.Sin(horn.Phase2 * k)) / k;
                horn.Phase1 += step1; horn.Phase2 += step2;
                if (horn.Phase1 > 2 * MathF.PI) horn.Phase1 -= 2 * MathF.PI;
                if (horn.Phase2 > 2 * MathF.PI) horn.Phase2 -= 2 * MathF.PI;
                float sound = horn.Tone.Run(tone) * horn.Envelope * 0.045f;
                left[s] += sound * horn.Left;
                right[s] += sound * horn.Right;
                wet[s] += sound * 2.2f;
                horn.Time += 1 / Rate;
            }
            if (horn.Time > horn.First + horn.Gap + horn.Second + 0.5f) horn.Live = false;
        }

        for (int s = 0; s < count; s++)
        {
            var (l, r) = room.Run(wet[s]);
            left[s] += l; right[s] += r;
        }
    }
}

#endregion
