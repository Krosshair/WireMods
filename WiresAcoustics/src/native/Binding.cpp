// Runtime binding candidate. Only the exact engine build may install the
// descriptor callsite redirect. Engine ownership and the release callback stay native.
#include "NativeDsp.cpp"
#define NOMINMAX
#include <windows.h>
#include <climits>
#include <mutex>
#include <atomic>
#include <array>
#include <memory>
#include <limits>
#include <utility>
#include <functional>
#include <cstdio>

struct EarTable {
 int id,rows,cols,n,past;
 std::vector<float> heights,taps,delays,sinc;bool zeroSinc;
 EarTable(int id,int rows,int cols,int n,int past,const float* h,const float* t,const float* d,const float* s):
  id(id),rows(rows),cols(cols),n(n),past(past),heights(h,h+rows),
  taps(t,t+(size_t)2*rows*cols*n),delays(d,d+(size_t)2*rows*cols),sinc(s,s+129*8),zeroSinc(positiveZeroSinc(s)){}
 void blend(float x,float y,float z,float amount,float* hL,float* hR,float& dl,float& dr)const{
  std::fill(hL,hL+n,0.f);std::fill(hR,hR+n,0.f);dl=dr=0.f;
  if(amount==0.f){hL[n-1]=hR[n-1]=1.f;return;}
  double len=std::sqrt((double)(x*x+y*y+z*z));
  if(!(len>1e-6)){x=y=0.f;z=1.f;len=1.;}
  constexpr double pi=3.1415926535897932384626433832795;
  double az=std::atan2((double)-x,(double)z)*(cols/(2*pi));
  double el=std::asin(std::max(-1.,std::min(1.,y/len)))*(180./pi);
  if(az<0)az+=cols;
  int row=0,col=(int)az;
  while(row<rows-2&&el>=heights[row+1])++row;
  float tr=(float)((el-heights[row])/(heights[row+1]-heights[row])),tc=(float)(az-col);
  col%=cols;int c1=(col+1)%cols;
  for(int k=0;k<4;k++){
   int c=(k&1)?c1:col,r=row+(k>>1);
   float w=((k&1)?tc:1.f-tc)*(k<2?1.f-tr:tr)*amount;
   int gl=r*cols+c,gr=rows*cols+gl;
   const float* sl=taps.data()+(size_t)gl*n,*sr=taps.data()+(size_t)gr*n;__m128 v=_mm_set1_ps(w);
   for(int i=0;i<n;i+=4){
    _mm_storeu_ps(hL+i,_mm_add_ps(_mm_loadu_ps(hL+i),_mm_mul_ps(_mm_loadu_ps(sl+i),v)));
    _mm_storeu_ps(hR+i,_mm_add_ps(_mm_loadu_ps(hR+i),_mm_mul_ps(_mm_loadu_ps(sr+i),v)));
   }
   dl+=delays[gl]*w;dr+=delays[gr]*w;
  }
  hL[n-1]+=1.f-amount;hR[n-1]+=1.f-amount;
  float loDelay=std::min(dl,dr);dl-=loDelay;dr-=loDelay;
 }
};
struct AirTable {
 int id,rate,entries;float bypass;std::vector<float> taps;std::vector<uint8_t> counts;
 AirTable(int id,int rate,int entries,float bypass,const float* t,const uint8_t* c):
  id(id),rate(rate),entries(entries),bypass(bypass),taps(t,t+(size_t)entries*16),counts(c,c+entries){}
};
static std::atomic<EarTable*> g_ear{nullptr};
static std::atomic<AirTable*> g_air{nullptr};
static std::atomic<int> g_rate{48000};
static std::atomic<float> g_strength{1.f};
static std::atomic<unsigned> g_readers{0};
static std::mutex g_writer;
static unsigned g_nextTable=0;
static std::vector<EarTable*> g_retiredEars;
static std::vector<AirTable*> g_retiredAir;
struct ReadGuard {
 ReadGuard(){g_readers.fetch_add(1,std::memory_order_seq_cst);}
 ~ReadGuard(){g_readers.fetch_sub(1,std::memory_order_seq_cst);}
 ReadGuard(const ReadGuard&)=delete;
};
static std::atomic<bool> g_meter{false},g_diagnostics{false},g_probe{false};
static std::atomic<unsigned> g_routeSeen{0};
static std::atomic<int64_t> g_ticks{0},g_ticksFull{0},g_ticksPlain{0},g_peak{0};
static std::atomic<int> g_calls{0},g_hrtfCalls{0},g_callsFull{0},g_callsPlain{0},g_callsSilent{0},g_channels{0},g_length{0};
static int64_t nowTicks(){LARGE_INTEGER q;QueryPerformanceCounter(&q);return q.QuadPart;}
static double energy(const float* d,int n){double e=0.;for(int i=0;i<n;i++)e+=d[i]*d[i];return e;}
struct NativeMeter {
 struct Packet {
  std::atomic<int64_t> version{0};
  std::atomic<double> input{0},output{0};
  std::atomic<int> samples{0};
 };
 Packet packets[512];
 int64_t next=0,consumed=0;
 std::atomic<int64_t> published{0};
 void publish(double in,double out,int n){
  int64_t seq=++next;auto& p=packets[seq&511];
  p.version.store(-seq);p.input.store(in);p.output.store(out);p.samples.store(n);
  p.version.store(seq);published.store(seq);
 }
 void read(double& in,double& out,int64_t& samples,int64_t& dropped){
  in=out=0.;samples=dropped=0;
  auto latest=published.load();if(latest<=consumed)return;
  auto first=consumed+1;
  if(latest-first>=512){auto start=latest-511;dropped+=start-first;first=start;}
  for(auto seq=first;seq<=latest;seq++){
   auto& p=packets[seq&511];if(p.version.load()!=seq){dropped++;continue;}
   double a=p.input.load(),b=p.output.load();int n=p.samples.load();
   if(p.version.load()!=seq){dropped++;continue;}
   in+=a;out+=b;samples+=n;
  }
  consumed=latest;
 }
};
struct Inputs {
 int flags;float gain,cutoff,airDist,dipDb,dipHz,x,y,z,width;
};
enum { Prime=32 };
struct InputSlot {Inputs p{};uint64_t snap=0,prime=0;};
struct VoiceStorage {
 std::vector<float> state,earScratch,dspScratch,left,right;
};
struct BoundVoice {
 Dsp dsp;
 InputSlot slots[3];
 int back=2,front=0;
 std::atomic<int> middle{1};
 uint64_t snapGen=0,primeGen=0,usedSnap=0,usedPrime=0;
 bool ready=false;
 SRWLOCK callbackLock=SRWLOCK_INIT;
 std::vector<float> left,right;
 float lastX=0,lastY=0,lastZ=0,lastAmount=-1,dl=0,dr=0;
 int earId=0;
 std::atomic<float> observedGain{1.f},observedCutoff{22000.f};
 std::atomic<unsigned long long> nativeCalls{0};
 std::atomic<NativeMeter*> meter{nullptr};
 ~BoundVoice(){delete meter.load();}
 BoundVoice(int n,int past,int frames):dsp(n,past,frames),left(n),right(n){}
 BoundVoice(int n,int past,int frames,VoiceStorage&& s):
  dsp(n,past,frames,std::move(s.state),std::move(s.earScratch),std::move(s.dspScratch)),
  left(clearedStorage(std::move(s.left),n)),right(clearedStorage(std::move(s.right),n)){}
 VoiceStorage takeStorage(){
  return {std::move(dsp.ear.state),std::move(dsp.ear.scratch),std::move(dsp.scratch),std::move(left),std::move(right)};
 }
 bool publish(const Inputs& p){
  auto& slot=slots[back];slot.p=p;
  if(p.flags&Snap)++snapGen;if(p.flags&Prime)++primeGen;
  slot.snap=snapGen;slot.prime=primeGen;
  back=middle.exchange(back|4,std::memory_order_acq_rel)&3;return true;
 }
 // Only needed on a device format change that exceeds the initial reserve.
 void reserve(int n,int past,int frames){
  int N=std::max(n,dsp.maxN),P=std::max(past,dsp.maxPast),F=std::max(frames,dsp.maxFrames);
  if(N==dsp.maxN&&P==dsp.maxPast&&F==dsp.maxFrames)return;
  dsp.scratch.resize((size_t)2*F);
  dsp.ear.state.resize((size_t)4*N+P+2*(N-1)+3);
  dsp.ear.scratch.resize((size_t)P+F+2*(N-1+F)+2*N);
  left.resize(N);right.resize(N);
  dsp.maxN=N;dsp.maxPast=P;dsp.maxFrames=F;dsp.ear.maxFrames=F;
 }
 static float clamp(float x,float lo,float hi){return x<lo?lo:x>hi?hi:x;}
 bool read(const float* in,float* out,unsigned frames,int ch,int outch,bool native){
  if(!in||!out||frames<1||frames>(unsigned)(INT_MAX/8)||ch<1||ch>8||ch!=outch)return false;
  // Unity's original script buffer lock also serializes calls. Preserve state
  // if the same owner is attached to multiple graphs or devices.
  AcquireSRWLockExclusive(&callbackLock);
  struct Unlock{SRWLOCK* p;~Unlock(){ReleaseSRWLockExclusive(p);}} unlock{&callbackLock};
  if(middle.load(std::memory_order_acquire)&4){front=middle.exchange(front,std::memory_order_acq_rel)&3;ready=true;}
  if(!ready)return false;
  const auto& slot=slots[front];const Inputs& v=slot.p;
  Params p{};p.rate=g_rate.load(std::memory_order_relaxed);
  p.flags=(v.flags&~(Snap|Prime))|Callback;
  if(slot.snap!=usedSnap)p.flags|=Snap;
  if(native&&g_probe.load(std::memory_order_relaxed))nativeCalls.fetch_add(1,std::memory_order_relaxed);
  if(!(p.flags&Active)){
   if(in!=out)cp(in,out,(int)frames*ch);
   return true;
  }
  // An enable transition clears HRTF priming, but not the occlusion glide.
  if(slot.prime!=usedPrime)dsp.primed=false;
  p.gain=v.gain;p.cutoff=v.cutoff;p.airDist=v.airDist;p.dipDb=v.dipDb;p.dipHz=v.dipHz;
  const AirTable* air=g_air.load(std::memory_order_seq_cst);
  if(air&&air->rate==p.rate){p.airId=air->id;p.entries=air->entries;p.airBypass=air->bypass;p.airTaps=air->taps.data();p.airCounts=air->counts.data();}
  const EarTable* ear=g_ear.load(std::memory_order_seq_cst);
  try{
   reserve(ear?ear->n:0,ear?ear->past:0,(int)frames);
   if((p.flags&Hrtf)&&ch==2&&ear){
    p.x=clamp(v.x,-1,1);p.y=clamp(v.y,-1,1);p.z=clamp(v.z,-1,1);
    p.amount=clamp((1.f-v.width)*g_strength.load(std::memory_order_relaxed),0,1);
    if(earId!=ear->id||p.x!=lastX||p.y!=lastY||p.z!=lastZ||p.amount!=lastAmount){
     ear->blend(p.x,p.y,p.z,p.amount,left.data(),right.data(),dl,dr);
     earId=ear->id;lastX=p.x;lastY=p.y;lastZ=p.z;lastAmount=p.amount;
    }
    p.earId=ear->id;p.taps=ear->n;p.past=ear->past;p.hL=left.data();p.hR=right.data();p.delayL=dl;p.delayR=dr;p.sinc=ear->sinc.data();p.zeroSinc=ear->zeroSinc;
   }
   int length=(int)frames*ch;
   NativeMeter* history=meter.load(std::memory_order_acquire);
   bool metered=g_meter.load(std::memory_order_relaxed)&&history!=nullptr;
   bool diagnostic=g_diagnostics.load(std::memory_order_relaxed),timed=metered||diagnostic;
   int64_t t0=timed?nowTicks():0;
   double before=metered?energy(in,length):0.;
   bool silent=dsp.gain<1e-4f&&p.gain<1e-4f;
   if(!silent){g_channels.store(ch,std::memory_order_relaxed);g_length.store(length,std::memory_order_relaxed);}
   if(!dsp.idleOutput(in,out,(int)frames,ch,p)){
    if(in!=out)cp(in,out,length);
    if(!dsp.run(out,(int)frames,ch,p))return false;
   }
   usedSnap=slot.snap;usedPrime=slot.prime;
   observedGain.store(dsp.gain,std::memory_order_relaxed);observedCutoff.store(dsp.cutoff,std::memory_order_relaxed);
   if(timed){
    int64_t t1=nowTicks();
    if(metered)history->publish(before,energy(out,length),length);
    int64_t t2=nowTicks(),duration=t2-t0;
    bool hrtf=(p.flags&Hrtf)&&ch==2;
    g_ticks.fetch_add(duration,std::memory_order_relaxed);g_calls.fetch_add(1,std::memory_order_relaxed);
    if(hrtf&&!silent)g_hrtfCalls.fetch_add(1,std::memory_order_relaxed);
    if(diagnostic){
     auto old=g_peak.load(std::memory_order_relaxed);
     while(duration>old&&!g_peak.compare_exchange_weak(old,duration,std::memory_order_relaxed)){}
     if(silent)g_callsSilent.fetch_add(1,std::memory_order_relaxed);
     else if(hrtf){g_ticksFull.fetch_add(t1-t0,std::memory_order_relaxed);g_callsFull.fetch_add(1,std::memory_order_relaxed);}
     else{g_ticksPlain.fetch_add(t1-t0,std::memory_order_relaxed);g_callsPlain.fetch_add(1,std::memory_order_relaxed);}
    }
   }
   return true;
  }catch(...){return false;}
 }
};
struct Entry {
 void* owner;int id;uint64_t token=0;std::atomic<bool> dispatchEnabled{false};std::atomic<int> sourceId{0};std::atomic<bool> hdrRoute{false};std::atomic<uint64_t> hdrMeta{0x3f800000u};
 BoundVoice voice;
 Entry(void* owner,int id,int n,int past,int frames):owner(owner),id(id),voice(n,past,frames){}
 Entry(void* owner,int id,int n,int past,int frames,VoiceStorage&& s):owner(owner),id(id),voice(n,past,frames,std::move(s)){}
};
using Bucket=std::vector<Entry*>;
constexpr size_t BucketCount=1024;
static std::array<std::atomic<Bucket*>,BucketCount> g_buckets{};
static std::vector<Bucket*> g_retiredBuckets;
static std::array<std::unique_ptr<Bucket>,64> g_bucketStorage;
static size_t g_bucketStorageCount=0;
static std::vector<Entry*> g_retiredEntries;
// A reserve for the existing 32-real-voice budget, not a playback cap.
// Only detached arrays are cached. Owners, history, and tokens are never reused.
static std::array<VoiceStorage,32> g_voiceStorage;
static size_t g_voiceStorageCount=0;
static bool g_keepVoiceStorage=true;
static uint64_t g_nextEntry=0;
static std::atomic<unsigned> g_registered{0};
static std::atomic<bool> g_enabled{true};
static std::atomic<bool> traceOn{false},adaptiveOn{false},mixEnabled{true};
static std::atomic<void*> traceSfx{nullptr},traceMaster{nullptr},traceAmbient{nullptr},traceLarge{nullptr};
static thread_local unsigned traceNative=0,traceFallback=0,traceDisabled=0;
static size_t index(void* p){uintptr_t a=(uintptr_t)p;return ((a>>4)^(a>>15)^(a>>27))&(BucketCount-1);}
static Entry* find(void* p,int id){
 Bucket* b=g_buckets[index(p)].load(std::memory_order_seq_cst);
 if(b)for(Entry* e:*b)if(e->owner==p&&e->id==id)return e;
 return nullptr;
}
template<class T> static void drain(std::vector<T*>& retired){
 for(auto p:retired)delete p;
 retired.clear();
}
template<class T> static void reserveOne(std::vector<T>& list){
 if(list.size()==list.capacity())list.reserve(std::max(size_t(1),list.capacity()*2));
}
static std::unique_ptr<Bucket> takeBucket(size_t size){
 std::unique_ptr<Bucket> next=g_bucketStorageCount?
  std::move(g_bucketStorage[--g_bucketStorageCount]):std::make_unique<Bucket>();
 next->reserve(size);return next;
}
static void collect(){
 // Writers hold g_writer. Readers announce before loading any published
 // pointer, and the exchange and zero check use the same total ordering.
 if(g_readers.load(std::memory_order_seq_cst)!=0)return;
 for(auto b:g_retiredBuckets){
  if(g_keepVoiceStorage&&g_bucketStorageCount<g_bucketStorage.size()&&b->capacity()<=64){
   b->clear();g_bucketStorage[g_bucketStorageCount++].reset(b);
  }else delete b;
 }
 g_retiredBuckets.clear();
 for(auto e:g_retiredEntries){
  if(g_keepVoiceStorage&&g_voiceStorageCount<g_voiceStorage.size())
   g_voiceStorage[g_voiceStorageCount++]=e->voice.takeStorage();
  delete e;
 }
 g_retiredEntries.clear();
 drain(g_retiredEars);drain(g_retiredAir);
}
EXPORT void WireCollect(){std::unique_lock<std::mutex> l(g_writer,std::try_to_lock);if(l.owns_lock())collect();}
EXPORT void WireReserveVoiceStorage(int n,int past,int frames,int count){
 if(n<8||n%8||past<15||frames<1||count<=0)return;
 try{
  std::lock_guard<std::mutex> l(g_writer);
  g_keepVoiceStorage=true;
  const size_t wanted=std::min((size_t)count,g_voiceStorage.size());
  while(g_voiceStorageCount<wanted){
   BoundVoice voice(n,past,frames);
   g_voiceStorage[g_voiceStorageCount++]=voice.takeStorage();
  }
 }catch(...){/* Optional reserve. Ordinary allocation remains available. */}
}
EXPORT void WireTrimVoiceStorage(){
 std::lock_guard<std::mutex> l(g_writer);
 g_keepVoiceStorage=false;
 for(size_t i=0;i<g_bucketStorageCount;i++)g_bucketStorage[i].reset();
 g_bucketStorageCount=0;
 for(size_t i=0;i<g_voiceStorageCount;i++)g_voiceStorage[i]=VoiceStorage{};
 g_voiceStorageCount=0;
 collect();
}
EXPORT Entry* WireBindOwner(void* owner,int id,int n,int past,int frames,const Inputs* p){
 if(!owner||!p||n<8||n%8||past<15||frames<1)return nullptr;
 try{
  std::lock_guard<std::mutex> l(g_writer);
  auto& slot=g_buckets[index(owner)];Bucket* old=slot.load(std::memory_order_seq_cst);
  // No replacement of live registrations. Pooled ownership must detach first.
  if(old)for(auto e:*old)if(e->owner==owner)return nullptr;
  // Collect only after the old-pointer readers have left; never move arrays
  // out of a live or concurrently read voice.
  collect();
  std::unique_ptr<Entry> e(g_voiceStorageCount?
   new Entry(owner,id,n,past,frames,std::move(g_voiceStorage[--g_voiceStorageCount])):
   new Entry(owner,id,n,past,frames));
  e->token=++g_nextEntry;e->voice.publish(*p);
  auto next=takeBucket(old?old->size()+1:1);
  if(old)next->insert(next->end(),old->begin(),old->end());next->push_back(e.get());
  if(old)g_retiredBuckets.push_back(old);
  slot.store(next.release(),std::memory_order_seq_cst);
  auto result=e.release();g_registered.fetch_add(1,std::memory_order_release);collect();return result;
 }catch(...){return nullptr;}
}
EXPORT int WireUnbindOwner(void* owner,int id,Entry* handle){
 if(!owner||!handle)return 0;
 try{
  std::lock_guard<std::mutex> l(g_writer);
  auto& slot=g_buckets[index(owner)];Bucket* old=slot.load(std::memory_order_seq_cst);
  if(!old||find(owner,id)!=handle)return 0;
  handle->dispatchEnabled.store(false,std::memory_order_release);
  std::unique_ptr<Bucket> next;
  if(old->size()>1){
   next=takeBucket(old->size()-1);
   for(auto e:*old)if(e!=handle)next->push_back(e);
  }
  reserveOne(g_retiredBuckets);reserveOne(g_retiredEntries);
  g_retiredBuckets.push_back(old);g_retiredEntries.push_back(handle);
  slot.store(next.release(),std::memory_order_seq_cst);
  g_registered.fetch_sub(1,std::memory_order_release);
  collect();return 1;
 }catch(...){return 0;}
}
EXPORT void WireEnableRoute(Entry* e){if(e)e->dispatchEnabled.store(true,std::memory_order_release);}
EXPORT void WireSetEnabled(int value){g_enabled.store(value!=0,std::memory_order_release);}
EXPORT void WireSetHdrRoute(Entry* e,int on){if(e)e->hdrRoute.store(on!=0,std::memory_order_relaxed);}
EXPORT void WireSetHdrMetadata(Entry* e,float scale,int cached){
 if(!e)return;
 if(!std::isfinite(scale)||scale<.3535f||scale>2.829f){scale=1.f;cached=0;}
 uint32_t bits;memcpy(&bits,&scale,4);
 e->hdrMeta.store((uint64_t(cached!=0)<<32)|bits,std::memory_order_release);
}
EXPORT int WirePublish(Entry* e,const Inputs* p){return e&&p&&e->voice.publish(*p);}
EXPORT float WireObservedGain(Entry* e){return e?e->voice.observedGain.load(std::memory_order_relaxed):1.f;}
EXPORT float WireObservedCutoff(Entry* e){return e?e->voice.observedCutoff.load(std::memory_order_relaxed):22000.f;}
EXPORT unsigned long long WireNativeCalls(Entry* e){return e?e->voice.nativeCalls.load(std::memory_order_relaxed):0;}
EXPORT unsigned WireRouteSeen(){return g_routeSeen.load(std::memory_order_relaxed);}
EXPORT uint64_t WireToken(Entry* e){return e?e->token:0;}
EXPORT int WireReadManaged(void* owner,int id,uint64_t token,float* data,int frames,int ch){
 ReadGuard g;Entry* e=find(owner,id);
 return e&&e->token==token&&frames>0&&e->voice.read(data,data,(unsigned)frames,ch,ch,false);
}
EXPORT void WireSetFormat(int rate,float strength){if(rate>0)g_rate.store(rate,std::memory_order_relaxed);g_strength.store(strength,std::memory_order_relaxed);}
template<class T> static void publishTable(std::atomic<T*>& table,std::vector<T*>& retired,std::unique_ptr<T> next){
 std::lock_guard<std::mutex> l(g_writer);
 if(next)next->id=++g_nextTable;
 auto old=table.load(std::memory_order_seq_cst);
 if(old)retired.push_back(old);
 table.store(next.release(),std::memory_order_seq_cst);
 collect();
}
EXPORT int WireUploadEars(int rows,int cols,int n,int past,const float* h,const float* t,const float* d,const float* s){
 if(rows<2||cols<1||n<8||n%8||past<15||!h||!t||!d||!s)return 0;
 try{
  std::unique_ptr<EarTable> next(new EarTable(0,rows,cols,n,past,h,t,d,s));
  publishTable(g_ear,g_retiredEars,std::move(next));return 1;
 }catch(...){return 0;}
}
EXPORT int WireUploadAir(int rate,int entries,float bypass,const float* t,const uint8_t* c){
 if(rate<=0||(entries!=0&&(entries<2||!t||!c)))return 0;
 try{
  std::unique_ptr<AirTable> next;
  if(entries)next.reset(new AirTable(0,rate,entries,bypass,t,c));
  publishTable(g_air,g_retiredAir,std::move(next));return 1;
 }catch(...){return 0;}
}
EXPORT void WireSetDiagnostics(int meter,int diagnostic,int probe){g_meter.store(meter!=0);g_diagnostics.store(diagnostic!=0);g_probe.store(probe!=0);}
EXPORT int WireEnsureMeter(Entry* e){
 if(!e)return 0;
 if(e->voice.meter.load())return 1;
 try{std::unique_ptr<NativeMeter> m(new NativeMeter);NativeMeter* expected=nullptr;
 if(e->voice.meter.compare_exchange_strong(expected,m.get()))m.release();return 1;
 }catch(...){return 0;}
}
EXPORT void WireReadMeter(Entry* e,double* in,double* out,int64_t* samples,int64_t* dropped){
 *in=*out=0.;*samples=*dropped=0;
 if(e){auto m=e->voice.meter.load();if(m)m->read(*in,*out,*samples,*dropped);}
}
EXPORT int64_t WireTakeTicks(int* calls,int* hrtf){
 *calls=g_calls.exchange(0);*hrtf=g_hrtfCalls.exchange(0);return g_ticks.exchange(0);
}
EXPORT void WireTakeDiagnostics(int64_t* full,int64_t* plain,int64_t* peak,int* a,int* b,int* silent){
 *full=g_ticksFull.exchange(0);*plain=g_ticksPlain.exchange(0);*peak=g_peak.exchange(0);
 *a=g_callsFull.exchange(0);*b=g_callsPlain.exchange(0);*silent=g_callsSilent.exchange(0);
}
EXPORT void WireObservedFormat(int* ch,int* length){*ch=g_channels.load();*length=g_length.load();}
EXPORT size_t WireInputsSize(){return sizeof(Inputs);}
EXPORT int WireBlendCurrent(float x,float y,float z,float amount,float* l,float* r,float* dl,float* dr){
 ReadGuard guard;auto t=g_ear.load(std::memory_order_seq_cst);if(!t)return 0;t->blend(x,y,z,amount,l,r,*dl,*dr);return 1;
}

// The descriptor is a stack object in GetOrCreateDSP. FMOD copies it.
// Retain its release function and userdata, and never move the DSP graph.
using ReadFn=int(*)(void*,float*,float*,unsigned,int,int);
using CreateFn=int(*)(void*,void*,void**);
using GetDataFn=int(*)(void*,void**);
using AcquireFn=void(*)(void*,unsigned);
using WakeFn=void(WINAPI*)(void*);
using EnabledFn=bool(*)(void*);
struct EngineApi {
 ReadFn read=nullptr;
 CreateFn create=nullptr;
 GetDataFn getData=nullptr;
 AcquireFn acquire=nullptr;
 WakeFn wake=nullptr;
 void* release=nullptr;
 int instanceOffset=0;
};
static EngineApi engine;
template<class T> static T at(const void* p,size_t offset){T v;memcpy(&v,(const char*)p+offset,sizeof(v));return v;}
template<class T> static void put(void* p,size_t offset,T v){memcpy((char*)p+offset,&v,sizeof(v));}
struct EngineLock {
 char* lock;
 explicit EngineLock(void* user):lock((char*)user+8){engine.acquire(lock,200);}
 ~EngineLock(){
  // Exact release sequence from UnityPlayer 0xBC4A8E..0xBC4AAC:
  // recursion at +0x48, owner at +0x40, state at +0.
  int recursion=at<int>(lock,0x48);
  if(recursion){put(lock,0x48,recursion-1);return;}
  put(lock,0x40,(uint64_t)0);
  LONG old=InterlockedExchange((volatile LONG*)lock,0);
  if(old==2)engine.wake(lock);
 }
};
#include "TraceRing.h"
#include "VoiceTrace.h"
#include "HdrWindow.h"
static int Dispatch(void* dspState,float* in,float* out,unsigned frames,int ch,int outch){
 // No managed invocation on the native-owned path. For any unrelated
 // owner, format, or unknown graph, invoke the untouched original.
  bool tracing=traceOn.load(std::memory_order_relaxed);
 if(!dspState||!g_enabled.load(std::memory_order_acquire)||g_registered.load(std::memory_order_acquire)==0){if(tracing)++traceFallback;return engine.read(dspState,in,out,frames,ch,outch);}
 void* data=nullptr;
 if(engine.getData(at<void*>(dspState,0),&data)==0&&data){
  EngineLock guard(data);
  void* filter=at<void*>(data,0);
  void* owner=filter?at<void*>(filter,0x28):nullptr;
  if(owner){
   int id=at<int>(owner,engine.instanceOffset);
   ReadGuard read;
   Entry* entry=find(owner,id);
   if(entry&&entry->dispatchEnabled.load(std::memory_order_acquire)){
    auto vtable=at<void*>(owner,0);
    auto enabled=at<EnabledFn>(vtable,0xC8);
    if(!enabled(owner)){if(tracing)++traceDisabled;return 0;} // same no-output early exit as original
    const bool capture=tracing&&in&&out&&frames>0&&frames<=32768u&&ch>0&&ch<=8&&ch==outch;
    const uint64_t stamp=capture?nowTicks():0;
    const float before=capture?(float)(energy(in,(int)frames*ch)/(frames*ch)):0.f;
    bool ok=entry->voice.read(in,out,frames,ch,outch,true);
    if(capture)recordVoice(entry,stamp,frames,ch,before,out,ok);
    if(ok&&out&&frames&&ch>0&&ch<=8&&ch==outch&&frames<=32768u/(unsigned)ch&&
       adaptiveOn.load(std::memory_order_relaxed)&&mixEnabled.load(std::memory_order_relaxed)&&
       entry->hdrRoute.load(std::memory_order_relaxed)){
     uint64_t meta=entry->hdrMeta.load(std::memory_order_acquire);
     uint32_t bits=(uint32_t)meta;float scale;memcpy(&scale,&bits,4);
     observeHdr(out,frames*ch,scale,(meta>>32)!=0);
    }
    if(ok){if(tracing)++traceNative;if(!(g_routeSeen.load(std::memory_order_relaxed)&1))g_routeSeen.fetch_or(1,std::memory_order_relaxed);return 0;}
   }
  }
 }
 if(tracing)++traceFallback;return engine.read(dspState,in,out,frames,ch,outch);
}
static int Create(void* system,void* descriptor,void** dsp){
 if(!descriptor||at<ReadFn>(descriptor,0x40)!=engine.read||
    at<void*>(descriptor,0x30)!=engine.release||!at<void*>(descriptor,0x80))
  return engine.create(system,descriptor,dsp);
 put(descriptor,0x40,&Dispatch);
 int result=engine.create(system,descriptor,dsp);
 put(descriptor,0x40,engine.read);
 return result;
}
static constexpr unsigned char originalCall[]={0xE8,0xCA,0x6A,0xBD,0x00};
static constexpr unsigned char expectedRead[]={0x4C,0x89,0x44,0x24,0x18,0x48,0x89,0x54,0x24,0x10,0x55,0x41,0x55,0x41,0x56};
static constexpr unsigned char expectedDesc[]={0x48,0x8D,0x05,0xAD,0x02,0x00,0x00};
static constexpr unsigned char expectedAcquire[]={0x48,0x89,0x5C,0x24,0x08,0x48,0x89,0x74,0x24,0x20,0x57,0x48,0x83,0xEC,0x20};
static constexpr unsigned char expectedGet[]={0x40,0x53,0x48,0x83,0xEC,0x20,0x48,0x8B,0xDA,0x48,0x8D,0x54,0x24,0x40};
static constexpr unsigned char expectedRelease[]={0x48,0x8B,0xC4,0x53,0x48,0x83,0xEC,0x70,0x48,0x8B,0x09};
static constexpr unsigned char expectedCreate[]={0x48,0x89,0x5C,0x24,0x08,0x57,0x48,0x83,0xEC,0x20,0x48,0x8B,0xFA};
static constexpr unsigned char expectedUnlock[]={0x39,0x7E,0x48,0x75,0x16,0x48,0x89,0x7E,0x40,0x87,0x3E,0x83,0xFF,0x02};
static char* patchedSite=nullptr;
static void* relayPage=nullptr;
static unsigned char patchedCall[5]={};
static DWORD installThread=0;
static bool match(const char* b,size_t r,const unsigned char* a,size_t n){return memcmp(b+r,a,n)==0;}
static bool validate(const char* b,size_t length,int offset){
 if(!b||length<0x21D0000||offset!=8)return false;
 return match(b,0xBC44F1,originalCall,sizeof(originalCall))&&
 match(b,0xBC4720,expectedRead,sizeof(expectedRead))&&
 match(b,0xBC446C,expectedDesc,sizeof(expectedDesc))&&
 match(b,0x166ED0,expectedAcquire,sizeof(expectedAcquire))&&
 match(b,0x179C3C0,expectedGet,sizeof(expectedGet))&&
 match(b,0xBC40C0,expectedRelease,sizeof(expectedRelease))&&
 match(b,0x179AFC0,expectedCreate,sizeof(expectedCreate))&&
 match(b,0xBC4A8E,expectedUnlock,sizeof(expectedUnlock));
}
static void* allocateNear(void* site){
 SYSTEM_INFO si;GetSystemInfo(&si);
 const uintptr_t gran=si.dwAllocationGranularity,p=(uintptr_t)site;
 const uintptr_t low=std::max((uintptr_t)si.lpMinimumApplicationAddress,p>(uintptr_t)INT_MAX?p-INT_MAX:0),
 high=std::min((uintptr_t)si.lpMaximumApplicationAddress,p+INT_MAX);
 uintptr_t q=low;
 while(q<high){
  MEMORY_BASIC_INFORMATION mbi{};
  if(!VirtualQuery((void*)q,&mbi,sizeof(mbi)))break;
  uintptr_t start=(uintptr_t)mbi.BaseAddress,end=start+mbi.RegionSize;
  if(mbi.State==MEM_FREE){
   uintptr_t aligned=(std::max(start,low)+gran-1)&~(gran-1);
   if(aligned<high&&aligned+gran<=end){
    void* v=VirtualAlloc((void*)aligned,gran,MEM_COMMIT|MEM_RESERVE,PAGE_READWRITE);
    if(v)return v;
   }
  }
  if(end<=q)break;q=end;
 }
 return nullptr;
}
static bool writeCall(char* site,const unsigned char* expected,const unsigned char* bytes){
 // The call begins at ...F1. Its entire five-byte instruction and the
 // adjacent unchanged instruction bytes lie within one aligned 64-bit word.
 if(((uintptr_t)site&7)!=1)return false;
 char* aligned=site-1;
 unsigned char prior[8],next[8];
 memcpy(prior,aligned,8);
 if(prior[0]!=0||prior[6]!=0x8B||prior[7]!=0xC8||memcmp(prior+1,expected,5)!=0)return false;
 memcpy(next,prior,8);memcpy(next+1,bytes,5);
 DWORD old=0;if(!VirtualProtect(aligned,8,PAGE_EXECUTE_READWRITE,&old))return false;
 LONG64 a=at<LONG64>(prior,0),b=at<LONG64>(next,0);
 bool ok=InterlockedCompareExchange64((volatile LONG64*)aligned,b,a)==a;
 if(ok)FlushInstructionCache(GetCurrentProcess(),aligned,8);
 DWORD unused;VirtualProtect(aligned,8,old,&unused);
 return ok;
}
EXPORT int WireValidateEngine(const char* b,size_t length,int offset){return validate(b,length,offset)?1:0;}
EXPORT int WireInstallDescriptorHook(int instanceOffset){
 if(patchedSite)return installThread==GetCurrentThreadId()?1:0;
 char* b=(char*)GetModuleHandleW(L"UnityPlayer.dll");if(!b)return 0;
 auto dos=(IMAGE_DOS_HEADER*)b;if(dos->e_magic!=IMAGE_DOS_SIGNATURE)return 0;
 auto nt=(IMAGE_NT_HEADERS64*)(b+dos->e_lfanew);if(nt->Signature!=IMAGE_NT_SIGNATURE||nt->OptionalHeader.Magic!=IMAGE_NT_OPTIONAL_HDR64_MAGIC)return 0;
 if(!validate(b,nt->OptionalHeader.SizeOfImage,instanceOffset))return 0;
 EngineApi api{};
 api.read=(ReadFn)(b+0xBC4720);api.create=(CreateFn)(b+0x179AFC0);
 api.getData=(GetDataFn)(b+0x179C3C0);api.acquire=(AcquireFn)(b+0x166ED0);
 api.wake=at<WakeFn>(b,0x1A92FE8);api.release=b+0xBC40C0;api.instanceOffset=instanceOffset;
 if(!api.wake)return 0;
 char* site=b+0xBC44F1;
 void* page=allocateNear(site);if(!page)return 0;
 // An absolute jump, not a detour of the original engine read function.
 unsigned char thunk[14]={0xFF,0x25,0,0,0,0};put(thunk,6,&Create);
 memcpy(page,thunk,sizeof(thunk));DWORD old=0;
 if(!VirtualProtect(page,sizeof(thunk),PAGE_EXECUTE_READ,&old)){VirtualFree(page,0,MEM_RELEASE);return 0;}
 FlushInstructionCache(GetCurrentProcess(),page,sizeof(thunk));
 int64_t delta=(int64_t)(uintptr_t)page-(int64_t)(uintptr_t)(site+5);
 if(delta<INT32_MIN||delta>INT32_MAX){VirtualFree(page,0,MEM_RELEASE);return 0;}
 unsigned char call[5]={0xE8};put(call,1,(int32_t)delta);
 // FMOD can retain the wrapper until the last existing graph is released.
 // Pin the DLL rather than leaving dangling code pointers at plugin unload.
 HMODULE pinned=nullptr;
 if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_PIN,(LPCWSTR)&Dispatch,&pinned)){
  VirtualFree(page,0,MEM_RELEASE);return 0;
 }
 engine=api;
 if(!writeCall(site,originalCall,call)){VirtualFree(page,0,MEM_RELEASE);return 0;}
 memcpy(patchedCall,call,5);relayPage=page;patchedSite=site;installThread=GetCurrentThreadId();return 1;
}
EXPORT int WireRestoreDescriptorHook(){
 if(!patchedSite)return 1;
 if(installThread!=GetCurrentThreadId())return 0;
 if(!writeCall(patchedSite,patchedCall,originalCall))return 0;
 // The original graph release path does not reference the callsite thunk.
 // Keep it allocated defensively until process exit.
 patchedSite=nullptr;return 1;
}

#include "MixHeadroom.h"
#include "MixTrace.h"
#include "FrameTrace.h"
// Default FMOD codec pools: no reservation hook in the release build.
