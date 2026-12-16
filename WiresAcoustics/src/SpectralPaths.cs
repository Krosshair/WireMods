using System;
using UnityEngine;

namespace WiresAcoustics
{
    // A path's sound is carried as a gain (the lows) and a "cutoff" that stands
    // for the energy it keeps at 2 kHz next to them. That energy is defined as
    // two one-pole stages at the cutoff would leave it:
    // a = 1-exp(-2*pi*FilterStage*cutoff/sampleRate),
    // |H1(w)|^2 = a^2 / (a^2 + 2*(1-a)*(1-cos(w))), power |H1|^4.
    // The DSP runs two high shelves with that energy at 2 kHz (ShelvesFor)
    // and a third energy, at 16 kHz (Tone); nothing at all from 20000 Hz up with
    // the top untouched; Decode accounts for that step.
    //
    // Incoherent alternative paths add spectral energy; consecutive
    // transmissions multiply spectral energy. This is a three-point
    // approximation (DC, 2 kHz and 16 kHz), NOT full-band acoustic propagation.
    internal static class SpectralPaths
    {
        private const float Frequency = 2000f;
        private const float Bypass = 20000f;
        private static int s_sampleRate = 48000;
        internal static int SampleRate => s_sampleRate;
        // Two-kHz angular-distance constant depends only on sample rate.
        // Compute it when the output format changes, not once per sound path.
        private static double s_bandK = BandK(48000);

        private static double BandK(int rate)
        {
            double w = 2.0 * Math.PI * Math.Min(Frequency, rate * .49) / rate;
            return 2.0 * (1.0 - Math.Cos(w));
        }

        internal static void SetSampleRate(int rate)
        {
            if (rate < 8000 || rate > 384000 || rate == s_sampleRate) return;
            s_sampleRate = rate;
            s_bandK = BandK(rate);
            s_evenTop = EvenTable(rate);
        }

        internal static float Response(float cutoff)
        {
            if (cutoff >= Bypass) return 1f;
            double rate = s_sampleRate;
            double a = 1.0 - Math.Exp(-2.0 * Math.PI *
                AcousticMath.FilterStage * Math.Max(1.0, cutoff) / rate);
            double a2 = a * a;
            double denom = a2 + (1.0 - a) * s_bandK;
            if (denom <= 0.0) return 0f;
            double onePoleEnergy = a2 / denom;
            return (float)(onePoleEnergy * onePoleEnergy);
        }

        // What the DSP runs for a tone: two first-order high shelves, one near 250 Hz and
        // one near 2 kHz, their depths set to keep exactly the tone's energy at 2 kHz and
        // at 16 kHz (as near as two shelves can). The corners were fitted against
        // Kurze-Anderson edge diffraction, 125 Hz - 16 kHz. NativeDsp.cpp is the same.
        internal struct Shelves { internal float A1, A2, D1, D2; }

        private const double ShelfLow = 250.0, ShelfHigh = 2000.0, TopFrequency = 16000.0;

        // One shelf's pole seen at one frequency; the energy it passes at depth g is
        // A*g*g + B*g + C, so a wanted energy gives its depth directly.
        private struct Pole
        {
            internal double A, B, C;

            internal Pole(double hz, double at, double rate)
            {
                double a = 1.0 - Math.Exp(-2.0 * Math.PI * hz / rate);
                double w = 2.0 * Math.PI * Math.Min(at, rate * (at > 8000.0 ? .45 : .49)) / rate;
                double br = 1.0 - (1.0 - a) * Math.Cos(w), bi = (1.0 - a) * Math.Sin(w), q = br * br + bi * bi;
                double re = a * br / q, sq = a * a / q;
                A = 1.0 - 2.0 * re + sq;
                B = 2.0 * (re - sq);
                C = sq;
            }

            internal double Power(double g) => (A * g + B) * g + C;

            internal double Depth(double power)
            {
                double g = (-B + Math.Sqrt(Math.Max(0.0, B * B - 4.0 * A * (C - power)))) / (2.0 * A);
                return Math.Min(1.0, Math.Max(0.0, g));
            }
        }

        // The DC-relative energy two one-pole stages at a cutoff leave at 2 kHz.
        private static double Mid(float cutoff, double rate)
        {
            if (cutoff >= Bypass) return 1.0;
            double p = 1.0 - Math.Exp(-2.0 * Math.PI * Math.Max(1f, cutoff) * 1.5538 / rate);
            double one = p * p / (p * p + (1.0 - p) * BandK((int)rate));
            return one * one;
        }

        // Too dark for two full-depth shelves: both corners move down instead.
        private static double CornerScale(double mid, double rate)
        {
            double lo = 0.0, hi = 1.0;
            for (int i = 0; i < 30; i++)
            {
                double m = (lo + hi) * .5;
                if (new Pole(ShelfLow * m, Frequency, rate).C * new Pole(ShelfHigh * m, Frequency, rate).C > mid) hi = m;
                else lo = m;
            }
            return (lo + hi) * .5;
        }

        internal static Shelves ShelvesFor(float cutoff, float top, int rate)
        {
            if (cutoff >= Bypass && top >= .999f) return new Shelves { A1 = 1f, A2 = 1f, D1 = 1f, D2 = 1f };
            double mid = Mid(cutoff, rate), d1 = 0.0, d2 = 0.0, scale = 1.0;
            Pole one = new Pole(ShelfLow, Frequency, rate), two = new Pole(ShelfHigh, Frequency, rate);
            if (mid <= one.C * two.C) scale = CornerScale(mid, rate);
            else
            {
                Pole oneTop = new Pole(ShelfLow, TopFrequency, rate), twoTop = new Pole(ShelfHigh, TopFrequency, rate);
                // Every depth of the first shelf that leaves the second able to reach 2 kHz:
                // the shallower the first is, the darker the top end gets.
                double lo = one.Depth(mid), hi = one.Depth(Math.Min(1.0, mid / two.C));
                if (top >= oneTop.Power(lo) * twoTop.Power(two.Depth(mid / one.Power(lo)))) d1 = lo;
                else if (top <= oneTop.Power(hi) * twoTop.Power(two.Depth(mid / one.Power(hi)))) d1 = hi;
                else
                {
                    for (int i = 0; i < 24; i++)
                    {
                        double m = (lo + hi) * .5;
                        if (oneTop.Power(m) * twoTop.Power(two.Depth(mid / one.Power(m))) > top) lo = m;
                        else hi = m;
                    }
                    d1 = (lo + hi) * .5;
                }
                d2 = two.Depth(mid / one.Power(d1));
            }
            return new Shelves
            {
                A1 = (float)(1.0 - Math.Exp(-2.0 * Math.PI * ShelfLow * scale / rate)),
                A2 = (float)(1.0 - Math.Exp(-2.0 * Math.PI * ShelfHigh * scale / rate)),
                D1 = (float)d1, D2 = (float)d2
            };
        }

        // The top end of a tone given only as a cutoff (ambience, the old muffling table):
        // what two equal shelves leave. A table over the cutoff's logarithm.
        private const int EvenSteps = 128;
        private const float EvenLow = 20f;
        private static float[] s_evenTop = EvenTable(48000);

        private static float[] EvenTable(int rate)
        {
            var table = new float[EvenSteps + 1];
            for (int i = 0; i <= EvenSteps; i++)
            {
                float cutoff = EvenLow * (float)Math.Pow(Bypass / EvenLow, i / (double)EvenSteps);
                double mid = Mid(Math.Min(cutoff, 19999f), rate);
                Pole one = new Pole(ShelfLow, Frequency, rate), two = new Pole(ShelfHigh, Frequency, rate);
                double depth = 0.0, scale = 1.0;
                if (mid <= one.C * two.C) scale = CornerScale(mid, rate);
                else
                {
                    double lo = 0.0, hi = 1.0;
                    for (int k = 0; k < 30; k++)
                    {
                        double m = (lo + hi) * .5;
                        if (one.Power(m) * two.Power(m) > mid) hi = m;
                        else lo = m;
                    }
                    depth = (lo + hi) * .5;
                }
                table[i] = (float)(new Pole(ShelfLow * scale, TopFrequency, rate).Power(depth) *
                                   new Pole(ShelfHigh * scale, TopFrequency, rate).Power(depth));
            }
            return table;
        }

        internal static float EvenTop(float cutoff)
        {
            if (cutoff >= Bypass) return 1f;
            float u = Mathf.Clamp(Mathf.Log(Mathf.Max(EvenLow, cutoff) / EvenLow) /
                Mathf.Log(Bypass / EvenLow) * EvenSteps, 0f, EvenSteps);
            int i = Mathf.Min((int)u, EvenSteps - 1);
            float[] table = s_evenTop;
            return Mathf.Lerp(table[i], table[i + 1], u - i);
        }

        internal static float HighEnergy(float gain, Tone tone)
        {
            return gain * gain * Response(tone.Cut);
        }

        internal static float TopEnergy(float gain, Tone tone)
        {
            return gain * gain * tone.Top;
        }

        internal static void Add(float gain, Tone tone,
                                 ref float dc, ref float high, ref float top)
        {
            dc += gain * gain;
            high += HighEnergy(gain, tone);
            top += TopEnergy(gain, tone);
        }

        // Analytic inverse of the cascaded digital one-pole response.
        // q=sqrt(E_high/E_DC) is the one-pole power response. Solving
        // q=a^2/(a^2+K*(1-a)) for the positive a yields
        // a=2*q*K/(sqrt(q*q*K*K+4*q*K*(1-q))+q*K).
        private static float CutoffFor(float fraction)
        {
            if (fraction >= 1f) return 22000f;
            if (fraction <= 0f) return 1f;

            double rate = s_sampleRate;
            double k = s_bandK;
            double q = Math.Sqrt(fraction);
            double b = q * k;
            double disc = Math.Sqrt(b * b + 4.0 * q * k * (1.0 - q));
            double a = (2.0 * q * k) / (disc + b);
            a = Math.Min(1.0 - 1e-14, Math.Max(1e-14, a));
            double cutoff = -rate * Math.Log(1.0 - a) /
                (2.0 * Math.PI * AcousticMath.FilterStage);

            // The actual DSP bypasses at 20k rather than approaching it
            // continuously. Choose whichever implementable response is closer.
            if (cutoff >= Bypass)
            {
                float filtered = Response(19999f);
                return Math.Abs(fraction - 1f) < Math.Abs(fraction - filtered)
                    ? 22000f : 19999f;
            }
            return (float)Math.Max(1.0, cutoff);
        }

        internal static void Decode(float low, float high, float top,
                                    out float gain, out Tone tone)
        {
            // When separate paths sum above unity, attenuate the whole
            // energy spectrum by the same factor before fitting the DSP.
            // Clamping DC alone would spuriously change the spectral shape.
            float total = Mathf.Max(0f, low);
            float ratio = total > 1f ? 1f / total : 1f;
            low = Mathf.Min(1f, total);
            high = Mathf.Clamp(high * ratio, 0f, low);
            top = Mathf.Clamp(top * ratio, 0f, high);
            gain = Mathf.Sqrt(low);
            if (low <= 1e-12f)
            {
                tone = new Tone(22000f, 1f);
                return;
            }
            float cutoff = CutoffFor(high / low), share = top / low;
            // 20 kHz up means untouched: only when the top end is untouched too.
            if (cutoff >= Bypass)
            {
                if (share < .999f) cutoff = 19999f;
                else share = 1f;
            }
            tone = new Tone(cutoff, share);
        }

        internal static void Cascade(float aGain, Tone aTone,
                                     float bGain, Tone bTone,
                                     out float gain, out Tone tone)
        {
            float low = aGain * aGain * bGain * bGain;
            float high = HighEnergy(aGain, aTone) * HighEnergy(bGain, bTone);
            float top = TopEnergy(aGain, aTone) * TopEnergy(bGain, bTone);
            Decode(low, high, top, out gain, out tone);
        }

        internal static void Combine(float aGain, Tone aTone,
                                     float bGain, Tone bTone,
                                     out float gain, out Tone tone)
        {
            float low = 0f, high = 0f, top = 0f;
            Add(aGain, aTone, ref low, ref high, ref top);
            Add(bGain, bTone, ref low, ref high, ref top);
            Decode(low, high, top, out gain, out tone);
        }
    }

    // How a path colours a sound, next to its level: the cutoff stands for the energy kept
    // at 2 kHz (SpectralPaths.Response), Top is the energy kept at 16 kHz next to the lows.
    // A bare cutoff converts with the top end two equal shelves would give it.
    internal struct Tone
    {
        internal float Cut, Top;
        internal Tone(float cut, float top) { Cut = cut; Top = top; }
        public static implicit operator Tone(float cut) => new Tone(cut, SpectralPaths.EvenTop(cut));
        internal string ToString(string format) => Cut.ToString(format);
        internal bool Clear => Cut >= 20000f && Top >= .999f;
        internal static Tone Between(Tone a, Tone b, float t) => new Tone(
            AcousticMath.LogLerp(a.Cut, b.Cut, t),
            AcousticMath.LogLerp(Mathf.Max(1e-6f, a.Top), Mathf.Max(1e-6f, b.Top), t));
        internal static Tone Darker(Tone a, Tone b) => new Tone(Mathf.Min(a.Cut, b.Cut), Mathf.Min(a.Top, b.Top));
        internal bool Differs(Tone other) => Mathf.Abs(Cut - other.Cut) > .5f || Mathf.Abs(Top - other.Top) > 1e-4f;
    }
}
