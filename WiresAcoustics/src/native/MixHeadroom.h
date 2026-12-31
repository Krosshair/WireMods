// Also the Master group's 25 Hz high-pass, taken out of the path: it turns the deep end of long sounds
// (caves, portals, thunder) into a rumble that isn't in the recordings. Turning it down instead makes it
// worse in another way: the lower its cutoff, the more hiss its arithmetic lays over deep sounds (at
// 10 Hz, its setting's lowest, 11 dB more above 12 kHz). Below 2 Hz it copies the sound through
// untouched, so the cutoff it runs on is written past the setting's limit.
// MasterMixer fingerprint from the shipped 8d5dbad8 bundle. No graph changes:
// adjust the existing SFX compressor and group attenuation at the engine's
// snapshot-application boundary, before Unity publishes DSP parameters.
using ApplyMixFn=void(*)(void*,const void*,void*,float);
static ApplyMixFn originalMixApply=nullptr;
static char* mixSite=nullptr;
static unsigned char mixPatched[5]={};
static std::atomic<unsigned> mixSeen{0};

EXPORT void WireSetMixEnabled(int value){mixEnabled.store(value!=0,std::memory_order_release);}
// Valheim's own two reverbs, built into the mixer on SFX and SFX_LARGE. While the room's is on they are
// the surroundings' echo: their level and lateness come from the mod (Echo.cs), the tails stay Valheim's.
static std::atomic<bool> echoOn{false};
static std::atomic<float> echoLevel{-10000.f},echoDelay{0.f}; // millibels on top of Valheim's, seconds
EXPORT void WireSetMixerEcho(int on,float level,float delay){
 echoLevel.store(level,std::memory_order_relaxed);echoDelay.store(delay,std::memory_order_relaxed);echoOn.store(on!=0,std::memory_order_release);
}
// where the mixer keeps each one's Room, Reflections, Reflect Delay, Reverb and Reverb Delay
static int reverbAt[10]={-1,-1,-1,-1,-1,-1,-1,-1,-1,-1};
static const void* matchedMix=nullptr;
static int highpassCut=-1; // where the mixer keeps the high-pass's cutoff
static bool highpassKnown=false; // this player's high-pass is the one read below
static constexpr float highpassSkip=1.f;
static constexpr size_t highpassRunning=0x1EC; // the cutoff the effect itself is heading for
static constexpr unsigned char mixOriginal[5]={0xE8,0xCA,0xF4,0xFF,0xFF};
static constexpr unsigned char sfxGuid[16]={0xD6,0x90,0xBE,0x70,0xA8,0x0D,0x4D,0x6C,0x91,0x12,0xAD,0xDD,0x83,0x32,0x68,0x79};
static constexpr unsigned char masterGuid[16]={0x3D,0x9E,0xCB,0xC2,0x38,0x8D,0x43,0x4A,0x8C,0xB4,0x20,0x1C,0x1E,0x21,0x51,0x46};
static constexpr int mixValueCount=94;
static constexpr int mixIndices[]={12,42,44};
static constexpr float mixHeadroomDb=0.f,mixThreshold=-2.f,mixRelease=40.f;
static bool mixReadable(const void* p,size_t bytes,bool write=false){
 if(!p||!bytes)return false;
 MEMORY_BASIC_INFORMATION m{};
 if(!VirtualQuery(p,&m,sizeof(m))||m.State!=MEM_COMMIT||(m.Protect&(PAGE_NOACCESS|PAGE_GUARD)))return false;
 auto a=(uintptr_t)p,b=(uintptr_t)m.BaseAddress;
 if(a<b||bytes>m.RegionSize||a-b>m.RegionSize-bytes)return false;
 if(write&&!(m.Protect&(PAGE_READWRITE|PAGE_WRITECOPY|PAGE_EXECUTE_READWRITE|PAGE_EXECUTE_WRITECOPY)))return false;
 return true;
}
static const char* mixRelative(const void* p,size_t off,size_t bytes){
 auto field=(const char*)p+off;
 auto rel=at<int64_t>(p,off);
 if(!rel)return nullptr;
 auto target=(const char*)((uintptr_t)field+(uint64_t)rel);
 return mixReadable(target,bytes)?target:nullptr;
}
static bool mixFingerprint(const void* c){
 if(!mixReadable(c,0x98)||at<int>(c,0)!=9||at<int>(c,0x18)!=20||at<int>(c,0x38)!=3)return false;
 auto groups=mixRelative(c,8,9*16),guids=mixRelative(c,0x10,9*16),effects=mixRelative(c,0x20,20*40);
 if(!groups||!guids||!effects||memcmp(guids,masterGuid,16)||memcmp(guids+6*16,sfxGuid,16))return false;
 auto g=groups+6*16;
 if(at<int>(g,0)!=4||at<int>(g,4)!=12||at<int>(g,8)!=13)return false;
 auto master=effects+40,fx=effects+10*40;
 if(at<int>(master,0)!=16||at<int>(master,4)!=0||at<int>(fx,0)!=16||at<int>(fx,4)!=6||at<int>(fx,0x18)!=4)return false;
 auto params=mixRelative(fx,0x20,16);
 const int expected[4]={42,43,44,45};
 if(!params||memcmp(params,expected,16))return false;
 // the two reverbs are the effects with 14 settings: Room is the 2nd, Reflections the 6th, Reverb the 8th
 int reverbs=0;
 for(int e=0;e<20;e++){
  if(at<int>(effects+e*40,0x18)!=14)continue;
  auto p=mixRelative(effects+e*40,0x20,14*4);
  if(!p||reverbs==2){reverbs=0;break;}
  const int setting[5]={1,5,6,7,8};
  for(int k=0;k<5;k++){
   int i=at<int>(p,setting[k]*4);
   reverbAt[reverbs*5+k]=i>=0&&i<mixValueCount?i:-1;
  }
  reverbs++;
 }
 if(reverbs!=2)for(int& i:reverbAt)i=-1;
 // the Master group's first effect: the high-pass (cutoff, resonance)
 highpassCut=-1;
 auto pass=at<int>(effects,0x18)==2?mixRelative(effects,0x20,8):nullptr;
 if(pass){int cut=at<int>(pass,0);if(cut>=0&&cut<mixValueCount)highpassCut=cut;}
 return true;
}
struct MixOverride {
 float* current=nullptr;
 unsigned char* changed=nullptr;
 int index[13]{};
 float saved[13]{};
 unsigned char flags[13]{};
 int count=0;
 void keep(float* v,unsigned char* dirty,int i){index[count]=i;saved[count]=v[i];flags[count]=dirty[i];count++;}
 // true when the compressor was changed (Full detail)
 bool prepare(const void* c,void* m,bool detail,bool echo){
  if(!c||!m||at<int>(c,0)!=9||at<int>(c,0x18)!=20||at<uint64_t>(m,0x20)!=mixValueCount)return false;
  // Validate once per mixer lifetime; the GUID is also checked after
  // a pointer change. The engine is the sole owner of these buffers.
  if(c!=matchedMix){if(!mixFingerprint(c))return false;matchedMix=c;} else {auto g=(const char*)((uintptr_t)c+0x10+(uint64_t)at<int64_t>(c,0x10));if(memcmp(g+6*16,sfxGuid,16))return false;}
  auto v=at<float*>(m,0x30),prev=at<float*>(m,0x38);
  auto dirty=at<unsigned char*>(m,0x40);
  if(!v||!prev||!dirty)return false;
  current=v;changed=dirty;
  // Written as they come when the room's reverb is off, so Valheim's are back at once. With nothing
  // around, all three levels at the bottom: Room alone leaves a trace.
  float level=echoLevel.load(std::memory_order_relaxed),delay=echoDelay.load(std::memory_order_relaxed);
  for(int e=0;e<2;e++){
   const int* r=reverbAt+e*5;
   bool known=true;
   for(int k=0;k<5;k++)known=known&&r[k]>=0&&std::isfinite(v[r[k]]);
   if(!known)continue;
   float was[5];
   for(int k=0;k<5;k++){keep(v,dirty,r[k]);was[k]=v[r[k]];}
   if(echo){
    if(level<=-10000.f){v[r[0]]=v[r[1]]=v[r[3]]=-10000.f;}
    else{
     v[r[0]]=std::max(-10000.f,was[0]+level);
     v[r[2]]=std::min(.3f,std::max(was[2],delay)); // the effect's longest
     v[r[4]]=std::min(.1f,was[4]+std::max(0.f,delay-.3f));
    }
   }
   for(int k=0;k<5;k++)dirty[r[k]]=dirty[r[k]]||v[r[k]]!=prev[r[k]];
  }
  if(!detail||!std::isfinite(v[12])||v[12]<-80.f||v[12]>20.f||
     !std::isfinite(v[42])||!std::isfinite(v[43])||!std::isfinite(v[44])||!std::isfinite(v[45])||std::abs(v[42]+9.8f)>0.001f||std::abs(v[43]-10.f)>0.001f||
     std::abs(v[44]-154.f)>0.001f||std::abs(v[45]-1.6f)>0.001f)return false;
  const float tuned[3]={std::max(-80.f,v[12]-mixHeadroomDb),mixThreshold,mixRelease};
  for(int j=0;j<3;j++){int i=mixIndices[j];keep(v,dirty,i);v[i]=tuned[j];dirty[i]=(v[i]!=prev[i]);}
  return true;
 }
 void restore(){
  if(!current)return;
  // ApplyBlendedSnapshots has copied the actual applied values to
  // its previous-values buffer. Do not contaminate the next snapshot
  // transition with our offset, or accumulate it on every update.
  for(int j=0;j<count;j++){current[index[j]]=saved[j];changed[index[j]]=flags[j];}
 }
};
// Out of the path while Full detail is on; its own cutoff back when off.
static void skipHighpass(char* effect,const void* memory,bool skip){
 if(!highpassKnown||highpassCut<0||!mixReadable(effect,highpassRunning+4,true))return;
 auto values=at<float*>(memory,0x30);
 if(!values||std::abs(values[highpassCut]-25.f)>0.001f)return;
 float* cutoff=(float*)(effect+highpassRunning);
 if(skip){if(std::abs(*cutoff-25.f)<0.001f)*cutoff=highpassSkip;}
 else if(*cutoff==highpassSkip)*cutoff=25.f;
}
static void ApplyHeadroom(void* system,const void* constant,void* memory,float delta){
 MixOverride edit;
 bool on=g_enabled.load(std::memory_order_acquire);
 bool tuned=edit.prepare(constant,memory,on&&mixEnabled.load(std::memory_order_acquire),on&&echoOn.load(std::memory_order_acquire));
 originalMixApply(system,constant,memory,delta);
 edit.restore();
 if(tuned&&!mixSeen.load(std::memory_order_relaxed))mixSeen.store(1,std::memory_order_relaxed);
 // The actual FMOD handles live in the per-effect runtime table used by
 // ApplyBlendedSnapshots when it calls DSP::setParameter. No graph edits.
 if(constant&&constant==matchedMix&&memory&&at<uint64_t>(memory,0x20)==mixValueCount){
  auto effects=at<void*>(memory,0x18);
  if(mixReadable(effects,20*0x38)){
   skipHighpass(at<char*>(effects,0),memory,tuned);
   traceSfx.store(at<void*>(effects,10*0x38),std::memory_order_release);
   traceMaster.store(at<void*>(effects,1*0x38),std::memory_order_release);
   traceAmbient.store(at<void*>(effects,8*0x38),std::memory_order_release);
   traceLarge.store(at<void*>(effects,18*0x38),std::memory_order_release);
  }
 }
}
static bool mixWriteCall(char* site,const unsigned char* expected,const unsigned char* replacement){
 if(((uintptr_t)site&7)!=1)return false;
 auto aligned=site-1;unsigned char a[8],b[8];
 memcpy(a,aligned,8);
 if(a[0]!=0xCD||a[6]!=0x48||a[7]!=0x8B||memcmp(a+1,expected,5))return false;
 memcpy(b,a,8);memcpy(b+1,replacement,5);
 DWORD old=0;if(!VirtualProtect(aligned,8,PAGE_EXECUTE_READWRITE,&old))return false;
 LONG64 before=at<LONG64>(a,0),after=at<LONG64>(b,0);
 bool ok=InterlockedCompareExchange64((volatile LONG64*)aligned,after,before)==before;
 if(ok)FlushInstructionCache(GetCurrentProcess(),aligned,8);
 DWORD unused;VirtualProtect(aligned,8,old,&unused);
 return ok;
}
EXPORT int WireInstallMixHook(){
 if(mixSite)return 1;
 if(!patchedSite||GetCurrentThreadId()!=installThread)return 0;
 auto b=(char*)GetModuleHandleW(L"UnityPlayer.dll");
 if(!b)return 0;
 const unsigned char expectedApply[]={0x48,0x8B,0xC4,0xF3,0x0F,0x11,0x58,0x20,0x4C,0x89,0x40,0x18};
 if(!match(b,0xBFAB40,expectedApply,sizeof(expectedApply))||!match(b,0xBFB671,mixOriginal,5))return 0;
 // the high-pass's processing: its entry, its "below 2 Hz, just copy" test and that 2
 const unsigned char passEntry[]={0x33,0xC0,0x4C,0x8D,0x51,0xC8,0x48,0x85,0xC9,0x4C,0x0F,0x44,0xD0,0x49,0x8B,0xCA};
 const unsigned char passTest[]={0x0F,0x2F,0x83,0xE8,0x01,0x00,0x00,0x77,0x64},two[]={0x00,0x00,0x00,0x40};
 highpassKnown=match(b,0x17E1F70,passEntry,sizeof(passEntry))&&match(b,0x17E212B,passTest,sizeof(passTest))&&match(b,0x1D8CAD8,two,sizeof(two));
 auto site=b+0xBFB671;auto page=allocateNear(site);if(!page)return 0;
 unsigned char thunk[14]={0xFF,0x25,0,0,0,0};put(thunk,6,&ApplyHeadroom);
 memcpy(page,thunk,sizeof(thunk));DWORD old=0;
 if(!VirtualProtect(page,sizeof(thunk),PAGE_EXECUTE_READ,&old)){VirtualFree(page,0,MEM_RELEASE);return 0;}
 FlushInstructionCache(GetCurrentProcess(),page,sizeof(thunk));
 int64_t d=(int64_t)(uintptr_t)page-(int64_t)(uintptr_t)(site+5);
 if(d<INT32_MIN||d>INT32_MAX){VirtualFree(page,0,MEM_RELEASE);return 0;}
 unsigned char call[5]={0xE8};put(call,1,(int32_t)d);
 originalMixApply=(ApplyMixFn)(b+0xBFAB40);
 if(!mixWriteCall(site,mixOriginal,call)){VirtualFree(page,0,MEM_RELEASE);return 0;}
 memcpy(mixPatched,call,5);mixSite=site;return 1;
}
EXPORT int WireRestoreMixHook(){
 if(!mixSite)return 1;
 if(GetCurrentThreadId()!=installThread||!mixWriteCall(mixSite,mixPatched,mixOriginal))return 0;
 mixSite=nullptr;matchedMix=nullptr;mixSeen.store(0,std::memory_order_relaxed);return 1;
}
EXPORT unsigned WireMixSeen(){return mixSeen.load(std::memory_order_relaxed);}
