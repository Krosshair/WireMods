using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Cached point light shadows. Lights near or in view get a slot: their
    // Unity shadows are turned off (no per-frame shadow rendering) and a
    // shadow cube is rendered from the real meshes into a cube map array the
    // lighting shader reads, only again when something near it changes.
    // Full-size slots for close lights, low-res ones for distant lights.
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
            internal int KeptTier = -1, KeptCube = -1, KeptChange;
            internal float NativeCacheRange = 1f; // normalized range of the actually rendered native-depth map
            internal bool StagedNativeReady;
            internal Vector3 CacheCenter; // exact origin of the published depth map
            internal int Slot = -1;
            // During a non-destructive distant->near promotion both maps exist.
            // Only the distant source is registered in Lights/ByLight.
            internal Tracked PromotionTo;
            internal Tracked PromotionFrom;
            internal float Reach, Priority;
            internal bool Tiny;          // an item's glow: only a spare slot
            internal bool Item;          // on an item (dropped, placed or on a stand): never shaded by it
            internal ItemStand Stand;    // the stand holding it, if any
            internal float LitAt = -10f;  // when it was last switched on
            internal bool Instant;       // next render shows at full strength
            internal bool Temporary;     // a passing effect (an attack's fire, a spell): lights, but never gets a shadow map
            internal int ReleasedFrame = -1;
            internal float NearEligibleSince = -1f; // far map has remained eligible for near promotion
            internal float LastNearPromotionAt = -100f; // diagnostic for repeat promotions
            internal int MapStamp;       // counts its cached map redraws (machines behind walls are counted again)
            internal Rigidbody Body;     // a loose item's physics body
            internal sbyte CanMove = -1; // 1: on something with a body (item, ship, cart, character); 0: a fixed piece's; -1: not looked yet
            internal bool Rolling;       // using the game's own shadows while it moves
            internal bool Staged;        // re-rendering into the staging cube, swapped in when done
            internal readonly List<Renderer> Explicit = new List<Renderer>();  // untagged shaders, drawn directly
            internal readonly List<Renderer> Sheets = new List<Renderer>();     // two-sided flat ones, both passes
            internal readonly List<Mesh> ProxyMeshes = new List<Mesh>();       // colliders inside the near plane
            internal readonly List<Matrix4x4> ProxyMatrices = new List<Matrix4x4>();
            internal int NearProxies;
            internal readonly List<int> ExplicitSub = new List<int>();
            internal readonly List<Renderer> Direct = new List<Renderer>();     // everything else in reach, drawn straight into the map (DrawDirect)
            internal readonly List<int> DirectSub = new List<int>();
            internal Vector3 Center;
            internal bool Dirty;         // waiting for a full re-render
            internal float DirtyAt;      // not before this time (bursts of changes coalesce)
            internal int Face = -1;      // face being rendered, -1 when idle
            internal int DoorFaces;      // affected static faces queued on a gate/shutter change
            internal bool DoorPrepared;  // the caster lists are current (gathered, plus pieces placed since)
            // Pieces placed or broken in reach since the lists were gathered: a placed one is sorted
            // into them on its own; a broken one needs nothing (gone, the camera can't draw it) but
            // its near-plane stand-ins (FindProxies).
            internal readonly List<Transform> AddedRoots = new List<Transform>();
            internal bool ProxiesStale;
            internal float RegisteredAt; // when it was registered (Reassign's classification)
            internal bool Interact;      // something you did changed it, in view: first in the 2 ms a frame
            internal bool Ready;         // has a complete map
            internal bool SizeOnly;      // waiting for a redraw only to change its map's size
            internal float Fade;         // shadow strength fading in, as LightLod does (1 s)
            internal bool SnapOnFirstMap; // registered during world load; no post-load fade
            internal LightShadows OriginalShadows;
            internal bool OriginalShadowLod;
            internal bool Suppressed;    // Unity's own shadows off for this light
            internal bool Sconce;        // detected once per registered light
            // Identify firelights to use the resting cached source position.
            internal bool FakeFlame;
            internal float OriginalShadowStrength;
            internal float OriginalShadowNearPlane;
            internal Vector3 RootPos;    // where the light's object stood when its map was made
            internal Quaternion RootRot;
            internal int WantTier;       // map size it needs on screen (Tiers)
            internal int RenderTier, RenderCube = -1; // where the render in progress goes (Tiers)
            internal float RenderRange;
            internal float WaitSince = -1f, WaitUntil; // waiting for its area to load in (AreaWait)
            internal readonly List<Animator> Animators = new List<Animator>();
            internal readonly List<AnimatorCullingMode> AnimatorModes = new List<AnimatorCullingMode>();
        }

        internal static ShadowCache Instance;

        // Record prefab class once; no additional work in the rendering loop.
        private static bool IsSconce(Light light)
        {
            if (light == null) return false;
            Piece piece = light.GetComponentInParent<Piece>();
            string n = (piece != null ? piece.name : light.transform.root.name).ToLowerInvariant();
            return n.Contains("sconce") || n.Contains("walltorch") ||
                n.Contains("wall_torch") || n.Contains("walllantern") ||
                n.Contains("wall_lantern") || n.Contains("walllight") ||
                n.Contains("wall_light");
        }
        internal static Shader DistanceShader;

        private static readonly List<Tracked> Lights = new List<Tracked>();
        private static readonly Dictionary<Light, Tracked> ByLight = new Dictionary<Light, Tracked>();
        private static readonly AccessTools.FieldRef<LightLod, bool> ShadowLod =
            AccessTools.FieldRefAccess<LightLod, bool>("m_shadowLod");

        private static readonly int LightsId = Shader.PropertyToID("_WireShadowLights");
        private static readonly int CountId = Shader.PropertyToID("_WireShadowCount");
        private static readonly int CenterId = Shader.PropertyToID("_WireLightCenter");

        private const int NearMax = 32, FarMax = 64, MaxSlots = NearMax + FarMax;
        private const float SettleSeconds = 0.15f;
        private const float UrgentMargin = 12f;
        private const float MovedDistance = 0.25f;
        private const int LoadingFacesPerFrame = 6;
        private const float KeepMargin = 15f;
        private const float SwapMargin = 10f;
        // Near slots need a tighter hysteresis: nearby lights must not remain
        // trapped in the 256px tier because an old light owns a near slot.
        private const float NearSwapMargin = 2.5f;

        // Moving casters (characters, doors, the preview): a second map per
        // full-size slot, redrawn every frame, only for the cube faces they're
        // in and only for lights whose reach is on screen.
        private RenderTexture _dynMaps;
        private readonly float[] _dynActive = new float[MaxSlots]; // 1 = the slot's moving map is in use
        private RenderTexture _farDynMaps;
        private static readonly int FarDynMapsId = Shader.PropertyToID("_WireFarDynMaps");

        // Static shadow slots are logical. Moving-shadow faces occupy a compact,
        // lossless physical cube pool, growing only when another light really
        // needs moving shadows. Resolution and exact shader comparisons unchanged.
        // The native comparison copies are made from 16-bit maps (RHalf, RGHalf): 16-bit depth
        // keeps all of it at half the memory of 24-bit (which the card stores in 4 bytes).
        private const int NativeDepthBits = 16;
        private int _dynNearCapacity, _dynFarCapacity;
        private readonly int[] _dynPhysical = new int[MaxSlots];
        private readonly int[] _dynNearOwners = new int[NearMax];
        private readonly int[] _dynFarOwners = new int[FarMax];
        private readonly float[] _dynPhysicalUniform = new float[MaxSlots];
        private static readonly int DynPhysicalId = Shader.PropertyToID("_WireDynPhysicalSlot");
        // Slot changes are often bursty (teleport, fires, large builds).
        // Upload this complete 96-float shader array only once at the next
        // main-camera pre-cull, AFTER all additions/removals have completed.
        // Never gate or delay shadow renders; command buffers consume their
        // physical map indices directly, and the shader sees final indices.
        private bool _dynPhysicalDirty;
        private void UploadDynPhysical()
        {
            if (!_dynPhysicalDirty) return;
            _dynPhysicalDirty = false;
            Shader.SetGlobalFloatArray(DynPhysicalId, _dynPhysicalUniform);
        }
        private void ResetDynPool()
        {
            for (int i = 0; i < MaxSlots; i++)
            {
                _dynPhysical[i] = -1;
                _dynPhysicalUniform[i] = -1f;
            }
            for (int i = 0; i < NearMax; i++) _dynNearOwners[i] = -1;
            for (int i = 0; i < FarMax; i++) _dynFarOwners[i] = -1;
            _dynPhysicalDirty = false;
            Shader.SetGlobalFloatArray(DynPhysicalId, _dynPhysicalUniform);
        }
        private void FreeDynSlot(int sl)
        {
            if (sl < 0 || sl >= MaxSlots) return;
            int physical = _dynPhysical[sl];
            if (physical < 0) return;
            int[] owners = sl < _near ? _dynNearOwners : _dynFarOwners;
            owners[physical] = -1;
            _dynPhysical[sl] = -1;
            _dynPhysicalUniform[sl] = -1f;
            _dynPhysicalDirty = true;
        }
        // At the cap, a light nearer the camera takes the moving map of the furthest light holding
        // one, if that one is a quarter further away (so two lights don't keep swapping). Not while a
        // recorded moving pass still points at the cubes.
        private readonly List<int> _movingDenied = new List<int>(8);
        private static Vector3 s_sortCam;
        private static Tracked[] s_sortSlots;
        private static readonly System.Comparison<int> NearerFirst = (a, b) =>
            (s_sortSlots[a].Center - s_sortCam).sqrMagnitude.CompareTo((s_sortSlots[b].Center - s_sortCam).sqrMagnitude);
        private bool EvictFurther(int sl, Vector3 cam)
        {
            if (_framePending) return false;
            Tracked want = _slots[sl];
            if (want == null) return false;
            float wantDist = (want.Center - cam).sqrMagnitude;
            bool near = sl < _near;
            int[] owners = near ? _dynNearOwners : _dynFarOwners;
            int capacity = near ? _dynNearCapacity : _dynFarCapacity;
            int victim = -1;
            float worst = wantDist * 1.5625f; // 1.25 x the distance
            for (int i = 0; i < capacity; i++)
            {
                int o = owners[i];
                if (o < 0 || o == sl) continue;
                Tracked t = _slots[o];
                float d = t != null ? (t.Center - cam).sqrMagnitude : float.MaxValue;
                if (d > worst) { worst = d; victim = o; }
            }
            if (victim < 0) return false;
            _dynFacesLast[victim] = 0;
            _dynActive[victim] = 0f;
            _nativeMovingActive[victim] = 0f;
            for (int f = 0; f < 6; f++) _faceHash[victim * 6 + f] = 0;
            FreeDynSlot(victim);
            return true;
        }
        // Squared camera distance of the furthest distant-tier light still allowed
        // moving shadows: the nearest "Distant lights with moving shadows" of them.
        private readonly float[] _farMovingDist = new float[MaxSlots];
        private float FarMovingCutoff(Vector3 cam)
        {
            int cap = _farMovingCap;
            int n = 0;
            for (int sl = _near; sl < UltraStart && sl < _slots.Length; sl++)
            {
                Tracked t = _slots[sl];
                if (t != null && t.Ready && !t.Tiny)
                    _farMovingDist[n++] = (t.Center - cam).sqrMagnitude;
            }
            if (n <= cap) return float.MaxValue;
            if (cap <= 0) return -1f;
            System.Array.Sort(_farMovingDist, 0, n);
            return _farMovingDist[cap - 1];
        }
        private bool EnsureDynSlot(int sl)
        {
            if (_dynPhysical[sl] >= 0) return true;
            bool near = sl < _near;
            int[] owners = near ? _dynNearOwners : _dynFarOwners;
            int capacity = near ? _dynNearCapacity : _dynFarCapacity;
            int free = -1;
            for (int i = 0; i < capacity; i++)
                if (owners[i] < 0) { free = i; break; }
            if (free < 0)
            {
                return false; // all in use: the pool is made at its full size (EvictFurther makes room)
            }
            owners[free] = sl;
            _dynPhysical[sl] = free;
            _dynPhysicalUniform[sl] = free;
            _dynPhysicalDirty = true;
            return true;
        }
        private void DynTarget(int sl, out RenderTexture maps, out int cube)
        {
            maps = sl < _near ? _dynMaps : _farDynMaps;
            cube = _dynPhysical[sl];
        }
        private readonly int[] _dynFacesLast = new int[MaxSlots];
        private readonly RectInt[] _dynRect = new RectInt[MaxSlots * 6]; // what each moving face drew last
        // Exactly the rect actually touched by the moving-face scissor.
        // Used ONLY while copying/converting an already dirty native face.
        private readonly RectInt[] _nativeMovingTouched = new RectInt[MaxSlots * 6];
        internal void InvalidateMovingFaces()
        {
            // One-shot invalidation on debug toggle, no additional per-frame
            // work when the scissor experiment is disabled.
            for (int f = 0; f < _faceHash.Length; f++)
                _faceHash[f] = int.MinValue;
        }
        private static readonly int DynMapsId = Shader.PropertyToID("_WireDynMaps");
        private static readonly int DynActiveId = Shader.PropertyToID("_WireDynActive");
        private bool _active;

        private Tracked[] _slots = new Tracked[0];
        private readonly Vector4[] _slotData = new Vector4[MaxSlots];
        // Re-renders of a light that already has a map go into a spare cube
        // (one per tier), a face per frame, and are copied in whole when done:
        // no hitch, and never a half-updated map.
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
        private static readonly Dictionary<(Material, Shader, bool), Material> ClipMaterials = new Dictionary<(Material, Shader, bool), Material>();

        private static bool ItemCut(Material m)
        {
            string shader = m.shader.name;
            return (shader == "Custom/Creature" || shader == "Custom/Piece") && m.GetFloat("_Cutoff") > 0f;
        }

        private static Material ClipMaterial(Material orig, Shader shader, bool item = false)
        {
            if (!ClipMaterials.TryGetValue((orig, shader, item), out Material m) || m == null)
            {
                m = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                Texture tex = orig.HasProperty("_MainTex") ? orig.mainTexture : null;
                if (tex != null)
                {
                    m.mainTexture = tex;
                    m.mainTextureScale = orig.mainTextureScale;
                    m.mainTextureOffset = orig.mainTextureOffset;
                }
                m.SetFloat("_Cutoff", orig.HasProperty("_Cutoff") ? orig.GetFloat("_Cutoff") : 0.5f);
                // Holes only where the material has a cutoff: an opaque one's
                // texture alpha is often something else (gloss).
                // Items (on stands, placed food) are cut only where Valheim's shader visibly cuts them:
                // Custom/Creature and Custom/Piece with a cutoff above 0 (a feast's flat leaf cast a
                // solid patch). Others keep casting whole: their alpha is often gloss.
                bool clip = tex != null && orig.HasProperty("_Cutoff") && (!item || ItemCut(orig));
                m.SetFloat("_WireClip", clip ? 1f : 0f);
                if (!clip) m.SetFloat("_Cutoff", 0f); // the shaders clip on any cutoff now
                ClipMaterials[(orig, shader, item)] = m;
            }
            return m;
        }
        // The moving maps draw an item's cut-out parts with their holes too (the WIRE_CUT variant of
        // WireShadowDistance), where Valheim's shader cuts them (ItemCut): a dropped feast's leaf was a
        // solid patch there, as it was in the cached maps (ClipMaterial).
        private static readonly Dictionary<Material, Material> ItemCuts = new Dictionary<Material, Material>();
        private static readonly Dictionary<Renderer, Material[]> ItemCutsOf = new Dictionary<Renderer, Material[]>();
        private static readonly List<Material> ItemMats = new List<Material>(4);

        private static Material ItemDraw(Renderer r, int sub, Material plain)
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
            return cuts != null && sub < cuts.Length && cuts[sub] != null ? cuts[sub] : plain;
        }

        private static Material ItemCutOf(Material orig)
        {
            if (orig == null || DistanceShader == null) return null;
            if (ItemCuts.TryGetValue(orig, out Material m) && (ReferenceEquals(m, null) || m != null)) return m;
            m = null;
            Texture tex = orig.HasProperty("_MainTex") ? orig.mainTexture : null;
            if (tex != null && orig.HasProperty("_Cutoff") && ItemCut(orig))
            {
                m = new Material(DistanceShader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = tex,
                    mainTextureScale = orig.mainTextureScale, mainTextureOffset = orig.mainTextureOffset };
                m.EnableKeyword("WIRE_CUT");
                m.SetFloat("_Cutoff", orig.GetFloat("_Cutoff"));
            }
            ItemCuts[orig] = m;
            return m;
        }
        private static MaterialPropertyBlock _proxyProps, _structProps;
        private static readonly int NearCutId = Shader.PropertyToID("_WireNearCut");
        internal static Shader CombineShader;
        internal static Shader NativeCopyShader;
        // Extra depth-only cube ARRAYS: same slots/resolutions as existing WLO
        // cached static maps. Conversion runs on face refresh, not per frame.
        // Each tier owns one temporary native-depth cube, just like the
        // existing RHalf stage. Never expose a partially refreshed PCF cube.
        private CommandBuffer _nativeCopyCb;
        private readonly float[] _nativeActive = new float[MaxSlots];
        private readonly float[] _nativeInvRanges = new float[MaxSlots];
        // Native moving depth is a second representation of the same existing
        // RGHalf faces. No new caster traversal and no new face refreshes.
        private RenderTexture _nativeMovingNear, _nativeMovingFar, _nativeMovingFlat;
        private Material _nativeMovingCopyMat;
        private readonly float[] _nativeMovingActive = new float[MaxSlots];
        private readonly float[] _nativeMovingInvRanges = new float[MaxSlots];
        private bool _nativeMovingFailed;
        private static readonly int NativeMovingNearId = Shader.PropertyToID("_WireNativeMovingNearMaps");
        private static readonly int NativeMovingFarId = Shader.PropertyToID("_WireNativeMovingFarMaps");
        private static readonly int NativeMovingSourceId = Shader.PropertyToID("_WireNativeMovingSource");
        private static readonly int NativeMovingCubeId = Shader.PropertyToID("_WireNativeMovingCube"),
            MovingFaceId = Shader.PropertyToID("_WireMovingFace"),
            MovingCubeIndexId = Shader.PropertyToID("_WireMovingCubeIndex"),
            MovingResId = Shader.PropertyToID("_WireMovingRes");
        private static readonly int NativeMovingActiveId = Shader.PropertyToID("_WireNativeMovingActive");
        private static readonly int NativeMovingRangesId = Shader.PropertyToID("_WireNativeMovingInvRanges");

        // Graphics-format support is immutable for a running graphics device.
        // Both static and moving native-depth paths previously crossed the
        // Unity native boundary once for each active light/refresh.
        private static bool? _supportsShadowmap;
        private static bool SupportsShadowmap()
        {
            if (!_supportsShadowmap.HasValue)
                _supportsShadowmap = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Shadowmap);
            return _supportsShadowmap.Value;
        }
        // Avoid repeated 96-float Unity global-array uploads when the state
        // did not change. Compare exact floats so every real status/range
        // transition, including tiny ones, reaches the GPU unchanged.
        // One retained snapshot per array; no new work loop or GC each frame.
        private static void UploadArrayIfChanged(int shaderId, float[] values,
            float[] previous, ref bool uploaded)
        {
            bool changed = !uploaded;
            if (!changed)
                for (int i = 0; i < values.Length; i++)
                    if (values[i] != previous[i])
                    {
                        changed = true;
                        break;
                    }
            if (!changed) return;
            System.Array.Copy(values, previous, values.Length);
            Shader.SetGlobalFloatArray(shaderId, values);
            uploaded = true;
        }

        private readonly float[] _uploadedDynActive = new float[MaxSlots];
        private readonly float[] _uploadedNativeMovingActive = new float[MaxSlots];
        private readonly float[] _uploadedNativeMovingRanges = new float[MaxSlots];
        private bool _hasUploadedDynActive, _hasUploadedNativeMovingActive, _hasUploadedNativeMovingRanges;
        // Static comparison arrays change only when a map becomes ready, a slot changes,
        // or a native resource is reset. Fade updates must not resend them.

        private void UploadDynActive()
        {
            UploadArrayIfChanged(DynActiveId, _dynActive, _uploadedDynActive, ref _hasUploadedDynActive);
            // Which faces of each moving map hold anything: the shader skips its moving taps elsewhere.
            // Faces not in _dynFacesLast are cleared (or never drawn), so they read as lit.
            for (int sl = 0; sl < MaxSlots; sl++)
                _dynFaceMask[sl] = _dynActive[sl] > 0.5f ? _dynFacesLast[sl] : 0f;
            UploadArrayIfChanged(DynFaceMaskId, _dynFaceMask, _uploadedDynFaceMask, ref _hasUploadedDynFaceMask);
        }
        private static readonly int DynFaceMaskId = Shader.PropertyToID("_WireDynFaceMask");
        private readonly float[] _dynFaceMask = new float[MaxSlots];
        private readonly float[] _uploadedDynFaceMask = new float[MaxSlots];
        private bool _hasUploadedDynFaceMask;
        private void UploadNativeMovingActive() =>
            UploadArrayIfChanged(NativeMovingActiveId, _nativeMovingActive,
                _uploadedNativeMovingActive, ref _hasUploadedNativeMovingActive);
        private void UploadNativeMovingRanges() =>
            UploadArrayIfChanged(NativeMovingRangesId, _nativeMovingInvRanges,
                _uploadedNativeMovingRanges, ref _hasUploadedNativeMovingRanges);
        private void ReleaseNativeMovingResources()
        {
            if (_nativeMovingNear != null) _nativeMovingNear.Release();
            if (_nativeMovingFar != null) _nativeMovingFar.Release();
            if (_nativeMovingFlat != null) _nativeMovingFlat.Release();
            if (_nativeMovingCopyMat != null) Destroy(_nativeMovingCopyMat);
            _nativeMovingNear = _nativeMovingFar = _nativeMovingFlat = null;
            _nativeMovingCopyMat = null;
            System.Array.Clear(_nativeMovingActive, 0, MaxSlots);
            UploadNativeMovingActive();
        }
        private bool EnsureNativeMovingTier(bool near)
        {
            if (_nativeMovingFailed || NativeCopyShader == null) return false;
            if (!SupportsShadowmap())
            {
                _nativeMovingFailed = true;
                Plugin.Log.LogWarning("[native-moving] Shadowmap unsupported; point lights keep Valheim's own shadows.");
                return false;
            }
            RenderTexture source = near ? _dynMaps : _farDynMaps;
            if (source == null || !source.IsCreated()) return false;
            int width = _movRes; // the moving maps' size
            int slices = near ? _dynNearCapacity : _dynFarCapacity;
            RenderTexture target = near ? _nativeMovingNear : _nativeMovingFar;
            if (target != null && target.IsCreated() && target.width == width && target.volumeDepth == 6 * slices)
                return true;
            RenderTexture oldNative = target;
            int oldCubes = oldNative != null && oldNative.IsCreated() ? oldNative.volumeDepth / 6 : 0;
            // 16-bit depth: the maps it's converted from are 16-bit (RGHalf), more bits would hold nothing
            target = new RenderTexture(width, width, NativeDepthBits, RenderTextureFormat.Shadowmap)
            {
                dimension = TextureDimension.CubeArray, volumeDepth = slices * 6,
                useMipMap = false, filterMode = FilterMode.Bilinear,
                name = near ? "WireNativeMovingNearDepth" : "WireNativeMovingFarDepth"
            };
            if (!target.Create())
            {
                target.Release();
                _nativeMovingFailed = true;
                Plugin.Log.LogWarning("[native-moving] Depth array allocation failed; point lights keep Valheim's own shadows.");
                return false;
            }
            if (oldNative != null && oldCubes > 0)
            {
                // Preserve the native comparison depth of every populated
                // physical cube during sparse-pool growth (whole faces).
                int[] owners = near ? _dynNearOwners : _dynFarOwners;
                for (int cube = 0; cube < oldCubes; cube++)
                {
                    int logical = owners[cube];
                    if (logical < 0 || _nativeMovingActive[logical] <= 0.5f) continue;
                    for (int face = 0; face < 6; face++)
                        Graphics.CopyTexture(oldNative, cube * 6 + face, 0,
                            target, cube * 6 + face, 0);
                }
                oldNative.Release();
                Destroy(oldNative);
            }
            if (near) _nativeMovingNear = target; else _nativeMovingFar = target;
            Shader.SetGlobalTexture(near ? NativeMovingNearId : NativeMovingFarId, target);
            Plugin.Note("[native-moving] " + (near ? "NEAR" : "FAR") +
                " comparison depth array ready: " + slices + " slots, " + width + "px faces.");
            return true;
        }
        // src/srcSlice: where the face was drawn (its slot's cube in the colour array, or the
        // native-only scratch cube); cube/face: where it goes in the depth array.
        private bool QueueNativeMovingFace(Tracked t, RenderTexture src, int srcSlice, int cube, int face, RectInt touched)
        {
            // Caller already validated the native tier once for this light.
            // Retain the cheap failure guard: the scratch texture can
            // still fail to allocate on the first face of this batch.
            bool near = t.Slot < _near;
            if (_nativeMovingFailed ||
                (near ? _nativeMovingNear == null : _nativeMovingFar == null))
                return false;
            if (_nativeMovingFlat == null || _nativeMovingFlat.width != src.width)
            {
                if (_nativeMovingFlat != null) _nativeMovingFlat.Release();
                _nativeMovingFlat = new RenderTexture(src.width, src.width, 0, RenderTextureFormat.RFloat)
                {
                    dimension = TextureDimension.Tex2D, useMipMap = false,
                    filterMode = FilterMode.Point, name = "WireMovingDepthConversionScratch"
                };
                if (!_nativeMovingFlat.Create())
                {
                    _nativeMovingFailed = true;
                    ReleaseNativeMovingResources();
                    return false;
                }
            }
            if (_nativeMovingCopyMat == null)
                _nativeMovingCopyMat = new Material(NativeCopyShader) { hideFlags = HideFlags.HideAndDontSave };
            RenderTexture dst = near ? _nativeMovingNear : _nativeMovingFar;
            int slice = cube * 6 + face;
            // The source draw and both conversion steps run in-order in the
            // SAME GPU command buffer, avoiding readback, stalls and extra CPU.
            // The direct moving-caster pass drew only a small scissored rect
            // on this face; copying and converting all of it for every changed light
            // and face was far more than changed.
            // Copy and convert only pixels actually changed. Empty/full-face
            // and non-direct fallbacks stay exactly as before.
            bool partial = touched.width > 0 && touched.height > 0 &&
                touched.x >= 0 && touched.y >= 0 &&
                touched.xMax <= src.width && touched.yMax <= src.height &&
                (touched.width < src.width || touched.height < src.height);
            // A bundle with the direct pass (2) reads the drawn face from its cube array itself;
            // otherwise the face is copied to a flat texture first, as before.
            bool direct = _nativeMovingCopyMat.passCount > 2 && src.dimension == TextureDimension.CubeArray;
            if (direct)
            {
                _frameCb.SetGlobalTexture(NativeMovingCubeId, src);
                _frameCb.SetGlobalFloat(MovingFaceId, srcSlice % 6);
                _frameCb.SetGlobalFloat(MovingCubeIndexId, srcSlice / 6);
                _frameCb.SetGlobalFloat(MovingResId, src.width);
            }
            else if (partial)
                _frameCb.CopyTexture(src, srcSlice, 0,
                    touched.x, touched.y, touched.width, touched.height,
                    _nativeMovingFlat, 0, 0, touched.x, touched.y);
            else
                _frameCb.CopyTexture(src, srcSlice, 0, _nativeMovingFlat, 0, 0);
            _frameCb.SetRenderTarget(new RenderTargetIdentifier(dst, 0, CubemapFace.Unknown, slice));
            if (!direct) _frameCb.SetGlobalTexture(NativeMovingSourceId, _nativeMovingFlat);
            _frameCb.SetGlobalFloat(NativeInvRangeId, 1f / Mathf.Max(1f, Range(t)));
            if (partial)
                _frameCb.EnableScissorRect(new Rect(touched.x, touched.y, touched.width, touched.height));
            _frameCb.DrawProcedural(Matrix4x4.identity, _nativeMovingCopyMat, direct ? 2 : 1, MeshTopology.Triangles, 3);
            if (partial)
                _frameCb.DisableScissorRect();
            return true;
        }
        private void InitNativeMovingSlot(Tracked t, int cube)
        {
            RenderTexture dst = t.Slot < _near ? _nativeMovingNear : _nativeMovingFar;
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
        private static readonly int NativeActiveId = Shader.PropertyToID("_WireNativeActive");
        private static readonly int NativeRangesId = Shader.PropertyToID("_WireNativeInvRanges");

        private void ReleaseNativeResources()
        {
            System.Array.Clear(_nativeActive, 0, MaxSlots);
            Shader.SetGlobalFloatArray(NativeActiveId, _nativeActive);
            // Direct shader reset bypasses UploadArrayIfChanged: force next sync.
        }





        // A staged re-render that won't finish (slot lost, item started rolling).
        private void AbortStage(Tracked t)
        {
            DropTierRender(t);
            t.StagedNativeReady = false;
            if (!t.Staged)
                return;
            if (!t.Center.Equals(t.CacheCenter))
            {
                // A cancelled rebuild must not relabel the old depth map.
                t.Center = t.CacheCenter;
                t.DoorPrepared = false;
                t.SizeOnly = false;
            }
            t.Staged = false;
        }


        private static readonly int NearCountId = Shader.PropertyToID("_WireNearCount");
        private int _resolution;
        private bool _rendering;
        // Shadow maps still waiting to be drawn (the benchmark waits for them before measuring the mod).
        internal static bool Drawing => Instance != null && Instance._rendering;

        internal static int SlotCount => Mathf.Clamp(Plugin.Slots, 1, NearMax);
        internal static int FarCount => Mathf.Clamp(Plugin.FarSlots, 0, FarMax);
        // Ultra-distant slots share the distant tier's maps (same resolution), after
        // its own slots; together they must fit the distant tier's maximum.
        internal static int UltraCount => Mathf.Clamp(Plugin.UltraSlots, 0, FarMax - FarCount);
        private int UltraStart => _slots.Length - _ultra;
        private int _ultra;
        private int _near; // slots below this use the full-size maps

        // ---- Setup ----

        private void Awake()
        {
            Instance = this;
            InvokeRepeating(nameof(Reassign), 1f, 1f);
            InvokeRepeating(nameof(ForgetGoneCharacters), 10f, 10f);
        }

        private void OnDestroy()
        {
            _active = false;
            LitRelease();
            Occlusion.Disable();
            SeenRelease();
            s_entryBuf?.Release(); s_entryBuf = null;
            TiledRelease();
            JobsShutdown();
            DestroyDrawCopies();

            ReleaseAll();
            foreach (Tracked t in Lights)
                Unsuppress(t);
            ReleaseNativeResources();
            _nativeCopyCb?.Release();
            ReleaseNativeMovingResources();
            ReleaseTiers();
            if (_movScratch != null) _movScratch.Release();
            if (_movRipple != null) _movRipple.Release();
            if (_dynMaps != null) _dynMaps.Release();

            if (_farDynMaps != null) _farDynMaps.Release();

            _frameCb?.Release();
            Stands.Clear();
            PendingStands.Clear();
            StandVisuals.Clear();
            Drops.Clear();
            DropVisuals.Clear();
            PlacedDrops.Clear();
            LostDrops.Clear();
            Instance = null;
        }

        private static readonly List<Character> GoneCharacterScratch = new List<Character>(16);
        private void ForgetGoneCharacters()
        {
            // Reuse the same cleanup list instead of allocating one on each
            // existing 10-second cleanup event in long play sessions.
            if (CharacterRenderers.Count == 0) return;
            GoneCharacterScratch.Clear();
            foreach (var kv in CharacterRenderers)
                if (kv.Key == null) GoneCharacterScratch.Add(kv.Key);
            foreach (Character c in GoneCharacterScratch)
                CharacterRenderers.Remove(c);
        }

        // Video memory. Maps that don't fit push the game's textures out to system memory, and
        // everything slows. The maps may take what Windows' budget for the game leaves free
        // (MapBudget); without that budget, a fifth of the card (a judgement value, no source).
        // What doesn't fit is given up in this order: moving maps (down to 6 near and 2
        // distant lights), near slots (down to 12), near resolution (halved, down to 512), near slots (down
        // to 8). Sizes as allocated below (Need).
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
        private int _nearMovingCap = NearMax, _farMovingCap = Plugin.FarMovingLights;
        private int _fitKey = int.MinValue, _fitRes, _fitSlots, _fitNearMoving, _fitFarMoving;
        private long _fitBudget; // MapBudget when the sizes were last worked out

        // Bytes a texel, as allocated below. The cached and moving maps are kept only as 16-bit
        // comparison depth (2 B); the colour versions (RHalf 2 B, RGHalf 4 B) are scratch faces and
        // one moving scratch cube (RFloat, 24 B a texel for its 6 faces). Scratch faces: front/back
        // cubes with 16-bit depth (4 B x 6 x 2), two flat faces (2 B x 2), the native copy flat
        // (2 B), the native stage cube (2 B x 6) and the moving flat (4 B).
        // The depth buffers for rippled pieces (OnePass): 32-bit, one a size of the four sized maps
        // (a half, a quarter, an eighth as wide) and one the moving maps' size; 4 B x (1 + 1/4 + 1/16 +
        // 1/64 + 1) a texel of the near size, 149 / 16.
        private static long Need(int res, int slots, int far, int farRes, int moving)
        {
            long r2 = (long)res * res, f2 = (long)farRes * farRes, ripple = r2 * 149 / 16;
            return slots * 6 * r2 * 2 + far * 6 * f2 * 2 + moving * 6 * r2 * 2 + r2 * (48 + 4 + 2 + 12 + 4 + 24) + f2 * (48 + 4 + 2 + 12) + ripple;
        }

        // Every map as native comparison depth: needs the depth conversion shaders (the combine
        // shader's depth pass), the Shadowmap format and the direct moving-shadow draws. Anything
        // failing at runtime gives the lights Valheim's shadows at the next reassignment.
        private bool CanKeepDepthMaps() =>
            !_nativeMovingFailed && NativeCopyShader != null &&
            CombineShader != null && CombineShader.passCount >= 4 && SupportsShadowmap();
        private RenderTexture _movScratch; // moving shadows are drawn here, then converted
        private int _movRes;

        private static RenderTexture CubeArray(int res, int cubes, RenderTextureFormat format, string name)
        {
            var rt = new RenderTexture(res, res, 0, format)
            {
                dimension = TextureDimension.CubeArray, volumeDepth = 6 * Mathf.Max(1, cubes),
                useMipMap = false, filterMode = FilterMode.Point, name = name
            };
            rt.Create();
            return rt;
        }

        private void FitToMemory(ref int res, ref int slots, int far, int farRes)
        {
            // Worked out again only when the settings change: a budget that moves a little mustn't
            // throw every map away. Pools still follow it as they grow (GrowPool).
            int key = (res * 31 + slots) * 31 + far;
            if (key != _fitKey)
            {
                _fitKey = key;
                int r = res, s = slots, nm = slots, fm = Mathf.Min(Plugin.FarMovingLights, Mathf.Max(1, far));
                long budget = MapBudget(_tiered ? _heldFixed + PoolBytes() : 0L);
                while (Need(r, s, far, farRes, nm + fm) > budget)
                    {
                        if (nm > 6) nm = Mathf.Max(6, nm - 2);
                        else if (fm > 2) fm--;
                        else if (s > 12) { s = Mathf.Max(12, s - 4); nm = Mathf.Min(nm, s); }
                        else if (r > 512) r /= 2;
                        else if (s > 8) { s--; nm = Mathf.Min(nm, s); }
                        else break;
                    }
                _fitRes = r; _fitSlots = s; _fitNearMoving = nm; _fitFarMoving = fm; _fitBudget = budget;
                Plugin.Log.LogInfo("Video memory for shadow maps " + (budget >> 20) + " MB: up to ~" + (Need(r, s, far, farRes, nm + fm) >> 20) +
                    " MB (" + s + " near lights at " + r + " px, moving shadows for " + nm + " near and " + fm + " distant lights).");
            }
            res = _fitRes;
            slots = _fitSlots;
            _nearMovingCap = _fitNearMoving;
            _farMovingCap = _fitFarMoving;
        }

        // One way to keep shadow maps: each light's map sized by the screen, kept once as 16-bit
        // depth in a pool of its size, both sides of a face drawn in one render (Tiers, OnePass).
        // The near/far arrays, their colour copies and the two-render faces that came before it are
        // gone. A GPU or bundle that can't do it gets the game's own point-light shadows instead.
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
            int res = 1024;
            int slots = SlotCount, far = FarCount, ultra = UltraCount;
            int farRes = res / 4;
            FitToMemory(ref res, ref slots, far + ultra, farRes);
            if (_tiered && _resolution == res && _near == slots && _slots.Length == slots + far + ultra && _ultra == ultra &&
                _dynMaps != null && _farDynMaps != null && _movRes == res)
                return true;
            _movRes = res;
            ReleaseAll();
            _resolution = res;
            _near = slots;
            _ultra = ultra;
            far += ultra;
            _slots = new Tracked[slots + far];
            // Moving-shadow pools at their full size from the start: the memory share already
            // counts them whole (FitToMemory), and growing them as lights need them meant a new
            // texture and a copy of every moving map, several times over on arriving at a base.
            _dynNearCapacity = Mathf.Max(1, Mathf.Min(slots, _nearMovingCap));
            _dynFarCapacity = Mathf.Max(1, Mathf.Min(far, _farMovingCap));
            ResetDynPool();
            Shader.SetGlobalFloat("_WireDynRes", res);

            // The cached maps' pools: what's left of the memory budget after the moving maps and scratch.
            long r2 = (long)res * res;
            long other = (long)(_fitNearMoving + _fitFarMoving) * 6 * r2 * 2 + r2 * 2 * 24
                + (SystemInfo.supportsGeometryShaders ? r2 * 4 * 6 * (ScratchCubes - 1) : 0); // the batch's extra scratch cubes (RFloat)
            _heldFixed = other;
            _tiered = SetUpTiers(System.Math.Max(_fitBudget - other, 0L));
            if (!_tiered)
            {
                ReleaseTiers();
                _tiersFailed = true;
                Plugin.Log.LogWarning("Couldn't make the shadow map pools; point lights keep the game's own shadows.");
                return false;
            }

            // Moving shadows: drawn into one scratch cube, kept only as depth (EnsureNativeMovingTier).
            // The colour arrays the shader still declares stay tiny.
            ReleaseNativeMovingResources();
            if (_dynMaps != null) _dynMaps.Release();
            if (_farDynMaps != null) _farDynMaps.Release();
            if (_movScratch != null) { _movScratch.Release(); Destroy(_movScratch); _movScratch = null; }
            if (_movRipple != null) { _movRipple.Release(); _movRipple = null; }
            _dynMaps = CubeArray(16, 1, RenderTextureFormat.RGHalf, "WireDynShadowMaps");
            _farDynMaps = CubeArray(16, 1, RenderTextureFormat.RGHalf, "WireFarDynShadowMaps");
            _movScratch = CubeArray(res, SystemInfo.supportsGeometryShaders ? ScratchCubes : 1, RenderTextureFormat.RFloat, "WireMovingScratch"); // room for a batch (Batching); full floats for the 2 mm bias
            if (!_dynMaps.IsCreated() || !_farDynMaps.IsCreated() || !_movScratch.IsCreated())
            {
                Plugin.Log.LogError("Couldn't create moving-shadow maps at " + res + " px.");
                return false;
            }
            Shader.SetGlobalTexture(DynMapsId, _dynMaps);
            Shader.SetGlobalTexture(FarDynMapsId, _farDynMaps);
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
