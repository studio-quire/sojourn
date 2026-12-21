namespace Sojourn.Access.Sound;

/// <summary>
/// How loud a sound is to the ear, the measure the own IM sounds are matched by (docs/access-app.md > Someone's own IM
/// sound): the mean square of its loudest 400 ms, K-weighted (ITU-R BS.1770's curve, as pyloudnorm builds it at any rate)
/// and A-weighted, each in dB, averaged. A sound shorter than 400 ms counts as padded with silence. Mono, any rate.
/// Written by Claude Opus 5.5, 2026-12-20.
/// </summary>
public static class Loudness
{
    public static double Of(float[] pcm, int rate) => (Loudest(Filter(pcm, KWeighting(rate)), rate) + Loudest(Filter(pcm, AWeighting(rate)), rate)) / 2;

    readonly record struct Biquad(double B0, double B1, double B2, double A1, double A2);

    static double[] Filter(float[] pcm, Biquad[] chain)
    {
        var y = new double[pcm.Length];
        for (int i = 0; i < y.Length; i++) y[i] = pcm[i];
        foreach (var q in chain)
        {
            double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
            for (int i = 0; i < y.Length; i++)
            {
                double x = y[i], o = q.B0 * x + q.B1 * x1 + q.B2 * x2 - q.A1 * y1 - q.A2 * y2;
                x2 = x1; x1 = x; y2 = y1; y1 = o;
                y[i] = o;
            }
        }
        return y;
    }

    static double Loudest(double[] y, int rate)
    {
        int window = (int)(0.4 * rate);
        double sum = 0, best = 0;
        for (int i = 0; i < y.Length; i++)
        {
            sum += y[i] * y[i];
            if (i >= window) sum -= y[i - window] * y[i - window];
            best = Math.Max(best, sum);
        }
        return 10 * Math.Log10(Math.Max(best / window, 1e-12));
    }

    /// <summary>BS.1770's K-weighting: a +4 dB shelf above 1.5 kHz, then a high pass at 38 Hz (pyloudnorm's biquads).</summary>
    static Biquad[] KWeighting(int rate)
    {
        double w = 2 * Math.PI * 1500 / rate, a = Math.Pow(10, 4.0 / 40), alpha = Math.Sin(w) / (2 / Math.Sqrt(2)), c = Math.Cos(w), r = 2 * Math.Sqrt(a) * alpha;
        double a0 = a + 1 - (a - 1) * c + r;
        var shelf = new Biquad(a * (a + 1 + (a - 1) * c + r) / a0, -2 * a * (a - 1 + (a + 1) * c) / a0, a * (a + 1 + (a - 1) * c - r) / a0,
            2 * (a - 1 - (a + 1) * c) / a0, (a + 1 - (a - 1) * c - r) / a0);
        w = 2 * Math.PI * 38 / rate;
        alpha = Math.Sin(w) / (2 * 0.5);
        c = Math.Cos(w);
        a0 = 1 + alpha;
        var high = new Biquad((1 + c) / 2 / a0, -(1 + c) / a0, (1 + c) / 2 / a0, -2 * c / a0, (1 - alpha) / a0);
        return new[] { shelf, high };
    }

    /// <summary>IEC 61672's A-weighting: its analog poles (20.6 Hz twice, 107.7, 737.9; 12194 Hz twice as low passes)
    /// as first-order sections by the bilinear transform, prewarped, and 0 dB at 1 kHz.</summary>
    static Biquad[] AWeighting(int rate)
    {
        double k = 2.0 * rate;
        Biquad First(double hz, bool highPass)
        {
            double w = k * Math.Tan(Math.PI * Math.Min(hz, rate * 0.49) / rate), n = highPass ? k : w;
            return new Biquad(n / (k + w), (highPass ? -n : n) / (k + w), 0, (w - k) / (k + w), 0);
        }
        var chain = new[] { First(20.598997, true), First(20.598997, true), First(107.65265, true), First(737.86223, true),
            First(12194.217, false), First(12194.217, false) };
        // the chain's gain at 1 kHz, put into the first section
        double th = 2 * Math.PI * 1000 / rate, gain = 1;
        foreach (var q in chain)
        {
            var z = System.Numerics.Complex.FromPolarCoordinates(1, -th);
            gain *= ((q.B0 + q.B1 * z) / (1 + q.A1 * z)).Magnitude;
        }
        chain[0] = chain[0] with { B0 = chain[0].B0 / gain, B1 = chain[0].B1 / gain };
        return chain;
    }
}
