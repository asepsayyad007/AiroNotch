using System.IO;
using System.Runtime.InteropServices;

namespace AiroSharePlay.Core;

/// <summary>
/// Synthesizes crisp, authentic iOS AirDrop notification tones ("Pulse" marimba-bell chime)
/// into in-memory 44.1 kHz 16-bit PCM WAV buffers with zero external audio asset dependencies,
/// played via pinned Win32 winmm PlaySound (SND_MEMORY | SND_ASYNC | SND_NODEFAULT).
/// </summary>
public static class AirDropSoundPlayer
{
    const int SampleRate = 44100;
    const uint SND_ASYNC = 0x0001;
    const uint SND_NODEFAULT = 0x0002;
    const uint SND_MEMORY = 0x0004;

    static readonly byte[] ReceivedWav = BuildAirDropReceivedWav();
    static readonly byte[] IncomingOfferWav = BuildIncomingOfferWav();
    static readonly GCHandle ReceivedPin = GCHandle.Alloc(ReceivedWav, GCHandleType.Pinned);
    static readonly GCHandle IncomingOfferPin = GCHandle.Alloc(IncomingOfferWav, GCHandleType.Pinned);

    static readonly object Sync = new();
    static long _lastPlayTickMs;

    /// <summary>
    /// Signature iOS AirDrop file-received chime (warm marimba-glass ascending Pulse cadence + studio room bloom).
    /// </summary>
    public static void PlayFileReceivedTone() => PlayPinnedWav(ReceivedPin.AddrOfPinnedObject());

    /// <summary>
    /// Gentler inviting double-pulse played when an incoming AirDrop / Quick Share offer asks for acceptance.
    /// </summary>
    public static void PlayIncomingOfferTone() => PlayPinnedWav(IncomingOfferPin.AddrOfPinnedObject());

    /// <summary>
    /// Exposes synthesized WAV buffers for automated unit verification without requiring audio hardware.
    /// </summary>
    public static ReadOnlyMemory<byte> GetReceivedWavBytes() => ReceivedWav;

    public static ReadOnlyMemory<byte> GetIncomingOfferWavBytes() => IncomingOfferWav;

    static void PlayPinnedWav(IntPtr wavPtr)
    {
        long now = Environment.TickCount64;
        lock (Sync)
        {
            if (now - _lastPlayTickMs < 140)
                return;
            _lastPlayTickMs = now;
        }

        try
        {
            PlaySound(wavPtr, IntPtr.Zero, SND_MEMORY | SND_ASYNC | SND_NODEFAULT);
        }
        catch { }
    }

    [DllImport("winmm.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

    static byte[] BuildAirDropReceivedWav()
    {
        // Classic iOS AirDrop "Pulse" melodic motif: bright G-major warm mallet notes
        // G5 (783.99 Hz) -> B5 (987.77 Hz) -> D6 (1174.66 Hz) -> G6 (1567.98 Hz)
        return RenderMarimbaSequence(
            durationSec: 1.05,
            notes:
            [
                (StartSec: 0.000, FreqHz: 783.99, Gain: 0.42, DecayRate: 13.5),
                (StartSec: 0.082, FreqHz: 987.77, Gain: 0.46, DecayRate: 13.0),
                (StartSec: 0.164, FreqHz: 1174.66, Gain: 0.50, DecayRate: 12.2),
                (StartSec: 0.252, FreqHz: 1567.98, Gain: 0.56, DecayRate: 6.4),
            ],
            reverbDelaySec: 0.048,
            reverbMix: 0.20);
    }

    static byte[] BuildIncomingOfferWav()
    {
        // Inviting AirDrop ask pulse: warm two-step G5 -> D6 prompt
        return RenderMarimbaSequence(
            durationSec: 0.72,
            notes:
            [
                (StartSec: 0.000, FreqHz: 783.99, Gain: 0.36, DecayRate: 12.0),
                (StartSec: 0.105, FreqHz: 1174.66, Gain: 0.42, DecayRate: 7.5),
            ],
            reverbDelaySec: 0.042,
            reverbMix: 0.16);
    }

    static byte[] RenderMarimbaSequence(
        double durationSec,
        (double StartSec, double FreqHz, double Gain, double DecayRate)[] notes,
        double reverbDelaySec,
        double reverbMix)
    {
        int totalSamples = (int)Math.Ceiling(durationSec * SampleRate);
        var buf = new double[totalSamples];

        foreach (var note in notes)
        {
            int startSample = Math.Max(0, (int)(note.StartSec * SampleRate));
            for (int i = startSample; i < totalSamples; i++)
            {
                double t = (i - startSample) / (double)SampleRate;
                if (t > 0.78) break;

                // Crisp mallet attack (3.5ms) + smooth exponential wood/glass decay
                double attack = 1.0 - Math.Exp(-t / 0.0032);
                double env = attack * Math.Exp(-t * note.DecayRate);

                // Tuned bar synthesis: fundamental + bright octave + subtle 3.98x marimba bar overtone
                double w = 2.0 * Math.PI * note.FreqHz;
                double body =
                    0.74 * Math.Sin(w * t) +
                    0.22 * Math.Exp(-t * 14.0) * Math.Sin(2.0 * w * t) +
                    0.07 * Math.Exp(-t * 48.0) * Math.Sin(3.98 * w * t) +
                    0.05 * Math.Exp(-t * 120.0) * Math.Sin(2.0 * Math.PI * (note.FreqHz * 2.5) * t);

                buf[i] += note.Gain * env * body;
            }
        }

        // Subtle studio early reflection + micro fade-out to avoid any DC click
        int delaySamples = Math.Max(1, (int)(reverbDelaySec * SampleRate));
        var wet = new double[totalSamples];
        for (int i = 0; i < totalSamples; i++)
        {
            double echo = i >= delaySamples ? buf[i - delaySamples] * reverbMix : 0.0;
            double v = buf[i] + echo;

            int tailRemaining = totalSamples - 1 - i;
            if (tailRemaining < 440)
                v *= tailRemaining / 440.0;

            // Soft limiter for clean Apple-like punch without clipping
            wet[i] = Math.Tanh(v * 0.92);
        }

        return EncodePcm16MonoWav(wet, SampleRate);
    }

    static byte[] EncodePcm16MonoWav(double[] samples, int sampleRate)
    {
        int dataBytes = samples.Length * 2;
        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);

        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // Mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);

        bw.Write("data"u8);
        bw.Write(dataBytes);
        for (int i = 0; i < samples.Length; i++)
        {
            short pcm = (short)Math.Clamp(Math.Round(samples[i] * 32760.0), short.MinValue, short.MaxValue);
            bw.Write(pcm);
        }
        return ms.ToArray();
    }
}
