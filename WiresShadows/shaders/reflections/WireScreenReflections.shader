// Screen reflections (Reflect.cs, Water.cs). The water's rays walk a pyramid of the closest depths and reflect
// what's on screen; where they miss, the sky. Solid surfaces reflect the light on screen round them instead of the
// probe's sky (pass 13).
Shader "Hidden/WireScreenReflections"
{
    Properties { _MainTex("Source",2D)="black"{} }
    CGINCLUDE
    #pragma target 5.0
    #include "UnityCG.cginc"

    Texture2D<float> _CameraDepthTexture;
    Texture2D<float4> _WireSrc;       // the pyramid level below the one being made
    Texture2D<float4> _WireDepth;     // the pyramid: nearest and farthest valid eye depth in each half-size cell, without what is under water, for the water rays
    Texture2D _WireColour;           // the lit picture, with smaller blurrier copies
    Texture2D _CameraGBufferTexture0, _CameraGBufferTexture1, _CameraGBufferTexture2;
    Texture2D _WireProbe;            // what the reflection probes added
    Texture2D _WireNear;             // the lit picture without reflections, blurrier copies and all (pass 12)
    SamplerState sampler_trilinear_clamp;
    float4 _WireFull;                // the screen: width, height, 1/width, 1/height
    float4 _WireHalf;                // pyramid level 0: width, height, 1/width, 1/height
    int _WireLevels;
    Texture2D<float2> _WireSunSeen;  // 1 where the sun reaches: r the water, g what's under it
    
    Texture2D<float> _WireWaterZ;    // the water's depth, waves and all
    float3 _WireSunDir, _WireSunLight;
    float4 _WireLustreStrength; // ambient light, water, sun glint, unused

    float4 _WireLustreQuality; // unused, water steps, unused, caustics
    float _WireInside;               // 1 in a dungeon
    float3 _WireAmbient;             // the light there is all round

    // Valheim's own 100 m precipitation depth camera, same radial depth
    // convention as the game's rain shader. No independent cover map.
    Texture2D<float> _SkyAlphaTexture;
    float3 _SkyAlphaPosition;
    float _WireNativeMaskReady;

    // World-anchored impacts. Each cell has its own phase and each
    // cycle gets a new random centre/size. No repeat texture, particles or geometry.
    float _WireRainActive, _WireRainClock;
    float4 _WireRainTuning; // slope strength, density, size, unused
    float4 _WireRainHistory[8]; // emission, actual rain velocity X/Z divided by fall speed, energy
    uint RainHash(uint x)
    {
        x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15;
        x *= 0x846ca68bu; return x ^ (x >> 16);
    }
    float RainRandom(uint x) { return (RainHash(x) >> 8) * (1.0/16777216.0); }

    // The mask defines eligible world-space cells. Only the spawn pass sees
    // it; the water pass reads living impacts, never their shelter status.
    Texture2D<float4> _WireRainImpacts, _WireRainPrevious;
    float4 _WireRainGrid; // world-cell origin xy, width, spacing
    float4 _WireRainOldGrid;
    float2 _WireRainInterval; // previous and current game time
    float _WireRainLevel;
    float4 RainSpawn(int2 pixel)
    {
        int2 cell=int2(_WireRainGrid.xy)+pixel;
        int2 old=cell-int2(_WireRainOldGrid.xy);
        int oldSize=(int)_WireRainOldGrid.z;
        if(all(old>=0)&&all(old<oldSize))
        {
            float4 living=_WireRainPrevious.Load(int3(old,0));
            if(living.w>0 && _WireRainInterval.y-living.z<0.76)
                return living;
        }

        // Eligible zones are evaluated before any impact position is made.
        // Cell phase only schedules when that zone can emit.
        uint seed=RainHash(asuint(cell.x)*0x9e3779b9u^asuint(cell.y)*0x85ebca6bu);
        float phase=RainRandom(seed);
        float cycle=floor(_WireRainInterval.y/0.8+phase);
        float birth=(cycle-phase)*0.8;
        if(birth<=_WireRainInterval.x||birth<0)return 0;
        float4 rain=_WireRainHistory[(int)floor(birth*8)&7];
        if(rain.x<=0)return 0;
        float spacing=_WireRainGrid.w;
        float2 zone=(float2(cell)+0.5)*spacing;
        if(any(abs(zone-_SkyAlphaPosition.xz)>=46))return 0;
        // Binary spawn domain, without the visual shelter-edge blend.
        if(_WireNativeMaskReady<0.5||_WireInside>0.5)return 0;
        float2 uv=0.5+(zone-_SkyAlphaPosition.xz)*0.01;
        float depth=_SkyAlphaTexture.SampleLevel(sampler_trilinear_clamp,uv,0)*100;
        if(length(float3(zone.x,_WireRainLevel,zone.y)-_SkyAlphaPosition)>depth+0.1)return 0;

        uint h=RainHash(seed^asuint((int)cycle));
        if(RainRandom(h+5u)>=saturate(rain.x*_WireRainTuning.y*0.40))return 0;
        float2 centre=(float2(cell)+float2(RainRandom(h+1u),RainRandom(h+2u)))*spacing;
        return float4(centre,birth,rain.w*lerp(.75,1.25,RainRandom(h+7u)));
    }

    Texture2D _WireRingColour, _WireRingNormal;
    Texture3D<float2> _WireRainAnimation;
    float4 _WireRainFieldAt; // minimum world xz, inverse span, span
    float4 _WireRainStamp; // minimum cell xz, count, native normal present

    // Stamp the native ring once into the shared world-space field.
    // The full-resolution water pass never searches neighbouring impacts.
    struct RainStampVaryings
    {
        float4 pos:SV_POSITION;
        float2 uv:TEXCOORD0;
        nointerpolation float strength:TEXCOORD1;
        nointerpolation float2 animation:TEXCOORD2; // baked lifetime frame, native accent
    };
    RainStampVaryings RainStampVertex(uint vertex:SV_VertexID,uint instance:SV_InstanceID)
    {
        RainStampVaryings o;
        o.pos=float4(-2,-2,0,1);o.uv=0;o.strength=0;o.animation=0;
        uint n=(uint)_WireRainStamp.z;
        int2 c=int2(_WireRainStamp.xy)+int2(instance%n,instance/n);
        int2 at=c-int2(_WireRainGrid.xy);
        if(any(at<0)||any(at>=(int)_WireRainGrid.z))return o;
        float4 impact=_WireRainImpacts.Load(int3(at,0));
        float age=_WireRainClock-impact.z;
        if(impact.w<=0||age<0||age>=0.76)return o;
        float t=age/0.76;
        float size=_WireRainGrid.w/0.52;
        float variety=lerp(.65,1.1,frac(impact.x/_WireRainGrid.w));
        bool native=_WireRainStamp.w>0.5&&frac(impact.y/_WireRainGrid.w)<.12;
        float radius=(native?lerp(.025,.28,t):.45)*size*variety;
        o.animation=float2((t*63+.5)/64,native?1:0);
        float fade=smoothstep(0,.045,age)*(1-smoothstep(.35,.76,age));
        float2 uv=float2(vertex==1||vertex==2||vertex==4,vertex==2||vertex==4||vertex==5);
        // Two triangles: 00 10 11 / 00 11 01.
        float2 offset=(uv*2-1)*radius;
        float4 rain=_WireRainHistory[(int)floor(impact.z*8)&7];
        float tilt=length(rain.yz);
        float2 axis=rain.yz/max(tilt,1e-5);
        offset+=axis*dot(offset,axis)*(min(tilt*.18,.18)*(1-saturate(age*3)));
        float2 q=(impact.xy+offset-_WireRainFieldAt.xy)*_WireRainFieldAt.z;
        o.pos=float4(q.x*2-1,1-q.y*2,0,1);
        o.uv=uv;o.strength=impact.w*(native?fade:1);
        return o;
    }
    float4 RainStampFragment(RainStampVaryings i):SV_Target
    {
        // Most impacts disturb lighting/refraction only. A sparse subset
        // carries the actual Valheim splash artwork, with reduced opacity.
        [branch] if(i.animation.y>0.5)
        {
            float ring=_WireRingColour.Sample(sampler_trilinear_clamp,i.uv).a;
            float2 normal=UnpackNormal(_WireRingNormal.Sample(sampler_trilinear_clamp,i.uv)).xy;
            return float4(normal*(i.strength*.15),ring*(i.strength*.075),0);
        }
        float2 baked=_WireRainAnimation.Sample(sampler_trilinear_clamp,float3(i.uv,i.animation.x));
        return float4(baked*(i.strength*.72),0,0);
    }

    float4 vert(uint id : SV_VertexID) : SV_POSITION
    {
        float2 uv = float2((id << 1) & 2, id & 2);
        return float4(uv * 2 - 1, 0, 1);
    }

    // Full screen, kept to where the water's rays can end (_Reach: all of it for anything else).
    #include "WireReach.cginc"
    StructuredBuffer<uint> _Reach;
    float4 ReachArea() { return ReachRounded(uint2(_Reach[0], _Reach[1]), uint2(_Reach[2], _Reach[3])); }
    struct Kept { float4 pos : SV_POSITION; float4 cut : SV_ClipDistance0; };
    Kept vertReach(uint id : SV_VertexID)
    {
        Kept o;
        o.pos = vert(id);
        float4 a = ReachArea() * _WireFull.zwzw; // (row 0 is at the top here)
        o.cut = float4(o.pos.x - (a.x * 2 - 1), (a.z * 2 - 1) - o.pos.x, o.pos.y - (1 - a.w * 2), (1 - a.y * 2) - o.pos.y);
        return o;
    }

    #include "WireWalk.cginc"
    Texture2D<float> _WireSkyShine;  // how much of the sheen GI leaves, per pixel (WireSkyApply.shader)
    float _WireShineCut;             // 1 while it does
    float SheenLeft(int2 p) { return _WireShineCut > 0 ? _WireSkyShine.Load(int3(p, 0)) : 1; }
    float3 WorldNormal(int2 p) { return normalize(_CameraGBufferTexture2.Load(int3(p, 0)).xyz * 2 - 1); }
    // The water's shape and ripples (pass 5).
    sampler2D _WireWaves;            // the water's ripple normal map
    float4 _WireRipple;              // the water material's NormalScale, NormalPower, WaveVel, Glossiness
    float3 WaterAt(int2 q)
    {
        q = clamp(q, 0, int2(_WireFull.xy) - 1);
        float3 view = ViewPos((q + 0.5) * _WireFull.zw, Eye(_WireWaterZ.Load(int3(q, 0))));
        return mul(unity_CameraToWorld, float4(view.xy, -view.z, 1)).xyz;
    }

    float3 Bump(float2 uv, float2 dx, float2 dy)
    {
        float4 t = tex2Dgrad(_WireWaves, uv, dx, dy);
        float3 n = float3(float2(t.a * t.r, t.g) * 2 - 1, 0);
        n.z = sqrt(1 - min(dot(n.xy, n.xy), 1));
        return n;
    }

    // Unity's roughness from smoothness, as its Standard shader has it.
    float Alpha(float smooth) { float r = 1 - smooth; return max(r * r, 0.002); }
    float Luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

    // How much of the sun shows in the sky: how far it stands out from the sky just
    // round it, against the light it gives. Fog and cloud swallow it there, so its glint
    // goes with it. The moon is the same, at night.
    // Wire's Shadows' cloud shadows, if it is installed with them on (it sets these, and
    // _WireCloudCentre.w is 1 then; without it that stays 0 and the sun is never dimmed here).
    // The same sums as its sun shader (WireToonDeferredShading), so the sun's lines on the
    // bottom go where its cloud shadows do.
    sampler2D _WireCloudTex, _WireCloudRainTex, _WireCloudRefractTex;
    float4 _WireCloudCentre, _WireCloudRadii, _WireCloudClear, _WireCloudRain, _WireCloudRefract, _CloudOffset;

    float WireCloudAlpha(float2 xz)
    {
        float4 n = tex2Dlod(_WireCloudRefractTex, float4(xz * _WireCloudRefract.x + float2(0, _Time.x * _WireCloudRefract.z), 0, 0));
        float2 wobble = (float2(n.r * n.a, n.g) * 2 - 1) * _WireCloudRefract.y;
        float2 a = (xz - _CloudOffset.xz * 2500) * _WireCloudClear.x + wobble;
        float2 b = (xz - _CloudOffset.xz * 1731) * _WireCloudClear.x + wobble;
        float alpha = saturate(tex2Dlod(_WireCloudTex, float4(a, 0, 0)).a * tex2Dlod(_WireCloudTex, float4(b, 0, 0)).a * _WireCloudClear.y);
        [branch] if (_WireCloudRain.y > 0)
        {
            a = (xz - _CloudOffset.xz * 2500) * _WireCloudRain.x + wobble;
            b = (xz - _CloudOffset.xz * 1731) * _WireCloudRain.x + wobble;
            // under the rain layer, its thickness (WireToonDeferredShading.shader)
            float thick = tex2Dlod(_WireCloudRainTex, float4(a, 0, 0)).a * tex2Dlod(_WireCloudRainTex, float4(b, 0, 0)).a;
            alpha = lerp(alpha, thick, saturate(_WireCloudRain.y));
        }
        return alpha;
    }

    // the share of the sun's light that reaches wpos past the clouds
    float WireCloudLight(float3 wpos, float3 toSun)
    {
        if (_WireCloudCentre.w == 0) return 1;
        float3 radii = _WireCloudRadii.xyx;
        float3 o = (wpos - _WireCloudCentre.xyz) / radii, d = toSun / radii;
        float c = dot(o, o) - 1;
        if (c >= 0 || toSun.y <= 0) return 1;
        float a = dot(d, d), h = dot(o, d);
        float t = (sqrt(h * h - a * c) - h) / a;
        float2 at = wpos.xz + toSun.xz * t;
        float rim = 0.5 * length((at - _WireCloudCentre.xz) / _WireCloudRadii.x);
        return 1 - WireCloudAlpha(at) * (1 - smoothstep(0.4, 0.5, rim));
    }

    sampler2D _WireGlintCloudTex, _WireGlintCloudRainTex, _WireGlintCloudRefractTex;
    float4 _WireGlintCloudCentre, _WireGlintCloudRadii, _WireGlintCloudClear, _WireGlintCloudRain, _WireGlintCloudRefract;

    float GlintCloudAlpha(float2 xz)
    {
        float4 n = tex2Dlod(_WireGlintCloudRefractTex, float4(xz * _WireGlintCloudRefract.x + float2(0, _Time.x * _WireGlintCloudRefract.z), 0, 0));
        float2 wobble = (float2(n.r * n.a, n.g) * 2 - 1) * _WireGlintCloudRefract.y;
        float2 a = (xz - _CloudOffset.xz * 2500) * _WireGlintCloudClear.x + wobble;
        float2 b = (xz - _CloudOffset.xz * 1731) * _WireGlintCloudClear.x + wobble;
        float alpha = saturate(tex2Dlod(_WireGlintCloudTex, float4(a, 0, 0)).a * tex2Dlod(_WireGlintCloudTex, float4(b, 0, 0)).a * _WireGlintCloudClear.y);
        [branch] if (_WireGlintCloudRain.y > 0)
        {
            a = (xz - _CloudOffset.xz * 2500) * _WireGlintCloudRain.x + wobble;
            b = (xz - _CloudOffset.xz * 1731) * _WireGlintCloudRain.x + wobble;
            float rain = saturate(tex2Dlod(_WireGlintCloudRainTex, float4(a, 0, 0)).a * tex2Dlod(_WireGlintCloudRainTex, float4(b, 0, 0)).a * _WireGlintCloudRain.y);
            alpha = lerp(alpha, 1, rain);
        }
        return alpha;
    }

    // the share of the sun's light that reaches wpos past the clouds
    float GlintCloudLight(float3 wpos, float3 toSun)
    {
        if (_WireGlintCloudCentre.w == 0) return 1;
        float3 radii = _WireGlintCloudRadii.xyx;
        float3 o = (wpos - _WireGlintCloudCentre.xyz) / radii, d = toSun / radii;
        float c = dot(o, o) - 1;
        if (toSun.y <= 0) return 1;
        float a = dot(d, d), h = dot(o, d);
        float discriminant=h*h-a*c;
        if(discriminant<0||a<=0)return 1;
        float t=(sqrt(discriminant)-h)/a;
        if(t<0||wpos.y+toSun.y*t<_WireGlintCloudCentre.y)return 1;
        float2 at = wpos.xz + toSun.xz * t;
        float rim = 0.5 * length((at - _WireGlintCloudCentre.xz) / _WireGlintCloudRadii.x);
        return 1 - GlintCloudAlpha(at) * (1 - smoothstep(0.4, 0.5, rim));
    }

    // The scene flipped in the water (pass 8): where any of it lands, at half size. What stands in
    // front of a missed ray only says something is there; this says whether the water could show it.
    Texture2D<float> _WireMirror;
    float _WireWaterLevel;
    // where on screen flat water shows a point above it
    bool MirrorUV(float3 world,out float2 uv)
    {
        world.y=2*_WireWaterLevel-world.y;
        float3 v=mul(unity_WorldToCamera,float4(world,1)).xyz;
        uv=0;
        if(v.z<=_ProjectionParams.y)return false;
        uv=ToPixel(float3(v.xy,-v.z),_WireFull.xy)*_WireFull.zw;
        return all(uv>=0)&&all(uv<1);
    }
    // The flipped scene lands here (3 by 3: the flip leaves pinholes)
    bool Mirrored(float2 uv)
    {
        uint w,h;_WireMirror.GetDimensions(w,h);
        int2 at=int2(uv*int2(w,h));
        [unroll] for(int y=-1;y<=1;y++)[unroll] for(int x=-1;x<=1;x++)
            if(_WireMirror.Load(int3(at+int2(x,y),0))>0)return true;
        return false;
    }
    ENDCG

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        // 0: pyramid level 0, nearest and farthest valid depths of each 2x2 screen block.
        Pass
        {
            CGPROGRAM
            #pragma vertex vertReach
            #pragma fragment frag
            float2 Range(float4 z)
            {
                float lo=min(min(z.x,z.y),min(z.z,z.w));
                z= z < _ProjectionParams.z ? z : 0;
                return float2(lo,max(max(z.x,z.y),max(z.z,z.w)));
            }
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                int2 p = int2(pos.xy) * 2;
                float4 z=float4(EyeAt(p),EyeAt(p+int2(1,0)),EyeAt(p+int2(0,1)),EyeAt(p+int2(1,1)));
                // a ray off the water can't end on what's under it (the sea floor), so theirs leaves it
                // out and they don't stop to look
                float far=_ProjectionParams.z;
                float4 above=float4(UnderWater(p,z.x)?far:z.x, UnderWater(p+int2(1,0),z.y)?far:z.y,
                                    UnderWater(p+int2(0,1),z.z)?far:z.z, UnderWater(p+int2(1,1),z.w)?far:z.w);
                return float4(Range(above),0,0);
            }
            ENDCG
        }

        // 1: each further level, merge the depth bounds of the cells under it (three across where the level
        // below has an odd size, so none is left out).
        Pass
        {
            CGPROGRAM
            #pragma vertex vertReach
            #pragma fragment frag
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                uint w, h;
                _WireSrc.GetDimensions(w, h);
                int2 p = int2(pos.xy) * 2, last = int2(w, h) - 1;
                int2 n = int2((w & 1) ? 3 : 2, (h & 1) ? 3 : 2);
                float2 z = float2(1e9,0);
                for (int y = 0; y < n.y; y++)
                    for (int x = 0; x < n.x; x++)
                    {
                        float2 d=_WireSrc.Load(int3(min(p+int2(x,y),last),0)).xy;
                        z=float2(min(z.x,d.x),max(z.y,d.y));
                    }
                return float4(z,0,0);
            }
            ENDCG
        }

        // 2: what's on screen, mirrored in the water: its colour, and how much of the reflection it is (a). Valheim's water
        // takes it in where it reads its reflection (tools/water_sky.hlsl), so how strongly it shows, the foam, the shore
        // and the fog are Valheim's. One mirror ray from each water pixel, off the very surface Valheim's water shines
        // with (WireWaterShape).
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            Texture2D<float2> _WireWaterN;   // which way the water faces, waves, ripples and all: x and z
            float4 _SunFogColor; float3 _SunDir;
            float unity_FogDensity, unity_FogStart, unity_FogEnd;
            // the ray's length, and what it found: 0 no water, 1 sky, 2 something on screen, 3 fill the flip cut out (pass 9)
            static float2 wireMark;
            // Half the rays. One pass marches every other pixel in a checkerboard into targets
            // half as wide, turning over every frame. The second copies those, and for the
            // pixels between borrows a ray length: the one this spot had last frame, or a
            // neighbour's. It only counts where it lands on this frame's depth, and the colour
            // is read fresh.
            Texture2D _HalfWet, _WireLastWet;
            Texture2D<float2> _HalfMark, _WireLastMark;
            float _WireHalfPass,_WireHalfFrame;
            float4x4 _WireLastToCamera;
            static float wireLast; static bool wireBlend;
            static const int2 wireBeside[4]={int2(1,0),int2(-1,0),int2(0,1),int2(0,-1)};
            // Whether a ray that long ends on something on screen, closer than the best so far.
            bool Fits(float3 p,float3 r,float len,inout float best,inout int2 spot,inout float depth)
            {
                if(len<=0)return false;
                float3 q=p+r*len;
                if(q.z>=-_ProjectionParams.y)return false;
                int2 at=int2(floor(ToPixel(q,_WireFull.xy)));
                if(any(at<0)||any(at>=int2(_WireFull.xy)))return false;
                float front=EyeAt(at);
                if(front>=_ProjectionParams.z||UnderWater(at,front))return false;
                float off=abs(-q.z-front);
                // (a borrowed ray has to land closer than a marched one: half a percent left the fewest wrong pixels)
                if(off>front*0.005||off>=best)return false;
                [branch] if(-q.z>front){if(!Deep(at,front,-q.z-front))return false;}
                best=off;spot=at;depth=front;return true;
            }
            static int2 wireKeep=-1; static bool wireMoved=false; static int2 wireWas=0; bool Borrow(int2 f,float3 p,float3 r,float eye,out float2 hit,out float trust)
            {
                hit=0;trust=0;wireHidden=false;
                float best=1e9,depth=0;int2 spot=0;
                // what this spot of water got last frame (it was one of the marched ones then)
                float2 last=0; int2 before=-1;
                float3 here=mul(unity_CameraToWorld,float4(p.xy,-p.z,1)).xyz;
                float3 was=mul(_WireLastToCamera,float4(here,1)).xyz;
                if(was.z>_ProjectionParams.y)
                {
                    int2 w=int2(floor(ToPixel(float3(was.xy,-was.z),_WireFull.xy)));
                    if(all(w>=0)&&all(w<int2(_WireFull.xy))){before=int2(w.x/2,w.y);wireMoved=any(w!=f);wireWas=w;last=_WireLastMark.Load(int3(before,0));}
                }
                wireLast=last.y;
                bool missed=last.y>2.5||(last.y>1.5&&last.x<=0);
                int solid=0,skies=0;
                bool own=last.y>1.5&&last.y<2.5&&Fits(p,r,last.x,best,spot,depth);
                [loop] for(int k=0;k<4;k++)
                {
                    int2 n=f+wireBeside[k];
                    if(any(n<0)||any(n>=int2(_WireFull.xy)))continue;
                    float2 m=_HalfMark.Load(int3(n.x/2,n.y,0));
                    if(m.y>.5&&m.y<1.5)skies++;
                    if(m.y<1.5)continue;
                    solid++;
                    if(m.y<2.5&&!own&&!missed)Fits(p,r,m.x,best,spot,depth);
                }
                // sky last frame only stays sky if this frame's neighbours see it too,
                // or a moving thing leaves a sky-coloured ghost behind
                if(before.x>=0&&last.y>.5&&(!wireMoved||(last.y<1.5?skies>0:solid>0))){wireKeep=before;return false;}
                if(last.y>.5&&last.y<1.5&&skies>=2)return false;
                if(best>=1e9){wireBlend=solid>=2;return false;}
                wireSurfaceCell=spot;wireSurfaceSolid=0;
                hit=(spot+.5)*_WireFull.zw;wireHitDepth=depth;
                trust=saturate(4-(eye-depth));return trust>0;
            }

            float3 Here(float3 p) { return mul(unity_CameraToWorld, float4(p.xy, -p.z, 1)).xyz; }

            // What the mirror ray from this pixel shows, times how much it counts (a). Nothing: the sky's there.
            float4 Wet(int2 full)
            {
                wireMark=float2(0,1);wireLast=0;wireBlend=false;
                float2 uv = (full + 0.5) * _WireFull.zw;
                float eye = Eye(_WireWaterZ.Load(int3(full, 0)));
                float3 p = ViewPos(uv, eye), here = Here(p);
                float2 lean = _WireWaterN.Load(int3(full, 0));
                float3 nw = float3(lean.x, sqrt(saturate(1 - dot(lean, lean))), lean.y);
                float3 rw = reflect(normalize(here - _WorldSpaceCameraPos), nw);
                rw.y = abs(rw.y); // a ripple can't send the ray down into the water
                float3 r = mul((float3x3)unity_WorldToCamera, rw);
                r.z = -r.z;

                float2 hit = 0;
                float trust = 0;
                bool found;
                [branch] if (_WireHalfPass > 0.5) found = SurfaceWalk(p, r, eye, hit, trust) && trust > 0;
                else found = Borrow(full, p, r, eye, hit, trust) && trust > 0;
                if (!found)
                {
                    // something nearer than the water isn't what a ray heading away ran into: open sky
                    if(r.z<=0&&wireHiddenDepth<eye)wireHidden=false;
                    // hidden behind something: the light round that spot stands in, a floor piece (2 m)
                    // across and without the sky
                    [branch] if(wireHidden)
                    {
                        float across=2/wireHiddenDepth*unity_CameraProjection._m11*.5*_WireFull.y;
                        float4 all0=_WireColour.SampleLevel(sampler_trilinear_clamp,wireHiddenUV,log2(max(across,1)));
                        if(all0.a>0)
                        {
                            float3 there=Here(ViewPos(wireHiddenUV,wireHiddenDepth));
                            float2 flatUV;
                            // where the scene flipped in the water has nothing it's the sky after all, unless that's
                            // only a hole with other things all round: pass 9 decides
                            bool cut=MirrorUV(here+rw*distance(here,there),flatUV)&&!Mirrored(flatUV);
                            wireMark=float2(0,cut?3:2);
                            return float4(all0.rgb/all0.a,1);
                        }
                    }
                    return 0;
                }

                float rayDistance=distance(p,ViewPos(hit,wireHitDepth));
                wireMark=float2(rayDistance,2);
                float wide = Alpha(_WireRipple.w) * rayDistance / wireHitDepth * unity_CameraProjection._m11 * 0.5 * _WireFull.y;
                // Fade only where the reflection's blur actually reaches past the screen's edge.
                float2 edgePixels=min(hit,1-hit)*_WireFull.xy;
                trust*=saturate(min(edgePixels.x,edgePixels.y)/max(2,wide));
                float4 found0 = WaterSource(hit,wide,wireHitDepth);
                // (a: how much of it is something and not sky; the colour is times that already)
                return found0*trust;
            }

            // A lone ray that got far past where the rays around it stopped saw through a crack: take theirs.
            bool Speck(int2 f,bool across,float own,inout float4 wet,inout float2 mark)
            {
                float4 sum=0;float len=0,n=0;
                [loop] for(int k=0;k<4;k++)
                {
                    int2 at=f+(across?int2(k<2?-1:1,(k&1)?1:-1):wireBeside[k]);
                    if(any(at<0)||any(at>=int2(_WireFull.xy)))continue;
                    int3 h=int3(at.x/2,at.y,0);float2 m=_HalfMark.Load(h);
                    if(m.y<1.5||m.y>2.5||own-m.x<=max(.015,own*.015))continue;
                    sum+=_HalfWet.Load(h);len+=m.x;n++;
                }
                if(n<3)return false;
                wet=sum/n;mark=float2(len/n,2);return true;
            }
            // Each water pixel, with its own ray or a borrowed one.
            void Pixel(int2 f,bool marched,out float4 wet,out float2 mark)
            {
                [branch] if(marched)
                {
                    int3 h=int3(f.x/2,f.y,0);
                    wet=_HalfWet.Load(h);mark=_HalfMark.Load(h);
                    [branch] if(mark.y>1.5&&mark.y<2.5)Speck(f,true,mark.x,wet,mark);
                    return;
                }
                wet=Wet(f);mark=wireMark;
                [branch] if(wireKeep.x>=0)
                {
                    wet=_WireLastWet.Load(int3(wireKeep,0));mark=_WireLastMark.Load(int3(wireKeep,0));
                    [branch] if(mark.y>1.5&&mark.y<2.5)
                    {
                        float4 sum=0;float len=0,num=0;
                        [loop] for(int k=0;k<4;k++)
                        {
                            int2 at=wireWas+int2(k<2?-1:1,(k&1)?1:-1);
                            if(any(at<0)||any(at>=int2(_WireFull.xy)))continue;
                            float2 m=_WireLastMark.Load(int3(at.x/2,at.y,0));
                            if(m.y<1.5||m.y>2.5||mark.x-m.x<=max(.015,mark.x*.015))continue;
                            sum+=_WireLastWet.Load(int3(at.x/2,at.y,0));len+=m.x;num++;
                        }
                        if(num>=3){wet=sum/num;mark=float2(len/num,2);}
                    }
                    [branch] if(wireMoved)
                    {
                        float4 lo=1e9,hi=-1e9;
                        [loop] for(int k=0;k<4;k++)
                        {
                            int2 n=f+wireBeside[k];
                            if(any(n<0)||any(n>=int2(_WireFull.xy))||_HalfMark.Load(int3(n.x/2,n.y,0)).y<.5)continue;
                            float4 c=_HalfWet.Load(int3(n.x/2,n.y,0));lo=min(lo,c);hi=max(hi,c);
                        }
                        if(hi.a>-1e8)wet=clamp(wet,lo,hi);
                    }
                    return;
                }
                [branch] if(wireBlend)
                {
                    // no borrowed ray fits, yet there's something beside it: between them, as most
                    // of them are (a plain reflection, or fill the sky cut-out took away)
                    float4 a2=0,a3=0;float n2=0,n3=0;
                    [loop] for(int k=0;k<4;k++)
                    {
                        int2 n=f+wireBeside[k];
                        if(any(n<0)||any(n>=int2(_WireFull.xy)))continue;
                        int3 h=int3(n.x/2,n.y,0);float2 m=_HalfMark.Load(h);
                        if(m.y<1.5)continue;
                        if(m.y>2.5){a3+=_HalfWet.Load(h);n3++;}
                        else{a2+=_HalfWet.Load(h);n2++;}
                    }
                    // (what it was last frame decides, where that is beside it)
                    if(wireLast>2.5?n3>0:wireLast>1.5?n2==0:n3>n2){wet=a3/n3;mark=float2(0,3);}
                    else{wet=a2/n2;mark=float2(0,2);}
                    return;
                }
                [branch] if(mark.y>1.5&&mark.y<2.5)Speck(f,false,mark.x,wet,mark);
            }
            void frag(float4 pos : SV_POSITION, out float4 wet : SV_Target0, out float2 mark : SV_Target1)
            {
                int2 f=int2(pos.xy);
                int turn=(int)_WireHalfFrame;
                bool march=_WireHalfPass>.5;
                int2 at=march?int2(f.x*2+((f.y+turn)&1),f.y):f;
                // no water here: leave the cleared targets as they are
                float eye=Eye(_WireWaterZ.Load(int3(at,0)));
                clip(eye<_ProjectionParams.z&&eye<=EyeAt(at)?1:-1);
                [branch] if(march){wet=Wet(at);mark=wireMark;return;}
                Pixel(f,((f.x+f.y+turn)&1)==0,wet,mark);
                mark.x=wet.a; // (here: how much of the reflection it is, for pass 10)
                [branch] if(wet.a>0)
                {
                    // What's on screen has its fog on it, and Valheim's water puts its own on everything it shows. So
                    // the water's is taken off beforehand: put back on, what's left is the picture as it was.
                    float3 look=normalize(Here(ViewPos((f+.5)*_WireFull.zw,eye))-_WorldSpaceCameraPos);
                    float fog=max(1-min(exp2(-eye*unity_FogDensity),1),1-saturate((unity_FogEnd-eye)/(unity_FogEnd-unity_FogStart)));
                    float3 haze=lerp(unity_FogColor.rgb,pow(_SunFogColor.rgb,2.2),saturate(dot(look,_SunDir)));
                    wet.rgb=(wet.rgb-haze*(fog*wet.a))/max(1-fog,1e-3);
                    wet*=_WireLustreStrength.y;
                }
            }
            ENDCG
        }

        // 3: whether the sun reaches each water pixel, drawn while the sun draws its shadows (Glint.cs).
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            Texture2D<float> _WireSunMap;     // the sun's shadow map
            SamplerComparisonState sampler_linear_clamp_compare;
            float4x4 _WireProj, _WireViewToWorld;

            // whether the sun reaches the point 'deep' metres along this pixel
            float Reaches(float4 pos, float deep)
            {
                float2 ndc = pos.xy / _ScreenParams.xy * 2 - 1;
                float3 view = float3((ndc.x + _WireProj._m02) / _WireProj._m00 * deep,
                                     (ndc.y + _WireProj._m12) / _WireProj._m11 * deep, -deep);
                float3 w = mul(_WireViewToWorld, float4(view, 1)).xyz;
                for (int i = 0; i < 4; i++)
                {
                    float3 off = w - unity_ShadowSplitSpheres[i].xyz;
                    if (dot(off, off) >= unity_ShadowSplitSqRadii[i]) continue;
                    float3 at = mul(unity_WorldToShadow[i], float4(w, 1)).xyz;
                    // Unity's fading of the shadows out at the shadow distance
                    float d = lerp(deep, distance(w, unity_ShadowFadeCenterAndType.xyz), unity_ShadowFadeCenterAndType.w);
                    float fade = saturate(d * _LightShadowData.z + _LightShadowData.w);
                    return saturate(_WireSunMap.SampleCmpLevelZero(sampler_linear_clamp_compare, at.xy, at.z) + fade);
                }
                return 1;
            }

            float2 frag(float4 pos : SV_POSITION) : SV_Target
            {
                float deep = Eye(_WireWaterZ.Load(int3(int2(pos.xy), 0)));
                if (deep >= _ProjectionParams.z) return 1;
                float lit = Reaches(pos, deep);
                float bottom = EyeAt(int2(pos.xy));
                [branch] if (bottom > deep) return float2(lit, Reaches(pos, bottom));
                return lit.xx;
            }
            ENDCG
        }

        // 4: the scene geometry alone. The RGB and coverage channels
        // are filtered together, so no sky colour leaks across silhouettes.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            Texture2D<float4> _MainTex;
            float4 frag(v2f_img i):SV_Target
            {
                int2 p=int2(i.pos.xy);
                if (EyeAt(p) >= _ProjectionParams.z) return 0;
                return float4(_MainTex.Load(int3(p,0)).rgb,1);
            }
            ENDCG
        }

        // 5: caustics, the bright wavering lines on what's under water. Valheim's ripple map,
        // three times over, each sliding its own way, bends the sunlight: where neighbouring
        // bits of water send their light to the same place it's bright, and where they spread
        // it, dim. The copies cross each other, so the lines form, bend and part where they
        // are. Multiplied onto the lit picture, before fog and water.
        Pass
        {
            Blend DstColor Zero, Zero One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float _WireTexel; // metres of water to one pixel of the ripple map
            // how far a ray is thrown sideways per metre of water, for each unit of tilt:
            // Snell's law, ten times as strong, the same as the view's bend
            #define THROW (10 * (1 - 1 / 1.333))
            // the most light a spot can gather is 1 / LEAST times what flat water gives it
            #define LEAST 0.3

            // the water's tilt at a spot
            float2 Tilt(float2 at, float across)
            {
                float time = _WireRipple.z * _Time.x;
                float2 sum = 0;
                for (int i = 0; i < 3; i++)
                {
                    // a third of a turn apart
                    float s, c;
                    sincos(0.5 + i * 2.0944, s, c);
                    float scale = _WireRipple.x * 0.707; // (spread out: half as many lines as Valheim's size)
                    float2 uv = float2(c * at.x + s * at.y, c * at.y - s * at.x) * scale;
                    // each along its own way, at about the pace Valheim slides them
                    uv += float2(0.37, 0.61) * i + float2(0, -(0.2 + 0.01 * i) * time);
                    float2 g = Bump(uv, float2(c, -s) * (across * scale), float2(s, c) * (across * scale)).xy;
                    sum += float2(c * g.x - s * g.y, s * g.x + c * g.y);
                }
                // steep enough to light the bottom as much as a single sliding map does
                return sum * (0.21 * 0.15 * 1.414) * _WireRipple.y; // (1.414: wider ripples, as much steeper to focus the same)
            }

            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                int2 full = int2(pos.xy);
                float surface = Eye(_WireWaterZ.Load(int3(full, 0))), solid = EyeAt(full);
                if (_WireInside > 0.5 || _WireSunDir.y <= 0 || surface >= _ProjectionParams.z || surface >= solid) discard;
                float3 view = ViewPos(pos.xy * _WireFull.zw, solid);
                float3 here = mul(unity_CameraToWorld, float4(view.xy, -view.z, 1)).xyz;
                float under = WaterAt(full).y - here.y;
                // (crisp in the shallows, washed out a few metres down)
                if (under <= 0 || under >= 5) discard;
                float sunSeen = _WireSunSeen.Load(int3(full, 0)).g;
                float3 down = refract(-_WireSunDir, float3(0, 1, 0), 1 / 1.333);
                float sun = Luma(_WireSunLight) * saturate(dot(WorldNormal(full), -down)) * sunSeen;
                sun *= WireCloudLight(here, _WireSunDir); // (1 without Wire's Shadows' cloud shadows)
                if (sun <= 0) discard;
                float way = under / -down.y;                 // the light's way through the water
                float2 top = here.xz - down.xz * way;        // where it came in
                // far off, a pixel covers more water than one ripple: the map's smaller copies
                float across = max(solid / (unity_CameraProjection._m11 * 0.5 * _WireFull.y), _WireTexel);
                // the ripples as calm as in the shallows at every depth: thrown further than 2 m
                // of water does, the lines cross over into static
                float2 n = Tilt(top, across);
                float2 gx = (Tilt(top + float2(across, 0), across) - n) / across;
                float2 gz = (Tilt(top + float2(0, across), across) - n) / across;
                float s = THROW * min(way, 2);
                // how much a small square of water has grown or shrunk by the time its light lands
                float spread = (1 - s * gx.x) * (1 - s * gz.y) - s * s * gz.x * gx.y;
                float gathered = 1 / max(abs(spread), LEAST);
                // only the sun's part of the light does this
                float share = sun / max(sun + Luma(_WireAmbient), 1e-4);
                // fading out from 1 m down, gone at 5
                share *= 1 - saturate((under - 1) / 4);
                return float4((1 + (gathered - 1) * share * _WireLustreQuality.w).xxx, 1);
            }
            ENDCG
        }

        // 6: Generate new impacts only in native-mask-exposed zones.
        // Existing impacts survive unchanged until their own expiry.
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(float4 pos:SV_POSITION):SV_Target
            {
                return RainSpawn(int2(pos.xy));
            }
            ENDCG
        }
        // 7: Stamp native ring artwork into one world-space normal/opacity field.
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            Blend One One
            CGPROGRAM
            #pragma vertex RainStampVertex
            #pragma fragment RainStampFragment
            ENDCG
        }

        // 8: the scene flipped in the water, one point for each 2 by 2 pixels standing above it.
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma vertex flip
            #pragma fragment mark
            #pragma target 4.5
            float4 flip(uint id : SV_VertexID) : SV_POSITION
            {
                // one point for each 2 by 2 pixels: the flipped picture is half size anyway
                uint w=((uint)_WireFull.x+1)/2;
                int2 p=min(int2(id%w,id/w)*2+1,int2(_WireFull.xy)-1);
                float4 area=ReachArea();
                if(any(p<area.xy)||any(p>=area.zw))return float4(2,2,0,1);
                float eye=EyeAt(p);
                float3 v=ViewPos((p+.5)*_WireFull.zw,eye);
                float3 world=mul(unity_CameraToWorld,float4(v.xy,-v.z,1)).xyz;
                float2 uv;
                if(eye>=_ProjectionParams.z||world.y<=_WireWaterLevel+.01||!MirrorUV(world,uv))return float4(2,2,0,1);
                // (row 0 of the target is the bottom of the picture, as where it's read)
                return float4(uv.x*2-1,1-uv.y*2,0,1);
            }
            float4 mark() : SV_Target { return 1; }
            ENDCG
        }

        // 9: fill the flip cut out stays only where there's something off the screen within 16
        // pixels on all four sides (waves and the flip's gaps leave specks); elsewhere it's sky.
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            Blend Zero OneMinusSrcAlpha
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 4.5
            Texture2D<float2> _WireMark;
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                int2 p=int2(pos.xy);
                if(_WireMark.Load(int3(p,0)).y<2.5)discard;
                static const int2 way[4]={int2(2,0),int2(-2,0),int2(0,2),int2(0,-2)};
                bool closed=true;
                [loop] for(int side=0;side<4&&closed;side++)
                {
                    bool met=false;
                    [loop] for(int k=1;k<=8;k++)
                    {
                        float a=_WireMark.Load(int3(p+way[side]*k,0)).y;
                        if(a>1.5&&a<2.5){met=true;break;}
                        if(a<.5)break; // off the water
                    }
                    closed=met;
                }
                if(closed)discard;
                return 1;
            }
            ENDCG
        }

        // 10: r: how much of the sun's or moon's glint shows on each water pixel, which Valheim's water multiplies its
        // glint with (tools/make_glint_pass.py). None in shadow, behind clouds, or where the water mirrors something in
        // front of the sun. gba: the light on the rain rings, times how much of the water they cover (water_rings.hlsl).
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            Texture2D<float2> _WireMark, _WireWaterN;
            Texture2D _WireRainSlope;
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                int3 p=int3(pos.xy,0);
                float eye=Eye(_WireWaterZ.Load(p));
                clip(eye<_ProjectionParams.z&&eye<=EyeAt(p.xy)?1:-1);
                float2 mark=_WireMark.Load(p);
                float seen=_WireSunSeen.Load(p).r;
                // (cut fill: the ray went behind something, so whether the sun gets through isn't known)
                // z: the glint kept to where the light gets (1), or all of it as Valheim has it (0)
                float glint=_WireLustreStrength.z<=0?1:_WireSunDir.y>0&&mark.y<2.5?seen*(1-mark.x):0;
                [branch] if(_WireLustreStrength.z>0&&glint>0)
                {
                    float3 here=WaterAt(p.xy);
                    glint*=_WireGlintCloudCentre.w>0?GlintCloudLight(here,_WireSunDir):WireCloudLight(here,_WireSunDir);
                }
                float3 light=0;
                [branch] if(_WireRainActive>.5)
                {
                    float2 lean=_WireWaterN.Load(p);
                    float3 up=float3(lean.x,sqrt(saturate(1-dot(lean,lean))),lean.y);
                    light=(_WireAmbient+_WireSunLight*(saturate(dot(up,_WireSunDir))*seen))*_WireRainSlope.Load(p).z;
                }
                return float4(glint,light);
            }
            ENDCG
        }

        // 11: pass 4 for the water, drawn only while some shows (Water.cs).
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            CGPROGRAM
            #pragma vertex vertReach
            #pragma fragment frag
            Texture2D<float4> _WireScreen;
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                int2 p=int2(pos.xy);
                if (EyeAt(p) >= _ProjectionParams.z) return 0;
                return float4(_WireScreen.Load(int3(p,0)).rgb,1);
            }
            ENDCG
        }

        // 12: the lit picture at quarter size (it's only ever read blurred), without what the reflection probe added, each pixel
        // times a weight that goes in a (0 for sky). Its smaller copies are the light round each
        // spot (pass 13). The brighter a pixel the less it weighs, or one flame lights up
        // everything within metres of it.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                float4 sum = 0;
                for (int y = 0; y < 2; y++)
                    for (int x = 0; x < 2; x++)
                    {
                        // 4 of the 16 pixels under this one, evenly spread
                        int2 q = min(int2(pos.xy) * 4 + int2(x, y) * 2 + 1, int2(_WireFull.xy) - 1);
                        if (EyeAt(q) >= _ProjectionParams.z) continue;
                        float3 c = max(_WireColour.Load(int3(q, 0)).rgb - _WireProbe.Load(int3(q, 0)).rgb * SheenLeft(q), 0);
                        sum += float4(c, 1) / (1 + Luma(c));
                    }
                return sum / 4;
            }
            ENDCG
        }

        // 13: added to the lit picture: what solid surfaces reflect takes its colour from the light round each spot on screen
        // in place of the probe's sky, at the brightness the probe gave it.
        Pass
        {
            Blend One One
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            float4 frag(float4 pos : SV_POSITION) : SV_Target
            {
                int2 full = int2(pos.xy);
                float2 uv = pos.xy * _WireFull.zw;
                float eye = EyeAt(full);
                // (without a sky yet, Valheim's probe stays)
                if (eye >= _ProjectionParams.z) return 0;
                float3 probe = _WireProbe.Load(int3(full, 0)).rgb;
                float left = SheenLeft(full);
                float4 g0 = _CameraGBufferTexture0.Load(int3(full, 0));
                float4 g1 = _CameraGBufferTexture1.Load(int3(full, 0));
                float3 nw = WorldNormal(full);
                float3 view = ViewPos(uv, eye);
                float3 world = mul(unity_CameraToWorld, float4(view.xy, -view.z, 1)).xyz;
                float3 toEye = normalize(_WorldSpaceCameraPos - world);
                // Unity's Standard shader, indirect specular (UnityStandardBRDF BRDF1)
                float smooth = g1.a, rough = 1 - smooth, r2 = rough * rough;
                float grazing = saturate(smooth + max(max(g1.r, g1.g), g1.b));
                float3 fresnel = lerp(g1.rgb, grazing.xxx, pow(1 - saturate(dot(nw, toEye)), 5));
                float3 shows = fresnel * g0.a / (r2 * r2 + 1);
                // The colour from round the spot. Where the sky's sheen gets in, as bright as what Valheim put there; where GI
                // shuts it out, what is round the spot reflects at its own brightness instead, no brighter than that.
                float3 round = Round(uv, eye) * shows;
                float sky = Luma(probe);
                float bright = lerp(min(Luma(round), sky), sky, left);
                return float4((round * (bright / max(Luma(round), 1e-6)) - probe * left) * _WireLustreStrength.x, 0);
            }
            ENDCG
        }

        // 14: a plain copy, for what has to be skipped along with the draws when no water shows
        Pass
        {
            CGPROGRAM
            #pragma vertex vertReach
            #pragma fragment frag
            float4 frag(float4 pos : SV_POSITION) : SV_Target { return _WireSrc.Load(int3(pos.xy, 0)); }
            ENDCG
        }

        // 15: depth only, right at the lens. Drawn over the sky's picture while no water shows, so nothing behind it
        // is shaded (SkyRaster.cs).
        Pass
        {
            ZWrite On ZTest Always ColorMask 0
            CGPROGRAM
            #pragma vertex cover
            #pragma fragment none
            float4 cover(uint id : SV_VertexID) : SV_POSITION
            {
                return float4((id << 1 & 2) * 2.0 - 1.0, (id & 2) * 2.0 - 1.0, UNITY_NEAR_CLIP_VALUE, 1);
            }
            void none() { }
            ENDCG
        }

        // 16: water that isn't the sea's (a trough, a tub: StillWater.cs), drawn over it: the water's own ray walk from
        // its flat top, shown as much as water reflects at that angle. Where the ray finds nothing it stays as it was.
        Pass
        {
            ZWrite Off ZTest LEqual Offset -1, -1
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            CGPROGRAM
            #pragma vertex still
            #pragma fragment frag
            struct Still { float4 pos : SV_POSITION; float3 view : TEXCOORD0; float3 normal : TEXCOORD1; };
            Still still(float4 v : POSITION, float3 n : NORMAL)
            {
                Still o;
                o.pos = UnityObjectToClipPos(v);
                o.view = UnityObjectToViewPos(v);
                o.normal = mul((float3x3)UNITY_MATRIX_V, UnityObjectToWorldNormal(n));
                return o;
            }
            float4 frag(Still i) : SV_Target
            {
                float3 normal = normalize(i.normal), toPoint = normalize(i.view);
                float2 hit; float trust;
                [branch] if (!SurfaceWalk(i.view, reflect(toPoint, normal), -i.view.z, hit, trust)) return 0;
                // Fresnel, water against air: 2% head on
                float shows = 0.02 + 0.98 * pow(1 - saturate(dot(normal, -toPoint)), 5);
                return float4(WaterSource(hit, 1, 0).rgb, trust * shows);
            }
            ENDCG
        }

        // 17: where that water is, for the card to tell whether any of it shows (Water.Gate).
        Pass
        {
            ZWrite On ZTest LEqual ColorMask 0
            CGPROGRAM
            #pragma vertex place
            #pragma fragment none
            float4 place(float4 v : POSITION) : SV_POSITION { return UnityObjectToClipPos(v); }
            void none() { }
            ENDCG
        }
    }
}
