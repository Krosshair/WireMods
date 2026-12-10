Shader "Hidden/WireSunProjection"
{
    SubShader
    {
        Pass
        {
            Name "WIRE_SUN_PROJECTION"
            Cull Off ZTest Always ZWrite Off ColorMask 0
            CGPROGRAM
            #pragma only_renderers d3d11
            #pragma target 5.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityShaderVariables.cginc"
            // One fragment writes the actual matrix of the current native
            // cascade. No color or depth writes to the shadow atlas.
            RWStructuredBuffer<uint> _WireSunCapture : register(u1);
            struct CaptureVaryings
            {
                float4 pos : SV_POSITION;
                nointerpolation float4 r0 : TEXCOORD0;
                nointerpolation float4 r1 : TEXCOORD1;
                nointerpolation float4 r2 : TEXCOORD2;
                nointerpolation float4 r3 : TEXCOORD3;
                float2 clip : TEXCOORD4;
            };
            CaptureVaryings vert(uint id:SV_VertexID)
            {
                CaptureVaryings o;
                float2 q=float2((id<<1)&2,id&2);
                // Small central patch, rather than touching the whole map.
                // If no sample is covered, selection keeps the full list.
                o.pos=float4(q*.02-.01,0,1);
                o.clip=o.pos.xy;
                o.r0=unity_MatrixVP[0];o.r1=unity_MatrixVP[1];
                o.r2=unity_MatrixVP[2];o.r3=unity_MatrixVP[3];
                return o;
            }
            void frag(CaptureVaryings i)
            {
                // clip units across one texel of this map
                float2 texel=float2(abs(ddx(i.clip.x)),abs(ddy(i.clip.y)));
                // Every pixel offers its size (the largest is kept): written by the one pixel
                // below only, the compiler moved the derivative after the test and it came out 0.
                InterlockedMax(_WireSunCapture[17],asuint(texel.x));
                InterlockedMax(_WireSunCapture[18],asuint(texel.y));
                uint old;
                InterlockedCompareExchange(_WireSunCapture[0],0,1,old);
                if(old!=0)return;
                uint4 a=asuint(i.r0),b=asuint(i.r1),c=asuint(i.r2),d=asuint(i.r3);
                _WireSunCapture[1]=a.x;_WireSunCapture[2]=a.y;_WireSunCapture[3]=a.z;_WireSunCapture[4]=a.w;
                _WireSunCapture[5]=b.x;_WireSunCapture[6]=b.y;_WireSunCapture[7]=b.z;_WireSunCapture[8]=b.w;
                _WireSunCapture[9]=c.x;_WireSunCapture[10]=c.y;_WireSunCapture[11]=c.z;_WireSunCapture[12]=c.w;
                _WireSunCapture[13]=d.x;_WireSunCapture[14]=d.y;_WireSunCapture[15]=d.z;_WireSunCapture[16]=d.w;
            }
            ENDCG
        }
    }
    Fallback Off
}
