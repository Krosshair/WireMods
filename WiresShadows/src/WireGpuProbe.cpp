#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <wrl/client.h>
#include <cstdint>
#include <mutex>
#include <algorithm>
#include <cmath>

using Microsoft::WRL::ComPtr;
static constexpr int ScopeCount=11, Ring=32, PhaseCount=128;
struct Stats
{
    uint64_t ns, worst, samples, dropped, iaVertices, iaPrimitives, vs, gs, ps, cs;
};
struct CacheStats { uint64_t ns,worst,samples,splitSamples,flat,ripple,publish,flatMax,rippleMax,publishMax; };
static constexpr int CacheTags=20;
struct Phase
{
    int token=0, pending=0;
    bool closed=false;
    Stats stats[ScopeCount]{}, sun[4]{}; CacheStats cache[CacheTags]{};
};
struct Slot
{
    ComPtr<ID3D11Query> disjoint, start, end, pipeline, flatEnd, rippleEnd;
    int token=0, state=0; // 0 free, 1 open, 2 pending
    bool discard=false; int cacheTag=-1, split=0;
};
struct Scope
{
    Slot slots[Ring];
    int active=-1;
    unsigned skippedEnds=0;
};
static ComPtr<ID3D11Device> device;
static ComPtr<ID3D11DeviceContext> context;
static Scope scopes[ScopeCount];
static Phase phases[PhaseCount];
static std::mutex phaseLock;
static int current=0;
static bool initialized=false;
static Phase* Find(int token)
{
    if(token<=0)return nullptr;
    auto& p=phases[token%PhaseCount];return p.token==token?&p:nullptr;
}
static void Dropped(int token,int id,int tag)
{
    std::lock_guard<std::mutex> lock(phaseLock);
    if(auto p=Find(token)){p->stats[id].dropped++;if(id==0 && tag>=0 && tag<4)p->sun[tag].dropped++;}
}
static void Retire(int id,Slot& s,bool ok,UINT64 a,UINT64 b,const D3D11_QUERY_DATA_TIMESTAMP_DISJOINT& d,const D3D11_QUERY_DATA_PIPELINE_STATISTICS& q, UINT64 flat=0, UINT64 ripple=0)
{
    std::lock_guard<std::mutex> lock(phaseLock);
    if(auto p=Find(s.token))
    {
        auto& x=p->stats[id];
        if(ok && !s.discard && !d.Disjoint && d.Frequency>0 && b>=a)
        {
            uint64_t ns=(uint64_t)((double)(b-a)*1e9/d.Frequency+.5);
            x.ns+=ns;x.worst=std::max(x.worst,ns);x.samples++;
            x.iaVertices+=q.IAVertices;x.iaPrimitives+=q.IAPrimitives;x.vs+=q.VSInvocations;
            x.gs+=q.GSInvocations;x.ps+=q.PSInvocations;x.cs+=q.CSInvocations;
            if(id==0 && s.cacheTag>=0 && s.cacheTag<4)
            {
                auto& z=p->sun[s.cacheTag];
                z.ns+=ns;z.worst=std::max(z.worst,ns);z.samples++;
                z.iaVertices+=q.IAVertices;z.iaPrimitives+=q.IAPrimitives;z.vs+=q.VSInvocations;
                z.gs+=q.GSInvocations;z.ps+=q.PSInvocations;z.cs+=q.CSInvocations;
            }
            if(id==4 && s.cacheTag>=0 && s.cacheTag<CacheTags)
            {
                auto& z=p->cache[s.cacheTag];z.ns+=ns;z.worst=std::max(z.worst,ns);z.samples++;
                if(s.split==2 && a<=flat && flat<=ripple && ripple<=b)
                {
                    auto f=(uint64_t)((double)(flat-a)*1e9/d.Frequency+.5);
                    auto r=(uint64_t)((double)(ripple-flat)*1e9/d.Frequency+.5);
                    auto u=(uint64_t)((double)(b-ripple)*1e9/d.Frequency+.5);
                    z.splitSamples++;z.flat+=f;z.ripple+=r;z.publish+=u;
                    z.flatMax=std::max(z.flatMax,f);z.rippleMax=std::max(z.rippleMax,r);z.publishMax=std::max(z.publishMax,u);
                }
            }
        }
        else {x.dropped++;if(id==0 && s.cacheTag>=0 && s.cacheTag<4)p->sun[s.cacheTag].dropped++;}
        p->pending--;
    }
    s.state=0;s.token=0;s.discard=false;
}
static void Poll(int id)
{
    for(auto& s:scopes[id].slots)
    {
        if(s.state!=2)continue;
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT d{};
        D3D11_QUERY_DATA_PIPELINE_STATISTICS q{};
        UINT64 a=0,b=0;
        constexpr UINT flags=D3D11_ASYNC_GETDATA_DONOTFLUSH;
        HRESULT h=context->GetData(s.disjoint.Get(),&d,sizeof(d),flags);
        if(h==S_FALSE)continue;
        if(FAILED(h)){Retire(id,s,false,a,b,d,q);continue;}
        HRESULT h1=context->GetData(s.start.Get(),&a,sizeof(a),flags);
        HRESULT h2=context->GetData(s.end.Get(),&b,sizeof(b),flags);
        HRESULT h3=context->GetData(s.pipeline.Get(),&q,sizeof(q),flags);
        if(h1==S_FALSE||h2==S_FALSE||h3==S_FALSE)continue;
                UINT64 f=0,r=0;
        if(s.split==2)
        {
            HRESULT hf=context->GetData(s.flatEnd.Get(),&f,sizeof(f),flags);
            HRESULT hr=context->GetData(s.rippleEnd.Get(),&r,sizeof(r),flags);
            if(hf==S_FALSE||hr==S_FALSE)continue;
            if(FAILED(hf)||FAILED(hr))s.split=0;
        }
        Retire(id,s,SUCCEEDED(h1)&&SUCCEEDED(h2)&&SUCCEEDED(h3),a,b,d,q,f,r);
    }
}
static void PollAll(){for(int i=0;i<ScopeCount;i++)Poll(i);}
static void Finish(int id,bool discard)
{
    auto& scope=scopes[id];
    if(scope.active<0)return;
    auto& s=scope.slots[scope.active];
    s.discard=discard;
    context->End(s.end.Get());context->End(s.pipeline.Get());context->End(s.disjoint.Get());
    s.state=2;scope.active=-1;
}
static void ClosePhase()
{
    for(int i=0;i<ScopeCount;i++)
    {
        Finish(i,true);scopes[i].skippedEnds=0;
    }
    if(current)
    {
        std::lock_guard<std::mutex> lock(phaseLock);
        if(auto p=Find(current))p->closed=true;
    }
    current=0;PollAll();
}
extern "C" __declspec(dllexport) int __cdecl WireGpuInit(void* resource)
{
    if(!resource)return 0;
    ComPtr<ID3D11Resource> res;
    if(FAILED(static_cast<IUnknown*>(resource)->QueryInterface(IID_PPV_ARGS(&res))))return 0;
    ComPtr<ID3D11Device> d;res->GetDevice(&d);
    if(!d || (d->GetCreationFlags() & D3D11_CREATE_DEVICE_SINGLETHREADED))return 0;
    if(initialized)return d.Get()==device.Get()?1:0;
    device=d;device->GetImmediateContext(&context);
    if(!context)return 0;
    auto make=[&](D3D11_QUERY type,ComPtr<ID3D11Query>& q)
    {
        D3D11_QUERY_DESC desc{type,0};
        return SUCCEEDED(device->CreateQuery(&desc,&q));
    };
    for(auto& scope:scopes)for(auto& s:scope.slots)
        if(!make(D3D11_QUERY_TIMESTAMP_DISJOINT,s.disjoint)||!make(D3D11_QUERY_TIMESTAMP,s.start)||
           !make(D3D11_QUERY_TIMESTAMP,s.end)||!make(D3D11_QUERY_PIPELINE_STATISTICS,s.pipeline))return 0;
        for(auto& s:scopes[4].slots)
        if(!make(D3D11_QUERY_TIMESTAMP,s.flatEnd)||!make(D3D11_QUERY_TIMESTAMP,s.rippleEnd))return 0;
    initialized=true;return 1;
}
extern "C" __declspec(dllexport) void __stdcall WireGpuEvent(int id)
{
    if(!initialized)return;
    if(id>=1000)
    {
        ClosePhase();
        int token=id-1000;
        std::lock_guard<std::mutex> lock(phaseLock);
        auto& p=phases[token%PhaseCount];
        if(p.pending!=0)return; // never overwrite unresolved results
        p=Phase{};p.token=token;current=token;return;
    }
    if(id==99){ClosePhase();return;}
    if(id==98){PollAll();return;}
    if(id==96||id==97)
    {
        auto& sc=scopes[4];
        if(sc.active>=0 && sc.skippedEnds==0)
        {
            auto& s=sc.slots[sc.active];
            if(id==96 && s.split==0){context->End(s.flatEnd.Get());s.split=1;}
            else if(id==97 && s.split==1){context->End(s.rippleEnd.Get());s.split=2;}
            else s.split=-1;
        }
        return;
    }
    int tag=-1;
    if(id>=120 && id<124){tag=id-120;id=1;}
    else if(id>=100 && id<100+CacheTags){tag=id-100;id=9;}
    if(id<1||id>ScopeCount*2)return;
    int which=(id-1)/2;
    auto& sc=scopes[which];
    if((id&1)==0)
    {
        if(sc.skippedEnds){--sc.skippedEnds;return;}
        Finish(which,false);return;
    }
    if(!current)return;
    // Do not nest pipeline-statistics queries. A missed/nested event is
    // logged as dropped rather than silently attributed to another scope.
    for(const auto& other:scopes)if(other.active>=0)
    {
        ++sc.skippedEnds;Dropped(current,which,tag);return;
    }
    Poll(which);
    int index=-1;
    for(int i=0;i<Ring;i++)if(sc.slots[i].state==0){index=i;break;}
    if(index<0){++sc.skippedEnds;Dropped(current,which,tag);return;}
    auto& s=sc.slots[index];
    s.token=current;s.state=1;s.discard=false;s.cacheTag=tag;s.split=0;sc.active=index;
    {
        std::lock_guard<std::mutex> lock(phaseLock);
        if(auto p=Find(current))p->pending++;
    }
    context->Begin(s.disjoint.Get());context->Begin(s.pipeline.Get());context->End(s.start.Get());
}
extern "C" __declspec(dllexport) int __cdecl WireGpuRead(int token,Stats* output,int count)
{
    if(!output||count!=ScopeCount)return -1;
    std::lock_guard<std::mutex> lock(phaseLock);
    auto p=Find(token);
    if(!p||!p->closed||p->pending!=0)return 0;
    for(int i=0;i<ScopeCount;i++)output[i]=p->stats[i];
    return 1;
}

extern "C" __declspec(dllexport) int __cdecl WireGpuReadSun(int token,Stats* output,int count)
{
    if(!output||count!=4)return -1;
    std::lock_guard<std::mutex> lock(phaseLock);
    auto p=Find(token);
    if(!p||!p->closed||p->pending!=0)return 0;
    for(int i=0;i<4;i++)output[i]=p->sun[i];
    return 1;
}

extern "C" __declspec(dllexport) int __cdecl WireGpuReadCache(int token,CacheStats* output,int count)
{
    if(!output||count!=CacheTags)return -1;
    std::lock_guard<std::mutex> lock(phaseLock);
    auto p=Find(token);
    if(!p||!p->closed||p->pending!=0)return 0;
    for(int i=0;i<CacheTags;i++)output[i]=p->cache[i];
    return 1;
}
// Debug-only, read-only capture of native raster state. Independent of benchmark
// scopes; never modifies or waits on the GPU. Report transitions, not every pass.
struct AtlasState
{
    uint32_t width,height,mip,format,views;
    float x,y,w,h;
};
struct AtlasEvent
{
    uint64_t serial,qpc;
    uint32_t kind,reserved;
    AtlasState state;
};
static constexpr unsigned AtlasCapacity=512;
static AtlasEvent atlasEvents[AtlasCapacity];
static AtlasState atlasLast[8]{};
static bool atlasSeen[8]{};
static uint64_t atlasSerial=0,atlasDrops=0;
static unsigned atlasHead=0,atlasCount=0;
static std::mutex atlasLock;
static bool SameAtlas(const AtlasState& a,const AtlasState& b)
{
    return a.width==b.width&&a.height==b.height&&a.mip==b.mip&&a.format==b.format&&a.views==b.views&&
        a.x==b.x&&a.y==b.y&&a.w==b.w&&a.h==b.h;
}
extern "C" __declspec(dllexport) void __stdcall WireAtlasEvent(int kind)
{
    if(!initialized||kind<0||kind>10)return;
    if(kind==10){std::lock_guard<std::mutex> l(atlasLock);for(auto& x:atlasSeen)x=false;atlasHead=atlasCount=0;atlasDrops=0;return;}
    AtlasState state{};
    if(kind<8)
    {
        D3D11_VIEWPORT v[D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE]{};
        UINT n=static_cast<UINT>(sizeof(v)/sizeof(v[0]));context->RSGetViewports(&n,v);
        state.views=n;if(n){state.x=v[0].TopLeftX;state.y=v[0].TopLeftY;state.w=v[0].Width;state.h=v[0].Height;}
        ComPtr<ID3D11DepthStencilView> depth;context->OMGetRenderTargets(0,nullptr,&depth);
        if(depth)
        {
            D3D11_DEPTH_STENCIL_VIEW_DESC desc{};depth->GetDesc(&desc);
            state.format=desc.Format;
            if(desc.ViewDimension==D3D11_DSV_DIMENSION_TEXTURE2D)state.mip=desc.Texture2D.MipSlice;
            else if(desc.ViewDimension==D3D11_DSV_DIMENSION_TEXTURE2DARRAY)state.mip=desc.Texture2DArray.MipSlice;
            ComPtr<ID3D11Resource> res;depth->GetResource(&res);ComPtr<ID3D11Texture2D> tex;
            if(res&&SUCCEEDED(res.As(&tex)))
            {
                D3D11_TEXTURE2D_DESC td{};tex->GetDesc(&td);
                state.width=std::max(1u,td.Width>>state.mip);state.height=std::max(1u,td.Height>>state.mip);
            }
        }
        if(atlasSeen[kind]&&SameAtlas(atlasLast[kind],state))return;
        atlasSeen[kind]=true;atlasLast[kind]=state;
    }
    LARGE_INTEGER q{};QueryPerformanceCounter(&q);
    std::lock_guard<std::mutex> l(atlasLock);
    if(atlasCount==AtlasCapacity){atlasHead=(atlasHead+1)%AtlasCapacity;atlasCount--;atlasDrops++;}
    auto& e=atlasEvents[(atlasHead+atlasCount++)%AtlasCapacity];
    e={++atlasSerial,(uint64_t)q.QuadPart,(uint32_t)kind,0,state};
}
extern "C" __declspec(dllexport) int __cdecl WireAtlasRead(AtlasEvent* output,int capacity,uint64_t* drops)
{
    if(!output||capacity<=0||!drops)return -1;
    std::lock_guard<std::mutex> l(atlasLock);
    unsigned n=std::min((unsigned)capacity,atlasCount);
    for(unsigned i=0;i<n;i++)output[i]=atlasEvents[(atlasHead+i)%AtlasCapacity];
    atlasHead=(atlasHead+n)%AtlasCapacity;atlasCount-=n;
    *drops=atlasDrops;atlasDrops=0;return (int)n;
}