using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Cached shadow maps sized by what they cover on screen, as game engines size theirs: a map
    // needs about as many texels across a cube face as the light's reach is wide on screen in
    // pixels (a face sees the reach over 90 degrees, its width at the edge of the reach). So each
    // light gets the smallest of four sizes (double the full size, the full size, half, quarter)
    // that covers that. Measured from its distance alone, as if in view, so turning round never
    // shows a map being swapped.
    //
    // A light's reach caps it too, so shadows come out about as sharp from one light to the next:
    // a map's texels spread with distance, so a light reaching twice as far wants twice the size.
    //
    // Maps of one size share a cube array (a pool) that grows as needed, within the memory left for
    // them. A light that needs a different size renders into a new cube while its old map stays on
    // screen, then switches over, the old cube freed. A light only gets smaller when there isn't
    // memory for another light's bigger map (smaller doesn't save anything otherwise).
    //
    // Needs the lighting shader that reads these pools (it declares _WireTieredShader) and native depth;
    // otherwise the near/far arrays stay as before.
    internal sealed partial class ShadowCache
    {
        internal static Shader LightingShader;
        internal const int TierCount = 4;
        private const int FullTier = 1; // the size of a light of common reach, and of moving maps
        // The reach that gets the full size: the median of Valheim's fire prefabs (campfire,
        // braziers, most torches).
        private const float CommonReach = 10f;
        private bool _tiered;
        private readonly RenderTexture[] _pool = new RenderTexture[TierCount];
        private readonly List<bool>[] _poolUsed = { new List<bool>(), new List<bool>(), new List<bool>(), new List<bool>() };
        private readonly float[] _mapTier = new float[MaxSlots];
        private readonly float[] _mapCube = new float[MaxSlots];
        private long _poolBudget;
        private bool _compactRequested;
        private static readonly int[] TierIds =
        {
            Shader.PropertyToID("_WireTier0"), Shader.PropertyToID("_WireTier1"),
            Shader.PropertyToID("_WireTier2"), Shader.PropertyToID("_WireTier3")
        };
        private static readonly int MapTierId = Shader.PropertyToID("_WireMapTier");
        private static readonly int MapCubeId = Shader.PropertyToID("_WireMapCube");
        private static readonly int TierResId = Shader.PropertyToID("_WireTierRes");
        private static readonly int TieredId = Shader.PropertyToID("_WireTiered");

        private int TierRes(int tier) => Mathf.Max(1, (_resolution << FullTier) >> tier);
        private long CubeBytes(int tier) { long r = TierRes(tier); return 6L * r * r * 2; } // 16-bit depth

        private bool _tiersFailed; // couldn't make the pools once: the game's own shadows from then on
        private bool WantTiered() =>
            !_tiersFailed && LightingShader != null && LightingShader.FindPropertyIndex("_WireTieredShader") >= 0;

        // From EnsureResources.
        private bool SetUpTiers(long budget)
        {
            ReleaseTiers();
            _poolBudget = budget;
            for (int k = 0; k < TierCount; k++)
            {
                // one cube to start with, so every pool is bound
                _poolUsed[k].Clear();
                if (!GrowPool(k, 1, true)) return false;
            }
            for (int s = 0; s < MaxSlots; s++) { _mapTier[s] = -1f; _mapCube[s] = -1f; }
            Shader.SetGlobalVector(TierResId, new Vector4(TierRes(0), TierRes(1), TierRes(2), TierRes(3)));
            Shader.SetGlobalFloat(TieredId, 1f);
            if (!MakeOnePassFaces()) return false;
            Plugin.Log.LogInfo("Shadow maps sized by screen: " + TierRes(0) + "/" + TierRes(1) + "/" + TierRes(2) + "/" + TierRes(3) +
                " px, up to " + (_poolBudget >> 20) + " MB for them.");
            return true;
        }

        private void ReleaseTiers()
        {
            ReleaseOnePassFaces();
            DropAllKept();
            for (int k = 0; k < TierCount; k++)
            {
                if (_pool[k] != null) { _pool[k].Release(); Destroy(_pool[k]); _pool[k] = null; }
                _poolUsed[k].Clear();
            }
            for (int s = 0; s < MaxSlots; s++) { _mapTier[s] = -1f; _mapCube[s] = -1f; }
            Shader.SetGlobalFloat(TieredId, 0f);
        }

        private long PoolBytes()
        {
            long sum = 0;
            for (int k = 0; k < TierCount; k++) sum += _poolUsed[k].Count * CubeBytes(k);
            return sum;
        }

        // Grows a pool to hold `cubes`, keeping the cubes in use. False if over the memory left.
        private bool GrowPool(int tier, int cubes, bool force = false)
        {
            int old = _poolUsed[tier].Count;
            if (cubes <= old) return true;
            // The budget as it is now: the game's own use of memory moves (a new area's textures).
            if (!force) _poolBudget = System.Math.Max(0L, MapBudget(_heldFixed + PoolBytes()) - _heldFixed);
            // While it grows the old texture stays until the copy is done, so for a moment both
            // exist: the whole new pool counts on top of everything held now.
            if (!force && PoolBytes() + cubes * CubeBytes(tier) > _poolBudget)
            {
                _compactRequested = true;
                return false;
            }
            // Room to spare, not one cube at a time: every growth is a new texture and a copy of every
            // map in it, a hitch on the frame it happens (walking about grew a pool by one cube a
            // dozen times in a row). A quarter more, at least 4, as far as the budget allows.
            int roomy = Mathf.Max(cubes, old + Mathf.Max(4, old / 4));
            if (force || PoolBytes() + roomy * CubeBytes(tier) <= _poolBudget) cubes = roomy;
            int r = TierRes(tier);
            var next = new RenderTexture(r, r, NativeDepthBits, RenderTextureFormat.Shadowmap)
            {
                dimension = TextureDimension.CubeArray, volumeDepth = 6 * cubes,
                useMipMap = false, filterMode = FilterMode.Bilinear, name = "WireShadowPool" + r
            };
            if (!next.Create()) { next.Release(); Destroy(next); return false; }
            RenderTexture prev = _pool[tier];
            if (prev != null)
            {
                for (int c = 0; c < old; c++)
                    if (_poolUsed[tier][c])
                        for (int f = 0; f < 6; f++)
                            Graphics.CopyTexture(prev, c * 6 + f, 0, next, c * 6 + f, 0);
                prev.Release(); Destroy(prev);
            }
            _pool[tier] = next;
            while (_poolUsed[tier].Count < cubes) _poolUsed[tier].Add(false);
            Shader.SetGlobalTexture(TierIds[tier], next);
            return true;
        }

        // After each reassignment: each pool grown once to hold every map waiting to be rendered
        // into it, not doubled again and again as they come (each growth is a new texture and a
        // copy of every map in it; arriving at a base that was several in a few seconds).
        private readonly int[] _waiting = new int[TierCount];
        private readonly bool[] _refresh = new bool[TierCount];
        private void SizePoolsForWaiting()
        {
            System.Array.Clear(_waiting, 0, TierCount);
            System.Array.Clear(_refresh, 0, TierCount);
            foreach (Tracked t in _slots)
                if (t != null && t.Light != null && t.Dirty && t.RenderCube < 0)
                {
                    int tier = Mathf.Clamp(t.WantTier, 0, TierCount - 1);
                    // Serial same-tier refreshes can reuse the cube returned by the last map.
                    if (t.Ready && t.Slot >= 0 && _mapTier[t.Slot] == tier)
                        _refresh[tier] = true;
                    else _waiting[tier]++;
                }
            for (int k = 0; k < TierCount; k++) if (_refresh[k]) _waiting[k]++;
            for (int k = 0; k < TierCount; k++)
            {
                if (_waiting[k] == 0) continue;
                int used = 0;
                foreach (bool u in _poolUsed[k]) if (u) used++;
                int need = used + _waiting[k];
                if (need > _poolUsed[k].Count) GrowPool(k, need); // over the budget: AllocCube falls back as before
            }
        }

        // From the 1 s reassignment, with nothing rendering: a pool at least a quarter empty is made
        // again at the size it uses, its maps packed together (copied on the GPU) and everything
        // pointing at them (the lights using them) moved along. Re-renders go into new cubes
        // while the old ones stay on screen, so a burst of them (arriving at a base, a setting
        // changed) grows the pools far past what they hold once it's over.
        private void CompactPools()
        {
            foreach (Tracked t in _slots)
                if (t != null && (t.Face >= 0 || t.RenderCube >= 0))
                    return;
            // Keep allocated capacity until actual memory pressure requires packing.
            if (!_compactRequested)
            {
                bool reclaimable = false;
                for (int k = 0; k < TierCount; k++)
                {
                    int n = _poolUsed[k].Count, u = 0;
                    foreach (bool used in _poolUsed[k]) if (used) u++;
                    if (n - Mathf.Max(1, u + Mathf.Max(2, u / 8)) >= Mathf.Max(1, n / 4))
                    { reclaimable = true; break; }
                }
                if (!reclaimable) return;
                _poolBudget = System.Math.Max(0L, MapBudget(_heldFixed + PoolBytes()) - _heldFixed);
                if (PoolBytes() <= _poolBudget) return;
            }
            _compactRequested = false;
            bool packed = false;
            for (int k = 0; k < TierCount; k++)
            {
                List<bool> used = _poolUsed[k];
                int n = used.Count, u = 0;
                foreach (bool b in used) if (b) u++;
                // packed once a quarter of it is empty (as before the headroom), to what it uses plus
                // an eighth (at least 2) to spare: packing to the exact size made the next re-render
                // grow it again, and waiting for half empty let a pool sit at twice what it held
                int size = Mathf.Max(1, u + Mathf.Max(2, u / 8));
                if (n - size < Mathf.Max(1, n / 4)) continue;
                int r = TierRes(k);
                var next = new RenderTexture(r, r, NativeDepthBits, RenderTextureFormat.Shadowmap)
                {
                    dimension = TextureDimension.CubeArray, volumeDepth = 6 * size,
                    useMipMap = false, filterMode = FilterMode.Bilinear, name = "WireShadowPool" + r
                };
                if (!next.Create()) { next.Release(); Destroy(next); continue; }
                // old cube -> new cube
                int[] moved = new int[n];
                int at = 0;
                for (int c = 0; c < n; c++)
                {
                    moved[c] = -1;
                    if (!used[c]) continue;
                    for (int f = 0; f < 6; f++)
                        Graphics.CopyTexture(_pool[k], c * 6 + f, 0, next, at * 6 + f, 0);
                    moved[c] = at++;
                }
                _pool[k].Release(); Destroy(_pool[k]);
                _pool[k] = next;
                used.Clear();
                for (int c = 0; c < size; c++) used.Add(c < u);
                Shader.SetGlobalTexture(TierIds[k], next);
                for (int sl = 0; sl < MaxSlots; sl++)
                    if ((int)_mapTier[sl] == k && _mapCube[sl] >= 0f) _mapCube[sl] = moved[(int)_mapCube[sl]];
                foreach (Tracked t in _kept)
                    if (t.KeptTier == k && t.KeptCube >= 0) t.KeptCube = moved[t.KeptCube];
                packed = true;
            }
            if (packed) UploadTierMaps();
        }

        private int AllocCube(int tier)
        {
            List<bool> used = _poolUsed[tier];
            for (int c = 0; c < used.Count; c++)
                if (!used[c]) { used[c] = true; return c; }
            // a kept map's cube before more memory: kept maps only use room the pool has anyway
            int kept = TakeKeptCube(tier);
            if (kept >= 0) return kept;
            // one more, not double: a pool grown ahead of a burst (SizePoolsForWaiting) rarely
            // needs this, and doubling left it twice the size it needed (1.8 GB) for the session
            int n = used.Count;
            if (GrowPool(tier, n + 1))
            {
                used[n] = true;
                return n;
            }
            return -1;
        }

        private void FreeCube(int tier, int cube)
        {
            if (tier < 0 || tier >= TierCount || cube < 0 || cube >= _poolUsed[tier].Count) return;
            _poolUsed[tier][cube] = false;
        }

        // The size a light's map needs: its reach's width on screen in pixels.
        private int WantTier(Tracked t, Camera cam)
        {
            if (t.Light == null) return FullTier;
            float range = Range(t);
            // the size whose texels come nearest a common light's (halfway between sizes: x 1.41)
            int sized = Mathf.Clamp(FullTier - Mathf.RoundToInt(Mathf.Log(Mathf.Max(.1f, range) / CommonReach, 2f)), 0, TierCount - 1);
            if (cam == null) return sized;
            Vector3 lp = t.Light.transform.position;
            float dist = Vector3.Distance(lp, cam.transform.position);
            if (dist <= range) return sized; // inside its reach: its shadows can fill the screen
            // One map texel no bigger than one screen pixel where its shadows come nearest the
            // camera: at the edge of its reach (a texel there is range x 2 / size wide, a pixel
            // at that distance (dist - range) x 2 tan(fov/2) / screen height). Measured from the
            // light's centre it came out a size too small for shadows between you and the light.
            // Out of view it's sized as if you looked at it, so turning round doesn't show a
            // small map being swapped for a bigger one.
            float px = range * cam.pixelHeight / ((dist - range) * Mathf.Tan(cam.fieldOfView * .5f * Mathf.Deg2Rad));
            int tier = sized;
            while (tier < TierCount - 1 && TierRes(tier + 1) >= px) tier++;
            return tier;
        }

        // A render starting: a new cube of the size it wants (or the next smaller one with room).
        // -1: none free and no memory to grow.
        private bool StartTierRender(Tracked t)
        {
            for (int k = Mathf.Clamp(t.WantTier, 0, TierCount - 1); k < TierCount; k++)
            {
                int c = AllocCube(k);
                if (c < 0)
                {
                    if (k == t.WantTier) ShrinkOversized(); // make room over the next renders
                    continue;
                }
                if (k > t.WantTier) Squeeze(); // had to take a smaller size: the memory is full
                t.RenderTier = k;
                t.RenderCube = c;
                t.RenderRange = Mathf.Max(1f, Range(t));
                return true;
            }
            return false;
        }

        // Memory full and the maps still don't all fit: every light is sized one step smaller
        // than it wants (the least that gets them all in, not none at all). Released again when
        // there is room to spare (Relax), a step at a time.
        private int _squeeze;
        private float _squeezeAt;
        private void Squeeze()
        {
            if (_squeeze >= TierCount - 1 || Time.time - _squeezeAt < 5f) return;
            _squeeze++;
            _squeezeAt = Time.time;
            Plugin.Log.LogInfo("Shadow map memory is full: lights' maps sized " + _squeeze + " step(s) smaller than they want.");
        }

        // From the 1 s reassignment: with the budget well clear of what's held, one step back.
        private void Relax()
        {
            if (_squeeze == 0 || Time.time - _squeezeAt < 30f) return;
            long budget = System.Math.Max(0L, MapBudget(_heldFixed + PoolBytes()) - _heldFixed);
            if (PoolBytes() + PoolBytes() / 2 > budget) return; // needs a half again of room
            _squeeze--;
            _squeezeAt = Time.time;
        }

        // Out of memory for a map: lights holding bigger maps than they need re-render smaller.
        private void ShrinkOversized()
        {
            foreach (Tracked o in _slots)
                if (o != null && o.Ready && !o.Dirty && o.Face < 0 && o.Slot >= 0 &&
                    _mapTier[o.Slot] >= 0f && (int)_mapTier[o.Slot] < o.WantTier)
                {
                    o.Dirty = true;
                    o.DirtyAt = Time.time;
                }
        }

        // Each finished render: the new cube on screen, the old one freed.
        private void PublishTierMap(Tracked t)
        {
            int sl = t.Slot;
            if (sl < 0 || t.RenderCube < 0) return;
            if (_mapTier[sl] >= 0f) FreeCube((int)_mapTier[sl], (int)_mapCube[sl]);
            _mapTier[sl] = t.RenderTier;
            _mapCube[sl] = t.RenderCube;
            t.NativeCacheRange = t.RenderRange;
            t.CacheCenter = t.Center;
            t.RenderCube = -1;
        }

        private void DropTierRender(Tracked t)
        {
            if (t.RenderCube >= 0) FreeCube(t.RenderTier, t.RenderCube);
            t.RenderCube = -1;
        }

        private void FreeSlotMap(int sl)
        {
            if (sl < 0 || sl >= MaxSlots) return;
            if (_mapTier[sl] >= 0f) FreeCube((int)_mapTier[sl], (int)_mapCube[sl]);
            _mapTier[sl] = -1f;
            _mapCube[sl] = -1f;
        }


        private void UploadTierMaps()
        {
            for (int sl = 0; sl < MaxSlots; sl++)
            {
                Tracked t = sl < _slots.Length ? _slots[sl] : null;
                bool ready = t != null && t.Ready && t.Light != null && _mapTier[sl] >= 0f;
                _nativeActive[sl] = 0f; // the near/far arrays aren't used
                _nativeInvRanges[sl] = ready ? 1f / t.NativeCacheRange : 0f;
            }
            Shader.SetGlobalFloatArray(MapTierId, _mapTier);
            Shader.SetGlobalFloatArray(MapCubeId, _mapCube);
            Shader.SetGlobalFloatArray(NativeActiveId, _nativeActive);
            Shader.SetGlobalFloatArray(NativeRangesId, _nativeInvRanges);
        }
    }
}
