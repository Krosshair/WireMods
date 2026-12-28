// The water's ray over what is on screen, the reading of what it lands on, and the light round a spot (pass 13).

    // How far away what's drawn on a pixel is, or the far plane where that's nothing but sky. Sky is where the depth is
    // still what it was cleared to, not a distance: with the near plane at 0.1 m, where Valheim moves it when something is
    // right behind the camera, rounding puts it at 19784 m of 20000.
    float Eye(float raw)
    {
    #if defined(UNITY_REVERSED_Z)
        if (raw <= 0) return _ProjectionParams.z;
    #else
        if (raw >= 1) return _ProjectionParams.z;
    #endif
        return min(LinearEyeDepth(raw), _ProjectionParams.z * 0.9999); // (as Unity's own fog tells the two apart)
    }
    float EyeAt(int2 p) { return Eye(_CameraDepthTexture.Load(int3(min(p, int2(_WireFull.xy) - 1), 0))); }

    // View space (looking down -z) of the point at uv, 'eye' metres deep.
    float3 ViewPos(float2 uv, float eye)
    {
        float2 ndc = uv * 2 - 1;
        return float3((ndc.x + unity_CameraProjection._m02) / unity_CameraProjection._m00 * eye,
                      (ndc.y + unity_CameraProjection._m12) / unity_CameraProjection._m11 * eye, -eye);
    }
    float2 ToPixel(float3 view, float2 size)
    {
        float4 clip = mul(unity_CameraProjection, float4(view, 1));
        return (clip.xy / clip.w * 0.5 + 0.5) * size;
    }

    static float wireHitDepth = 0;

    static int2 wireSurfaceCell; static bool wireSurfaceUpper; static float3 wireSurfaceKeep=1;
    static float2 wirePatchZ=0; // nearest and farthest corner of the last patch looked at
    static int wireSurfaceSolid=-1; // hit an edge pixel itself: which corner, else -1
    bool CrossTriangle(float3 k,float2 a,float2 b,float2 c,float2 origin,float2 d,
        float k0,float dk,float lo,float hi,out float t)
    {
        float2 e=b-a,f=c-a;
        float det=e.x*f.y-e.y*f.x;
        float2 g=float2(f.y*(k.y-k.x)-e.y*(k.z-k.x),e.x*(k.z-k.x)-f.x*(k.y-k.x))/det;
        float denom=dk-dot(g,d);
        t=0;
        if(denom>=-1e-10)return false;
        t=(k.x+dot(g,origin-a)-k0)/denom;
        if(t<lo-1e-7||t>hi+1e-7)return false;
        float2 v=origin+d*t-a;
        float2 bary=float2(v.x*f.y-v.y*f.x,e.x*v.y-e.y*v.x)/det;
        return all(bary>=-.0001)&&bary.x+bary.y<=1.0001;
    }
    bool PatchCross(int2 cell,float2 origin,float2 d,float k0,float dk,float lo,float hi,out float t)
    {
        float4 raw=_CameraDepthTexture.GatherRed(sampler_trilinear_clamp,(cell+1)*_WireFull.zw).wzxy;
        float4 z=float4(Eye(raw.x),Eye(raw.y),Eye(raw.z),Eye(raw.w));
        float near=min(min(z.x,z.y),min(z.z,z.w)),far=max(max(z.x,z.y),max(z.z,z.w));
        t=1e30;wirePatchZ=float2(near,far);
        if(near>=_ProjectionParams.z||max(1/(k0+dk*lo),1/(k0+dk*hi))<near||min(1/(k0+dk*lo),1/(k0+dk*hi))>far)return false;
        float bound=max(.015,near*.06);
        float4 k=rcp(z);
        float2 a=cell;float u;wireSurfaceUpper=false;wireSurfaceKeep=1;wireSurfaceSolid=-1;
        // A triangle across a depth jump (a reed against the wall behind it) is not dropped: the ray can
        // still reach the far side, which is what shows through the gap. It stands as a flat surface at
        // its farthest depth, and only its far corners give it colour (WaterSource).
        float zf=max(z.x,max(z.y,z.z));
        if(zf<_ProjectionParams.z)
        {
            bool jump=zf-min(z.x,min(z.y,z.z))>bound;
            float3 kt=jump?rcp(zf):k.xyz;
            if(CrossTriangle(kt,a,a+float2(1,0),a+float2(0,1),origin,d,k0,dk,lo,hi,u))
            {
                t=u;
                wireSurfaceKeep=jump?float3(abs(z.x-zf)<=bound?1:0,abs(z.y-zf)<=bound?1:0,abs(z.z-zf)<=bound?1:0):float3(1,1,1);
            }
        }
        zf=max(z.w,max(z.y,z.z));
        if(zf<_ProjectionParams.z)
        {
            bool jump=zf-min(z.w,min(z.y,z.z))>bound;
            float3 kt=jump?rcp(zf):k.wzy;
            if(CrossTriangle(kt,a+1,a+float2(0,1),a+float2(1,0),origin,d,k0,dk,lo,hi,u)&&u<t)
            {
                t=u;wireSurfaceUpper=true;
                // in WaterSource's order: the (1,1) corner, then (1,0), then (0,1)
                wireSurfaceKeep=jump?float3(abs(z.w-zf)<=bound?1:0,abs(z.y-zf)<=bound?1:0,abs(z.z-zf)<=bound?1:0):float3(1,1,1);
            }
        }
        // The near side of a depth jump is still there: a reed or branch a pixel wide is on screen, so each
        // such pixel stands as its own little flat square. Without this the flattening above erases it.
        float deepest=max(z.x,max(z.y,max(z.z,z.w)));
        [branch] if(dk<0&&deepest-near>bound)
            [unroll] for(int n=0;n<4;n++)
            {
                if(z[n]>=_ProjectionParams.z||deepest-z[n]<=bound)continue;
                u=(k[n]-k0)/dk;
                if(u<lo-1e-7||u>hi+1e-7||u>=t)continue;
                if(all(abs(origin+d*u-a-float2(n&1,n>>1))<=.5)){t=u;wireSurfaceSolid=n;}
            }
        wireSurfaceCell=cell;return t<1e29;
    }
    // Existing hierarchy is defined over pixels rather than reconstructed
    // triangles. Include the next block to cover each triangle's far vertex.
    float2 PatchBounds(int2 cell,int level)
    {
        int mip=level-1;
        int2 dim=max(int2(_WireHalf.xy)>>mip,1)-1;
        int2 a=clamp(cell,0,dim),b=min(a+1,dim);
        float2 p=_WireDepth.Load(int3(a,mip)).xy,q=_WireDepth.Load(int3(b.x,a.y,mip)).xy,
               r=_WireDepth.Load(int3(a.x,b.y,mip)).xy,s=_WireDepth.Load(int3(b,mip)).xy;
        return float2(min(min(p.x,q.x),min(r.x,s.x)),max(max(p.y,q.y),max(r.y,s.y)));
    }
    bool SameDepth(float z,float wall){return abs(z-wall)<=max(.015,wall*.06);}
    // The ray went in under something nearer while still in front of the surface behind it (wall). If
    // that surface is later alone and the ray is already behind it, it crossed it out of sight.
    bool Emerged(float2 z,float za,float zb,inout float wall)
    {
        if(wall<=0||!SameDepth(z.x,wall)||!SameDepth(z.y,wall))return false;
        if(min(za,zb)>z.y)return true;
        if(max(za,zb)<z.x)wall=0;
        return false;
    }
    // How far behind a surface still counts as touching it, as a share of its distance: the depth buffer
    // only holds fronts. 1.5 percent left the fewest wrong pixels against a true mirror image (.5 to 4).
    static const float WireBehind=0.015;
    // a missed ray that ends up behind something: what it would show is covered, so it is not the sky
    static bool wireHidden=false; static float2 wireHiddenUV=0; static float wireHiddenDepth=1;

    // A ray behind a thin thing misses it: a thing is taken to be as deep as it is wide on screen (a reed
    // is thin, a log isn't). Only a gap with something farther behind it ends the width.
    static const float WireDeep=1.00;
    // Whether what the screen holds at this pixel is only seen through the water (a sea floor, say). A ray
    // reflected off the water goes up and away: it cannot end on something under the water, whatever the
    // depth says. Behind by more than the march's own depth tolerance, so a shore at the waterline stays.
    #ifndef _WireDry
    float _WireDry; // 1 while the surfaces' rays are made (pass 16): the water isn't drawn yet, and nothing is left out for it
    #endif
    bool UnderWater(int2 at,float front)
    {
        if(_WireDry>.5)return false;
        float w=Eye(_WireWaterZ.Load(int3(at,0)));
        return w<_ProjectionParams.z&&front-w>max(.015,front*WireBehind);
    }
    bool Deep(int2 at,float front,float gap)
    {
        float need=gap*unity_CameraProjection._m00*_WireFull.x/(2*front*WireDeep);
        for(int axis=0;axis<2;axis++)
        {
            float n=1;
            for(int side=-1;side<2&&n<need;side+=2)
            {
                int2 o=axis==0?int2(side,0):int2(0,side);float prev=front;
                [loop] for(int k=1;k<=64&&n<need;k++)
                {
                    float z=Eye(_CameraDepthTexture.Load(int3(at+o*k,0)).r);
                    if(z-prev>max(.015,prev*.015))break;
                    prev=z;n++;
                }
            }
            if(n<need)return false;
        }
        return true;
    }
    bool SurfaceWalk(float3 p,float3 r,float eye,out float2 hit,out float trust)
    {
        hit=0;trust=0;
        float len=_ProjectionParams.z;
        if(r.z>0)len=min(len,(eye-_ProjectionParams.y)/r.z);
        if(len<=0)return false;
        float3 q=p+r*len;
        float2 s0=ToPixel(p,_WireFull.xy)-.5,d=ToPixel(q,_WireFull.xy)-.5-s0;
        float across=max(abs(d.x),abs(d.y));if(across<1||any(_WireFull.xy<2))return false;
        float end=1;
        if(d.x>0)end=min(end,(_WireFull.x-1-s0.x)/d.x);else if(d.x<0)end=min(end,-s0.x/d.x);
        if(d.y>0)end=min(end,(_WireFull.y-1-s0.y)/d.y);else if(d.y<0)end=min(end,-s0.y/d.y);
        float2 safe=float2(abs(d.x)<1e-5?1e-5:d.x,abs(d.y)<1e-5?1e-5:d.y);
        float2 forward=step(0,safe);int2 stepDir=int2(forward)*2-1;
        float k0=rcp(eye),dk=rcp(-q.z)-k0;
        // from the water itself: starting even half a pixel out loses what stands in it (a dashed line
        // along every shore)
        float t=0,wall=0;int level=1;bool under=false;
        // Move at exact boundaries, use a small bias for choosing the cell
        // only; the mathematical interval itself is not shifted.
        [loop] for(int i=0;i<(int)_WireLustreQuality.y*4;i++)
        {
            if(t>=end)break;
            float2 s=s0+d*t;
            int2 cell=int2(floor((s+stepDir*.001)/(1<<level)));
            if(any(cell<0))break;
            float2 edge=((cell+forward)*(1<<level)-s0)/safe;
            float leave=min(end,max(t,min(edge.x,edge.y)));
            if(leave<=t){t+=.001/across;continue;}
            if(level>0)
            {
                float2 bound=PatchBounds(cell,level);
                float za=rcp(k0+dk*t),zb=rcp(k0+dk*leave);
                // Sky texels are not triangles; bounds include their near
                // depth but ignore their far depth just as the native pyramid.
                bool oddEdge=any(((cell+1)*(1<<level)>=int2(_WireFull.xy)-1) && ((int2(_WireFull.xy)&1)!=0));
                if(oddEdge||(bound.x<_ProjectionParams.z&&max(za,zb)>=bound.x&&min(za,zb)<=bound.y*(1+WireBehind)))
                {level--;i--;continue;}
                [branch] if(wall>0)
                {
                    int mip=level-1;
                    float2 own=_WireDepth.Load(int3(min(cell,max(int2(_WireHalf.xy)>>mip,1)-1),mip)).xy;
                    if(Emerged(own,za,zb,wall)){under=true;break;}
                    // behind the wall, in a block holding it and something else: look closer
                    if(wall>0&&min(za,zb)>own.y&&SameDepth(own.y,wall)&&!SameDepth(own.x,wall)){level--;i--;continue;}
                }
            }
            else
            {
                if(any(cell>=int2(_WireFull.xy)-1))break;
                float ht;
                if(PatchCross(cell,s0,d,k0,dk,t,leave,ht)&&!UnderWater(clamp(int2(round(s0+d*ht)),0,int2(_WireFull.xy)-1),rcp(k0+dk*ht)))
                {
                    hit=(s0+d*ht+.5)*_WireFull.zw;
                    wireHitDepth=rcp(k0+dk*ht);
                    trust=saturate(4-(eye-wireHitDepth));return trust>0;
                }
                // passing just behind the surface under the middle of this stretch
                float mid=(t+leave)*.5,along=rcp(k0+dk*mid);
                int2 at=int2(round(s0+d*mid));
                float front=Eye(_CameraDepthTexture.Load(int3(at,0)).r);
                if(front<_ProjectionParams.z&&along>front&&along-front<=max(.015,front*WireBehind)&&!UnderWater(at,front))
                [branch] if(Deep(at,front,along-front))
                {
                    wireSurfaceCell=cell;wireSurfaceSolid=clamp(at.x-cell.x,0,1)+clamp(at.y-cell.y,0,1)*2;
                    hit=(at+.5)*_WireFull.zw;wireHitDepth=front;
                    trust=saturate(4-(eye-front));return trust>0;
                }
                float za=rcp(k0+dk*t),zb=rcp(k0+dk*leave);
                float2 z=wirePatchZ;
                if(Emerged(z,za,zb,wall)){under=true;break;}
                if(wall<=0&&z.y<_ProjectionParams.z&&!SameDepth(z.x,z.y)&&min(za,zb)<=z.y&&max(za,zb)>z.x)wall=z.y;
            }
            t=leave;
            // one level up after each step; a step taken pixel by pixel stays free of the step limit
            if(level==0)i--; level=min(level+1,_WireLevels);
        }
        if(under&&!UnderWater(clamp(int2(round(s0+d*t)),0,int2(_WireFull.xy)-1),wall))
        {
            // the colour is the wall's, where the ray comes back out
            float2 s=s0+d*t;
            wireSurfaceCell=clamp(int2(round(s)),0,int2(_WireFull.xy)-1);wireSurfaceSolid=0;
            hit=(s+.5)*_WireFull.zw;wireHitDepth=wall;
            trust=saturate(4-(eye-wall));return trust>0;
        }
        float last=min(t,end);
        float under0=Eye(_CameraDepthTexture.Load(int3(clamp(int2(round(s0+d*last)),0,int2(_WireFull.xy)-1),0)).r);
        wireHidden=under0<_ProjectionParams.z&&rcp(k0+dk*last)>under0;
        wireHiddenUV=(s0+d*last+.5)*_WireFull.zw;wireHiddenDepth=under0;
        return false;
    }
    // The exact reconstructed triangle supplies its own colour footprint.
    // Wide lobes retain the existing mip filtering and coverage weighting.
    float4 WaterSource(float2 hit,float wide,float deep)
    {
        if(wide>=2)return _WireColour.SampleLevel(sampler_trilinear_clamp,hit,log2(wide));
        int2 cell=wireSurfaceCell;
        if(wireSurfaceSolid>=0)
        {
            float4 own=_WireColour.Load(int3(cell+int2(wireSurfaceSolid&1,wireSurfaceSolid>>1),0));
            return wide>1?lerp(own,_WireColour.SampleLevel(sampler_trilinear_clamp,hit,1),log2(wide)):own;
        }
        float2 f=saturate(hit*_WireFull.xy-.5-cell);
        float3 w=wireSurfaceUpper?float3(f.x+f.y-1,1-f.y,1-f.x):float3(1-f.x-f.y,f.x,f.y);
        // across a depth jump only the far corners count, so the colour is what's behind, not the edge
        w=max(w,0)*wireSurfaceKeep;
        float ws=dot(w,1);
        w=ws>1e-4?w/ws:wireSurfaceKeep/dot(wireSurfaceKeep,1);
        int2 a=cell+(wireSurfaceUpper?1:0);
        float4 c=_WireColour.Load(int3(a,0))*w.x
                +_WireColour.Load(int3(cell+int2(1,0),0))*w.y
                +_WireColour.Load(int3(cell+int2(0,1),0))*w.z;
        // Continue trilinear filtering from the actual surface sample.
        if(wide>1)c=lerp(c,_WireColour.SampleLevel(sampler_trilinear_clamp,hit,1),log2(wide));
        return c;
    }
    // What's round a spot is about as lit as it is, so that's the light on screen round it, a floor piece (2 m)
    // across: dim in a dark corner, warm by a fire, hazy in haze.
    float3 Round(float2 uv, float eye)
    {
        float across = 2 / eye * unity_CameraProjection._m11 * 0.25 * _WireHalf.y; // 2 m, in quarter-size pixels
        float4 around = _WireNear.SampleLevel(sampler_trilinear_clamp, uv, log2(max(across, 1)));
        return around.rgb / max(around.a, 1e-4);
    }
