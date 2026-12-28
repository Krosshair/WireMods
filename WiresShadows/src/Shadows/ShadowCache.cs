using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Cached point light shadows. Every light in range gets a slot: its
    // Unity shadows are turned off (no per-frame shadow rendering) and a
    // shadow cube is rendered from the real meshes into a cube map array the
    // lighting shader reads, only again when something near it changes.
    // Each map is sized by how big its light is on screen (Tiers).
    // Characters, swinging doors and the building preview go into separate
    // moving maps, redrawn every frame for lights they're near.
    internal sealed partial class ShadowCache : MonoBehaviour
    {
        private sealed class Tracked
        {
            internal Light Light;
            internal LightLod Lod;
            internal LightFlicker Flicker;   // looked up once (SteadyIntensity)
            internal bool FlickerLooked;
            // Its last map, kept when it lost its slot (KeepMap), for a slot it gets back.
            internal int KeptTier = -1, KeptCube = -1;
            internal bool KeptLists; // its lists are whole, its map kept without a slot
            internal float NativeCacheRange = 1f; // normalized range of the actually rendered native-depth map
            internal Vector3 CacheCenter; // exact origin of the published depth map
            internal int Slot = -1;
            internal float Reach, Priority;
            internal ulong TiledProjectionVersion;
            internal Vector3 TiledPosition;
            internal float TiledRange;
            internal int TiledSeen = -1; // the frame TiledPosition is where the light is
            internal Vector4 TiledRect;
            internal int TiledReason;
            internal float[] Walls;       // how far its walls are every way (Reach.cs)
            internal long WallsMap = -1, WallsAsked = -1; // the map those are of, and the one asked about
            internal bool Tiny;          // an item's glow: only a spare slot
            internal bool Item;          // on an item (dropped, placed or on a stand): never shaded by it
            internal ItemStand Stand;    // the stand holding it, if any
            internal float LitAt = -10f;  // when it was last switched on
            internal bool Instant;       // just lit: its new map is drawn whole and shows at the flame's strength
            internal bool Temporary;     // a passing effect (an attack's fire, a spell): lights, but never gets a shadow map
            internal int MapStamp;       // counts its cached map redraws (machines behind walls are counted again)
            internal Rigidbody Body;     // a loose item's physics body
            internal sbyte CanMove = -1; // 1: on something with a body (item, ship, cart, character); 0: a fixed piece's; -1: not looked yet
            internal bool Rolling;       // using the game's own shadows while it moves
            internal bool Staged;        // redrawn into a new cube, its old map shown until that's done
            internal List<Renderer> Explicit = new List<Renderer>();  // untagged shaders, drawn directly
            internal List<Renderer> Sheets = new List<Renderer>();     // two-sided flat ones, both passes
            internal List<int> ExplicitSub = new List<int>();
            internal List<Renderer> Direct = new List<Renderer>();     // everything else in reach, drawn straight into the map (DrawDirect)
            internal List<int> DirectSub = new List<int>();
            internal Vector3 Center;
            internal bool Dirty;         // waiting for a full re-render
            internal float DirtyAt;      // not before this time (bursts of changes coalesce)
            internal int LeftSeen;       // the unloaded pieces it last looked at (ShadowCache.Leaving)
            internal int Face = -1;      // face being rendered, -1 when idle
            internal int DirtyFaces;      // dirty persistent faces
            internal int BoundedFaces;
            internal Bounds[] FaceDamage; // world bounds accumulated until the face is published
            internal bool ListsReady;  // the caster lists are current (gathered, plus pieces placed since)
            // Pieces placed or broken in reach since the lists were gathered: a placed one is sorted
            // into them on its own; a broken one needs nothing (gone, it isn't drawn).
            internal readonly List<Transform> AddedRoots = new List<Transform>();
            internal float RegisteredAt; // when it was registered (Reassign's classification)
            internal bool Interact;      // something you did changed it, in view: first in the 2 ms a frame
            internal bool Ready;         // has a complete map
            internal bool SizeOnly;      // waiting for a redraw only to change its map's size
            internal float Fade;         // shadow strength fading in, as LightLod does (1 s)
    
            internal LightShadows OriginalShadows;
            internal bool OriginalShadowLod;
            internal bool Suppressed;    // Unity's own shadows off for this light
            // Identify firelights to use the resting cached source position.
            internal bool FakeFlame;
            internal float OriginalShadowNearPlane;
            internal Vector3 RootPos;    // where the light's object stood when its map was made
            internal Quaternion RootRot;
            internal int WantTier;       // map size it needs on screen (Tiers)
            internal int RenderTier, RenderCube = -1; // where the render in progress goes (Tiers)
            internal float RenderRange;
            internal float WaitSince = -1f, WaitUntil; // waiting for its area to load in (AreaWait)
            internal readonly List<Animator> Animators = new List<Animator>();
        }

        internal static ShadowCache Instance;

        internal static Shader CasterShader;

        private static readonly List<Tracked> Lights = new List<Tracked>();
        private static readonly Dictionary<Light, Tracked> ByLight = new Dictionary<Light, Tracked>();
        private static readonly AccessTools.FieldRef<LightLod, bool> ShadowLod =
            AccessTools.FieldRefAccess<LightLod, bool>("m_shadowLod");

        private static readonly int CountId = Shader.PropertyToID("_WireShadowCount");
        private static readonly int CenterId = Shader.PropertyToID("_WireLightCenter");

        // Every light in range has a slot, with its map. The only ceilings are video memory (Tiers) and
        // Direct3D's: 2048 faces to a cube array, one array for each size.
        private const int CubesPerPool = 2048 / 6, MaxSlots = TierCount * CubesPerPool;
        private const float SettleSeconds = 0.15f;
        private const float UrgentMargin = 12f;
        private const float MovedDistance = 0.25f;
        private const int LoadingFacesPerFrame = 6;
        private const float KeepMargin = 15f;

        // Moving casters (characters, doors, the preview): a second map per light, only for the cube
        // faces they're in and only for lights whose reach is on screen.
        private readonly float[] _dynActive = new float[MaxSlots]; // 1 = the slot's moving map is in use

        // A light only has a moving map while something moves in its reach, from one pool that grows as
        // more lights need one at once.
        // 16-bit depth: half the memory of 24-bit, which the card stores in 4 bytes.
        private const int NativeDepthBits = 16;
        private readonly int[] _dynPhysical = new int[MaxSlots]; // slot -> cube in the pool, -1: none
        private readonly List<int> _dynOwners = new List<int>(); // cube -> slot, -1: free
        private void ResetDynPool()
        {
            for (int i = 0; i < MaxSlots; i++) _dynPhysical[i] = -1;
            _dynOwners.Clear();
        }
        private void FreeDynSlot(int sl)
        {
            if (sl < 0 || sl >= MaxSlots || _dynPhysical[sl] < 0) return;
            _dynOwners[_dynPhysical[sl]] = -1;
            _dynPhysical[sl] = -1;
        }
        // No memory for another moving map: a light nearer you takes the one of the furthest light
        // holding one, if that's a good bit further (so two lights don't keep swapping). Not while a
        // recorded moving pass still points at the cubes.
        private readonly List<int> _movingDenied = new List<int>(8);
        private static Vector3 s_sortYou;
        private static Tracked[] s_sortSlots;
        private static readonly System.Comparison<int> NearerFirst = (a, b) =>
            Beyond(s_sortSlots[a], s_sortYou).CompareTo(Beyond(s_sortSlots[b], s_sortYou));
        // How far outside a light's reach your character is; below zero, its light falls on
        // you. Who gets moving shadows goes by this, so turning the camera changes nothing.
        private static float Beyond(Tracked t, Vector3 you) => Vector3.Distance(t.Center, you) - Range(t);
        // Cached maps have no limit, but a moving shadow is drawn again every time the thing moves. Only the
        // lights that reach nearest you have them, and none further than moving things cast shadows.
        private const int MovingLights = 32;
        private readonly bool[] _mayMove = new bool[MaxSlots];
        private readonly float[] _movingDist = new float[MovingLights]; // the nearest of them, in order
        private void ChooseMovingLights(Vector3 you)
        {
            int n = 0;
            for (int sl = 0; sl < _slots.Length; sl++)
            {
                Tracked t = _slots[sl];
                _mayMove[sl] = false;
                if (t == null || !t.Ready || t.Tiny || t.Light == null) continue;
                float far = Beyond(t, you);
                if (far > Plugin.MovingDistance) continue;
                _mayMove[sl] = true;
                int at = Mathf.Min(n++, MovingLights);
                if (at == MovingLights && far >= _movingDist[--at]) continue;
                for (; at > 0 && _movingDist[at - 1] > far; at--) _movingDist[at] = _movingDist[at - 1];
                _movingDist[at] = far;
            }
            if (n <= MovingLights) return;
            float last = _movingDist[MovingLights - 1];
            for (int sl = 0; sl < _slots.Length; sl++)
                if (_mayMove[sl] && Beyond(_slots[sl], you) > last) _mayMove[sl] = false;
        }
        private const float EvictMargin = 2f; // metres: two lights about as near don't trade a map back and forth
        private bool EvictFurther(int sl, Vector3 you)
        {
            if (_framePending) return false;
            Tracked want = _slots[sl];
            if (want == null) return false;
            int victim = -1;
            float worst = Beyond(want, you) + EvictMargin;
            foreach (int o in _dynOwners)
            {
                if (o < 0 || o == sl) continue;
                Tracked t = _slots[o];
                float d = t != null ? Beyond(t, you) : float.MaxValue;
                if (d > worst) { worst = d; victim = o; }
            }
            if (victim < 0) return false;
            DropMoving(victim);
            for (int f = 0; f < 6; f++) _faceHash[victim * 6 + f] = 0;
            return true;
        }
        private bool EnsureDynSlot(int sl)
        {
            if (_dynPhysical[sl] >= 0) return true;
            int free = _dynOwners.IndexOf(-1);
            if (free < 0)
            {
                free = _dynOwners.Count;
                if (!GrowMoving()) return false; // out of memory (EvictFurther makes room)
            }
            _dynOwners[free] = sl;
            _dynPhysical[sl] = free;
            return true;
        }
        private readonly int[] _dynFacesLast = new int[MaxSlots];
        private readonly RectInt[] _dynRect = new RectInt[MaxSlots * 6]; // what each moving face drew last
        // Exactly the rect actually touched by the moving-face scissor.
        // Used ONLY while copying/converting an already dirty native face.
        private readonly RectInt[] _nativeMovingTouched = new RectInt[MaxSlots * 6];
        private bool _active;

        private Tracked[] _slots = new Tracked[0];
        private Material _combine;


        private const float ClothPush = 0.15f;
        private static readonly Dictionary<Renderer, bool> ClothRenderers = new Dictionary<Renderer, bool>();
        private static readonly List<Material> ClothMats = new List<Material>();

        // Banners and hanging cloth: Custom/Vegetation bent by wind (_PushClothMode).
        private static bool IsClothRenderer(Renderer r)
        {
            if (!ClothRenderers.TryGetValue(r, out bool cloth))
            {
                r.GetSharedMaterials(ClothMats);
                foreach (Material m in ClothMats)
                    if (m != null && m.shader != null && m.shader.name == "Custom/Vegetation" &&
                        m.HasProperty("_PushClothMode") && m.GetFloat("_PushClothMode") > 0.5f)
                    { cloth = true; break; }
                if (ClothRenderers.Count > 4096) ClothRenderers.Clear();
                ClothRenderers[r] = cloth;
            }
            return cloth;
        }

        // The pass's shader with a material's texture and cutoff, so drawn
        // directly it keeps its holes (leaves, a banner's edge).
        private static readonly Dictionary<(Material, bool, bool), Material> ClipMaterials = new Dictionary<(Material, bool, bool), Material>();
        private static readonly Dictionary<ClipState, Material> SharedClipMaterials = new Dictionary<ClipState, Material>();
        private struct ClipState : System.IEquatable<ClipState>
        {
            internal Texture Texture;
            internal Vector2 Scale, Offset;
            internal float Cutoff;
            internal bool Clip;
            public bool Equals(ClipState other) =>
                ReferenceEquals(Texture, other.Texture) && Scale.Equals(other.Scale) &&
                Offset.Equals(other.Offset) && Cutoff.Equals(other.Cutoff) && Clip == other.Clip;
            public override bool Equals(object obj) => obj is ClipState other && Equals(other);
            public override int GetHashCode()
            {
                unchecked
                {
                    int h = ReferenceEquals(Texture, null) ? 0 : Texture.GetInstanceID();
                    h = h * 31 + Scale.GetHashCode(); h = h * 31 + Offset.GetHashCode();
                    return (h * 31 + Cutoff.GetHashCode()) * 2 + (Clip ? 1 : 0);
                }
            }
        }

        private static bool ItemCut(Material m)
        {
            string shader = m.shader.name;
            return (shader == "Custom/Creature" || shader == "Custom/Piece") && m.GetFloat("_Cutoff") > 0f;
        }

        private static Material ClipMaterial(Material orig, bool item = false, bool flatBatch = false)
        {
            var alias = (orig, item, flatBatch);
            if (ClipMaterials.TryGetValue(alias, out Material m) && m != null) return m;
            Texture tex = orig.HasProperty("_MainTex") ? orig.mainTexture : null;
            bool clip = tex != null && orig.HasProperty("_Cutoff") && (!item || ItemCut(orig));
            // The indirect flat pass has no renderer property block. If
            // there is no alpha test, the texture and UVs cannot affect it.
            // Direct draws retain all values for renderer property overrides.
            if (flatBatch && !clip) tex = null;
            var state = new ClipState
            {
                Texture = tex != null ? tex : null,
                Scale = tex != null ? orig.mainTextureScale : Vector2.one,
                Offset = tex != null ? orig.mainTextureOffset : Vector2.zero,
                Cutoff = clip ? orig.GetFloat("_Cutoff") : 0f,
                Clip = clip
            };
            if (!SharedClipMaterials.TryGetValue(state, out m) || m == null)
            {
                m = new Material(CasterShader) { hideFlags = HideFlags.HideAndDontSave };
                if (state.Texture != null)
                {
                    m.mainTexture = state.Texture;
                    m.mainTextureScale = state.Scale;
                    m.mainTextureOffset = state.Offset;
                }
                m.SetFloat("_Cutoff", state.Cutoff);
                m.SetFloat("_WireClip", state.Clip ? 1f : 0f);
                if (state.Clip) m.EnableKeyword("WIRE_CUT");
                SharedClipMaterials[state] = m;
            }
            ClipMaterials[alias] = m;
            return m;
        }
                // The moving maps draw an item's cut-out parts with their holes too (the WIRE_CUT variant of
        // WireShadowFrontBack), where Valheim's shader cuts them (ItemCut), or a dropped feast's leaf is a
        // solid patch there; the cached maps do the same (ClipMaterial).
        private static readonly Dictionary<Renderer, Material[]> ItemCutsOf = new Dictionary<Renderer, Material[]>();
        private static readonly List<Material> ItemMats = new List<Material>(4);

        private static Material[] ItemCuts(Renderer r)
        {
            if (!ItemCutsOf.TryGetValue(r, out Material[] cuts))
            {
                if (ItemCutsOf.Count > 8192) ItemCutsOf.Clear();
                r.GetSharedMaterials(ItemMats);
                for (int i = 0; i < ItemMats.Count; i++)
                {
                    Material cut = ItemCutOf(ItemMats[i]);
                    if (cut == null) continue;
                    if (cuts == null) cuts = new Material[ItemMats.Count];
                    cuts[i] = cut;
                }
                ItemMats.Clear();
                ItemCutsOf[r] = cuts;
            }
            return cuts;
        }

        private static Material ItemCutOf(Material orig) =>
            orig != null && CasterShader != null && orig.HasProperty("_MainTex") && orig.mainTexture != null &&
            orig.HasProperty("_Cutoff") && ItemCut(orig) ? ClipMaterial(orig, true) : null;
        private static readonly int NearCutId = Shader.PropertyToID("_WireNearCut");
        internal static Shader CombineShader;

        private RenderTexture _movingMaps; // the moving maps' pool

        private readonly float[] _nativeMovingActive = new float[MaxSlots];
        private readonly float[] _nativeMovingInvRanges = new float[MaxSlots];
        private bool _nativeMovingFailed;
        private static readonly int MovingMapsId = Shader.PropertyToID("_WireMovingMaps");

        // Graphics-format support is immutable for a running graphics device.
        // Asked once: each ask crosses into Unity's engine.
        private static bool? _supportsShadowmap;
        private static bool SupportsShadowmap()
        {
            if (!_supportsShadowmap.HasValue)
                _supportsShadowmap = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Shadowmap);
            return _supportsShadowmap.Value;
        }
        // All the shaders know of each slotted light (WireSlot in WireLightShared.cginc): sent together, once
        // a frame right before a camera draws, only from the first slot that changed to the last.
        private struct SlotData
        {
            public Vector4 Light;  // where its map was drawn from, w: how far it has faded in
            public Vector4 Now;    // where it is this frame, w: 1 for a flame, whose shadows stay at its resting spot
            public Vector4 Map;    // its map's size, cube and 1 / range, -1: none yet
            public Vector4 Moving; // its moving map's cube (-1: none), the faces that hold anything, 1 / range
        }
        private static ComputeBuffer s_slotBuf;
        private static readonly int SlotsId = Shader.PropertyToID("_WireSlots");
        private readonly SlotData[] _slotSent = new SlotData[MaxSlots];
        private int _slotsSent, _slotCountSent = -1;

        // Bound from the start: Unity leaves out any draw whose shader has a buffer missing.
        private static void MakeSlotBuffer()
        {
            if (s_slotBuf == null) s_slotBuf = new ComputeBuffer(MaxSlots, 64);
            Shader.SetGlobalBuffer(SlotsId, s_slotBuf);
        }

        private void UploadSlots()
        {
            int n = _slots.Length, first = -1, last = -1, frame = Time.frameCount;
            for (int s = 0; s < n; s++)
            {
                Tracked t = _slots[s];
                // Not drawn yet: a place nothing matches, so the shader skips it.
                float lx = 1e9f, ly = 1e9f, lz = 1e9f, fade = 0f, nx = 1e9f, ny = 1e9f, nz = 1e9f, flame = 0f;
                float tier = -1f, cube = -1f, inv = 0f, moving = -1f, faces = 0f, movingInv = 0f;
                if (t != null && t.Ready)
                {
                    Light l = t.Light;
                    if (l != null)
                    {
                        Vector3 from = t.CacheCenter, at = t.TiledSeen == frame ? t.TiledPosition : l.transform.position; // the lights in one pass read it just before
                        lx = from.x; ly = from.y; lz = from.z; fade = t.Fade;
                        nx = at.x; ny = at.y; nz = at.z; flame = t.FakeFlame ? 1f : 0f;
                        if (_mapTier[s] >= 0f) { tier = _mapTier[s]; cube = _mapCube[s]; inv = 1f / t.NativeCacheRange; }
                        if (_dynPhysical[s] >= 0 && _dynActive[s] > 0.5f && _nativeMovingActive[s] > 0.5f)
                        { moving = _dynPhysical[s]; faces = _dynFacesLast[s]; movingInv = _nativeMovingInvRanges[s]; }
                    }
                }
                // most are as they were sent: compared number by number, nothing built for them
                if (s < _slotsSent)
                {
                    ref SlotData was = ref _slotSent[s];
                    if (was.Now.x == nx && was.Now.y == ny && was.Now.z == nz && was.Now.w == flame &&
                        was.Light.x == lx && was.Light.y == ly && was.Light.z == lz && was.Light.w == fade &&
                        was.Map.x == tier && was.Map.y == cube && was.Map.z == inv &&
                        was.Moving.x == moving && was.Moving.y == faces && was.Moving.z == movingInv) continue;
                }
                _slotSent[s] = new SlotData { Light = new Vector4(lx, ly, lz, fade), Now = new Vector4(nx, ny, nz, flame),
                    Map = new Vector4(tier, cube, inv, 0f), Moving = new Vector4(moving, faces, movingInv, 0f) };
                if (first < 0) first = s;
                last = s;
            }
            if (first >= 0) s_slotBuf.SetData(_slotSent, first, first, last - first + 1);
            _slotsSent = Mathf.Max(_slotsSent, n);
            if (n != _slotCountSent) { _slotCountSent = n; Shader.SetGlobalFloat(CountId, n); }
        }

        private void ReleaseNativeMovingResources()
        {
            _framePending = false; // a recorded pass draws into the maps going away
            if (_movingMaps != null) { _movingMaps.Release(); Destroy(_movingMaps); _movingMaps = null; }
            ResetDynPool();
            System.Array.Clear(_nativeMovingActive, 0, MaxSlots);
        }
        // Room for more lights with something moving near them at once, the maps there now kept. A
        // quarter more at a time, at least 4, as the cached maps' pools grow (GrowPool).
        private bool GrowMoving()
        {
            if (_nativeMovingFailed || CombineShader == null || !SupportsShadowmap()) return false;
            int old = _dynOwners.Count, cubes = Mathf.Min(CubesPerPool, old + Mathf.Max(4, old / 4));
            if (cubes <= old) return false;
            long cube = 6L * _movRes * _movRes * 2, held = _heldFixed + PoolBytes();
            // the old pool stays until the copy is done, so the whole new one counts on top. The first
            // few always: without them nothing moving has a shadow.
            if (old > 0 && held + cubes * cube > MapBudget(held))
            {
                cubes = old + 1;
                if (held + cubes * cube > MapBudget(held)) return false;
            }
            var next = new RenderTexture(_movRes, _movRes, NativeDepthBits, RenderTextureFormat.Shadowmap)
            {
                dimension = TextureDimension.CubeArray, volumeDepth = cubes * 6,
                useMipMap = false, filterMode = FilterMode.Bilinear, name = "WireMovingMaps"
            };
            if (!next.Create())
            {
                next.Release(); Destroy(next);
                if (old > 0) return false;
                _nativeMovingFailed = true;
                Plugin.Log.LogWarning("[native-moving] Depth array allocation failed; point lights keep Valheim's own shadows.");
                return false;
            }
            if (_movingMaps != null)
            {
                for (int c = 0; c < old; c++)
                    if (_dynOwners[c] >= 0)
                        for (int f = 0; f < 6; f++) Graphics.CopyTexture(_movingMaps, c * 6 + f, 0, next, c * 6 + f, 0);
                _movingMaps.Release(); Destroy(_movingMaps);
            }
            _movingMaps = next;
            while (_dynOwners.Count < cubes) _dynOwners.Add(-1);
            _heldFixed += (cubes - old) * cube;
            Shader.SetGlobalTexture(MovingMapsId, next);
            return true;
        }
        // src/srcSlice: the scratch slice the face was drawn in; cube/face: where it goes in the depth array.
        private bool QueueNativeMovingFace(Tracked t, RenderTexture src, int srcSlice, int cube, int face, RectInt touched)
        {
            // Caller already validated the native tier once for this light.
            // Retain the cheap failure guard: the scratch texture can
            // still fail to allocate on the first face of this batch.
            RenderTexture dst = _movingMaps;
            if (_nativeMovingFailed || dst == null) return false;
            int slice = cube * 6 + face;
            // The source draw and both conversion steps run in-order in the
            // SAME GPU command buffer, avoiding readback, stalls and extra CPU.
            // Only the pixels that changed; the whole face if that isn't known.
            PublishFaceDepth(_frameCb, dst, slice, 1f / Mathf.Max(1f, Range(t)), src, srcSlice,
                PartialFaceRegion(touched, src.width));
            return true;
        }
        private void InitNativeMovingSlot(int cube)
        {
            RenderTexture dst = _movingMaps;
            if (dst == null) return;
            float far = SystemInfo.usesReversedZBuffer ? 0f : 1f;
            // Clear all faces only when a light starts using a moving map.
            for (int f = 0; f < 6; f++)
            {
                _frameCb.SetRenderTarget(new RenderTargetIdentifier(dst, 0, CubemapFace.Unknown, cube * 6 + f));
                _frameCb.ClearRenderTarget(true, false, Color.clear, far);
            }
        }
        private static readonly int NativeInvRangeId = Shader.PropertyToID("_WireNativeInvRange");

        // A staged re-render that won't finish (slot lost, item started rolling).
        private void AbortStage(Tracked t)
        {
            DropTierRender(t);
            if (!t.Staged)
                return;
            if (!t.Center.Equals(t.CacheCenter))
            {
                // A cancelled rebuild must not relabel the old depth map.
                t.Center = t.CacheCenter;
                t.ListsReady = false;
                t.SizeOnly = false;
            }
            t.Staged = false;
        }


        private int _resolution;
        private bool _rendering;
        // Shadow maps still waiting to be drawn (the benchmark waits for them before measuring the mod).
        internal static bool Drawing => Instance != null && Instance._rendering;

        // ---- Setup ----

        private void Awake()
        {
            Instance = this;
            MakeSlotBuffer();
            InvokeRepeating(nameof(Reassign), 1f, 1f);
            InvokeRepeating(nameof(ForgetGoneCharacters), 10f, 10f);
        }

        private void OnDestroy()
        {
            _active = false;
            LitRelease();
            Occlusion.Disable();
            Instancing.Disable();
            SeenRelease();
            s_entryBuf?.Release(); s_entryBuf = null; s_slotBuf?.Release(); s_slotBuf = null;
            TiledRelease();
            JobsShutdown();
            DestroyDrawCopies();
            if (_casterMaterial != null) Destroy(_casterMaterial);
            if (_combine != null) Destroy(_combine);
            s_shadowFilters.Clear();
            SubCounts.Clear();
            s_movingIndex.Clear(true);
            s_removedBounds.Clear();
            s_leaving = false; s_left.Clear(); s_leftLights.Clear(); s_leftStands.Clear();

            ReleaseAll();
            foreach (Tracked t in Lights)
                Unsuppress(t);
            ReleaseNativeMovingResources();
            ReleaseTiers();

            ReleaseReach();

            _frameCb?.Release();
            _faceCb?.Release();
            Stands.Clear();
            PendingStands.Clear();
            StandVisuals.Clear();
            Drops.Clear();
            DropVisuals.Clear();
            PlacedDrops.Clear();
            LostDrops.Clear();
            TagCache.Clear(); // keyed by the world's materials and meshes
            CasterCache.Clear();
            SheetCache.Clear();
            Instance = null;
        }

        private static readonly List<Character> GoneCharacterScratch = new List<Character>(16);
        private void ForgetGoneCharacters()
        {
            // Reuse the same cleanup list instead of allocating one on each
            // existing 10-second cleanup event in long play sessions.
            if (CharacterRenderers.Count == 0 && CharacterParts.Count == 0) return;
            GoneCharacterScratch.Clear();
            foreach (var kv in CharacterParts)
                if (kv.Key == null) GoneCharacterScratch.Add(kv.Key);
            foreach (Character c in GoneCharacterScratch) CharacterParts.Remove(c);
            GoneCharacterScratch.Clear();
            foreach (var kv in CharacterRenderers)
                if (kv.Key == null) GoneCharacterScratch.Add(kv.Key);
            foreach (Character c in GoneCharacterScratch)
                CharacterRenderers.Remove(c);
        }

        // Video memory. Maps that don't fit push the game's textures out to system memory, and
        // everything slows. The maps may take what Windows' budget for the game leaves free
        // (MapBudget); without that budget, a fifth of the card (a judgement value, no source).
        // On a small card the resolution is halved first (down to 512), then each light's map (Squeeze).
        private const float VramShare = .2f;
        private long _heldFixed; // the maps' bytes outside the pools (moving maps, scratch), as last set up

        // Bytes the maps may use in all, `held` being what they hold now: Windows' budget for the game
        // minus what everything else in it uses (VideoMemory), as games size their streaming.
        private static long MapBudget(long held)
        {
            if (VideoMemory.Query(out long budget, out long usage))
                return System.Math.Max(0L, budget - System.Math.Max(0L, usage - held));
            int vram = SystemInfo.graphicsMemorySize; // MB
            return vram > 0 ? (long)(vram * VramShare) << 20 : long.MaxValue / 4;
        }
        private int _fitKey = int.MinValue, _fitRes;
        private long _fitBudget; // MapBudget when the sizes were last worked out

        // Bytes outside the cached maps' pools: the moving maps (16-bit depth), and each size's faces
        // to draw into, as MakeOnePassFaces makes them (distances 4 B a texel, the depth for rippled
        // pieces 8 B, as Unity's 32-bit depth comes with a stencil).
        private static long FixedBytes(int res, int moving)
        {
            long sum = moving * 6L * res * res * 2;
            for (int k = 0; k < TierCount; k++)
            {
                long r = (res << FullTier) >> k;
                sum += r * r * (4 * FaceSlices(k) + 8);
            }
            return sum;
        }

        // What the sizes are chosen for: a dozen lights round you at the full size, 64 others at a
        // quarter of it, 8 with something moving. Not a limit: the pools hold what the lights turn out to
        // need, within what's left.
        private static long Need(int res) =>
            12 * 6L * res * res * 2 + 64 * 6L * (res / 4) * (res / 4) * 2 + FixedBytes(res, 8);

        // Every map as native comparison depth: needs the depth conversion shaders (the combine
        // shader's depth pass), the Shadowmap format and the direct moving-shadow draws. Anything
        // failing at runtime gives the lights Valheim's shadows at the next reassignment.
        private bool CanKeepDepthMaps() =>
            !_nativeMovingFailed && SystemInfo.supports2DArrayTextures &&
            CombineShader != null && CombineShader.passCount >= 3 && SupportsShadowmap() && SharedFacePass();
        private RenderTexture _movScratch; // moving shadows are drawn here, then converted
        private int _movRes;

        private int FitToMemory(int res)
        {
            // Worked out again only when the size changes: a budget that moves a little mustn't
            // throw every map away. Pools still follow it as they grow (GrowPool).
            if (res != _fitKey)
            {
                _fitKey = res;
                long budget = MapBudget(_tiered ? _heldFixed + PoolBytes() : 0L);
                while (res > 512 && Need(res) > budget) res /= 2;
                _fitRes = res; _fitBudget = budget;
                Plugin.Log.LogInfo("Video memory for shadow maps: " + (budget >> 20) + " MB, common lights at " + res + " px.");
            }
            return _fitRes;
        }

        // One way to keep shadow maps: each light's map sized by the screen, kept once as 16-bit
        // depth in a pool of its size, both sides of a face drawn in one render (Tiers, OnePass).
        // A GPU or bundle that can't do it gets Valheim's point-light shadows instead.
        private static bool s_unsupportedLogged;
        private bool EnsureResources()
        {
            if (!CanKeepDepthMaps() || !WantTiered() || !OnePass)
            {
                if (!s_unsupportedLogged)
                {
                    s_unsupportedLogged = true;
                    Plugin.Log.LogWarning("This GPU or shader bundle can't keep the shadow maps (depth maps, cube arrays, the one-render pass); point lights keep the game's own shadows.");
                }
                return false;
            }
            // 1024 at every shadow quality: the maps are kept, not redrawn each frame, so a smaller
            // size (Valheim gives 512 on Low) saves nothing worth the blur.
            int res = FitToMemory(1024);
            if (_tiered && _resolution == res && _movScratch != null && _movRes == res)
                return true;
            _movRes = res;
            ReleaseAll();
            _resolution = res;
            _slots = new Tracked[64]; // grows with the lights (FreeSlot)
            Shader.SetGlobalFloat("_WireDynRes", res);

            // The cached maps' pools: what's left of the memory budget after the moving maps and scratch.
            _heldFixed = FixedBytes(res, 0); // the moving maps are added as they're made (GrowMoving)
            _tiered = SetUpTiers(System.Math.Max(_fitBudget - _heldFixed, 0L));
            if (!_tiered)
            {
                ReleaseTiers();
                _tiersFailed = true;
                Plugin.Log.LogWarning("Couldn't make the shadow map pools; point lights keep the game's own shadows.");
                return false;
            }

            // Moving shadows: drawn into the scratch faces, kept only as depth (GrowMoving).
            ReleaseNativeMovingResources();
            _movScratch = _tierFlatRG[FullTier]; // its last slice is the cached faces'
            System.Array.Clear(_dynActive, 0, _dynActive.Length);
            System.Array.Clear(_dynFacesLast, 0, _dynFacesLast.Length);

            StaticLayerMask = StaticMask(); // the layers a stored map draws (SortRoot, AddUntagged)
            return true;
        }


        private static int StaticMask()
        {
            int mask = 0;
            foreach (string name in new[] { "Default", "static_solid", "Default_small", "piece", "piece_nonsolid", "terrain", "blocker" })
            {
                int layer = LayerMask.NameToLayer(name);
                if (layer >= 0)
                    mask |= 1 << layer;
            }
            return mask;
        }

    }

}
