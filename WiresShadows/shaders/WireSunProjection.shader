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
            // One fragment writes the actual matrix of the current native cascade, its shadow bias
            // and where in the atlas it is drawn. No color or depth writes to the shadow atlas.
            // 28 words a cascade: 0 written, 1 matrix, 17 texel, 19 bias, 23 pixel, 25 clip position.
            RWStructuredBuffer<uint> _WireSunCapture : register(u1);
            uint _WireSunPass;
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
                uint m=_WireSunPass*28;
                // Every pixel offers its size (the largest is kept): written by the one pixel
                // below only, the compiler moved the derivative after the test and it came out 0.
                InterlockedMax(_WireSunCapture[m+17],asuint(texel.x));
                InterlockedMax(_WireSunCapture[m+18],asuint(texel.y));
                uint old;
                InterlockedCompareExchange(_WireSunCapture[m+0],0,1,old);
                if(old!=0)return;
                uint4 a=asuint(i.r0),b=asuint(i.r1),c=asuint(i.r2),d=asuint(i.r3);
                _WireSunCapture[m+1]=a.x;_WireSunCapture[m+2]=a.y;_WireSunCapture[m+3]=a.z;_WireSunCapture[m+4]=a.w;
                _WireSunCapture[m+5]=b.x;_WireSunCapture[m+6]=b.y;_WireSunCapture[m+7]=b.z;_WireSunCapture[m+8]=b.w;
                _WireSunCapture[m+9]=c.x;_WireSunCapture[m+10]=c.y;_WireSunCapture[m+11]=c.z;_WireSunCapture[m+12]=c.w;
                _WireSunCapture[m+13]=d.x;_WireSunCapture[m+14]=d.y;_WireSunCapture[m+15]=d.z;_WireSunCapture[m+16]=d.w;
                uint4 bias=asuint(unity_LightShadowBias),at=asuint(float4(i.pos.xy,i.clip));
                _WireSunCapture[m+19]=bias.x;_WireSunCapture[m+20]=bias.y;_WireSunCapture[m+21]=bias.z;_WireSunCapture[m+22]=bias.w;
                _WireSunCapture[m+23]=at.x;_WireSunCapture[m+24]=at.y;_WireSunCapture[m+25]=at.z;_WireSunCapture[m+26]=at.w;
            }
            ENDCG
        }
        // the stand-in Unity fits the cascades to (Instancing.SunStand): a caster with no surface
        Pass
        {
            Name "WIRE_SUN_STAND"
            Tags { "LightMode"="ShadowCaster" }
            ColorMask 0
            CGPROGRAM
            #pragma only_renderers d3d11
            #pragma target 5.0
            #pragma vertex vert
            #pragma fragment frag
            float4 vert():SV_POSITION{return float4(0,0,0,1);}
            void frag(){}
            ENDCG
        }
    }
    Fallback Off
}
