using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // Every point light in one pass (WireTiledLights). Unity lights a deferred scene one light at a
    // time: each light a sphere drawn over the screen that reads the G-buffer again and adds itself
    // on top, so where lights overlap (a hearth, sconces and torches in one room) every pixel is lit
    // over and over. Here, after Unity's lighting, a compute shader sorts the lights into 16 x 16
    // pixel tiles (each tile's depth range against each light's box on screen and depth range), and
    // one full-screen pass lights each pixel with the lights of its tile, reading the G-buffer once.
    // Unity still issues its own draw for each of those lights, collapsed to nothing in its vertex
    // shader (WireIsTiled), so nothing is lit twice; forward-drawn things (water, glass) are still
    // lit by Unity as before, and lights the mod doesn't know (an effect's flash, a cookie or a
    // light with Unity's own shadows) stay Unity's entirely.
    // The falloff is Unity's own: its texture is only bound in Unity's light pass, so for the first
    // frames lights are drawn the normal way and that pass writes the texture's values into a
    // buffer (_WireAttenCapture), read back once; then the tiled pass takes over.
    // Per frame: the lights' positions, colours and boxes (they flicker), one dispatch, one draw.
    internal sealed partial class ShadowCache
    {
        internal static Shader TiledShader;
        internal static ComputeShader TiledCompute;
        private const int TileSize = 16, PerTile = 64, MaxTiled = 256, LutSize = 256;

        private ComputeBuffer _tPosBuf, _tColorBuf, _tRectBuf, _tTileBuf, _tCapture, _tDummy;
        private Material _tMat;
        private CommandBuffer _tCb, _tCaptureOn, _tCaptureOff;
        private Camera _tCam, _capCam;
        private Texture2D _tLut;
        private bool _tHaveLut, _tReading, _tAddedDepth;
        private float _tNextRead;
        private int _tTilesX, _tTilesY, _tKernel = -1, _tCount;
        private readonly Vector4[] _tPos = new Vector4[MaxTiled], _tColor = new Vector4[MaxTiled], _tRect = new Vector4[MaxTiled];
        private readonly Vector4[] _tSentPos = new Vector4[MaxTiled], _tSentColor = new Vector4[MaxTiled], _tSentRect = new Vector4[MaxTiled];
        private int _tSentCount = -1;
        private bool _tDrawRecorded, _tHdr, _tDrawMarked;
        private Vector4 _tDrawScreen, _tDrawClip;
        private Matrix4x4 _tDrawInverse;
        private Vector3 _tDrawEye;
        private static ulong s_tProjectionSerial;
        private ulong _tProjectionVersion;
        private Matrix4x4 _tProjectionView, _tProjectionProj;
        private float _tProjectionWidth,_tProjectionHeight,_tProjectionNear;
        private bool _tProjectionPaired;


        private static readonly int TiledPosId = Shader.PropertyToID("_WireTiledPos"), TiledCountId = Shader.PropertyToID("_WireTiledCount"),
            TiledColorId = Shader.PropertyToID("_WireTiledColor"), TileLightsId = Shader.PropertyToID("_WireTileLights"),
            TiledRectId = Shader.PropertyToID("_WireTiledRect"), TiledBoxId = Shader.PropertyToID("_WireTiledBox"),
            WireScreenId = Shader.PropertyToID("_WireScreen"),
            AttenId = Shader.PropertyToID("_WireAtten"), CapturingId = Shader.PropertyToID("_WireCapturing"),
            SrcId = Shader.PropertyToID("_WireSrc"), DstId = Shader.PropertyToID("_WireDst");

        private bool TiledWanted =>
            Plugin.TiledLights != null && Plugin.TiledLights.Value && Plugin.UseShader.Value &&
            TiledShader != null && TiledShader.isSupported && TiledCompute != null && SystemInfo.supportsComputeShaders;

        // From RunFrame, for the main camera, after the lights have moved for the frame.
        private void TiledFrame(Camera cam)
        {
            if (!TiledWanted) { TiledOff(LitWanted); return; } // the falloff copy carries on for the weather particles
            if (_tCam != cam) { TiledOff(); _tCam = cam; }
            // The tiles' depth: the camera's depth texture, which the game's camera doesn't ask
            // Unity for (without it the tiles all read as sky and nothing was lit). One depth copy a
            // frame, Unity's own.
            if ((cam.depthTextureMode & DepthTextureMode.Depth) == 0)
            {
                cam.depthTextureMode |= DepthTextureMode.Depth;
                _tAddedDepth = true;
            }
            if (_tPosBuf == null) TiledMake();
            if (!_tHaveLut) { TiledCapture(cam); return; }
            int n = _tCount = TiledGather(cam);
            int w = cam.pixelWidth, h = cam.pixelHeight;
            int tx = (w + TileSize - 1) / TileSize, ty = (h + TileSize - 1) / TileSize;
            bool resized = _tTileBuf == null || tx != _tTilesX || ty != _tTilesY;
            if (resized)
            {
                _tTileBuf?.Release();
                _tTileBuf = new ComputeBuffer(tx * ty * PerTile, 4);
                _tTilesX = tx; _tTilesY = ty;
            }
            bool countChanged = n != _tSentCount;
            UploadTiled(_tPosBuf, _tPos, _tSentPos, n, countChanged);
            UploadTiled(_tColorBuf, _tColor, _tSentColor, n, countChanged);
            bool rectChanged = UploadTiled(_tRectBuf, _tRect, _tSentRect, n, countChanged);
            _tSentCount = n;
            Shader.SetGlobalBuffer(TiledPosId, _tPosBuf);
            Shader.SetGlobalFloat(TiledCountId, n);

            var screen = new Vector4(w, h, tx, n);
            bool hdr = cam.allowHDR;
            bool hdrChanged = !_tDrawRecorded || hdr != _tHdr;
            if (hdrChanged)
            {
                _tMat.SetFloat(SrcId, hdr ? (float)BlendMode.One : (float)BlendMode.DstColor);
                _tMat.SetFloat(DstId, hdr ? (float)BlendMode.One : (float)BlendMode.Zero);
                if (hdr) _tMat.DisableKeyword("WIRE_LDR"); else _tMat.EnableKeyword("WIRE_LDR");
                _tHdr = hdr;
            }

            // The compute pass only reads screen rectangles, not camera depth.
            // Submit it now so the retained list is valid even if rendering is skipped.
            if (n > 0 && (resized || rectChanged || countChanged))
            {
                TiledCompute.SetVector(WireScreenId, screen);
                TiledCompute.SetBuffer(_tKernel, TiledRectId, _tRectBuf);
                TiledCompute.SetBuffer(_tKernel, TileLightsId, _tTileBuf);
                GpuBench.Begin(GpuBench.Scope.TiledBuild);
                TiledCompute.Dispatch(_tKernel, tx, ty, 1);
                GpuBench.End(GpuBench.Scope.TiledBuild);
            }
            // The pass only needs to cover the lights' boxes: a light's reach lies inside its box, so
            // nothing outside the box of all of them can be lit. Same pixels as before, fewer drawn.
            Vector4 clip = TiledClip(n, w, h);
            if (!_tDrawRecorded || _tDrawMarked != GpuBench.Active || hdrChanged || resized || !_tDrawScreen.Equals(screen) ||
                !_tDrawInverse.Equals(_receiverInverse) || !_tDrawEye.Equals(_receiverEye) || !_tDrawClip.Equals(clip))
            {
                _tDrawRecorded = true; _tDrawMarked = GpuBench.Active;
                _tDrawScreen = screen; _tDrawInverse = _receiverInverse; _tDrawEye = _receiverEye; _tDrawClip = clip;
                _tCb.Clear();
                if (n > 0 && clip.z > clip.x && clip.w > clip.y)
                {
                    _tCb.SetGlobalBuffer(TileLightsId, _tTileBuf);
                    _tCb.SetGlobalBuffer(TiledColorId, _tColorBuf);
                    _tCb.SetGlobalVector(WireScreenId, screen);
                    RecordReceiverProjection(_tCb);
                    _tCb.SetGlobalTexture(AttenId, _tLut);
                    GpuBench.BeginRetained(_tCb,GpuBench.Scope.TiledShade);
                    _tCb.SetGlobalVector(TiledBoxId, new Vector4(clip.x / w, clip.y / h, clip.z / w, clip.w / h));
                    _tCb.DrawProcedural(Matrix4x4.identity, _tMat, 0, MeshTopology.Triangles, 6);
                    GpuBench.EndRetained(_tCb,GpuBench.Scope.TiledShade);
                }
            }
        }

        // The box round every light's box, whole pixels, the same y-up screen as the lights' boxes: min x, min y, max x, max y
        private Vector4 TiledClip(int n, int w, int h)
        {
            if (n == 0) return default;
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                Vector4 r = _tRect[i];
                if (r.x < x0) x0 = r.x; if (r.y < y0) y0 = r.y;
                if (r.z > x1) x1 = r.z; if (r.w > y1) y1 = r.w;
            }
            int ix0 = Mathf.Clamp(Mathf.FloorToInt(x0), 0, w), iy0 = Mathf.Clamp(Mathf.FloorToInt(y0), 0, h);
            int ix1 = Mathf.Clamp(Mathf.CeilToInt(x1), 0, w), iy1 = Mathf.Clamp(Mathf.CeilToInt(y1), 0, h);
            return new Vector4(ix0, iy0, ix1, iy1);
        }

        private static bool UploadTiled(ComputeBuffer buffer, Vector4[] current, Vector4[] sent, int count, bool changed)
        {
            if (count == 0) return changed;
            int first = 0, last = count - 1;
            if (!changed)
            {
                while (first < count && current[first].Equals(sent[first])) first++;
                if (first == count) return false;
                while (last > first && current[last].Equals(sent[last])) last--;
            }
            int length = last - first + 1;
            // Keep one upload, but send only the span that can have changed.
            buffer.SetData(current, first, first, length);
            System.Array.Copy(current, first, sent, first, length);
            return true;
        }

        // The lights for this frame: every one the mod knows that Unity would light this way (a point
        // light, on, no cookie, no Unity shadows), with its box on screen and its depth range.
        private int TiledGather(Camera cam)
        {
            Matrix4x4 view = cam.worldToCameraMatrix, proj = cam.projectionMatrix;
            float w = cam.pixelWidth, h = cam.pixelHeight, near = cam.nearClipPlane;
            if(_tProjectionVersion==0 || !_tProjectionView.Equals(view) || !_tProjectionProj.Equals(proj) ||
                _tProjectionWidth!=w || _tProjectionHeight!=h || _tProjectionNear!=near)
            {
                _tProjectionVersion=++s_tProjectionSerial;
                _tProjectionView=view;_tProjectionProj=proj;
                _tProjectionWidth=w;_tProjectionHeight=h;_tProjectionNear=near;
                // With independent clip X/Y axes and common denominator,
                // the other two corners at each Z duplicate these extrema.
                Vector4 a=proj.GetColumn(0),b=proj.GetColumn(1);
                _tProjectionPaired=a.y==0f && b.x==0f && a.w==0f && b.w==0f;
            }
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            bool temperature = GraphicsSettings.lightsUseColorTemperature, linearIntensity = GraphicsSettings.lightsUseLinearIntensity;
            int n = 0;
            foreach (Tracked t in Lights)
            {
                if (n >= MaxTiled) break;
                Light l = t != null ? t.Light : null;
                if (l == null) continue;
                if (!l.isActiveAndEnabled) continue;
                // where it is first: most lights that are on but not lit this frame are behind or off screen
                Vector3 p = l.transform.position;
                float r = l.range;
                if (r <= 0f) continue;
                if(t.TiledProjectionVersion!=_tProjectionVersion || !t.TiledPosition.Equals(p) || !t.TiledRange.Equals(r))
                {
                    t.TiledReason=ProjectTiledRect(view,proj,p,r,w,h,near,_tProjectionPaired,out t.TiledRect);
                    t.TiledProjectionVersion=_tProjectionVersion;t.TiledPosition=p;t.TiledRange=r;
                }
                if(t.TiledReason!=0)continue;
                Vector4 rect=t.TiledRect;
                if (l.type != LightType.Point || l.cookie != null) continue;
                if (l.shadows != LightShadows.None) continue;
                if (l.intensity <= 0f) continue;
                // The tracked light already knows its slot. Check ownership to
                // preserve the exact readiness/membership rules of the old map.
                int sl = t.Slot;
                int slot = t.Ready && sl >= 0 && sl < _slots.Length &&
                    ReferenceEquals(_slots[sl], t) ? sl : -1;
                _tPos[n] = new Vector4(p.x, p.y, p.z, 1f / (r * r));
                _tColor[n] = UnityLightColor(l, linear, temperature, linearIntensity);
                _tColor[n].w = slot;
                _tRect[n] = rect;
                n++;
            }
            return n;
        }

        private static int ProjectTiledRect(Matrix4x4 view,Matrix4x4 proj,Vector3 p,float r,float w,float h,float near,bool paired,out Vector4 rect)
        {
                Vector3 c = view.MultiplyPoint3x4(p);
                float depth = -c.z;
                rect=default; if (depth + r < near) return 5; // behind the camera

                if (depth - r <= near) rect = new Vector4(0f, 0f, w, h); // the camera inside its reach
                else
                {
                    float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                    // The eight projected light-box corners share a centre and
                    // three scaled axes. Only clip X/Y/W reach the screen box.
                    Vector4 pc = proj * new Vector4(c.x, c.y, c.z, 1f);
                    Vector4 ax = proj.GetColumn(0) * r, ay = proj.GetColumn(1) * r, az = proj.GetColumn(2) * r;
                    int step=paired && !float.IsInfinity(r) && !float.IsNaN(r)?3:1; for(int z=0;z<8;z+=4) for(int xy=0;xy<4;xy+=step)
                    {
                        int k=z+xy; float sx0 = (k & 1) != 0 ? 1f : -1f;
                        float sy0 = (k & 2) != 0 ? 1f : -1f;
                        float sz0 = (k & 4) != 0 ? 1f : -1f;
                        float cw = pc.w + sx0 * ax.w + sy0 * ay.w + sz0 * az.w;
                        float sx = ((pc.x + sx0 * ax.x + sy0 * ay.x + sz0 * az.x) / cw * .5f + .5f) * w;
                        float sy = ((pc.y + sx0 * ax.y + sy0 * ay.y + sz0 * az.y) / cw * .5f + .5f) * h;
                        x0 = Mathf.Min(x0, sx); x1 = Mathf.Max(x1, sx); y0 = Mathf.Min(y0, sy); y1 = Mathf.Max(y1, sy);
                    }
                    rect = new Vector4(x0 - 1f, y0 - 1f, x1 + 1f, y1 + 1f);
                    if (rect.z < 0f || rect.x > w || rect.w < 0f || rect.y > h) return 6; // off screen
                }
            return 0;
        }

        // Unity's _LightColor: colour times intensity, made linear as Unity does it
        private static Vector4 UnityLightColor(Light l, bool linear, bool temperature, bool linearIntensity)
        {
            Color col = l.color;
            if (temperature && l.useColorTemperature) col *= Mathf.CorrelatedColorTemperatureToRGB(l.colorTemperature);
            float intensity = l.intensity;
            Color lc = !linear ? col * intensity : linearIntensity ? col.linear * intensity : (col * intensity).linear;
            return new Vector4(lc.r, lc.g, lc.b, -1f);
        }

        private void TiledMake()
        {
            _tPosBuf = new ComputeBuffer(MaxTiled, 16);
            _tColorBuf = new ComputeBuffer(MaxTiled, 16);
            _tRectBuf = new ComputeBuffer(MaxTiled, 16);
            _tMat = new Material(TiledShader) { hideFlags = HideFlags.HideAndDontSave };
            _tKernel = TiledCompute.FindKernel("Cull");
            _tCb = new CommandBuffer { name = "Wire's Shadows tiled lights" };
            _tCam.AddCommandBuffer(CameraEvent.AfterLighting, _tCb);
        }


        // Unity's falloff, copied from its own light pass (see the top).
        private const string CaptureKeyword = "WIRE_CAPTURE";
        private void TiledCapture(Camera cam)
        {
            Shader.SetGlobalFloat(TiledCountId, 0f);
            if (_tCapture == null)
            {
                _tCapture = new ComputeBuffer(LutSize, 4);
                var none = new float[LutSize];
                for (int i = 0; i < LutSize; i++) none[i] = -1f;
                _tCapture.SetData(none);
                _tCaptureOn = new CommandBuffer { name = "Wire's Shadows falloff copy" };
                _tCaptureOn.SetRandomWriteTarget(1, _tCapture);
                _tCaptureOn.SetGlobalFloat(CapturingId, 1f);
                _tCaptureOn.EnableShaderKeyword(CaptureKeyword); // the light pass variant that can write it
                _tCaptureOff = new CommandBuffer { name = "Wire's Shadows falloff copy done" };
                _tCaptureOff.ClearRandomWriteTargets();
                _tCaptureOff.SetGlobalFloat(CapturingId, 0f);
                _tCaptureOff.DisableShaderKeyword(CaptureKeyword);
                cam.AddCommandBuffer(CameraEvent.BeforeLighting, _tCaptureOn);
                cam.AddCommandBuffer(CameraEvent.AfterLighting, _tCaptureOff);
                _capCam = cam;
            }
            if (_tReading || Time.unscaledTime < _tNextRead) return;
            _tNextRead = Time.unscaledTime + .5f;
            _tReading = true;
            AsyncGPUReadback.Request(_tCapture, req =>
            {
                _tReading = false;
                if (req.hasError || _tCapture == null) return;
                var v = req.GetData<float>();
                for (int i = 0; i < LutSize; i++) if (v[i] < 0f) return; // not every column lit yet
                _tLut = new Texture2D(LutSize, 1, TextureFormat.RFloat, false, true)
                {
                    wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave
                };
                for (int i = 0; i < LutSize; i++) _tLut.SetPixel(i, 0, new Color(v[i], 0f, 0f, 0f));
                _tLut.Apply(false, true);
                _tHaveLut = true;
                TiledCaptureDone();
                Plugin.Log.LogInfo("[tiled] Unity's point light falloff copied (" + v[0].ToString("F3") + " at the light, " + v[LutSize / 2].ToString("F3") + " half way): every known point light is now lit in one pass.");
            });
        }

        private void TiledCaptureDone()
        {
            if (_capCam != null)
            {
                if (_tCaptureOn != null) _capCam.RemoveCommandBuffer(CameraEvent.BeforeLighting, _tCaptureOn);
                if (_tCaptureOff != null) _capCam.RemoveCommandBuffer(CameraEvent.AfterLighting, _tCaptureOff);
            }
            _capCam = null;
            _tCaptureOn?.Release(); _tCaptureOn = null;
            _tCaptureOff?.Release(); _tCaptureOff = null;
            _tCapture?.Release(); _tCapture = null;
            Shader.SetGlobalFloat(CapturingId, 0f);
        }

        // Off (or a new camera): Unity draws every light itself again.
        private void TiledOff(bool keepCapture = false)
        {
            if (_tPosBuf == null && (keepCapture || _tCapture == null)) { if (_tDummy == null) EnsureTiledDummy(); return; } // already off: nothing to do each frame
            if (!keepCapture) TiledCaptureDone();
            if (_tCam != null && _tCb != null) _tCam.RemoveCommandBuffer(CameraEvent.AfterLighting, _tCb);
            _tCb?.Release(); _tCb = null;
            _tPosBuf?.Release(); _tPosBuf = null;
            _tColorBuf?.Release(); _tColorBuf = null;
            _tRectBuf?.Release(); _tRectBuf = null;
            _tTileBuf?.Release(); _tTileBuf = null;
            _tTilesX = _tTilesY = 0;
            if (_tMat != null) Destroy(_tMat);
            _tMat = null;
            if (_tCam != null && _tAddedDepth) _tCam.depthTextureMode &= ~DepthTextureMode.Depth;
            _tAddedDepth = false;
            _tCam = null;
            _tCount = 0;
            _tSentCount = -1; _tDrawRecorded = false;
            EnsureTiledDummy();
        }

        // The lighting shader always reads _WireTiledPos: a one-entry buffer while nothing is tiled.
        private void EnsureTiledDummy()
        {
            if (_tDummy == null) _tDummy = new ComputeBuffer(1, 16);
            Shader.SetGlobalBuffer(TiledPosId, _tDummy);
            Shader.SetGlobalFloat(TiledCountId, 0f);
        }

        private void TiledRelease()
        {
            TiledOff();
            _tDummy?.Release(); _tDummy = null;
            if (_tLut != null) Destroy(_tLut);
            _tLut = null;
            _tHaveLut = false;
        }
    }
}
