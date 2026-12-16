using System;
using UnityEngine;

namespace WiresAcoustics
{
    // The air where you are. Valheim has no thermometer, so every number here is an estimate of
    // what each biome would be like on average, started from the climate normals of a real place
    // (Dallol, Szeged, Bergen, Torshavn, Oulu, Sodankyla, Zugspitze, Ny-Alesund) and set by the author.
    //                  day / night   humidity   dungeon
    //   Meadows        19.5 / 10.5     76%        8.5   (and the sea)
    //   Black Forest   13   /  6       82%        3
    //   Swamp          11   /  3.5     83%        0.5
    //   Mountains      -7.5 / -12.5    69%       -3.5
    //   Plains         29   / 15.5     66%        8.5
    //   Mistlands      12   /  8       94%        7
    //   Ashlands       45.5 / 32       43%       49
    //   Deep North    -16.5 / -31      71%       -4.5
    //   Ocean          16   / 13       88%   (beside the Deep North -4 / -8, 90%)
    // The biomes around you blend over 150 m, the sea included, as a smooth gradient (Sample).
    // The humidity is the day's mean; the dew point stays about where it is through the day, so
    // the air gets drier as it warms and damper as it cools. Rain, mist and dungeons are
    // saturated. The temperature and humidity set how the air swallows highs (Filter), the
    // temperature the speed of sound (Doppler, travel time) and, with the hour and sky, whether
    // sound bends down to you or up over you.
    internal static class Climate
    {
        // Dallol's July record (49.0) over its mean daily maximum (45.6).
        private const float HeatStorm = 3.4f;
        // How fast the humidity follows (a percent a second), so rain starting isn't a jump.
        private const float HumidityPerSecond = 4f;
        // How much a clear night (inversion) or a high sun (lapse) bends sound, as the wind that
        // would bend it as much: Nord2000's profile coefficient +-0.4 m/s, over 10 m of height.
        private const float Bending = 2.4f;
        // Wind from which the air near the ground is mixed and doesn't bend with temperature
        // (Pasquill's stability classes).
        private const float Mixed = 6f;
        // How much of the weather outside gets into a dungeon.
        private const float CaveFollowsWeather = .1f;
        private const float GlidePerSecond = 2f, Underground = 3000f;

        internal static float Temperature { get; private set; } = 16f;
        internal static float Humidity { get; private set; } = 76f;
        // Metres a second of "wind from the sound to you" the temperature profile is worth.
        internal static float ThermalWind { get; private set; }

        private static float s_at = -1f;
        private static bool s_under;
        private static float s_dayMean;
        // How sheltered you are (Room's survey) and how much a metre of the air where you are
        // absorbs, next to a metre of the open air's. Redone only when one of them changes.
        private static float s_cover;
        private static float s_ratio = 1f;
        private static int s_ratioKey = int.MinValue;
        // A living room with a fire in it: 20 C is what a room is kept at.
        private const float HeatedRoom = 20f;

        internal static void Step()
        {
            EnvMan env = EnvMan.instance;
            if (env == null) return;
            EnvSetup weather = env.GetCurrentEnvironment();
            string name = weather != null ? weather.m_name : "";
            bool wet = weather != null && weather.m_isWet;
            float hour = env.GetDayFraction() * 24f;
            bool under = Hearing.At.y > Underground;
            float closed = under ? 1f : Mathf.Clamp01(Room.Closed);

            Sample(env, out Heightmap.Biome biome, out float high, out float low, out float mean);
            // the open air first: caves take a little of it too
            float open = AtHour(high, low, hour);
            if (biome == Heightmap.Biome.AshLands &&
                (Has(name, "storm") || Has(name, "meteor") || Has(name, "cinder"))) open += HeatStorm;
            // a blizzard: one day's swing colder
            else if (Has(name, "snowstorm") || name == "Moder") open -= high - low;
            float dayMean = (high + low) * .5f;
            float openRh = HumidityAt(mean, dayMean, open);
            if (wet) open = WetBulb(open, openRh);
            bool saturated = wet || Has(name, "mist");
            if (saturated) openRh = 100f;
            float air, rh;
            if (under)
            {
                air = Mathf.Lerp(CaveTemperature(biome), open, CaveFollowsWeather);
                rh = Mathf.Lerp(100f, openRh, CaveFollowsWeather);
            }
            else
            {
                // the open air; what a shelter or a heated room does to it is per path (PathLength)
                air = open;
                rh = openRh;
            }

            float now = Time.time;
            Temperature = s_at < 0f || under != s_under ? air :
                Mathf.MoveTowards(Temperature, air, GlidePerSecond * (now - s_at));
            Humidity = s_at < 0f || under != s_under ? rh :
                Mathf.MoveTowards(Humidity, rh, HumidityPerSecond * (now - s_at));
            s_at = now;
            s_under = under;
            s_dayMean = dayMean;

            float thermal = 0f;
            if (!wet && !Has(name, "snow") && !Has(name, "storm"))
            {
                // 1 at noon, 0 at six
                float sun = Mathf.Cos((hour - 12f) / 12f * Mathf.PI);
                // the night's inversion sets in from an hour before sunset till an hour after sunrise
                float night = Mathf.Clamp01(Mathf.Abs(hour - 12f) - 4.5f);
                // snow sends the sun back: no warm ground, no lapse by day
                bool snow = biome == Heightmap.Biome.Mountain || biome == Heightmap.Biome.DeepNorth;
                float day = snow ? 0f : -Bending * Mathf.Max(0f, sun);
                // the sun warms no water within a day: over the sea the night's inversion stays
                day = Mathf.Lerp(day, Bending, s_sea);
                thermal = Mathf.Lerp(day, Bending, night) *
                    Mathf.Clamp01(1f - env.GetWindIntensity() * 12f / Mixed) * (1f - closed);
            }
            ThermalWind = thermal;

            s_cover = closed;
            bool heated = HeatedAt(Hearing.At);
            int ratioKey = ((Mathf.RoundToInt(Temperature) + 100) * 128 + Mathf.RoundToInt(Humidity)) * 64 +
                Mathf.RoundToInt(closed * 20f) * 2 + (heated ? 1 : 0);
            if (ratioKey != s_ratioKey)
            {
                s_ratioKey = ratioKey;
                SpaceAir(closed, heated, out float insideT, out float insideRh);
                s_ratio = AcousticFilter.AirRatio(insideT, insideRh, Temperature, Humidity);
            }

            AcousticFilter.SetAirWeather(Mathf.RoundToInt(Temperature), Mathf.RoundToInt(Humidity));
            Doppler.Speed = 331.3f * Mathf.Sqrt(1f + Temperature / 273.15f);
        }

        // The air in the space you are in: the open air, kept from its day's swing by shelter, brought
        // toward a room's temperature by a heat area, the shelter deciding how much. The water in the
        // air stays what it was, so its humidity follows from the temperature (Magnus).
        private static void SpaceAir(float cover, bool heated, out float t, out float rh)
        {
            t = Temperature;
            if (!s_under) t = Mathf.Lerp(t, s_dayMean, cover);
            if (heated) t = Mathf.Lerp(t, HeatedRoom, cover);
            rh = Mathf.Clamp(Humidity * Saturation(Temperature) / Saturation(t), 5f, 100f);
        }

        // Valheim's own heat areas (fires, hearths), a handful: whether one covers the point.
        private static bool HeatedAt(Vector3 p)
        {
            var areas = EffectArea.GetAllAreas();
            for (int i = 0; i < areas.Count; i++)
            {
                EffectArea a = areas[i];
                if (a == null || (a.m_type & EffectArea.Type.Heat) == 0) continue;
                if ((a.transform.position - p).sqrMagnitude > 900f) continue;
                Collider c = a.GetComponent<Collider>();
                if (c != null && c.bounds.Contains(p)) return true;
            }
            return false;
        }

        // How long a path is as the open air's table counts it. A rough estimate: the stretch inside
        // the space you are in has its own air. A sound with no wall between you and it is in that
        // space, so the whole path has it; behind a wall only the stretch next to you does (as far
        // as the walls around you, Room.Reach, and no further than the path).
        internal static float PathLength(float distance, bool sameSpace)
        {
            float inside = s_cover * (sameSpace ? distance : Mathf.Min(Room.Reach, distance));
            return distance - inside + inside * s_ratio;
        }

        internal static void Reset() { s_at = -1f; s_ratioKey = int.MinValue; s_cover = 0f; s_ratio = 1f;ThermalWind = 0f; s_sampledAt = new Vector3(float.MaxValue, 0f, 0f); }

        private static bool Has(string name, string part) =>
            name.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        // How far one biome's air blends into the next one's, the sea being a biome like the others.
        private const float Rollover = 150f;
        // The open sea (estimates: Valheim's sea is cold and misty, with a small day and night swing),
        // and the Deep North's, which Valheim marks out (water close to freezing, -1.9 C for sea
        // water, with the cold air above it). The Ashlands' water counts as Ashlands: nothing here
        // tells it from the land.
        private const float OceanHigh = 16f, OceanLow = 13f, OceanHumidity = 88f;
        private const float ArcticHigh = -4f, ArcticLow = -8f, ArcticHumidity = 90f;
        private const int Rings = 8, Spokes = 8;
        private static Vector3 s_sampledAt = new Vector3(float.MaxValue, 0f, 0f);
        private static Heightmap.Biome s_biome = Heightmap.Biome.Meadows;
        private static float s_high, s_low, s_mean;
        // how much of the air around you is over the open sea, the Deep North's aside
        private static float s_sea;

        // 1 where you stand, down to 0 at the rollover, as smooth as a cosine.
        private static float Falloff(float distance) =>
            distance >= Rollover ? 0f : .5f * (1f + Mathf.Cos(Mathf.PI * distance / Rollover));

        // Valheim keeps the biome of every 12 m square of the world; rings of them around you say
        // which biomes are close and how much of each. Redone when you've moved half a square.
        private static void Sample(EnvMan env, out Heightmap.Biome biome, out float high, out float low, out float mean)
        {
            WorldGenerator world = WorldGenerator.instance;
            Vector3 at = Hearing.At;
            if (world == null)
            {
                biome = env.GetCurrentBiome();
                s_sea = 0f;
                Normals(biome, out high, out low, out mean);
                return;
            }
            float dx = at.x - s_sampledAt.x, dz = at.z - s_sampledAt.z;
            if (dx * dx + dz * dz >= 36f)
            {
                s_sampledAt = at;
                Heightmap.Biome centre = world.GetBiomeSector(at, true).Biome;
                float weight = 0f, sumHigh = 0f, sumLow = 0f, sumMean = 0f, sumSea = 0f;
                for (int ring = 0; ring <= Rings; ring++)
                {
                    float distance = Rollover * ring / Rings;
                    int count = ring == 0 ? 1 : Spokes;
                    float w = Falloff(distance);
                    for (int spoke = 0; spoke < count; spoke++)
                    {
                        // every other ring turned half a step, so the spokes don't line up
                        float angle = (spoke + (ring & 1) * .5f) * Mathf.PI * 2f / Spokes;
                        Vector3 p = at + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * distance;
                        Heightmap.Biome b = ring == 0 ? centre : world.GetBiomeSector(p, true).Biome;
                        float h, l, m;
                        if (b == Heightmap.Biome.Ocean)
                        {
                            if (WorldGenerator.IsDeepnorth(p.x, p.z)) { h = ArcticHigh; l = ArcticLow; m = ArcticHumidity; }
                            else { h = OceanHigh; l = OceanLow; m = OceanHumidity; sumSea += w; }
                        }
                        else Normals(b, out h, out l, out m);
                        weight += w; sumHigh += h * w; sumLow += l * w; sumMean += m * w;
                    }
                }
                // at sea the last land biome stays, except the Deep North's sea (ice and snow, no lapse)
                s_biome = centre != Heightmap.Biome.Ocean ? centre :
                    WorldGenerator.IsDeepnorth(at.x, at.z) ? Heightmap.Biome.DeepNorth : s_biome;
                s_high = sumHigh / weight; s_low = sumLow / weight; s_mean = sumMean / weight;
                s_sea = sumSea / weight;
            }
            biome = s_biome; high = s_high; low = s_low; mean = s_mean;
        }

        private static void Normals(Heightmap.Biome biome, out float high, out float low, out float humidity)
        {
            switch (biome)
            {
                case Heightmap.Biome.AshLands: high = 45.5f; low = 32f; humidity = 43f; return;
                case Heightmap.Biome.Plains: high = 29f; low = 15.5f; humidity = 66f; return;
                case Heightmap.Biome.Mistlands: high = 12f; low = 8f; humidity = 94f; return;
                case Heightmap.Biome.BlackForest: high = 13f; low = 6f; humidity = 82f; return;
                case Heightmap.Biome.Swamp: high = 11f; low = 3.5f; humidity = 83f; return;
                case Heightmap.Biome.Mountain: high = -7.5f; low = -12.5f; humidity = 69f; return;
                case Heightmap.Biome.DeepNorth: high = -16.5f; low = -31f; humidity = 71f; return;
                default: high = 19.5f; low = 10.5f; humidity = 76f; return;
            }
        }

        // The humidity at another temperature with the same dew point (Magnus formula).
        private static float HumidityAt(float humidity, float atMean, float atNow)
        {
            float vapour = humidity * Saturation(atMean);
            return Mathf.Clamp(vapour / Saturation(atNow), 5f, 100f);
        }

        private static float Saturation(float t) => Mathf.Exp(17.62f * t / (243.12f + t));

        // What a dungeon is like when the weather outside doesn't reach it.
        private static float CaveTemperature(Heightmap.Biome biome)
        {
            switch (biome)
            {
                case Heightmap.Biome.AshLands: return 49f;
                case Heightmap.Biome.BlackForest: return 3f;
                case Heightmap.Biome.Swamp: return .5f;
                case Heightmap.Biome.Mountain: return -3.5f;
                case Heightmap.Biome.DeepNorth: return -4.5f;
                case Heightmap.Biome.Mistlands: return 7f;
                case Heightmap.Biome.Plains: return 8.5f;
                default: return 8.5f;
            }
        }

        // Coldest at sunrise, warmest at two in the afternoon, a half cosine each way.
        private static float AtHour(float high, float low, float hour)
        {
            float warming = hour >= 6f && hour <= 14f ? (hour - 6f) / 8f :
                1f - ((hour + 24f - 14f) % 24f) / 16f;
            return low + (high - low) * .5f * (1f - Mathf.Cos(Mathf.PI * warming));
        }

        // Rain cools the air toward its wet-bulb temperature (Stull 2011).
        // It takes the air as it was before the rain, at the humidity it had.
        private static float WetBulb(float t, float h)
        {
            h = Mathf.Clamp(h, 5f, 99f);
            return t * Mathf.Atan(.151977f * Mathf.Sqrt(h + 8.313659f)) + Mathf.Atan(t + h) -
                Mathf.Atan(h - 1.676331f) +
                .00391838f * Mathf.Pow(h, 1.5f) * Mathf.Atan(.023101f * h) - 4.686035f;
        }
    }
}
