// Where Valheim's water really is, for the reflections: its depth, and which way it faces, waves, ripples and all, as
// Valheim's water shader has it for its light and reflections.
// The water you see writes no depth, and the depth pass Valheim's shader does have lies lowered under it. So the same
// meshes are drawn once more, aside, with the same wave code and tessellation. Drawn with each renderer itself
// (CommandBuffer.DrawRenderer), so its place and its property block (Water.ApplySettings) are always the live ones.
Shader "Hidden/WireWaterShape"
{
    SubShader
    {
        Pass
        {
            ZWrite On
            ZTest LEqual
            Cull Back
            CGPROGRAM
            #pragma target 5.0
            #pragma vertex vs
            #pragma hull hs
            #pragma domain ds
            #pragma fragment ps
            #pragma multi_compile __ TESSELATION_ON
            #include "UnityCG.cginc"

float _depth[4];
float _WaterTime;
float _WaterEdge;
float4 _GlobalWind1;
float4 _GlobalWind2;
float _GlobalWindAlpha;
float _UseGlobalWind;
float _VisibleMaxDistance;
float _IsLod;
float _Tess;
sampler2D _Normal;
float _NormalScale, _NormalPower, _WaveVel;
float3 _NetRefPos;

struct CP { float4 p : INTERNALTESSPOS; float4 t : TANGENT; float3 n : NORMAL; float2 uv : TEXCOORD0; };
struct VIN { float4 p : POSITION; float4 t : TANGENT; float3 n : NORMAL; float2 uv : TEXCOORD0; };
struct PC { float e[3] : SV_TessFactor; float i : SV_InsideTessFactor; };
struct V2F { float4 pos : SV_POSITION; float4 t : TEXCOORD0; float3 b : TEXCOORD1; float3 n : TEXCOORD2; float2 at : TEXCOORD3; }; // t.w: the tile's depth

CP vs(VIN v) { CP o; o.p = v.p; o.t = v.t; o.n = v.n; o.uv = v.uv; return o; }

float TessAt(float4 p)
{
    float3 w = mul(unity_ObjectToWorld, float4(p.xyz, p.w)).xyz;
    return min(max(1.0 - (length(w - _WorldSpaceCameraPos) - 10.0) * 0.025, 0.01), 1.0);
}
PC pcf(InputPatch<CP, 3> p)
{
    PC o;
#ifdef TESSELATION_ON
    float f0 = TessAt(p[0].p) * _Tess, f1 = TessAt(p[1].p) * _Tess, f2 = TessAt(p[2].p) * _Tess;
    o.e[0] = (f1 + f2) * 0.5; o.e[1] = (f0 + f2) * 0.5; o.e[2] = (f0 + f1) * 0.5; o.i = (f0 + f1 + f2) * (1.0 / 3.0);
#else
    o.e[0] = o.e[1] = o.e[2] = o.i = 1.0;
#endif
    return o;
}
[domain("tri")] [partitioning("fractional_odd")] [outputtopology("triangle_cw")] [outputcontrolpoints(3)] [patchconstantfunc("pcf")]
CP hs(InputPatch<CP, 3> p, uint id : SV_OutputControlPointID) { return p[id]; }

static const int WaveCount = 10;

// One ripple: a pair of skewed sines crossing at right angles, along a direction turned by (c, s).
struct WaveRow
{
	float2 turn;   // cos, sin of the direction
	float2 spread; // how fast each sine varies across the water
	float2 speed;  // how fast each sine travels over time
	float skew;    // how sharply the crests lean
	float height;  // height share
};

static const WaveRow Waves[WaveCount] =
{
	{ float2(1, 0),                             float2(0.0399999991, 0.00524919992), float2(0.5, 0.0615000017),             0.5, 8 }, // follows the wind
	{ float2(0.957149208, 0.289595187),         float2(0.0799999982, 0.0104983998),  float2(0.706149995, 0.0868564546),     0.5, 6 },
	{ float2(-0.109165095, 0.994023621),        float2(0.100000001, 0.013123),       float2(1.11559999, 0.137218803),       0.5, 4 },
	{ float2(0.959618032, 0.281306446),         float2(0.200000003, 0.0262460001),   float2(1.57099998, 0.193233013),       0.5, 2 },
	{ float2(0.188733578, -0.982028306),        float2(0.400000006, 0.0524920002),   float2(1.77099991, 0.217832997),       0.5, 1 },
	{ float2(-0.632776439, -0.77433449),        float2(1.0, 0.131229997),            float2(1.90611494, 0.234452143),       0.7, 0.800000012 },
	{ float2(0.288534701, 0.957469463),         float2(1.20000005, 0.157476008),     float2(2.05611491, 0.25290215),        0.8, 0.600000024 },
	{ float2(0.967817366, -0.251653492),        float2(1.29999995, 0.170598984),     float2(2.57561493, 0.316800654),       0.9, 0.400000006 },
	{ float2(-0.591760695, 0.806113601),        float2(1.29999995, 0.170598984),     float2(2.71000004, 0.33333),           0.9, 0.300000012 },
	{ float2(0.547449231, -0.836838841),        float2(1.5, 0.196844995),            float2(2.8061502, 0.345156461),        0.9, 0.200000003 },
};

// how much the shore matters at a spot, from the four corners of its tile (_depth)
float TileDepth(float2 uv)
{
	return lerp(lerp(_depth[3], _depth[2], uv.x), lerp(_depth[0], _depth[1], uv.x), uv.y);
}

// 0 beyond the edge of the world (a wobbly circle of 12 km around z = -4 km), 1 inside; the big waves die out with it
float WorldEdgeFade(float2 p)
{
	float edge = 12000 + 100 * sin(20 * atan2(p.y, p.x));
	return 1 - saturate((length(p - float2(0, -4000)) - edge) * 0.005);
}

// speed * time wrapped to one turn. _WaterTime runs up to a day (86400 s), and speed * time is then too big for a float to keep
// the small steps between neighbouring points: Valheim's surface trembles by it, and slopes over half a metre far more. So
// the height is summed as Valheim does (it has to be the same surface) and the slope with this. The product is made exactly
// (split in halves), then whole turns are taken off in two pieces. 'precise' stops the compiler from regrouping it.
float WrapPhase(float speed, float time)
{
	precise float cs = 4097 * speed, ct = 4097 * time;
	precise float sh = cs - (cs - speed), th = ct - (ct - time);
	precise float sl = speed - sh, tl = time - th;
	precise float p = speed * time;
	precise float err = ((sh * th - p) + sh * tl + sl * th) + sl * tl;   // p + err is speed * time to the last bit
	precise float turns = round(p * 0.159154943);
	precise float r = (p - turns * 6.28125) + err;
	return r - turns * 0.00193530718;                                    // 6.28125 + 0.00193530718 = two pi
}

float Ripple(float phase, float skew)
{
	return 0.5 * sin(phase - skew * cos(phase)) + 0.5;
}

// total wave height at a spot, with wave 0 running along `wind`
float WaveSum(float2 p, float2 wind, float fade, float2 timePhase[WaveCount])
{
	float sum = 0;
	[unroll]
	for (int i = 0; i < WaveCount; i++)
	{
		WaveRow w = Waves[i];
		float2 turn = i == 0 ? wind : w.turn;
		float along = p.x * turn.x + p.y * turn.y;
		float across = p.y * turn.x - p.x * turn.y;
		float ripple = Ripple(timePhase[i].x - along * w.spread.x, w.skew)
		             * Ripple(timePhase[i].y - across * w.spread.y, w.skew) - 0.2;
		// the five big waves fade out completely at the edge, the small ones keep a tenth
		sum += ripple * w.height * (i < 5 ? fade : max(fade, 0.1));
	}
	return sum;
}

// height of the water at p (world xz); two winds are blended by _GlobalWindAlpha, `tile` is the bilinear _depth value
float WaterHeight(float2 p, float tile, float2 wind1, float strength1, float2 wind2, float strength2, float alpha, float2 timePhase[WaveCount])
{
	float fade = WorldEdgeFade(p);
	float h1 = tile * strength1 * WaveSum(p, wind1, fade, timePhase);
	float h2 = tile * strength2 * WaveSum(p, wind2, fade, timePhase);
	return lerp(h1, h2, alpha);
}

[domain("tri")]
V2F ds(PC f, float3 b : SV_DomainLocation, const OutputPatch<CP, 3> P)
{
    float3 pos = P[0].p.xyz * b.x + P[1].p.xyz * b.y + P[2].p.xyz * b.z;
    float2 uv = P[0].uv * b.x + P[1].uv * b.y + P[2].uv * b.z;
    float4 tan4 = P[0].t * b.x + P[1].t * b.y + P[2].t * b.z;
    float3 nrm = P[0].n * b.x + P[1].n * b.y + P[2].n * b.z;
    float tile = 1;
    if (_IsLod < 0.5)
    {
        float2 p = mul(unity_ObjectToWorld, float4(pos, 1)).xz;
        tile = TileDepth(uv);
        bool wind = _UseGlobalWind > 0.5;
        float2 wind1 = wind ? normalize(_GlobalWind1.xz) : float2(1, 0);
        float2 wind2 = wind ? normalize(_GlobalWind2.xz) : float2(1, 0);
        float s1 = wind ? _GlobalWind1.w : 0, s2 = wind ? _GlobalWind2.w : 0;
        float alpha = wind ? _GlobalWindAlpha : 0;

        float2 timePhase[WaveCount], plain[WaveCount];
        [unroll] for (int i = 0; i < WaveCount; i++)
        {
            timePhase[i] = float2(WrapPhase(Waves[i].speed.x, _WaterTime), WrapPhase(Waves[i].speed.y, _WaterTime));
            plain[i] = _WaterTime * Waves[i].speed;
        }
        float height = WaterHeight(p, tile, wind1, s1, wind2, s2, alpha, plain);
        float h = WaterHeight(p, tile, wind1, s1, wind2, s2, alpha, timePhase);
        float hx = WaterHeight(p + float2(0.5, 0), tile, wind1, s1, wind2, s2, alpha, timePhase);
        float hz = WaterHeight(p + float2(0, 0.5), tile, wind1, s1, wind2, s2, alpha, timePhase);

        float near = 1 - saturate((length(p - _NetRefPos.xz) - (_VisibleMaxDistance - 20)) / 20);
        float rim = saturate((length(p) - _WaterEdge) * 0.02);
        pos.y += height * near - smoothstep(0, 1, rim) * 500;
        nrm = float3(-20 * (hx - h), 1, -20 * (hz - h)); // (Valheim's: in the tile's own size, which is 32.1 across)
    }
    V2F o;
    float4 world = mul(unity_ObjectToWorld, float4(pos, 1));
    o.pos = mul(UNITY_MATRIX_VP, world);
    o.n = UnityObjectToWorldNormal(nrm);
    o.t = float4(UnityObjectToWorldDir(tan4.xyz), tile);
    o.b = cross(o.n, o.t.xyz) * (tan4.w * unity_WorldTransformParams.w);
    o.at = world.xz;
    return o;
}

// Valheim's ripples: its normal map three times over, running with the wind, calmer in the shallows
float3 Ripples(float4 wind, float2 at, float2 dx, float2 dy, float flatten)
{
    float s = _WaveVel * _Time.x;
    float2x2 turn = float2x2(-wind.z, wind.x, wind.x, wind.z) * _NormalScale;
    float2 uv = mul(turn, at), ux = mul(turn, dx), uy = mul(turn, dy);
    float3 sum = UnpackNormal(tex2Dgrad(_Normal, uv * 0.2 + float2(0, -0.2 * s), ux * 0.2, uy * 0.2))
        + 0.3 * UnpackNormal(tex2Dgrad(_Normal, uv + float2(0, -0.22 * s), ux, uy))
        + 0.3 * UnpackNormal(tex2Dgrad(_Normal, uv + float2(0.01 * s, -0.2 * s), ux, uy));
    sum.z += 1;
    return normalize(lerp(float3(0, 0, 1), sum, flatten));
}

// The rings where rain lands (passes 15 and 16 of WireScreenReflections): xy their slope, z how much of the water they cover.
Texture2D<float4> _WireRainField;
SamplerState sampler_trilinear_clamp;
float _WireRainActive, _WireInside;
float4 _WireRainTuning, _WireRainFieldAt; // x: strength; minimum world xz, inverse span, span
float3 _SkyAlphaPosition;
float3 RainSample(float3 world,float2 dx,float2 dy)
{
    [branch] if(_WireRainActive<0.5||_WireRainFieldAt.z<=0||_WireInside>0.5)return 0;
    float2 uv=(world.xz-_WireRainFieldAt.xy)*_WireRainFieldAt.z;
    float edge=1-smoothstep(.39,.49,max(abs(uv.x-.5),abs(uv.y-.5)));
    float2 fromMask=abs(world.xz-_SkyAlphaPosition.xz);
    edge*=1-smoothstep(35,46,max(fromMask.x,fromMask.y));
    if(edge<=0)return 0;
    return _WireRainField.SampleGrad(sampler_trilinear_clamp,uv,dx*_WireRainFieldAt.z,dy*_WireRainFieldAt.z).xyz
        *(_WireRainTuning.x*edge);
}

Texture2D<float> _WireSceneZ; // Valheim's depth

// which way the water faces: x and z (y is up, and what's left of 1)
void ps(V2F i, out float2 facing : SV_Target0, out float4 rings : SV_Target1)
{
    // The far plane is one flat sheet under everything. Valheim shows it only past the zones' own water, fading in over
    // their last 20 m, where their waves have died down to its height. Up to there it is not what you see.
    if (_IsLod > 0.5) clip(min(length(i.at - _NetRefPos.xz) - _VisibleMaxDistance, _WaterEdge - length(i.at)));
    float2 dx = ddx(i.at), dy = ddy(i.at);
    // Under the ground or behind a wall nobody sees this water: its depth is written as ever (the rays
    // read it), its waves aren't worked out.
    float scene = _WireSceneZ.Load(int3(i.pos.xy, 0));
#if UNITY_REVERSED_Z
    [branch] if (scene > i.pos.z) { facing = 0; rings = 0; return; }
#else
    [branch] if (scene < i.pos.z) { facing = 0; rings = 0; return; }
#endif
    float flatten = clamp(i.t.w, 0.2, 1);
    float3 tn = Ripples(_GlobalWind1, i.at, dx, dy, flatten);
    [branch] if (_GlobalWindAlpha != 0) tn = lerp(tn, Ripples(_GlobalWind2, i.at, dx, dy, flatten), _GlobalWindAlpha); // the wind is turning
    tn = lerp(float3(0, 0, 1), tn, _NormalPower);
    rings = float4(RainSample(float3(i.at.x, 0, i.at.y), dx, dy), 0);
    rings.z = saturate(rings.z);
    tn.xy += rings.xy; // (as make_glint_pass.py adds them in Valheim's)
    facing = normalize(i.t.xyz * tn.x + i.b * tn.y + i.n * tn.z).xz;
}
            ENDCG
        }
    }
}
