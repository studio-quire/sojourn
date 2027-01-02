namespace Sojourn.Access.Walk;

/// <summary>
/// The sound for coming onto land where she may rez (Walk/WalkMode.RezLand.cs): a warm major chord, C, its four notes
/// rolled upward 25 ms apart and ringing half a second, the top one softest; as loud as the IM's bells (Sound.Loudness).
/// A chord struck at once is no other cue's (the IM's and the openings' are two notes in turn, the sonar's opening three
/// quick ones, the beacon's reaching a flourish, a ban line a thud). Chosen from four made for it, heard blind among the
/// cues she hears most (the openings, the sonar's, the IM's, an offer, a notice, the beacon's, a road's bend, walk mode's
/// own): two listening models (GPT-6.3 Astra, Gemini 4 Neon; the studio's tools/listen.py) confused it with none of them,
/// heard it as "a friendly notification ... something becoming available" and "readiness", and neither found it
/// piercing, as they did a brighter one; a rise onto a glassy fifth was taken for the beacon's reaching. Claude Opus 5.5.
/// </summary>
public sealed partial class CueSounds
{
    static float[]? Rez(Cue cue, Random rnd) => cue switch
    {
        Cue.RezLand => Gain(Mix(Len(0.52), At(0, Warm(523, 0.5, 0.18, 0.2f)), At(0.025, Warm(659, 0.48, 0.16, 0.17f)),
            At(0.05, Warm(784, 0.46, 0.15, 0.15f)), At(0.075, Warm(1047, 0.44, 0.12, 0.09f))), 0.46f),
        _ => null,
    };

    /// <summary>A warm struck note: the tone with a little of its octave and less of its twelfth, dying sooner the higher.</summary>
    static float[] Warm(double hz, double secs, double decay, float amp) => Mix(Len(secs), Tone(hz, secs, 0.004, decay, amp),
        Tone(hz * 2, secs * 0.7, 0.004, decay * 0.5, amp * 0.14f), Tone(hz * 3, secs * 0.5, 0.004, decay * 0.3, amp * 0.03f));
}
