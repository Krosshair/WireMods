using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.PostProcessing;
using UnityEngine.UI;

namespace WiresUpscalers
{
    // On the game's camera. The game renders at its own render scale (graphics settings); the chosen
    // upscaler takes that image, its depth and motion, and makes the screen-size picture, which then
    // stands in for the game's own stretched one. At 100% render scale it's the upscaler's native
    // anti-aliasing (DLAA and the like).
    [RequireComponent(typeof(Camera))]
    internal sealed class UpscaleRenderer : MonoBehaviour
    {
        private static readonly List<UpscaleRenderer> All = new List<UpscaleRenderer>(2);
        private Camera _cam;
        private PostProcessingBehaviour _post;
        private RenderTexture _color, _depth, _motion, _output, _sharp, _final;
        private System.IntPtr _colorPtr, _depthPtr, _motionPtr, _outputPtr;
        private int _inW, _inH, _outW, _outH;
        private bool _reset = true, _jittered, _oldTransparentJitter, _aaOff, _oldAa;
        private Vector2 _jitter;
        private int _jitterIndex;
        private readonly List<RawImage> _shown = new List<RawImage>(2);
        private Upscaler _last;
        // looked up by name once, not every frame
        private static readonly int DepthId = Shader.PropertyToID("_CameraDepthTexture"), MotionId = Shader.PropertyToID("_CameraMotionVectorsTexture");

        private void Awake()
        {
            _cam = GetComponent<Camera>();
            _post = GetComponent<PostProcessingBehaviour>();
            All.Add(this);
        }

        private void OnDestroy() { Release(); All.Remove(this); }

        internal static void SettingsChanged()
        {
            foreach (UpscaleRenderer r in All) if (r != null) r.Release();
            Native.Release();
        }

        private bool Active => Plugin.Current != Upscaler.None && Native.Has(Plugin.Current);

        private static float Halton(int i, int b)
        {
            float f = 1f, r = 0f;
            for (; i > 0; i /= b) { f /= b; r += f * (i % b); }
            return r;
        }

        // A sub-pixel shift of the view each frame (the upscaler gathers detail from these over time).
        private void OnPreCull()
        {
            _jittered = false;
            if (!Active || _inW < 1) return;
            _cam.depthTextureMode |= DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
            float ratio = _outW / (float)_inW;
            int phases = Mathf.Clamp(Mathf.CeilToInt(8f * ratio * ratio), 8, 128);
            _jitterIndex = (_jitterIndex + 1) % phases;
            _jitter = new Vector2(Halton(_jitterIndex + 1, 2) - .5f, Halton(_jitterIndex + 1, 3) - .5f);
            _cam.ResetProjectionMatrix();
            Matrix4x4 p = _cam.projectionMatrix;
            _cam.nonJitteredProjectionMatrix = p;
            p.m02 += 2f * _jitter.x / _inW;
            p.m12 += 2f * _jitter.y / _inH;
            _oldTransparentJitter = _cam.useJitteredProjectionMatrixForTransparentRendering;
            _cam.projectionMatrix = p;
            _cam.useJitteredProjectionMatrixForTransparentRendering = true;
            _jittered = true;
        }

        private void OnPostRender()
        {
            if (!_jittered) return;
            _cam.ResetProjectionMatrix();
            _cam.nonJitteredProjectionMatrix = _cam.projectionMatrix;
            _cam.useJitteredProjectionMatrixForTransparentRendering = _oldTransparentJitter;
            _jittered = false;
        }

        private static RenderTexture Make(int w, int h, RenderTextureFormat f, bool uav, string name)
        {
            var rt = new RenderTexture(w, h, 0, f, RenderTextureReadWrite.Linear)
            { name = name, enableRandomWrite = uav, antiAliasing = 1, filterMode = FilterMode.Bilinear };
            rt.Create();
            return rt;
        }

        // Our own copies of the inputs: the image effect's source changes from frame to frame, and the
        // native side wants the same textures each time.
        private void Ensure(int inW, int inH)
        {
            int outW = Screen.width, outH = Screen.height;
            if (_color != null && inW == _inW && inH == _inH && outW == _outW && outH == _outH) return;
            Release();
            _inW = inW; _inH = inH; _outW = outW; _outH = outH;
            _color = Make(inW, inH, RenderTextureFormat.ARGBHalf, false, "Wire upscale color");
            _depth = Make(inW, inH, RenderTextureFormat.RFloat, false, "Wire upscale depth");
            _motion = Make(inW, inH, RenderTextureFormat.RGHalf, false, "Wire upscale motion");
            _output = Make(outW, outH, RenderTextureFormat.ARGBHalf, true, "Wire upscale output");
            // asked once per texture: it waits for the render thread
            _colorPtr = _color.GetNativeTexturePtr(); _depthPtr = _depth.GetNativeTexturePtr();
            _motionPtr = _motion.GetNativeTexturePtr(); _outputPtr = _output.GetNativeTexturePtr();
            _reset = true;
        }

        // At native size (DLAA) the upscaler runs where the game's own anti-aliasing would: first thing in
        // the post-processing, on the scene's light before bloom, depth of field, tonemapping and grain.
        // Upscalers want that picture, not the finished one. Below 100% render scale the game's picture
        // goes through a stretch buffer and everything after the post-processing is part of it, so
        // that stays the late path.
        private static readonly System.Action<PostProcessingBehaviour, RenderTexture, RenderTexture> PostImage =
            (System.Action<PostProcessingBehaviour, RenderTexture, RenderTexture>)System.Delegate.CreateDelegate(
                typeof(System.Action<PostProcessingBehaviour, RenderTexture, RenderTexture>),
                AccessTools.Method(typeof(PostProcessingBehaviour), "OnRenderImage"));
        private bool _early, _inside;

        private bool TryEarly(PostProcessingBehaviour post, RenderTexture source, RenderTexture destination)
        {
            if (_inside || !Active || source == null || _cam.targetTexture != null ||
                source.width != Screen.width || source.height != Screen.height) return false;
            RenderTexture up = Upscale(source);
            if (up == null) return false;
            _early = true;
            _inside = true;
            try { PostImage(post, up, destination); }
            finally { _inside = false; }
            return true;
        }

        [HarmonyPatch(typeof(PostProcessingBehaviour), "OnRenderImage")]
        private static class EarlyPass
        {
            private static bool Prefix(PostProcessingBehaviour __instance, RenderTexture source, RenderTexture destination)
            {
                foreach (UpscaleRenderer r in All)
                    if (r != null && r._post == __instance) return !r.TryEarly(__instance, source, destination);
                return true;
            }
        }

        // Applying any graphics setting sets all of them again, the game's own anti-aliasing included.
        // It stays off while an upscaler runs; what the game asked for is kept for when that stops.
        [HarmonyPatch(typeof(CameraEffects), "SetAntiAliasing")]
        private static class GameAntiAliasing
        {
            private static void Postfix(CameraEffects __instance, bool enabled)
            {
                UpscaleRenderer r = __instance.GetComponent<UpscaleRenderer>();
                if (r == null || !r._aaOff) return;
                r._oldAa = enabled;
                r._post.profile.antialiasing.enabled = false;
            }
        }

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (_early)
            {
                // already done before the post-processing; this is its finished picture
                _early = false;
                Graphics.Blit(source, destination);
                return;
            }
            RenderTexture up = Upscale(source);
            if (up == null) Graphics.Blit(source, destination);
            else if (_cam.targetTexture != null)
            {
                // scaled rendering: the game stretches its target onto the screen; ours goes there instead
                Show();
                Graphics.Blit(source, destination);
            }
            else Graphics.Blit(up, destination);
        }

        // The upscaled picture of this frame's source, or null when not upscaling.
        private RenderTexture Upscale(RenderTexture source)
        {
            Upscaler u = Plugin.Current;
            if (u != _last) { _last = u; _reset = true; }
            Texture depth = Shader.GetGlobalTexture(DepthId);
            Texture motion = Shader.GetGlobalTexture(MotionId);
            if (!Active || source == null || depth == null || motion == null)
            {
                Restore();
                return null;
            }
            Ensure(source.width, source.height);
            Graphics.Blit(source, _color);
            Graphics.Blit(depth, _depth);
            Graphics.Blit(motion, _motion);

            var p = new Native.Params
            {
                backend = (int)u,
                model = Plugin.DlssModel.Value,
                inW = _inW, inH = _inH, outW = _outW, outH = _outH,
                color = _colorPtr, depth = _depthPtr, motion = _motionPtr, output = _outputPtr,
                // DLSS takes the shift the other way round from the projection; FSR and XeSS as applied
                jitterX = u == Upscaler.DLSS ? -_jitter.x : _jitter.x,
                jitterY = u == Upscaler.DLSS ? -_jitter.y : _jitter.y,
                mvScaleX = -_inW, mvScaleY = -_inH,
                frameTimeMs = Time.unscaledDeltaTime * 1000f,
                cameraNear = _cam.nearClipPlane, cameraFar = _cam.farClipPlane,
                fovY = _cam.fieldOfView * Mathf.Deg2Rad,
                reset = _reset ? 1 : 0,
                hdr = _cam.allowHDR ? 1 : 0,
                depthInverted = SystemInfo.usesReversedZBuffer ? 1 : 0
            };
            Native.Evaluate(ref p);
            _reset = false;
            if (Time.frameCount % 120 == 0) Native.LogMessage();

            // the game's own anti-aliasing would blur what the upscaler resolved
            if (!_aaOff && _post != null && _post.profile != null)
            {
                _oldAa = _post.profile.antialiasing.enabled;
                _post.profile.antialiasing.enabled = false;
                _aaOff = true;
            }
            _final = _output;
            float s = Mathf.Clamp01(Plugin.Sharpness.Value);
            Material rcas = s > 0f ? Rcas() : null;
            if (rcas != null)
            {
                // AMD's RCAS on the upscaled picture, strength as AMD's upscaler maps it: 2 - 2 * sharpness stops
                if (_sharp == null) _sharp = Make(_outW, _outH, RenderTextureFormat.ARGBHalf, false, "Wire upscale sharpened");
                rcas.SetFloat(ConId, Mathf.Pow(2f, -(2f - 2f * s)));
                Graphics.Blit(_output, _sharp, rcas);
                _final = _sharp;
            }
            return _final;
        }

        private static readonly int ConId = Shader.PropertyToID("_Con");
        private static Material s_rcas;
        private static bool s_rcasLoaded;

        // The RCAS shader, from the bundle inside this DLL; loaded once.
        private static Material Rcas()
        {
            if (s_rcasLoaded) return s_rcas;
            s_rcasLoaded = true;
            using (System.IO.Stream stream = typeof(UpscaleRenderer).Assembly.GetManifestResourceStream("wirercas.bundle"))
            {
                if (stream == null) { Plugin.Warn("Sharpening not available: the shader bundle is missing."); return null; }
                var bytes = new System.IO.MemoryStream();
                stream.CopyTo(bytes);
                AssetBundle bundle = AssetBundle.LoadFromMemory(bytes.ToArray());
                Shader shader = null;
                if (bundle != null)
                    foreach (Shader sh in bundle.LoadAllAssets<Shader>())
                        if (sh.name == "Hidden/WiresRcas") shader = sh;
                if (shader == null || !shader.isSupported) { Plugin.Warn("Sharpening not available: the shader didn't load."); return null; }
                s_rcas = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            return s_rcas;
        }

        private void Show()
        {
            // Already showing ours: nothing to look for (this runs every frame while scaled, and the
            // search below goes through the whole scene).
            bool showing = _shown.Count > 0;
            foreach (RawImage raw in _shown)
                if (raw == null || raw.texture != _final) { showing = false; break; }
            if (showing) return;
            foreach (FrameBufferScaler s in FindObjectsByType<FrameBufferScaler>(FindObjectsSortMode.None))
            {
                RawImage raw = s != null ? s.GetComponent<RawImage>() : null;
                if (raw == null || (raw.texture != _cam.targetTexture && raw.texture != _output && raw.texture != _sharp)) continue;
                raw.texture = _final;
                if (!_shown.Contains(raw)) _shown.Add(raw);
            }
        }

        // The game's own picture back.
        private void Restore()
        {
            foreach (RawImage raw in _shown)
                if (raw != null && (raw.texture == _output || raw.texture == _sharp)) raw.texture = _cam.targetTexture;
            _shown.Clear();
            if (_aaOff && _post != null && _post.profile != null) _post.profile.antialiasing.enabled = _oldAa;
            _aaOff = false;
        }

        private void Release()
        {
            Restore();
            foreach (RenderTexture rt in new[] { _color, _depth, _motion, _output, _sharp })
                if (rt != null) { rt.Release(); Destroy(rt); }
            _color = _depth = _motion = _output = _sharp = _final = null;
            _inW = _inH = _outW = _outH = 0;
            _reset = true;
        }
    }
}
