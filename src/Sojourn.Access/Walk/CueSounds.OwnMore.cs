namespace Sojourn.Access.Walk;

/// <summary>
/// The second batch of sounds a person can give someone's IMs (Sound/ImSounds.cs; the first is CueSounds.Own.cs), after
/// the blind tester asked where to get more and named a cat's meow, a train whistle and a car's beep-beep.
/// Made as the first were: each its own family apart from the earcons' bells, wood, flute and breath and from walk mode's
/// cues, none two notes rising, each under half a second, as loud as the IM's bells by Sound.Loudness. Her three are made
/// to sound like what they are, which puts the whistle near the friends' flute (a pipe) and the horn near the track's end
/// (a beeping): kept apart by a chord, steam and a lower pitch for the whistle, and for the horn two even beeps of a
/// buzzing chord where the track's end is six quick high-low pairs. The voices (cat, dog, duck, frog) are harmonics of a
/// moving pitch shaped by moving resonances, as a throat and mouth shape them. Written by Claude Opus 5.5.
/// </summary>
public sealed partial class CueSounds
{
    static float[]? OwnMore(Cue cue, Random rnd) => cue switch
    {
        // a cat: one meow, opening from a hum to "ah" and closing to "ow", its pitch rising and falling
        Cue.ImCat => Gain(Meow(rnd), 0.212f),
        // a duck: two quacks, nasal and raspy, the second lower and softer
        Cue.ImDuck => Gain(Mix(Len(0.44), At(0, Quack(rnd, 1, 1)), At(0.23, Quack(rnd, 0.93, 0.8f))), 0.386f),
        // a frog: two croaks, a low rattle through the throat's resonances
        Cue.ImFrog => Gain(Mix(Len(0.4), At(0, Croak(rnd, 0.15, 1)), At(0.21, Croak(rnd, 0.17, 0.97))), 0.938f),
        // a steam train's whistle: three pipes in a minor chord, scooping up to pitch as the steam comes, with its hiss (a
        // chord at once and steam, where the friends' flute is two clean notes one after the other)
        Cue.ImTrainWhistle => Gain(Whistle(rnd), 0.31f),
        // a car's horn: beep-beep, two even blasts of two buzzing horns a third apart
        Cue.ImCarHorn => Gain(Mix(Len(0.44), At(0, Honk(0.15)), At(0.22, Honk(0.2))), 0.183f),
        // bongos: the small drum twice, the second lighter, then the big one
        Cue.ImBongos => Gain(Mix(Len(0.46), At(0, Bongo(rnd, 560, 0.045, 1)), At(0.1, Bongo(rnd, 560, 0.03, 0.6f)), At(0.2, Bongo(rnd, 360, 0.07, 1))), 0.728f),
        // a bee: a wing's buzz going by, wavering, a touch lower as it leaves
        Cue.ImBee => Gain(Bee(), 0.41f),
        // a spring's boing: a twang wobbling as it rises, its "oi" opening to "ng"
        Cue.ImBoing => Gain(Boing(rnd), 0.679f),
        _ => null,
    };

    readonly record struct Formant(double Hz, double Width, double Amp);

    /// <summary>A value along u (0-1) through points, eased between them.</summary>
    static double Along(double u, params (double U, double V)[] p)
    {
        if (u <= p[0].U) return p[0].V;
        for (int i = 1; i < p.Length; i++)
            if (u <= p[i].U)
            {
                double s = (u - p[i - 1].U) / (p[i].U - p[i - 1].U);
                return p[i - 1].V + (p[i].V - p[i - 1].V) * s * s * (3 - 2 * s);
            }
        return p[^1].V;
    }

    /// <summary>A resonance's gain at a frequency: 1 at its centre, falling off by its width (a two-pole resonator's).</summary>
    static double Resonance(double hz, Formant f) => f.Hz * f.Width / Math.Sqrt(Math.Pow(f.Hz * f.Hz - hz * hz, 2) + Math.Pow(f.Width * hz, 2));

    /// <summary>
    /// A voice: the harmonics of a pitch that moves (pitch(u), u from 0 to 1 over its length), falling off as n^-tilt,
    /// each as loud as the resonances (formants) make it at its frequency, with breath (noise through the same
    /// resonances), a little unsteadiness of pitch (jitter) and a rasp (a beat at half the pitch).
    /// </summary>
    static float[] Voice(Random rnd, double secs, Func<double, double> pitch, Func<double, double> loud, Func<double, Formant[]> shape,
        double tilt = 1, double breath = 0, double jitter = 0, double rasp = 0)
    {
        const int harmonics = 40, block = 48;
        var o = new float[N(secs)];
        var gain = new double[harmonics + 1];
        double phase = 0, wobble = 0, wobbleTo = 0;
        Formant[] fs = shape(0);
        var res = new (double Y1, double Y2, double A1, double A2, double G)[fs.Length];
        for (int i = 0; i < o.Length; i++)
        {
            double u = i / (double)o.Length;
            if (i % block == 0)
            {
                fs = shape(u);
                if (rnd.NextDouble() < 0.5) wobbleTo = rnd.NextDouble() * 2 - 1;
                double f0 = pitch(u);
                for (int n = 1; n <= harmonics; n++)
                {
                    double hz = n * f0, g = 0;
                    if (hz < Rate * 0.45) foreach (var f in fs) g += f.Amp * Resonance(hz, f);
                    gain[n] = g * Math.Pow(n, -tilt);
                }
                for (int k = 0; k < fs.Length; k++)
                {
                    double r = Math.Exp(-Math.PI * fs[k].Width / Rate), th = 2 * Math.PI * fs[k].Hz / Rate;
                    res[k] = (res[k].Y1, res[k].Y2, -2 * r * Math.Cos(th), r * r, (1 - r) * Math.Sqrt(1 - 2 * r * Math.Cos(2 * th) + r * r));
                }
            }
            wobble += (wobbleTo - wobble) * 0.002;
            phase += 2 * Math.PI * pitch(u) * (1 + jitter * wobble) / Rate;
            double y = 0;
            for (int n = 1; n <= harmonics; n++) if (gain[n] > 0) y += gain[n] * Math.Sin(n * phase);
            if (rasp > 0) y *= 1 + rasp * Math.Sin(phase / 2);
            if (breath > 0)
            {
                double x = rnd.NextDouble() * 2 - 1, b = 0;
                for (int k = 0; k < res.Length; k++)
                {
                    var q = res[k];
                    double v = q.G * x - q.A1 * q.Y1 - q.A2 * q.Y2;
                    res[k] = (v, q.Y1, q.A1, q.A2, q.G);
                    b += fs[k].Amp * v;
                }
                y += breath * 6 * b;
            }
            double t = i / (double)Rate, edge = Math.Min(1, t / 0.003) * Math.Min(1, (secs - t) / 0.008);
            o[i] = (float)(y * loud(u) * edge);
        }
        return o;
    }

    static double Ease(double a, double b, double u) => u <= a ? 0 : u >= b ? 1 : (u - a) / (b - a) * ((u - a) / (b - a)) * (3 - 2 * (u - a) / (b - a));

    /// <summary>A meow: a soft hum opening to a bright "ah" (the pitch rising to its top) and closing to "ow" as it falls.</summary>
    static float[] Meow(Random rnd) => Voice(rnd, 0.46,
        u => u < 0.7 ? 770 - 210 * Math.Pow((u - 0.33) / 0.37, 2) : 560 - 70 * (u - 0.7) / 0.3,
        u => (0.25 + 0.75 * Ease(0.04, 0.24, u)) * Math.Min(1, u / 0.03) * (1 - 0.85 * Ease(0.6, 1, u)),
        u => new Formant[]
        {
            new(Along(u, (0, 480), (0.3, 1250), (0.5, 1150), (1, 640)), 170, 1),
            new(Along(u, (0, 2300), (0.35, 1950), (1, 1150)), 220, Along(u, (0, 0.35), (0.3, 0.85), (1, 0.7))),
            new(Along(u, (0, 3900), (1, 3300)), 320, 0.3),
        }, tilt: 1.0, breath: 0.06, jitter: 0.012);

    /// <summary>A quack: a nasal, buzzing "kwah", its resonances narrow, a rasp at half its pitch.</summary>
    static float[] Quack(Random rnd, double pitch, float amp) => Gain(Voice(rnd, 0.19,
        u => pitch * Along(u, (0, 260), (0.2, 300), (1, 235)),
        u => Math.Min(1, u / 0.07) * (1 - 0.8 * Ease(0.7, 1, u)),
        u => new Formant[]
        {
            new(Along(u, (0, 650), (0.25, 950), (1, 850)), 130, 0.8),
            new(Along(u, (0, 1100), (0.25, 1650), (1, 1500)), 160, 1),
            new(2750, 220, 0.55),
        }, tilt: 0.55, breath: 0.12, jitter: 0.02, rasp: 0.45), amp);

    /// <summary>A croak: a pulse train at about 80 a second, beaten 25 times a second (a frog's sac), heard through the band
    /// a frog's call sits in, around 2 kHz.</summary>
    static float[] Croak(Random rnd, double secs, double pitch)
    {
        var o = Voice(rnd, secs, u => pitch * Along(u, (0, 72), (0.5, 84), (1, 80)),
            u => Math.Min(1, u / 0.1) * (1 - 0.7 * Ease(0.65, 1, u)),
            u => new Formant[] { new(2100 * Along(u, (0, 0.85), (0.7, 1)), 300, 1), new(3600, 400, 0.45) },
            tilt: 0, breath: 0.04, jitter: 0.03);
        for (int i = 0; i < o.Length; i++) o[i] *= (float)(0.5 + 0.5 * Math.Sin(2 * Math.PI * 25 * i / Rate));
        return o;
    }

    /// <summary>A steam whistle: three pipes (A, C, E), each a near-pure tone with a little of its octave and a band of airy
    /// noise at its pitch, swelling in with the pitch scooping up, sagging a touch as the steam is cut; a hiss of steam
    /// over the start.</summary>
    static float[] Whistle(Random rnd)
    {
        const double secs = 0.46;
        var o = new float[N(secs)];
        double[] notes = { 440 * 1.002, 523.3, 659.3 * 0.998 };
        var phase = new double[notes.Length];
        var air = new (double Y1, double Y2)[notes.Length];
        for (int i = 0; i < o.Length; i++)
        {
            double t = i / (double)Rate, u = t / secs;
            double env = Math.Pow(Ease(0, 0.12, u), 0.7) * (1 - Ease(0.8, 1, u)) * (1 + 0.08 * Math.Exp(-Math.Pow((t - 0.07) / 0.03, 2)));
            double bend = (1 - 0.07 * Math.Exp(-t / 0.045)) * (1 - 0.025 * Ease(0.75, 1, u));
            double y = 0, x = rnd.NextDouble() * 2 - 1;
            for (int k = 0; k < notes.Length; k++)
            {
                double hz = notes[k] * bend;
                phase[k] += 2 * Math.PI * hz / Rate;
                y += Math.Sin(phase[k]) + 0.18 * Math.Sin(2 * phase[k]) + 0.05 * Math.Sin(3 * phase[k]);
                double r = Math.Exp(-Math.PI * 30 / Rate), th = 2 * Math.PI * hz / Rate;
                double v = (1 - r) * 2 * Math.Sin(th) * x + 2 * r * Math.Cos(th) * air[k].Y1 - r * r * air[k].Y2;
                air[k] = (v, air[k].Y1);
                y += 2.5 * v;
            }
            o[i] = (float)(y * env);
        }
        return Mix(o, Noise(rnd, 0.3, 0.01, 0.09, highPass: 2500, amp: 0.22f));
    }

    /// <summary>One blast of a car's horn: two horns a major third apart (G sharp and C), each a buzz of many harmonics
    /// through the trumpet's resonance, starting a touch flat as the diaphragm gets going, the two together blaring.</summary>
    static float[] Honk(double secs)
    {
        float[] Horn(double hz) => Voice(new Random(7), secs, u => hz * (1 - 0.02 * Math.Exp(-u * secs / 0.012)),
            u => Math.Min(1, u * secs / 0.008) * Math.Min(1, (1 - u) * secs / 0.02),
            _ => new Formant[] { new(2600, 1800, 1), new(3900, 900, 0.5), new(1200, 700, 0.35) }, tilt: 0.7, rasp: 0.15);
        // the blare: two horns driven hard into their diaphragms' limit
        var both = Gain(Mix(Horn(415.3), Horn(523.3)), 1);
        for (int i = 0; i < both.Length; i++) both[i] = (float)Math.Tanh(3 * both[i]);
        return both;
    }

    /// <summary>A bongo: a skin's modes (the second and third a fifth-ish and an octave-ish up), its pitch dropping as the
    /// skin settles from the hand's blow, with the slap of the hand on it.</summary>
    static float[] Bongo(Random rnd, double hz, double decay, float amp)
    {
        double secs = Math.Min(0.28, decay * 3.2);
        var o = new float[N(secs)];
        (double Ratio, double Amp, double Decay)[] modes = { (1, 1, 1), (1.52, 0.45, 0.6), (1.98, 0.3, 0.45), (2.44, 0.18, 0.3), (2.9, 0.1, 0.22) };
        var phase = new double[modes.Length];
        for (int i = 0; i < o.Length; i++)
        {
            double t = i / (double)Rate, drop = 1 + 0.12 * Math.Exp(-t / 0.02), y = 0;
            for (int k = 0; k < modes.Length; k++)
            {
                phase[k] += 2 * Math.PI * hz * modes[k].Ratio * drop / Rate;
                y += modes[k].Amp * Math.Exp(-t / (decay * modes[k].Decay)) * Math.Sin(phase[k]);
            }
            o[i] = (float)(amp * y * Math.Min(1, t / 0.0008) * Math.Min(1, (secs - t) / 0.01));
        }
        return Mix(o, Noise(rnd, 0.03, 0.0005, 0.007, lowPass: 6000, highPass: 900, amp: 0.7f * amp));
    }

    /// <summary>A bee going by: its wings' buzz (a sawtooth's harmonics at about 260 beats a second) wavering in pitch and
    /// loudness, swelling as it nears and falling a little in pitch as it leaves.</summary>
    static float[] Bee()
    {
        const double secs = 0.46;
        var o = new float[N(secs)];
        double phase = 0;
        for (int i = 0; i < o.Length; i++)
        {
            double t = i / (double)Rate, u = t / secs;
            phase += 2 * Math.PI * 260 * (1 + 0.04 * Math.Sin(2 * Math.PI * 3 * t)) * Along(u, (0, 1.03), (0.5, 1), (1, 0.96)) / Rate;
            double y = 0;
            for (int h = 1; h < 30; h++) y += Math.Sin(h * phase) / Math.Pow(h, 0.9);
            o[i] = (float)(y * Math.Pow(Math.Sin(Math.PI * u), 1.2) * (1 + 0.15 * Math.Sin(2 * Math.PI * 37 * t)));
        }
        return o;
    }

    /// <summary>A boing: a spring's twang, its pitch rising a fifth-ish as it wobbles less and less, the resonance moving
    /// up through it ("oi" to "ng") as a jaw harp's does.</summary>
    static float[] Boing(Random rnd)
    {
        const double secs = 0.46;
        return Voice(rnd, secs,
            u => 150 * (1 + 0.38 * (1 - Math.Exp(-u * secs / 0.06))) * (1 + 0.2 * Math.Exp(-u * secs / 0.15) * Math.Sin(2 * Math.PI * 11 * u * secs)),
            u => Math.Min(1, u * secs / 0.004) * Math.Exp(-u * secs / 0.2) * (1 - Ease(0.85, 1, u)),
            u => new Formant[] { new(Along(u, (0, 450), (0.3, 1500), (1, 1150)), 280, 1), new(2900, 500, 0.25) },
            tilt: 0.8);
    }
}
