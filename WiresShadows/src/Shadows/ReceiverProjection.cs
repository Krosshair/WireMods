using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace WiresShadows
{
    internal sealed partial class ShadowCache
    {
        private static readonly int ReceiverInverseId = Shader.PropertyToID("_WireInvRelativeVP"),
            ReceiverEyeId = Shader.PropertyToID("_WireReceiverEye");

        private readonly double[] _receiverInverseWork = new double[32];
        private Matrix4x4 _receiverVP, _receiverInverse;
        private Vector3 _receiverEye;
        private bool _receiverValid;

        // Unity rasterizes through the rounded world-to-clip matrix. Invert that
        // matrix, not separately rounded camera/projection inverses. Subtract the
        // camera origin in double before storing the inverse as floats, so large
        // world translations never cancel in the pixel shader.
        private void PrepareReceiverProjection(Camera cam)
        {
            Matrix4x4 vp = GL.GetGPUProjectionMatrix(cam.projectionMatrix, false) * cam.worldToCameraMatrix;
            Vector3 eye = cam.transform.position;
            if (!_receiverValid || !_receiverVP.Equals(vp) || !_receiverEye.Equals(eye))
            {
                _receiverVP = vp;
                _receiverEye = eye;
                _receiverInverse = RelativeInverse(vp, eye);
                _receiverValid = true;
            }
            Shader.SetGlobalMatrix(ReceiverInverseId, _receiverInverse);
            Shader.SetGlobalVector(ReceiverEyeId, _receiverEye);
        }

        private void RecordReceiverProjection(CommandBuffer cb)
        {
            cb.SetGlobalMatrix(ReceiverInverseId, _receiverInverse);
            cb.SetGlobalVector(ReceiverEyeId, _receiverEye);
        }

        // Gauss-Jordan with pivoting, in a reused buffer: no garbage, no extra frame hook.
        private Matrix4x4 RelativeInverse(Matrix4x4 m, Vector3 eye)
        {
            double[] a = _receiverInverseWork;
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                {
                    a[i * 8 + j] = m[i, j];
                    a[i * 8 + j + 4] = i == j ? 1.0 : 0.0;
                }
            for (int i = 0; i < 4; ++i)
            {
                int pivot = i;
                for (int j = i + 1; j < 4; ++j)
                    if (Math.Abs(a[j * 8 + i]) > Math.Abs(a[pivot * 8 + i])) pivot = j;
                for (int k = 0; k < 8; ++k)
                {
                    double tmp = a[i * 8 + k];
                    a[i * 8 + k] = a[pivot * 8 + k];
                    a[pivot * 8 + k] = tmp;
                }
                double divisor = a[i * 8 + i];
                if (divisor == 0.0)
                    return Matrix4x4.Translate(-eye) * m.inverse;
                for (int k = 0; k < 8; ++k) a[i * 8 + k] /= divisor;
                for (int j = 0; j < 4; ++j)
                    if (j != i)
                    {
                        double factor = a[j * 8 + i];
                        for (int k = 0; k < 8; ++k) a[j * 8 + k] -= factor * a[i * 8 + k];
                    }
            }
            Matrix4x4 result = new Matrix4x4();
            for (int i = 0; i < 4; ++i)
                for (int j = 0; j < 4; ++j)
                    result[i, j] = (float)(a[i * 8 + j + 4] - (i < 3 ? (double)eye[i] * a[28 + j] : 0.0));
            return result;
        }
    }
}