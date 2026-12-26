using HarmonyLib;
using UnityEngine;
using UnityEngine.PostProcessing;

namespace WiresShakeItUp
{
    // Motion blur on the main camera, used while Valheim's Motion Blur setting is on. Drawn after
    // anti-aliasing (or the upscaler) and depth of field, and only where something moves.
    internal sealed class MotionBlurEffect : MonoBehaviour
    {
        // Valheim's: longest smear to either side, as a share of the screen height.
        private const float Longest = 0.05f;

        private Camera _camera;
        private PostProcessingBehaviour _post;
        private bool _wanted;
        private Vector3 _lastPosition;
        private Quaternion _lastRotation;
        private Vector2 _lastView;
        private int _lastFrame = -2;

        private static readonly int SmearId = Shader.PropertyToID("_WireSmear");
        private static readonly int AroundId = Shader.PropertyToID("_WireAround");
        private static readonly int MovedId = Shader.PropertyToID("_WireMoved");
        private static readonly int PrevViewId = Shader.PropertyToID("_WirePrevView");
        private static readonly int ViewId = Shader.PropertyToID("_WireView");
        private static readonly int PictureId = Shader.PropertyToID("_WirePicture");
        private static readonly int TilesId = Shader.PropertyToID("_WireTiles2");
        private static readonly int TileStepId = Shader.PropertyToID("_WireTileStep");
        private static readonly int ShutterId = Shader.PropertyToID("_WireShutter");
        private static readonly int FromId = Shader.PropertyToID("_WireFrom");
        private static readonly int MovementId = Shader.PropertyToID("_CameraMotionVectorsTexture");
        private static readonly int SmearMaxId = Shader.PropertyToID("_WireSmearMax");
        private static readonly int CameraOffId = Shader.PropertyToID("_WireCameraOff");

        private void Awake()
        {
            _camera = GetComponent<Camera>();
            _post = GetComponent<PostProcessingBehaviour>();
        }

        // Valheim's Motion Blur setting.
        internal void SetWanted(bool wanted)
        {
            _wanted = wanted;
            Refresh();
        }

        internal void Refresh()
        {
            bool on = _wanted && _post != null && BeforeBloomPatch.Found && ModConfig.MotionBlurEnabled.Value && LensEffect.Ready;
            if (on) _camera.depthTextureMode |= DepthTextureMode.Depth | DepthTextureMode.MotionVectors;
            if (_post != null && _post.profile != null) _post.profile.motionBlur.enabled = _wanted && !on;
            enabled = on;
        }


        // Blurs the picture in place: tiles where nothing moves are never touched.
        internal void Draw(RenderTexture picture)
        {
            Transform eye = transform;
            Vector3 position = eye.position;
            Quaternion rotation = eye.rotation;
            float tan = Mathf.Tan(_camera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            var view = new Vector2(tan * _camera.aspect, tan);
            // the first frame has nothing to compare with
            bool follows = _lastFrame == Time.frameCount - 1;
            Quaternion back = Quaternion.Inverse(_lastRotation);
            Matrix4x4 toLast = Flip * Matrix4x4.TRS(back * (position - _lastPosition), back * rotation, Vector3.one) * Flip;
            var views = new Vector4(view.x, view.y, _lastView.x, _lastView.y);
            Vector3 oldPosition = _lastPosition;
            Quaternion oldRotation = _lastRotation;
            Vector2 oldView = _lastView;
            _lastPosition = position;
            _lastRotation = rotation;
            _lastView = view;
            _lastFrame = Time.frameCount;
            float strength = ModConfig.MotionBlurStrength.Value;
            Texture movement = Shader.GetGlobalTexture(MovementId);
            if (!follows || strength <= 0f || Time.timeScale == 0f || movement == null) return;

            Material m = LensEffect.Material;
            int width = picture.width, height = picture.height;
            int tile = ((int)(height * Longest) + 7) / 8 * 8;
            int aw = (width + 7) / 8, ah = (height + 7) / 8;
            int bw = (width + tile - 1) / tile, bh = (height + tile - 1) / tile;
            float shutter = Mathf.Min(_post.profile.motionBlur.settings.shutterAngle / 360f * strength, 1f);
            m.SetMatrix(PrevViewId, toLast);
            m.SetVector(ViewId, views);
            m.SetVector(PictureId, new Vector4(width, height, 0f, 0f));
            m.SetFloat(ShutterId, shutter * 0.5f);
            m.SetFloat(SmearMaxId, tile);
            // With the camera still (or fully blurred) Unity's movement is what counts, so the tiles come
            // straight from it and only what moves needs its smear worked out.
            bool camera = ModConfig.MotionBlurCamera.Value < 1f && (position != oldPosition || rotation != oldRotation || view != oldView);
            m.SetFloat(CameraOffId, camera ? 1f - ModConfig.MotionBlurCamera.Value : 0f);

            RenderTexture smear = Small(width, height, RenderTextureFormat.ARGB2101010);
            if (camera) Graphics.Blit(null, smear, m, 8);
            Texture from = camera ? smear : movement;

            RenderTexture eighth = Small(aw, ah, RenderTextureFormat.ARGBHalf);
            RenderTexture tiles = Small(bw, bh, RenderTextureFormat.ARGBHalf);
            RenderTexture around = Small(bw, bh, RenderTextureFormat.ARGBHalf);
            m.SetFloat(FromId, camera ? 1f : 0f);
            m.SetFloat(TileStepId, 8f);
            m.SetVector(TilesId, new Vector4(aw, ah, 0f, 0f));
            Graphics.Blit(from, eighth, m, 9);
            m.SetFloat(FromId, 2f);
            m.SetFloat(TileStepId, tile / 8);
            m.SetVector(TilesId, new Vector4(bw, bh, 0f, 0f));
            Graphics.Blit(eighth, tiles, m, 9);
            Graphics.Blit(tiles, around, m, 10);
            RenderTexture.ReleaseTemporary(eighth);
            RenderTexture.ReleaseTemporary(tiles);
            m.SetTexture(AroundId, around);
            if (!camera) Tiles(smear, m, 13, bw * bh);
            m.SetTexture(SmearId, smear);

            // the moving tiles, blurred next to the picture and then put back into it
            RenderTexture moved = Small(width, height, picture.format);
            m.mainTexture = picture;
            Tiles(moved, m, 11, bw * bh);
            m.mainTexture = null;
            m.SetTexture(MovedId, moved);
            Tiles(picture, m, 12, bw * bh);
            RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(moved);
            RenderTexture.ReleaseTemporary(around);
            RenderTexture.ReleaseTemporary(smear);
        }

        // Unity's view space looks down -z, the camera's transform down +z.
        private static readonly Matrix4x4 Flip = Matrix4x4.Scale(new Vector3(1f, 1f, -1f));

        private static void Tiles(RenderTexture target, Material m, int pass, int count)
        {
            Graphics.SetRenderTarget(target);
            m.SetPass(pass);
            Graphics.DrawProceduralNow(MeshTopology.Triangles, count * 6);
        }

        private static RenderTexture Small(int width, int height, RenderTextureFormat format)
        {
            RenderTexture rt = RenderTexture.GetTemporary(width, height, 0, format, RenderTextureReadWrite.Linear);
            rt.filterMode = FilterMode.Point;
            return rt;
        }
    }

    [HarmonyPatch(typeof(CameraEffects), "SetMotionBlur")]
    internal static class CameraEffectsSetMotionBlurPatch
    {
        [HarmonyPostfix]
        private static void Postfix(CameraEffects __instance, bool enabled)
        {
            if (__instance.GetComponent<Camera>() == null) return;
            MotionBlurEffect blur = __instance.GetComponent<MotionBlurEffect>();
            if (blur == null) blur = __instance.gameObject.AddComponent<MotionBlurEffect>();
            blur.SetWanted(enabled);
        }
    }
}
