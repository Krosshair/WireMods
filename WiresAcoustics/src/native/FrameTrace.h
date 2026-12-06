// Diagnostic only. Preserve FMOD's entire graph-update call and its locks.
using FlushFn=int(*)(void*,bool,void*);
static FlushFn originalFlush=nullptr;
static char* flushSite=nullptr;
static unsigned char flushPatched[8]{};
static constexpr unsigned char flushOriginal[8]={0xCD,0xE8,0xD2,0x99,0xFF,0xFF,0x49,0x8B};
static std::atomic<unsigned> flushSeen{0};
static std::atomic<int> traceFrame{0};
static double tickMs=0.;
static int FlushTrace(void* system,bool update,void* dsp){
 if(!traceOn.load(std::memory_order_relaxed))return originalFlush(system,update,dsp);
 uint64_t start=nowTicks();
 int result=originalFlush(system,update,dsp);
 float ms=(float)((nowTicks()-start)*tickMs);
 flushSeen.fetch_add(1,std::memory_order_relaxed);
 if(ms>=.25f){
  MixPacket p{};p.qpc=start;p.object=(uintptr_t)system;p.kind=21;p.frame=traceFrame.load(std::memory_order_relaxed);
  p.params[0]=ms;p.params[1]=(float)result;p.params[2]=update?1.f:0.f;p.native=GetCurrentThreadId();tracePublish(p);
 }
 return result;
}
EXPORT void WireTraceFrame(int frame,float dt,float vanilla,float mod,float step,float schedule,float batch,float rays,int gc){
 if(!traceOn.load(std::memory_order_relaxed))return;
 traceFrame.store(frame,std::memory_order_relaxed);
 MixPacket p{};p.qpc=nowTicks();p.kind=20;p.frame=frame;p.params[0]=dt;p.params[1]=vanilla;p.params[2]=mod;p.params[3]=(float)gc;
 p.pre[0]=step;p.pre[1]=schedule;p.pre[2]=batch;p.pre[3]=rays;tracePublish(p);
}
EXPORT int WireInstallFlushTrace(){
 if(flushSite)return 1;
 if(!compressorSite||GetCurrentThreadId()!=installThread)return 0;
 auto b=(char*)GetModuleHandleW(L"UnityPlayer.dll");if(!b)return 0;
 const unsigned char expected[]={0x40,0x55,0x41,0x57,0x48,0x83,0xEC,0x48};
 if(!match(b,0x17A6540,expected,sizeof expected)||!match(b,0x17ACB68,flushOriginal,8))return 0;
 auto site=b+0x17ACB68;auto page=allocateNear(site);if(!page)return 0;
 unsigned char thunk[14]={0xFF,0x25,0,0,0,0};put(thunk,6,&FlushTrace);
 memcpy(page,thunk,sizeof thunk);DWORD old=0;
 if(!VirtualProtect(page,sizeof thunk,PAGE_EXECUTE_READ,&old)){VirtualFree(page,0,MEM_RELEASE);return 0;}
 FlushInstructionCache(GetCurrentProcess(),page,sizeof thunk);
 int64_t d=(int64_t)(uintptr_t)page-(int64_t)(uintptr_t)(site+6);
 if(d<INT32_MIN||d>INT32_MAX){VirtualFree(page,0,MEM_RELEASE);return 0;}
 LARGE_INTEGER hz;if(!QueryPerformanceFrequency(&hz)||hz.QuadPart<=0){VirtualFree(page,0,MEM_RELEASE);return 0;}
 tickMs=1000./hz.QuadPart;
 unsigned char next[8];memcpy(next,flushOriginal,8);put(next,2,(int32_t)d);
 originalFlush=(FlushFn)(b+0x17A6540);
 if(!compressorWrite(site,flushOriginal,next)){VirtualFree(page,0,MEM_RELEASE);return 0;}
 memcpy(flushPatched,next,8);flushSite=site;return 1;
}
EXPORT int WireRestoreFlushTrace(){
 if(!flushSite)return 1;
 if(GetCurrentThreadId()!=installThread||!compressorWrite(flushSite,flushPatched,flushOriginal))return 0;
 flushSite=nullptr;return 1;
}
EXPORT unsigned WireFlushSeen(){return flushSeen.load(std::memory_order_relaxed);}
