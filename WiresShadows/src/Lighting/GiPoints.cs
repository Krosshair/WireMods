using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    // GI's light at a list of points, asked of the graphics card (WireGiAt.compute). The answer comes
    // a few frames later; nothing new is asked while one is on its way.
    public sealed class GiPoints
    {
        public static ComputeShader Shader;
        private static readonly int Centre = UnityEngine.Shader.PropertyToID("_WireGiCentre");
        private ComputeBuffer _at, _light;
        private bool _waiting;
        private int _asked; // a new one, or a release: an answer to an earlier one is not wanted

        // (GI's textures are there once it replaces the ambient light at all: _WireGiCentre.w)
        public bool Free => !_waiting && Shader != null && UnityEngine.Shader.GetGlobalVector(Centre).w > 0f;

        public void Ask(List<Vector4> at, Vector3 camera, Action<NativeArray<Vector4>> answer)
        {
            if (at.Count == 0 || !Free) return;
            if (_at == null || _at.count < at.Count)
            {
                Release();
                int room = Mathf.NextPowerOfTwo(at.Count);
                _at = new ComputeBuffer(room, 16);
                _light = new ComputeBuffer(room, 16);
            }
            _at.SetData(at);
            int kernel = Shader.FindKernel("At");
            Shader.SetBuffer(kernel, "_WireAt", _at);
            Shader.SetBuffer(kernel, "_WireLit", _light);
            Shader.SetInt("_WireAtCount", at.Count);
            Shader.SetVector("_WorldSpaceCameraPos", camera);
            Shader.Dispatch(kernel, (at.Count + 63) / 64, 1, 1);
            _waiting = true;
            int asked = ++_asked;
            AsyncGPUReadback.Request(_light, at.Count * 16, 0, r =>
            {
                if (asked != _asked) return;
                _waiting = false;
                if (!r.hasError) answer(r.GetData<Vector4>());
            });
        }

        public void Release()
        {
            _asked++;
            _waiting = false;
            _at?.Release();
            _light?.Release();
            _at = _light = null;
        }
    }
}
