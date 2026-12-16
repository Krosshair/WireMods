// Standalone native DSP verification; does not launch Unity or modify game settings.
// Usage: VerifyPortable <absolute library path> [sample-file]
#include <algorithm>
#include <array>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <stdexcept>
#include <vector>
#include <cfenv>
#include <atomic>
#include <thread>
#ifdef _WIN32
#define NOMINMAX
#include <windows.h>
static void* openLib(const char* p){return (void*)LoadLibraryA(p);}
static void* symbol(void* h,const char* s){return (void*)GetProcAddress((HMODULE)h,s);}
#else
#include <dlfcn.h>
static void* openLib(const char* p){return dlopen(p,RTLD_NOW|RTLD_LOCAL);}
static void* symbol(void* h,const char* s){return dlsym(h,s);}
#endif
#if defined(__x86_64__) || defined(_M_X64)
#include <xmmintrin.h>
#endif
struct Inputs { int flags; float gain,cutoff,air,dip,hz,x,y,z,width,top; };
template<class T> T get(void* h,const char* s){auto p=symbol(h,s);if(!p)throw std::runtime_error(s);return reinterpret_cast<T>(p);}
static void check(bool b,const char* s){if(!b)throw std::runtime_error(s);}
static uint32_t random32(uint32_t& s){s^=s<<13;s^=s>>17;s^=s<<5;return s;}
static float sample(uint32_t& s){return (int(random32(s)&65535)-32768)*(1.f/131072.f);}
static uint32_t bits(float v){uint32_t b;std::memcpy(&b,&v,4);return b;}
static Inputs target(int mode,int b,int v){
 bool on=mode==0||mode==3||mode==4||(mode==1&&(v+b/12*7)%99<32)||(mode==2&&b%16<5);
 int flags=8|(mode==4?0:1)|(v%4==0?2:0)|(b%17==0?4:0)|(b%29==0?32:0);
 if(mode==3&&b%9==0)flags&=~8;
 float gain=on?(32+v%21*3)*(1.f/128.f):0.f;
 if(mode==0&&b%12<4) b-=b%12; // both settled and moving directions
 return {flags,gain,float(500+(v*997+b*389)%21500),float(4+(v*13+b*7)%45),
  float(v%3==0?3:0),350.f,float((v*17+b*3)%101-50)/64.f,
  float((v*3+b*5)%41-20)/64.f,float((v*19+b*7)%101-50)/64.f,float(v%4)/8.f,1.f/(1+(v+b/5)%9)};
}
int main(int argc,char** argv){
 try{
 if(argc<2)throw std::runtime_error("Specify native library path");
 std::fesetround(FE_TONEAREST);
 #if defined(__x86_64__) || defined(_M_X64)
 _mm_setcsr(0x1fa0);
 #endif
 auto lib=openLib(argv[1]);check(lib!=nullptr,"native load");
 #define API(N,T) auto N=get<T>(lib,#N)
 API(WireInputsSize,size_t(*)());check(WireInputsSize()==sizeof(Inputs),"input ABI");
 API(WireBindOwner,void*(*)(void*,int,int,int,int,const Inputs*));
 API(WireUnbindOwner,int(*)(void*,int,void*));
 API(WireToken,uint64_t(*)(void*));
 API(WirePublish,int(*)(void*,const Inputs*));
 API(WireReadManaged,int(*)(void*,int,uint64_t,float*,int,int));
 API(WireSetFormat,void(*)(int,float));
 API(WireUploadEars,int(*)(int,int,int,int,const float*,const float*,const float*,const float*));
 API(WireUploadAir,int(*)(int,int,float,const float*,const uint8_t*));
 API(WireSetDiagnostics,void(*)(int,int,int));
 API(WireEnsureMeter,int(*)(void*));
 API(WireReadMeter,void(*)(void*,double*,double*,int64_t*,int64_t*));
 API(WireTakeTicks,int64_t(*)(int*,int*));
 API(WireCollect,void(*)());
 API(WireTrimVoiceStorage,void(*)());
 API(WireReserveVoiceStorage,void(*)(int,int,int,int));
 #undef API
 constexpr int rows=5,cols=12,N=64,P=64,F=1024,V=99,B=48,E=64;
 float heights[rows]={-90,-45,0,45,90};
 std::vector<float> taps(2*rows*cols*N),delays(2*rows*cols),sinc(129*8),air(E*16);
 std::vector<uint8_t> counts(E);
 uint32_t seed=0x5c29f6a1;
 for(size_t i=0;i<taps.size();++i)taps[i]=sample(seed)/32.f;
 for(size_t i=0;i<delays.size();++i){delays[i]=(random32(seed)%64)/8.f;taps[i*N+N-1]+=.75f;}
 for(int j=0;j<=128;++j){sinc[j*8+3]=1.f-j/128.f;sinc[j*8+4]=j/128.f;}
 for(int e=0;e<E;++e){counts[e]=uint8_t(4*(1+e%4));air[e*16+15]=.75f;for(int j=16-counts[e];j<15;j++)air[e*16+j]=sample(seed)/16.f;}
 WireSetFormat(48000,1.f);
 check(WireUploadEars(rows,cols,N,P,heights,taps.data(),delays.data(),sinc.data())==1,"ear upload");
 check(WireUploadAir(48000,E,0.f,air.data(),counts.data())==1,"air upload");
 WireReserveVoiceStorage(N,P,F,32);
 FILE* out=argc>2?std::fopen(argv[2],"wb"):nullptr;
 uint64_t total=0;
 for(int mode=0;mode<5;mode++){
  std::array<void*,V> owners{},handles{};std::array<uint64_t,V> tokens{};
  std::array<std::vector<float>,V> data;std::array<int,V> channels{};
  for(int v=0;v<V;++v){owners[v]=reinterpret_cast<void*>(uintptr_t(0x10000+v*64));channels[v]=mode==3?(v%4==0?6:v%4==1?1:2):2;data[v].resize(F*channels[v]);auto p=target(mode,0,v);handles[v]=WireBindOwner(owners[v],v+1,N,P,F,&p);check(handles[v],"bind");tokens[v]=WireToken(handles[v]);}
  WireSetDiagnostics(1,1,0);check(WireEnsureMeter(handles[1]),"meter");
  seed=0x38f10319+mode;uint64_t hash=14695981039346656037ull,n=0;double e=0,ms=0;float peak=0;
  for(int b=0;b<B;++b){
   for(int v=0;v<V;++v){auto p=target(mode,b,v);check(WirePublish(handles[v],&p),"publish");bool audible=p.gain>0;for(auto& x:data[v]){float r=sample(seed);x=audible?r:0.f;}}
   auto t=std::chrono::steady_clock::now();
   for(int v=0;v<V;++v)check(WireReadManaged(owners[v],v+1,tokens[v],data[v].data(),F,channels[v])==1,"read");
   ms+=std::chrono::duration<double,std::milli>(std::chrono::steady_clock::now()-t).count();
   for(int v=0;v<V;++v)for(float x:data[v]){check(std::isfinite(x),"nonfinite");hash^=bits(x);hash*=1099511628211ull;e+=double(x)*x;peak=std::max(peak,std::abs(x));if(out&&n%8191==0)std::fwrite(&x,4,1,out);++n;}
  }
  double mi,mo;int64_t ns,drop;WireReadMeter(handles[1],&mi,&mo,&ns,&drop);check(ns>0&&std::isfinite(mi)&&std::isfinite(mo)&&!drop,"meter result");
  int calls,hrtf;check(WireTakeTicks(&calls,&hrtf)>0&&calls>0,"timing");
  for(int v=0;v<V;++v)check(WireUnbindOwner(owners[v],v+1,handles[v]),"unbind");
  WireSetDiagnostics(0,0,0);total+=n;
  std::printf("mode=%d samples=%llu hash=%016llx energy=%.17g peak=%.9g DSP+diagnostics=%.4fms/block\n",mode,(unsigned long long)n,(unsigned long long)hash,e,peak,ms/B);
 }
 if(out)std::fclose(out);
 // Owner lifetime and concurrent collection: live reads must survive registry churn.
 auto p=target(0,0,0);void* stable=(void*)uintptr_t(0x70000);
 auto live=WireBindOwner(stable,1,N,P,F,&p);check(live,"concurrent bind");auto token=WireToken(live);
 std::atomic<bool> done{false},ok{true};std::atomic<int> reads{0};
 std::thread reader([&]{float d[128]={};while(!done.load()){d[0]=.125f;if(!WireReadManaged(stable,1,token,d,64,2))ok=false;reads++;}});
 bool reuse=true;
 for(int j=0;j<10000;++j){void* key=(void*)uintptr_t(0x90000);auto old=WireBindOwner(key,2,N,P,F,&p);if(!old){reuse=false;break;}auto stale=WireToken(old);if(!WireUnbindOwner(key,2,old)){reuse=false;break;}auto fresh=WireBindOwner(key,2,N,P,F,&p);if(!fresh){reuse=false;break;}float d[64]={.125f};if(WireReadManaged(key,2,stale,d,32,2)||d[0]!=.125f||!WireReadManaged(key,2,WireToken(fresh),d,32,2)||!WireUnbindOwner(key,2,fresh)){reuse=false;break;}WireCollect();}
 done=true;reader.join();check(reuse&&ok&&reads>0,"concurrent owner lifetime");check(WireUnbindOwner(stable,1,live),"last unbind");WireTrimVoiceStorage();
 std::printf("PASS: %llu finite samples; 10000 owner-reuse cycles; %d concurrent callbacks\n",(unsigned long long)total,reads.load());return 0;
 }catch(const std::exception& e){std::fprintf(stderr,"FAIL: %s\n",e.what());return 1;}
}

