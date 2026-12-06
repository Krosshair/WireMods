// Diagnostic and HDR-inspired SFX dynamics. Callback tail redirect is an
// aligned, atomic five-byte jump; all original FMOD processing remains warm.

static std::atomic<unsigned> adaptiveSeen{0},masterSeen{0},hdrCacheSeen{0};
static std::atomic<bool> masterPeakOn{false};
EXPORT void WireSetMasterPeak(int on){masterPeakOn.store(on!=0,std::memory_order_release);}
EXPORT unsigned WireMasterPeakSeen(){return masterSeen.load(std::memory_order_relaxed);}


struct MixPacket {
 uint64_t qpc,object;
 uint32_t kind,frames,channels,frame,native,fallback,disabled,registered;
 float params[4],pre[8],post[8],prePeak,postPeak,originalPeak;
};
static_assert(sizeof(MixPacket)%8==0,"packet alignment");
constexpr unsigned TraceN=32768;
static TraceRing<MixPacket,TraceN> traceRing;
static auto& traceWrite=traceRing.count;
static void tracePublish(const MixPacket& p){traceRing.publish(p);}
static bool traceRead(uint64_t q,MixPacket& p){return traceRing.read(q,p);}
EXPORT int WireSetMixTrace(int on){
 bool ready=!on||(traceRing.prepare()&&voiceRing.prepare());
 traceOn.store(on&&ready,std::memory_order_release);
 return ready?1:0;
}
EXPORT void WireSetAdaptive(int on){adaptiveOn.store(on!=0,std::memory_order_release);}
EXPORT unsigned WireAdaptiveSeen(){return adaptiveSeen.load(std::memory_order_relaxed);}
EXPORT unsigned WireHdrCacheSeen(){return hdrCacheSeen.load(std::memory_order_relaxed);}
EXPORT void WireTraceStart(int frame,int id,float delay,int kind){
 if(!traceOn.load(std::memory_order_relaxed))return;
 MixPacket p{};p.qpc=nowTicks();p.object=(uint32_t)id;p.kind=kind;p.frame=frame;p.params[0]=delay;tracePublish(p);
}
EXPORT int WireSaveMixTrace(const wchar_t* path){
 if(!path)return 0;FILE* f=nullptr;if(_wfopen_s(&f,path,L"wb")||!f)return 0;
 LARGE_INTEGER hz;QueryPerformanceFrequency(&hz);
 fprintf(f,"# QPC frequency %lld\n# kinds 1 SFX 2 Master 3 Ambient 4 SFX_LARGE 5 other compressor 10 Play 11 PlayDelayed 12 marker 13 Play duration 14 PlayDelayed duration 15 held request 16 absolute scheduling 20 frame (params dt/vanilla/mod/GC count; pre step/schedule/batch/rays ms) 21 native graph flush (params duration ms/result/update; native field thread ID)\n",(long long)hz.QuadPart);
 fprintf(f,"seq\tqpc\tobject\tkind\tframes\tchannels\tframe\tnative\tfallback\tdisabled\tregistered\tthreshold\tattack\trelease\tmakeup\tprePeak\tpostPeak\toriginalPeak");
 for(int i=0;i<8;i++)fprintf(f,"\tpre%d",i);for(int i=0;i<8;i++)fprintf(f,"\tpost%d",i);fputc('\n',f);
 uint64_t end=traceWrite.load(std::memory_order_acquire),first=end>TraceN?end-TraceN+1:1;
 int n=0;for(uint64_t q=first;q<=end;q++){
  MixPacket p{};if(!traceRead(q,p))continue;
  fprintf(f,"%llu\t%llu\t%llx\t%u\t%u\t%u\t%u\t%u\t%u\t%u\t%u\t%.6g\t%.6g\t%.6g\t%.6g\t%.6g\t%.6g\t%.6g",
   (unsigned long long)q,(unsigned long long)p.qpc,(unsigned long long)p.object,p.kind,p.frames,p.channels,p.frame,p.native,p.fallback,p.disabled,p.registered,p.params[0],p.params[1],p.params[2],p.params[3],p.prePeak,p.postPeak,p.originalPeak);
  for(float x:p.pre)fprintf(f,"\t%.8g",x);for(float x:p.post)fprintf(f,"\t%.8g",x);fputc('\n',f);n++;
 }
 return fclose(f)==0?n:0;
}
static float traceStats(const float* a,unsigned frames,int ch,float* rms){
 float peak=0.f;
 for(unsigned b=0;b<8;b++){
  unsigned first=frames*b/8*ch,last=frames*(b+1)/8*ch;
  double e=0.;for(unsigned i=first;i<last;i++){float x=a[i];e+=(double)x*x;peak=std::max(peak,std::abs(x));}
  rms[b]=last>first?(float)std::sqrt(e/(last-first)):0.f;
 }
 return peak;
}
#include "PeakGuard.h"
static thread_local PeakGuard masterPeak;
static thread_local void* masterOwner=nullptr;
static thread_local HdrWindow adaptive;
static thread_local void* adaptiveOwner=nullptr;
static thread_local float adaptiveCopy[32768];
using CompressorReadFn=int(*)(void*,float*,float*,unsigned,int,int);
static CompressorReadFn originalCompressor=nullptr;
static char* compressorSite=nullptr;
static unsigned char compressorPatched[8]{};
static constexpr unsigned char compressorOriginal[8]={0xE9,0x0B,0,0,0,0xCC,0xCC,0xCC};
static int CompressorTap(void* object,float* in,float* out,unsigned frames,int ch,int outch){
 bool tracing=traceOn.load(std::memory_order_relaxed);
 bool enabled=object&&mixEnabled.load(std::memory_order_relaxed)&&g_enabled.load(std::memory_order_relaxed);
 bool candidate=enabled&&adaptiveOn.load(std::memory_order_relaxed)&&object==traceSfx.load(std::memory_order_acquire);
 bool master=enabled&&masterPeakOn.load(std::memory_order_relaxed)&&object==traceMaster.load(std::memory_order_acquire);
 if(object==masterOwner&&!master)masterOwner=nullptr;
 if(object==adaptiveOwner&&!candidate)adaptiveOwner=nullptr;
 if(!object||!in||!out||!frames||ch<1||ch>8||ch!=outch||frames>32768u/(unsigned)ch||(!tracing&&!candidate&&!master))
 {
  if(object&&(object==traceSfx.load(std::memory_order_relaxed)||object==traceMaster.load(std::memory_order_relaxed))){hdrVoicePeak=0.f;hdrVoiceCount=0;hdrCachedCount=0;}
  return originalCompressor(object,in,out,frames,ch,outch);
 }
 MixPacket p{};p.qpc=tracing?nowTicks():0;p.object=(uintptr_t)object;p.frames=frames;p.channels=ch;
 p.params[0]=at<float>(object,0x1FC);p.params[1]=at<float>(object,0x1EC);p.params[2]=at<float>(object,0x1F4);p.params[3]=at<float>(object,0x204);
 const bool linked=(at<uint16_t>(object,0x48)&((1u<<ch)-1))==((1u<<ch)-1);
 if(candidate)candidate=linked&&std::abs(p.params[0]+2.f)<.001f&&std::abs(p.params[1]-10.f)<.001f&&std::abs(p.params[2]-40.f)<.001f&&std::abs(p.params[3]-1.6f)<.001f;
 if(master)master=linked&&std::abs(p.params[0]+1.f)<.001f&&std::abs(p.params[1]-50.f)<.001f&&std::abs(p.params[2]-102.f)<.001f&&std::abs(p.params[3])<.001f;
 if(tracing){
  p.kind=object==traceSfx.load(std::memory_order_acquire)?1:object==traceMaster.load(std::memory_order_acquire)?2:object==traceAmbient.load(std::memory_order_acquire)?3:object==traceLarge.load(std::memory_order_acquire)?4:5;
  p.prePeak=traceStats(in,frames,ch,p.pre);p.native=traceNative;p.fallback=traceFallback;p.disabled=traceDisabled;p.registered=g_registered.load(std::memory_order_relaxed);
 }
 if(candidate||master){bool valid=finite(in,(int)frames*ch);candidate&=valid;master&=valid;if(valid)cp(in,adaptiveCopy,(int)frames*ch);}
 int result=originalCompressor(object,in,out,frames,ch,outch);
 if(!result&&(candidate||master)){
  if(tracing){float tmp[8];p.originalPeak=traceStats(out,frames,ch,tmp);}
  int hz=std::max(8000,g_rate.load(std::memory_order_relaxed));
  if(candidate){
   if(adaptiveOwner!=object){adaptive=HdrWindow{};adaptiveOwner=object;}
   adaptive.run(adaptiveCopy,out,frames,ch,hz,hdrVoicePeak);
   if(hdrVoiceCount&&!adaptiveSeen.load(std::memory_order_relaxed))adaptiveSeen.store(1,std::memory_order_relaxed);
   if(hdrCachedCount&&!hdrCacheSeen.load(std::memory_order_relaxed))hdrCacheSeen.store(1,std::memory_order_relaxed);
  }else{
   if(masterOwner!=object){masterPeak=PeakGuard{};masterOwner=object;}
   masterPeak.run(adaptiveCopy,out,frames,ch,hz);
   if(!masterSeen.load(std::memory_order_relaxed))masterSeen.store(1,std::memory_order_relaxed);
  }
 }
 if(object==traceSfx.load(std::memory_order_acquire)||object==traceMaster.load(std::memory_order_acquire)){
  hdrVoicePeak=0.f;hdrVoiceCount=0;hdrCachedCount=0;
 }
 if((result||!candidate)&&object==adaptiveOwner)adaptiveOwner=nullptr;
 if((result||!master)&&object==masterOwner)masterOwner=nullptr;
 if(tracing){if(!result)p.postPeak=traceStats(out,frames,ch,p.post);p.frame=result;tracePublish(p);}
 return result;
}
static bool compressorWrite(char* site,const unsigned char* expected,const unsigned char* next){
 if(((uintptr_t)site&7)||memcmp(site,expected,8))return false;
 DWORD old=0;if(!VirtualProtect(site,8,PAGE_EXECUTE_READWRITE,&old))return false;
 auto a=at<LONG64>(expected,0),b=at<LONG64>(next,0);
 bool ok=InterlockedCompareExchange64((volatile LONG64*)site,b,a)==a;
 if(ok)FlushInstructionCache(GetCurrentProcess(),site,8);
 DWORD unused;VirtualProtect(site,8,old,&unused);return ok;
}
EXPORT int WireInstallCompressorHook(){
 if(compressorSite)return 1;
 if(!mixSite||GetCurrentThreadId()!=installThread)return 0;
 auto b=(char*)GetModuleHandleW(L"UnityPlayer.dll");if(!b)return 0;
 const unsigned char callback[]={0x33,0xC0,0x4C,0x8D,0x51,0xC8,0x48,0x85,0xC9,0x4C,0x0F,0x44,0xD0,0x49,0x8B,0xCA};
 if(!match(b,0x17E4450,callback,sizeof(callback))||!match(b,0x17E4460,compressorOriginal,8))return 0;
 auto site=b+0x17E4460;auto page=allocateNear(site);if(!page)return 0;
 unsigned char thunk[14]={0xFF,0x25,0,0,0,0};put(thunk,6,&CompressorTap);
 memcpy(page,thunk,sizeof(thunk));DWORD old=0;
 if(!VirtualProtect(page,sizeof(thunk),PAGE_EXECUTE_READ,&old)){VirtualFree(page,0,MEM_RELEASE);return 0;}
 FlushInstructionCache(GetCurrentProcess(),page,sizeof(thunk));
 int64_t d=(int64_t)(uintptr_t)page-(int64_t)(uintptr_t)(site+5);
 if(d<INT32_MIN||d>INT32_MAX){VirtualFree(page,0,MEM_RELEASE);return 0;}
 unsigned char next[8]={0xE9,0,0,0,0,0xCC,0xCC,0xCC};put(next,1,(int32_t)d);
 originalCompressor=(CompressorReadFn)(b+0x17E4470);
 if(!compressorWrite(site,compressorOriginal,next)){VirtualFree(page,0,MEM_RELEASE);return 0;}
 memcpy(compressorPatched,next,8);compressorSite=site;return 1;
}
EXPORT int WireRestoreCompressorHook(){
 if(!compressorSite)return 1;
 if(GetCurrentThreadId()!=installThread||!compressorWrite(compressorSite,compressorPatched,compressorOriginal))return 0;
 compressorSite=nullptr;traceOn.store(false);adaptiveOn.store(false);masterPeakOn.store(false);return 1;
}
