using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using UnityEngine.PostProcessing;
using DepthOfField = UnityStandardAssets.ImageEffects.DepthOfField;

namespace WiresShakeItUp
{
    // Lens effect on the main camera: depth of field measured like a real lens (diopters). Replaces
    // Valheim's DoF while the in-game Depth of Field setting is on. Drawn inside Valheim's post
    // processing, after its anti-aliasing (or the upscaler) and before bloom, tonemapping and grain, so
    // blurred lights keep their brightness and the grain stays sharp. If the shader bundle can't load,
    // Valheim's DoF stays with the smoothed focus from DepthOfFieldPatch.
    internal sealed class LensEffect : MonoBehaviour
    {
        private const string BundleResource = "wirecameratweaks.bundle";

        // Post Processing v2 sizes its ring kernel's max blur as 4 px per ring past the first, + 6 px
        // in screen pixels (more and the gaps show). The shader has 6 rings.
        private const float MaxBlurPixels = 4f * (6 - 1) + 6f;
        // Player capsule radius (Player.prefab).
        private const float PlayerRadius = 0.49f;
        // The autofocus point: 2 degrees across at a 60 degree view, as a share of the screen height
        // (half of it, tan 1 / (2 tan 30)). The size Cyberpunk's Focus mod probes.
        private const float FocusRadius = 0.01512f;

        private static Material _material;
        private static bool _loadTried;

        internal static LensEffect Instance;

        private Camera _camera;
        private CameraEffects _effects;
        private PostProcessingBehaviour _post;
        private DepthOfField _vanillaDof;
        private bool _vanillaWanted;
        private bool _dofOn;
        private RenderTexture _focusA;
        private RenderTexture _focusB;
        private float _lastTime = -1f;
        private bool _onPlayer;
        private Vector2 _jitter;
        private WideLensEffect _wide;
        private MotionBlurEffect _motion;
        // What the lens values on the material were worked out for.
        private int _lensWidth;
        private int _lensHeight;
        private float _lensFov;

        private static readonly int FocusId = Shader.PropertyToID("_WireFocus");
        private static readonly int BlurId = Shader.PropertyToID("_WireBlur");
        private static readonly int BackId = Shader.PropertyToID("_WireBack");
        private readonly RenderBuffer[] _layers = new RenderBuffer[2];
        private static readonly int SmallTilesId = Shader.PropertyToID("_WireSmallTiles");
        private static readonly int TilesId = Shader.PropertyToID("_WireTiles");
        private static readonly int TileOutId = Shader.PropertyToID("_WireTileOut");
        private static readonly int TileScaleId = Shader.PropertyToID("_WireTileScale");
        private static readonly int JitterId = Shader.PropertyToID("_WireJitter");
        private static readonly int ExcludeId = Shader.PropertyToID("_WireExclude");
        private static readonly int PlayerId = Shader.PropertyToID("_WirePlayer");
        private static readonly int OnPlayerId = Shader.PropertyToID("_WireOnPlayer");
        private static readonly int KInId = Shader.PropertyToID("_WireKIn");
        private static readonly int KOutId = Shader.PropertyToID("_WireKOut");
        private static readonly int NearOnId = Shader.PropertyToID("_WireNearOn");
        private static readonly int FarCapId = Shader.PropertyToID("_WireFarCap");
        private static readonly int CocScaleId = Shader.PropertyToID("_WireCocScale");
        private static readonly int MaxRadiusId = Shader.PropertyToID("_WireMaxRadius");
        private static readonly int CocId = Shader.PropertyToID("_WireCoc");
        private static readonly int FocusAreaId = Shader.PropertyToID("_WireFocusArea");
        private static readonly int BarrelId = Shader.PropertyToID("_WireBarrel");

        private static readonly AccessTools.FieldRef<PostProcessingBehaviour, RenderTextureFactory> TexturesRef =
            AccessTools.FieldRefAccess<PostProcessingBehaviour, RenderTextureFactory>("m_RenderTextureFactory");
        private static readonly AccessTools.FieldRef<PostProcessingBehaviour, TaaComponent> TaaRef =
            AccessTools.FieldRefAccess<PostProcessingBehaviour, TaaComponent>("m_Taa");

        internal static bool Ready => LoadMaterial() != null;
        internal static Material Material => _material;

        private static Material LoadMaterial()
        {
            if (_loadTried) return _material;
            _loadTried = true;
            using (Stream stream = typeof(LensEffect).Assembly.GetManifestResourceStream(BundleResource))
            {
                if (stream == null)
                {
                    Plugin.Log.LogWarning("Lens shader bundle missing, using Valheim's depth of field.");
                    return null;
                }
                var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                AssetBundle bundle = AssetBundle.LoadFromMemory(bytes.ToArray());
                Shader shader = bundle != null ? bundle.LoadAsset<Shader>("Assets/Shaders/WireLens.shader") : null;
                if (shader == null || !shader.isSupported)
                {
                    Plugin.Log.LogWarning("Lens shader failed to load, using Valheim's depth of field.");
                    return null;
                }
                _material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            return _material;
        }

        internal void Init(CameraEffects effects, DepthOfField vanillaDof)
        {
            _effects = effects;
            _vanillaDof = vanillaDof;
            _post = GetComponent<PostProcessingBehaviour>();
            _vanillaWanted = vanillaDof != null && vanillaDof.enabled;
            _wide = GetComponent<WideLensEffect>();
            if (_wide == null) _wide = gameObject.AddComponent<WideLensEffect>();
            Refresh();
        }

        internal void SetVanillaWanted(bool wanted)
        {
            _vanillaWanted = wanted;
            Refresh();
        }

        internal void Refresh()
        {
            bool ready = Ready;
            _dofOn = ready && BeforeBloomPatch.Found && _post != null && _vanillaWanted && ModConfig.DofEnabled.Value &&
                     ModConfig.DofQuality.Value == ModConfig.DofMode.LensBlur;
            if (_vanillaDof != null)
                _vanillaDof.enabled = _vanillaWanted && !_dofOn;
            _lastTime = -1f;
            enabled = _dofOn;
            _wide.enabled = WideLens.Apply();
        }

        // Aperture or Near Blur changed: work the lens out again on the next frame.
        internal void LensChanged()
        {
            _lensFov = 0f;
        }

        internal static void SetBarrel(float amount)
        {
            _material.SetFloat(BarrelId, amount);
        }

        internal static void Bend(RenderTexture src, RenderTexture dst)
        {
            Graphics.Blit(src, dst, _material, 5);
        }

        private void Awake()
        {
            Instance = this;
            _camera = GetComponent<Camera>();
        }

        private void OnEnable()
        {
            if (_camera != null)
                _camera.depthTextureMode |= DepthTextureMode.Depth;
        }

        // Whoever jitters the camera (the upscaler or Valheim's TAA) does it in OnPreCull and puts the
        // unshifted matrix in nonJitteredProjectionMatrix; both are reset again after the render, so
        // the shift is read here. A clip-space offset d moves the picture by -d / 2 in uv.
        private void OnPreRender()
        {
            Matrix4x4 jittered = _camera.projectionMatrix;
            Matrix4x4 steady = _camera.nonJitteredProjectionMatrix;
            _jitter = new Vector2(jittered.m02 - steady.m02, jittered.m12 - steady.m12) * 0.5f;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            Release(ref _focusA);
            Release(ref _focusB);
        }

        private static void Release(ref RenderTexture rt)
        {
            if (rt == null) return;
            rt.Release();
            Destroy(rt);
            rt = null;
        }

        private static RenderTexture Focus(ref RenderTexture rt)
        {
            if (rt == null || !rt.IsCreated())
            {
                Release(ref rt);
                rt = new RenderTexture(1, 1, 0, RenderTextureFormat.RFloat) { hideFlags = HideFlags.HideAndDontSave };
                rt.Create();
            }
            return rt;
        }

        // Called from Valheim's post processing right before its bloom, with the picture so far.
        // Returns the picture with depth of field and motion blur, or the same one when there's nothing to do.
        internal static RenderTexture BeforeBloom(PostProcessingBehaviour post, RenderTexture picture)
        {
            LensEffect lens = Instance;
            if (lens == null || lens._post != post) return picture;
            if (lens._dofOn && lens.enabled) picture = lens.Draw(picture);
            if (lens._motion == null) lens._motion = lens.GetComponent<MotionBlurEffect>();
            if (lens._motion != null && lens._motion.enabled) lens._motion.Draw(picture);
            return picture;
        }

        private RenderTexture Draw(RenderTexture src)
        {
            Material m = _material;
            float now = Time.unscaledTime;
            bool reset = _lastTime < 0f || now - _lastTime > 0.5f;
            float dt = now - _lastTime;
            _lastTime = now;
            m.SetFloat(KInId, reset ? 1f : Blend(dt, ModConfig.DofBlurInTime.Value));
            m.SetFloat(KOutId, reset ? 1f : Blend(dt, ModConfig.DofClearTime.Value));

            float exclude = 0f, playerDepth = 1f;
            bool onPlayer = false;
            float farCap = 1e6f;
            Player player = Player.m_localPlayer;
            if (player != null)
            {
                // With the camera in their head (first person) there is no player to focus on.
                if (Vector3.Distance(transform.position, player.GetHeadPoint()) >= PlayerRadius)
                {
                    exclude = Vector3.Distance(transform.position, player.GetCenterPoint()) + PlayerRadius;
                    onPlayer = IsSubject(player, out playerDepth);
                }
                // Steering a ship keeps focus out at Valheim's ship minimum.
                if (player.GetControlledShip() != null)
                    farCap = 1f / Mathf.Max(_effects.m_dofMinDistanceShip, 1f);
            }

            // Anti-aliasing or a native-size upscaler has already taken the jitter out of the picture, so
            // depth has to follow. Below 100% render scale an upscaler only gets the picture later: it's
            // still shifted, exactly like the depth.
            bool steady = _camera.targetTexture == null || TaaRef(_post).active;
            RenderTextureFactory textures = TexturesRef(_post);

            int width = src.width, height = src.height;
            int w = Mathf.Max(1, width / 2);
            int h = Mathf.Max(1, height / 2);
            // Nearest blur per 16x16 block of the half-res picture (two 4x4 steps), so the ring
            // blur can skip rings that can't reach anything.
            int aw = (w + 3) / 4, ah = (h + 3) / 4;
            int bw = (aw + 3) / 4, bh = (ah + 3) / 4;
            float fov = _camera.fieldOfView;
            if (fov != _lensFov || width != _lensWidth || height != _lensHeight)
            {
                _lensFov = fov;
                _lensWidth = width;
                _lensHeight = height;
                float tanHalfFov = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
                // Aperture x diopters off focus is the width of the blur one metre away, where the picture is
                // 2 tan(fov / 2) metres high. Half of it for the radius, and half again for half-res pixels.
                m.SetFloat(CocScaleId, ModConfig.DofAperture.Value * 0.001f / (2f * tanHalfFov) * (height * 0.25f));
                m.SetFloat(MaxRadiusId, Mathf.Min(MaxBlurPixels, height * 0.05f) * 0.5f);
                m.SetFloat(NearOnId, ModConfig.DofNearBlur.Value ? 1f : 0f);
                m.SetVector(FocusAreaId, new Vector4(FocusRadius * height / width, FocusRadius, 0f, 0f));
                m.SetVector(TileScaleId, new Vector4(w / (16f * bw), h / (16f * bh), w / (4f * aw), h / (4f * ah)));
            }
            m.SetVector(JitterId, steady ? _jitter : Vector2.zero);
            _onPlayer = onPlayer;
            m.SetFloat(ExcludeId, exclude);
            m.SetFloat(PlayerId, 1f / playerDepth);
            m.SetFloat(OnPlayerId, onPlayer ? 1f : 0f);
            m.SetFloat(FarCapId, farCap);

            RenderTexture oldFocus = Focus(ref _focusA);
            RenderTexture newFocus = Focus(ref _focusB);
            Graphics.Blit(oldFocus, newFocus, m, 0);
            _focusA = newFocus;
            _focusB = oldFocus;
            m.SetTexture(FocusId, newFocus);

            // Every pixel's blur radius, worked out once for all the steps below.
            RenderTexture coc = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.RHalf, RenderTextureReadWrite.Linear);
            coc.filterMode = FilterMode.Point;
            Graphics.Blit(null, coc, m, 7);
            m.SetTexture(CocId, coc);

            RenderTexture prepared = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf);
            RenderTexture gathered = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf);
            RenderTexture blur = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf);
            Graphics.Blit(src, prepared, m, 1);

            RenderTexture tilesA = RenderTexture.GetTemporary(aw, ah, 0, RenderTextureFormat.ARGBHalf);
            RenderTexture tilesB = RenderTexture.GetTemporary(bw, bh, 0, RenderTextureFormat.ARGBHalf);
            tilesA.filterMode = FilterMode.Point;
            tilesB.filterMode = FilterMode.Point;
            m.SetVector(TileOutId, new Vector4(aw, ah, 0, 0));
            Graphics.Blit(prepared, tilesA, m, 6);
            m.SetVector(TileOutId, new Vector4(bw, bh, 0, 0));
            Graphics.Blit(tilesA, tilesB, m, 6);
            RenderTexture tiles = RenderTexture.GetTemporary(bw, bh, 0, RenderTextureFormat.ARGBHalf);
            RenderTexture smallTiles = RenderTexture.GetTemporary(aw, ah, 0, RenderTextureFormat.ARGBHalf);
            tiles.filterMode = FilterMode.Point;
            smallTiles.filterMode = FilterMode.Point;
            Graphics.Blit(tilesB, tiles, m, 14);
            Graphics.Blit(tilesA, smallTiles, m, 14);
            RenderTexture.ReleaseTemporary(tilesA);
            RenderTexture.ReleaseTemporary(tilesB);
            m.SetTexture(TilesId, tiles);
            m.SetTexture(SmallTilesId, smallTiles);

            RenderTexture gatheredBack = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf);
            RenderTexture back = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGBHalf);
            Layers(prepared, gathered, gatheredBack, 2);
            m.SetTexture(BackId, gatheredBack);
            Layers(gathered, blur, back, 3);
            m.SetTexture(BackId, back);
            RenderTexture.ReleaseTemporary(prepared);
            RenderTexture.ReleaseTemporary(gathered);
            RenderTexture.ReleaseTemporary(gatheredBack);
            m.SetTexture(BlurId, blur);

            // From Valheim's own pool: its post processing gives it back when it's done.
            RenderTexture result = textures.Get(width, height, 0, src.format,
                src.sRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);
            Graphics.Blit(src, result, m, 4);
            RenderTexture.ReleaseTemporary(blur);
            RenderTexture.ReleaseTemporary(back);
            RenderTexture.ReleaseTemporary(tiles);
            RenderTexture.ReleaseTemporary(smallTiles);
            RenderTexture.ReleaseTemporary(coc);
            return result;
        }

        // One pass into both layers: what is in front, and what is behind it.
        private void Layers(Texture src, RenderTexture front, RenderTexture back, int pass)
        {
            _layers[0] = front.colorBuffer;
            _layers[1] = back.colorBuffer;
            Graphics.SetRenderTarget(_layers, front.depthBuffer);
            Graphics.Blit(src, _material, pass);
        }

        // Like a camera that looks for faces in the middle of the picture. Valheim keeps the view 0.4 m off
        // the player's eyes, so zoomed in close you look past them and what is there gets the focus.
        // Valheim turns their head after your view up to 90 degrees to either side: then they look at
        // something with you. Past that you look at them. Once picked they may move out a little further, so
        // the bobbing of a step doesn't flip the focus.
        private bool IsSubject(Player player, out float depth)
        {
            Vector3 head = _camera.WorldToViewportPoint(player.GetHeadPoint());
            depth = Mathf.Max(head.z, _camera.nearClipPlane);
            var off = new Vector2((head.x - 0.5f) * _camera.aspect, head.y - 0.5f); // picture heights
            if (player.IsDead() || head.z <= 0f || off.magnitude > (_onPlayer ? 0.18f : 1f / 6f)) // the middle third
                return false;
            return Vector3.Dot(player.transform.forward, transform.forward) < 0f;
        }

        // Fraction to move this frame so a change is 95% done after `settle` seconds.
        private static float Blend(float dt, float settle)
        {
            return 1f - Mathf.Exp(-3f * dt / Mathf.Max(settle, 0.01f));
        }
    }

    // Valheim's post processing: right before it asks whether bloom is on, the picture goes through the lens.
    [HarmonyPatch(typeof(PostProcessingBehaviour), "OnRenderImage")]
    internal static class BeforeBloomPatch
    {
        internal static bool Found;

        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            FieldInfo bloom = AccessTools.Field(typeof(PostProcessingBehaviour), "m_Bloom");
            // "renderTexture = source" is the first thing stored from the source argument
            int store = code.FindIndex(c => c.IsStloc());
            while (store > 0 && !code[store - 1].IsLdarg(1))
                store = code.FindIndex(store + 1, c => c.IsStloc());
            int at = code.FindIndex(c => c.LoadsField(bloom)) - 1;
            if (store <= 0 || at < store || !code[at].IsLdarg(0))
            {
                Plugin.Log.LogWarning("Valheim's post processing has changed, using Valheim's depth of field.");
                return code;
            }
            Found = true;
            object picture = code[store].operand;
            OpCode set = code[store].opcode;
            OpCode get = set == OpCodes.Stloc_0 ? OpCodes.Ldloc_0 : set == OpCodes.Stloc_1 ? OpCodes.Ldloc_1
                : set == OpCodes.Stloc_2 ? OpCodes.Ldloc_2 : set == OpCodes.Stloc_3 ? OpCodes.Ldloc_3
                : set == OpCodes.Stloc_S ? OpCodes.Ldloc_S : OpCodes.Ldloc;
            var first = new CodeInstruction(OpCodes.Ldarg_0);
            first.labels.AddRange(code[at].labels);
            code[at].labels.Clear();
            code.InsertRange(at, new[]
            {
                first,
                new CodeInstruction(get, picture),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(LensEffect), nameof(LensEffect.BeforeBloom))),
                new CodeInstruction(set, picture)
            });
            return code;
        }
    }

    [HarmonyPatch(typeof(CameraEffects), "Awake")]
    internal static class CameraEffectsAwakePatch
    {
        private static readonly AccessTools.FieldRef<CameraEffects, DepthOfField> DofRef =
            AccessTools.FieldRefAccess<CameraEffects, DepthOfField>("m_dof");

        [HarmonyPostfix]
        private static void Postfix(CameraEffects __instance)
        {
            if (__instance.GetComponent<Camera>() == null) return;
            LensEffect lens = __instance.gameObject.GetComponent<LensEffect>();
            if (lens == null)
                lens = __instance.gameObject.AddComponent<LensEffect>();
            lens.Init(__instance, DofRef(__instance));
        }
    }

    [HarmonyPatch(typeof(CameraEffects), "SetDof")]
    internal static class CameraEffectsSetDofPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CameraEffects __instance, bool enabled)
        {
            LensEffect lens = __instance.GetComponent<LensEffect>();
            if (lens != null)
                lens.SetVanillaWanted(enabled || __instance.m_forceDof);
        }
    }
}
