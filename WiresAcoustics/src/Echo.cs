using System.Threading.Tasks;
using UnityEngine;

namespace WiresAcoustics
{
    // Valheim echoes every sound effect the same everywhere. While Room reverb is on, those two tails
    // are silent and the sound effects echo off your surroundings instead: from each eighth of the
    // compass one echo off what's near (the room's survey: rock, trees, buildings) and one off the hills
    // beyond its reach (the terrain's height). Each comes from its side, as late as it is far, duller
    // the further it travelled and the softer what it hit, thinner off tree trunks. Open ground and sea
    // have none, and indoors it's the room's reverb. The mixer plays them (native/EchoBus.h).
    internal static class Echo
    {
        private const int Bands = 8, Rings = 5, Taps = 2 * Bands;
        private const float Level = .35f;       // the survey's level rays, as for its roof: within 20 degrees
        private const float Refar = 8f;         // hills don't move: looked at again this far on
        private const float Air4k = .0229f;     // dB a metre at 4 kHz, 20 C and 70 % (ISO 9613-2, table 2)
        private const float SoilAlpha = .4f;    // rough soil at 500 Hz (Vorlander, Auralization)
        private const float SoftTop = 1.8f;     // and what it takes at 4 kHz beyond that (0.6 against 0.4), dB
        private const float TrunkCut = 180f;    // below c / (pi * 0.6 m) a trunk hardly throws sound back, Hz

        private static readonly float[] s_near = new float[Bands], s_nearAt = new float[Bands];
        private static readonly float[] s_soft = new float[Bands], s_tree = new float[Bands];
        private static readonly float[] s_solid = new float[Bands], s_energy = new float[Bands], s_at = new float[Bands];
        private static readonly float[] s_softSum = new float[Bands], s_treeSum = new float[Bands];
        private static readonly int[] s_rays = new int[Bands];
        private static readonly float[] s_behind = new float[Bands];
        private static float[] s_far = new float[Bands], s_farAt = new float[Bands];
        private static Task<(float[], float[])> s_looking; // the hills, on a worker
        private static WorldGenerator s_world;
        private static Vector3 s_farFrom;
        private static float s_open;
        // what each echo should be, what it is now (eased), and what the mixer was last told (five numbers each)
        private static readonly float[] s_goal = new float[Taps], s_gain = new float[Taps];
        private static readonly float[] s_delay = new float[Taps], s_low = new float[Taps], s_high = new float[Taps];
        private static readonly float[] s_send = new float[Taps * 5], s_sent = new float[Taps * 5];
        private static bool s_on;

        // A ray of the room's survey: how much of it met something (0 to 1), how far, and what.
        internal static void Ray(Vector3 dir, float solid, float distance, float alpha, bool tree, bool built)
        {
            if (Mathf.Abs(dir.y) > Level) return;
            int b = (int)((Mathf.Atan2(dir.z, dir.x) / (2f * Mathf.PI) + 1f) * Bands) % Bands;
            s_rays[b]++;
            float energy = solid * (1f - Mathf.Clamp01(alpha)); // what the surface doesn't absorb
            s_solid[b] += solid; s_energy[b] += energy; s_at[b] += energy * distance;
            if (tree) s_treeSum[b] += energy;
            else if (!built && alpha > .1f) s_softSum[b] += energy; // soil and growth, not rock
        }

        // The survey is in: keep its bands, and look at the hills again if they're from somewhere else.
        internal static void Measured(Vector3 from, float enclosure)
        {
            for (int b = 0; b < Bands; b++)
            {
                float e = s_energy[b];
                s_near[b] = s_rays[b] > 0 ? e / s_rays[b] : 0f;
                s_nearAt[b] = e > 0f ? s_at[b] / e : 0f;
                s_soft[b] = e > 0f ? s_softSum[b] / e : 0f;
                s_tree[b] = e > 0f ? s_treeSum[b] / e : 0f;
                s_behind[b] = s_rays[b] > 0 ? 1f - s_solid[b] / s_rays[b] : 1f; // what gets past the near things
                s_rays[b] = 0;
                s_solid[b] = s_energy[b] = s_at[b] = s_softSum[b] = s_treeSum[b] = 0f;
            }
            s_open = 1f - Mathf.Clamp01(enclosure);
            WorldGenerator world = WorldGenerator.instance;
            if (Plugin.RoomReverb.Value && world != null && s_looking == null &&
                (world != s_world || (from - s_farFrom).sqrMagnitude > Refar * Refar))
            {
                s_world = world; s_farFrom = from;
                // Valheim's own terrain thread reads heights the same way
                s_looking = Task.Run(() => Hills(world, from));
            }
            Combine();
        }

        // The echoes as they should be: near in the first eight, hills in the second.
        private static void Combine()
        {
            float each = s_open / Mathf.Sqrt(Bands); // all round at once, together as loud as one
            for (int b = 0; b < Bands; b++)
            {
                Tap(b, each * Mathf.Sqrt(s_near[b]), s_nearAt[b], s_soft[b], s_tree[b]);
                Tap(Bands + b, each * s_behind[b] * s_far[b] * Mathf.Sqrt(1f - SoilAlpha), s_farAt[b], 1f, 0f);
            }
        }

        private static void Tap(int i, float gain, float distance, float soft, float tree)
        {
            s_goal[i] = gain;
            if (gain <= 0f) return; // fading out where it was
            float there = 2f * distance;
            float lost = Air4k * there + SoftTop * soft; // dB at 4 kHz: a one-pole low-pass losing that much
            s_delay[i] = there / Doppler.Speed;
            s_low[i] = Mathf.Clamp(4000f / Mathf.Sqrt(Mathf.Max(.001f, Mathf.Pow(10f, lost / 10f) - 1f)), 20f, 20000f);
            s_high[i] = TrunkCut * tree;
        }

        // Land standing above your ears, past where the rays end: how much of the level band it fills,
        // weaker by 6 dB each doubling of the distance.
        private static (float[], float[]) Hills(WorldGenerator world, Vector3 from)
        {
            float[] far = new float[Bands], farAt = new float[Bands];
            float fills = Mathf.Asin(Level);
            for (int b = 0; b < Bands; b++)
            {
                float a = (b + .5f) * 2f * Mathf.PI / Bands, x = Mathf.Cos(a), z = Mathf.Sin(a), d = Room.MaxDistance;
                for (int r = 0; r < Rings; r++)
                {
                    d *= 1.5f;
                    float rise = world.GetHeight(from.x + x * d, from.z + z * d) - from.y;
                    float found = Mathf.Clamp01(Mathf.Atan2(rise, d) / fills) * (Room.MaxDistance / d);
                    if (found > far[b]) { far[b] = found; farAt[b] = d; }
                }
            }
            return (far, farAt);
        }

        // Every frame: ease toward the last survey, turn with the camera, and tell the mixer only when
        // something has changed enough to hear.
        internal static void Step(bool on, float ease)
        {
            if (s_looking != null && s_looking.IsCompleted)
            {
                if (s_looking.Status == TaskStatus.RanToCompletion) { (s_far, s_farAt) = s_looking.Result; Combine(); }
                s_looking = null;
            }
            if (!on)
            {
                if (!s_on) return;
                s_on = false;
                System.Array.Clear(s_gain, 0, Taps);
                NativeAudio.SetEcho(false, null);
                return;
            }
            Vector3 right = Hearing.Camera != null ? Hearing.Camera.right : Vector3.right;
            float strength = Mathf.Clamp01(Plugin.ReverbStrength.Value);
            bool changed = !s_on;
            for (int i = 0; i < Taps; i++)
            {
                s_gain[i] = Mathf.Lerp(s_gain[i], s_goal[i], ease);
                if (Mathf.Abs(s_gain[i] - s_goal[i]) < .002f) s_gain[i] = s_goal[i];
                float a = (i % Bands + .5f) * 2f * Mathf.PI / Bands;
                int k = i * 5;
                s_send[k] = s_delay[i]; s_send[k + 1] = s_gain[i] * strength;
                s_send[k + 2] = s_low[i]; s_send[k + 3] = s_high[i];
                s_send[k + 4] = Mathf.Cos(a) * right.x + Mathf.Sin(a) * right.z;
                changed |= s_send[k + 1] != s_sent[k + 1] && (Mathf.Abs(s_send[k + 1] - s_sent[k + 1]) > .002f || s_gain[i] == s_goal[i]);
                if (s_send[k + 1] <= 0f) continue;
                changed |= Mathf.Abs(s_send[k] - s_sent[k]) > .01f || Mathf.Abs(s_send[k + 4] - s_sent[k + 4]) > .05f ||
                           Mathf.Abs(s_send[k + 2] - s_sent[k + 2]) > .1f * s_sent[k + 2] || s_send[k + 3] != s_sent[k + 3];
            }
            if (!changed) return;
            s_on = true;
            System.Array.Copy(s_send, s_sent, s_send.Length);
            NativeAudio.SetEcho(true, s_send);
        }
    }
}
