using System.Threading.Tasks;
using UnityEngine;

namespace WiresAcoustics
{
    // Valheim echoes every sound effect the same everywhere. While Room reverb is on, those two tails are
    // your surroundings' instead: as loud as there is something to throw sound back, and as late as it is
    // far. Deliberately rough, a band of the compass at a time: near things from the room's survey (rock,
    // trees, buildings), hills beyond its reach from the terrain's height. Open ground and sea have none,
    // and indoors it's the room's reverb.
    internal static class Echo
    {
        private const int Bands = 8, Rings = 5;
        private const float Level = .35f;           // the survey's level rays, as for its roof: within 20 degrees
        private const float Refar = 8f;             // hills don't move: looked at again this far on
        private static readonly float[] s_near = new float[Bands], s_nearAt = new float[Bands];
        private static readonly float[] s_hit = new float[Bands], s_hitAt = new float[Bands];
        private static readonly int[] s_rays = new int[Bands];
        private static float[] s_far = new float[Bands], s_farAt = new float[Bands];
        private static Task<(float[], float[])> s_looking; // the hills, on a worker
        private static WorldGenerator s_world;
        private static Vector3 s_farFrom;
        private static bool s_on;
        private static float s_open, s_amount, s_delay, s_to, s_toDelay;

        // A ray of the room's survey: how much of it was thrown back (0 to 1), and from how far.
        internal static void Ray(Vector3 dir, float solid, float distance)
        {
            if (Mathf.Abs(dir.y) > Level) return;
            int b = (int)((Mathf.Atan2(dir.z, dir.x) / (2f * Mathf.PI) + 1f) * Bands) % Bands;
            s_rays[b]++; s_hit[b] += solid; s_hitAt[b] += solid * distance;
        }

        // The survey is in: keep its bands, and look at the hills again if they're from somewhere else.
        internal static void Measured(Vector3 from, float enclosure)
        {
            for (int b = 0; b < Bands; b++)
            {
                s_near[b] = s_rays[b] > 0 ? s_hit[b] / s_rays[b] : 0f;
                s_nearAt[b] = s_hit[b] > 0f ? s_hitAt[b] / s_hit[b] : 0f;
                s_rays[b] = 0; s_hit[b] = s_hitAt[b] = 0f;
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

        private static void Combine()
        {
            float sum = 0f, at = 0f;
            for (int b = 0; b < Bands; b++)
            {
                float beyond = (1f - s_near[b]) * s_far[b], amount = s_near[b] + beyond;
                if (amount <= 0f) continue;
                float distance = (s_near[b] * s_nearAt[b] + beyond * s_farAt[b]) / amount;
                sum += amount * amount; at += amount * amount * distance;
            }
            s_to = Mathf.Sqrt(sum / Bands) * s_open;
            if (sum > 0f) s_toDelay = 2f * (at / sum) / Doppler.Speed;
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

        // Every frame: ease toward the last survey, and tell the mixer only when it changes.
        internal static void Step(bool on, float ease)
        {
            if (s_looking != null && s_looking.IsCompleted)
            {
                if (s_looking.Status == TaskStatus.RanToCompletion) { (s_far, s_farAt) = s_looking.Result; Combine(); }
                s_looking = null;
            }
            float amount = on ? Mathf.Lerp(s_amount, s_to, ease) : 0f;
            if (on && Mathf.Abs(amount - s_to) < .005f) amount = s_to;
            float delay = Mathf.Abs(s_toDelay - s_delay) > .02f || s_amount <= 0f ? s_toDelay : s_delay;
            if (on == s_on && amount == s_amount && delay == s_delay) return;
            s_on = on; s_amount = amount; s_delay = delay;
            float level = amount * Mathf.Clamp01(Plugin.ReverbStrength.Value);
            NativeAudio.SetGameEcho(on, level > .0001f ? 2000f * Mathf.Log10(level) : -10000f, delay);
        }
    }
}
