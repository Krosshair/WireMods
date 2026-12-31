// Native acoustic DSP kernels, included by Binding.cpp.
#if defined(__aarch64__)
#include "NeonCompat.h"
#else
#include <emmintrin.h>
#endif
#ifdef _MSC_VER
#include <intrin.h>
#elif !defined(__aarch64__)
#include <cpuid.h>
#endif
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>
#include <new>
#ifdef _WIN32
#define EXPORT extern "C" __declspec(dllexport)
#else
#define EXPORT extern "C" __attribute__((visibility("default")))
#endif
static inline float sum4(__m128 v){float x[4];_mm_storeu_ps(x,v);return ((x[0]+x[1])+x[2])+x[3];}
static inline __m128 mul(const float* a,const float* b){return _mm_mul_ps(_mm_loadu_ps(a),_mm_loadu_ps(b));}
static inline float fir(const float* h,const float* x,int n){
 __m128 a=_mm_setzero_ps(),b=a;
 if(n==64){
 #define TAP(J) a=_mm_add_ps(a,mul(h+J,x+J));b=_mm_add_ps(b,mul(h+J+4,x+J+4));
 TAP(0) TAP(8) TAP(16) TAP(24) TAP(32) TAP(40) TAP(48) TAP(56)
 #undef TAP
 }else for(int j=0;j<n;j+=8){a=_mm_add_ps(a,mul(h+j,x+j));b=_mm_add_ps(b,mul(h+j+4,x+j+4));}
 return sum4(_mm_add_ps(a,b));
}
static inline void cp(const float* a,float* b,int n){memcpy(b,a,n*sizeof(float));}
static inline uint32_t bits(float v){uint32_t u;memcpy(&u,&v,4);return u;}
static inline bool sameBits(float a,float b){return bits(a)==bits(b);}
static bool allBits(const float* x,int n,uint32_t value){
 if(n<=0||bits(x[0])!=value||bits(x[n-1])!=value)return false;
 const __m128i wanted=_mm_set1_epi32((int)value);int i=0;
 for(;i+16<=n;i+=16){
  __m128i a=_mm_cmpeq_epi32(_mm_loadu_si128((const __m128i*)(x+i)),wanted);
  __m128i b=_mm_cmpeq_epi32(_mm_loadu_si128((const __m128i*)(x+i+4)),wanted);
  __m128i c=_mm_cmpeq_epi32(_mm_loadu_si128((const __m128i*)(x+i+8)),wanted);
  __m128i d=_mm_cmpeq_epi32(_mm_loadu_si128((const __m128i*)(x+i+12)),wanted);
  if(_mm_movemask_epi8(_mm_and_si128(_mm_and_si128(a,b),_mm_and_si128(c,d)))!=0xffff)return false;
 }
 for(;i<n;i++)if(bits(x[i])!=value)return false;
 return true;
}
static bool tinyHistory(const float* x,int n){
 // Only for proven silent input. -400 dBFS, including signed zeros.
 const __m128i mask=_mm_set1_epi32(0x7fffffff),limit=_mm_set1_epi32((int)bits(1e-20f));
 int i=0;
 for(;i+4<=n;i+=4){
  __m128i v=_mm_and_si128(_mm_loadu_si128((const __m128i*)(x+i)),mask);
  if(_mm_movemask_epi8(_mm_cmpgt_epi32(v,limit)))return false;
 }
 for(;i<n;i++)if((bits(x[i])&0x7fffffffu)>bits(1e-20f))return false;
 return true;
}
static bool zeroBits(const float* x,int n){
 if(n<=0||((bits(x[0])|bits(x[n-1]))&0x7fffffffu))return false;
 const __m128i mask=_mm_set1_epi32(0x7fffffff),zero=_mm_setzero_si128();int i=0;
 for(;i+16<=n;i+=16){
  __m128i a=_mm_or_si128(_mm_loadu_si128((const __m128i*)(x+i)),_mm_loadu_si128((const __m128i*)(x+i+4)));
  __m128i b=_mm_or_si128(_mm_loadu_si128((const __m128i*)(x+i+8)),_mm_loadu_si128((const __m128i*)(x+i+12)));
  if(_mm_movemask_epi8(_mm_cmpeq_epi32(_mm_and_si128(_mm_or_si128(a,b),mask),zero))!=0xffff)return false;
 }
 for(;i<n;i++)if(bits(x[i])&0x7fffffffu)return false;
 return true;
}
static bool sameZeroPair(const float* data,int n){
 uint32_t l=bits(data[0]),r=bits(data[1]);
 if((l|r)&0x7fffffffu)return false;
 if(l==r)return allBits(data,n*2,l);
 if(bits(data[2*n-2])!=l||bits(data[2*n-1])!=r)return false;
 const __m128i want=_mm_setr_epi32((int)l,(int)r,(int)l,(int)r);int i=0;
 for(;i+2<=n;i+=2)if(_mm_movemask_epi8(_mm_cmpeq_epi32(_mm_loadu_si128((const __m128i*)(data+2*i)),want))!=0xffff)return false;
 return i==n||(bits(data[2*i])==l&&bits(data[2*i+1])==r);
}
static inline void fillPair(float* dst,int n,float l,float r){
 __m128 v=_mm_setr_ps(l,r,l,r);int i=0;for(;i+2<=n;i+=2)_mm_storeu_ps(dst+2*i,v);
 if(i<n){dst[2*i]=l;dst[2*i+1]=r;}
}
static bool boundedTaps(const float* h,int n){
 for(int i=0;i<n;i++)if((bits(h[i])&0x7fffffffu)>bits(1e6f))return false;
 return true;
}
// A zero-valued input delay is +0 for every phase if the interpolated
// weights are finite and at least one product is +0 in every interval.
// Validate the actual immutable table once, not the audio samples.
static bool positiveZeroSinc(const float* table){
 for(int i=0;i<129*8;i++)if((bits(table[i])&0x7fffffffu)>bits(2.f))return false;
 for(int row=0;row<128;row++){
  bool positive=false;
  for(int j=0;j<8;j++)if(table[row*8+j]>=.25f&&table[(row+1)*8+j]>=.25f){positive=true;break;}
  if(!positive)return false;
 }
 return true;
}
static bool finite(const float* x,int n){
 const __m128i mask=_mm_set1_epi32(0x7f800000);
 int i=0;
 for(;i+16<=n;i+=16){
  __m128i a=_mm_cmpeq_epi32(_mm_and_si128(_mm_loadu_si128((const __m128i*)(x+i)),mask),mask);
  __m128i b=_mm_cmpeq_epi32(_mm_and_si128(_mm_loadu_si128((const __m128i*)(x+i+4)),mask),mask);
  __m128i c=_mm_cmpeq_epi32(_mm_and_si128(_mm_loadu_si128((const __m128i*)(x+i+8)),mask),mask);
  __m128i d=_mm_cmpeq_epi32(_mm_and_si128(_mm_loadu_si128((const __m128i*)(x+i+12)),mask),mask);
  if(_mm_movemask_epi8(_mm_or_si128(_mm_or_si128(a,b),_mm_or_si128(c,d))))return false;
 }
 for(;i<n;i++)if(!std::isfinite(x[i]))return false;
 return true;
}
static void impulseStereo(const float* l,const float* r,float* data,int n){
 int i=0;const __m128 zero=_mm_setzero_ps();
 for(;i+4<=n;i+=4){
  __m128 a=_mm_add_ps(_mm_loadu_ps(l+i),zero),b=_mm_add_ps(_mm_loadu_ps(r+i),zero);
  _mm_storeu_ps(data+i*2,_mm_unpacklo_ps(a,b));_mm_storeu_ps(data+i*2+4,_mm_unpackhi_ps(a,b));
 }
 for(;i<n;i++){data[2*i]=l[i]+0.f;data[2*i+1]=r[i]+0.f;}
}
static void weights(float f,const float* table,__m128& a,__m128& b){
 float p=f*128.f;int r=(int)p;if(r>=128)r=127;__m128 t=_mm_set1_ps(p-r);const float* w=table+r*8;
 a=_mm_loadu_ps(w);b=_mm_loadu_ps(w+4);
 a=_mm_add_ps(a,_mm_mul_ps(_mm_sub_ps(_mm_loadu_ps(w+8),a),t));
 b=_mm_add_ps(b,_mm_mul_ps(_mm_sub_ps(_mm_loadu_ps(w+12),b),t));
}
static inline float sumDelay(__m128 v){float x[4];_mm_storeu_ps(x,v);return ((x[0]+x[1])+x[2])+x[3];}
static void delayScalar(const float* x,float* o,int n,float from,float to,const float* table){
 __m128 a,b;
 if(from==to){int whole=(int)from;if(from==whole){cp(x-3-whole,o,n);return;}
 const float* q=x-3-whole-1;weights(1.f-(from-whole),table,a,b);
 for(int i=0;i<n;i++,q++)o[i]=sumDelay(_mm_add_ps(_mm_mul_ps(_mm_loadu_ps(q-3),a),_mm_mul_ps(_mm_loadu_ps(q+1),b)));
 return;}
 float step=(to-from)/n;
 for(int i=0;i<n;i++){float d=from+step*(i+1);if(d<0)d=0;int whole=(int)d;const float* q=x+i-3-whole-1;weights(1.f-(d-whole),table,a,b);
 o[i]=sumDelay(_mm_add_ps(_mm_mul_ps(_mm_loadu_ps(q-3),a),_mm_mul_ps(_mm_loadu_ps(q+1),b)));}
}
static bool supportsAvx2(){
#if defined(__aarch64__)
 return true; // paired NEON lanes implement the same eight-output kernels
#elif defined(_MSC_VER)
 int r[4]={};__cpuid(r,0);if(r[0]<7)return false;
 __cpuid(r,1);if((r[2]&0x18000000)!=0x18000000||(_xgetbv(0)&6)!=6)return false;
 __cpuidex(r,7,0);return (r[1]&(1<<5))!=0;
#else
 unsigned a,b,c,d;
 if(!__get_cpuid(1,&a,&b,&c,&d)||(c&0x18000000)!=0x18000000)return false;
 unsigned lo,hi;asm volatile("xgetbv":"=a"(lo),"=d"(hi):"c"(0));
 if((lo&6)!=6||__get_cpuid_max(0,nullptr)<7)return false;
 __cpuid_count(7,0,a,b,c,d);return (b&(1u<<5))!=0;
#endif
}
static const bool s_avx2=supportsAvx2();
static bool supportsFma(){
#if defined(__aarch64__)
 return true;
#elif defined(_MSC_VER)
 int r[4]={};__cpuid(r,1);return s_avx2&&(r[2]&(1<<12))!=0;
#else
 unsigned a,b,c,d;return s_avx2&&__get_cpuid(1,&a,&b,&c,&d)&&(c&(1u<<12));
#endif
}
static const bool s_fma=supportsFma();
void WireFirBlock8(const float*,const float*,const float*,const float*,int,float*,int);
void WireFirMoving(float*,float*,const float*,const float*,const float*,const float*,int,float*,int);
void WireFirWide64(const float*,const float*,const float*,const float*,int,float*,int);
static inline void firBlock(const float* l,const float* r,const float* x,const float* y,int n,float* out,int frames){
 if(s_fma)WireFirWide64(l,r,x,y,n,out,frames);
 else WireFirBlock8(l,r,x,y,n,out,frames);
}
extern void WireFirContiguous(const float*,float*,const float*,int,int);
extern void WireDelayMoving(const float*,float*,int,float,float,const float*);
static void delay(const float* x,float* o,int n,float from,float to,const float* table){
 if(s_avx2&&n>=8&&from==to&&std::isfinite(from)&&from!=(int)from){
  int whole=(int)from,end=n&~7;
  __m128 a,b;weights(1.f-(from-whole),table,a,b);
  float h[16];_mm_storeu_ps(h+8,a);_mm_storeu_ps(h+12,b);
  WireFirContiguous(x-3-whole-1-3,o,h,end,2);
  if(end<n)delayScalar(x+end,o+end,n-end,from,to,table);
  return;
 }
 // At most one 1/128-sample table interval per 8 outputs. Larger
 // changes cost more in the vector kernel and keep the scalar path.
 if(s_avx2&&n>=8&&from!=to&&std::isfinite(from)&&std::isfinite(to)&&
    std::abs(to-from)<=n*(1.f/1024.f)){
  WireDelayMoving(x,o,n,from,to,table);return;
 }
 delayScalar(x,o,n,from,to,table);
}
static std::vector<float> clearedStorage(std::vector<float>&& data,size_t n){
 data.resize(n);std::fill(data.begin(),data.end(),0.f);return std::move(data);
}
struct Ear {
 int N,past,maxFrames; bool initialized=false;int tableId=0;
 float dL=0,dR=0,dtL=0,dtR=0,x=0,y=0,z=0,amount=-1;
 std::vector<float> state,scratch;
 Ear(int n,int p,int f):N(n),past(p),maxFrames(f),state(4*n+2*p+2*(n-1)),scratch(2*(p+f)+2*(n-1+f)+2*n+2*f){}
 Ear(int n,int p,int f,std::vector<float>&& st,std::vector<float>&& sc):N(n),past(p),maxFrames(f),
  state(clearedStorage(std::move(st),4*n+2*p+2*(n-1))),scratch(clearedStorage(std::move(sc),2*(p+f)+2*(n-1+f)+2*n+2*f)){}
 // Exact state advance for a block whose mono and side inputs are +0.
 // The ordinary path must handle every nonzero history or unproven table.
 bool advanceZero(float* data,int n,float X,float Y,float Z,float Amount,bool start,int id,
                  const float* targetL,const float* targetR,float delayL,float delayR,const float* sinc,bool zeroSinc,bool stereo){
  if(n<=0||n>maxFrames||n>32768||!targetL||!targetR||!sinc||!zeroSinc||
     (_mm_getcsr()&_MM_ROUND_MASK)!=_MM_ROUND_NEAREST||
     !std::isfinite(delayL)||!std::isfinite(delayR)||delayL<0||delayR<0||delayL>past-12||delayR>past-12)return false;
  start=start||!initialized||tableId!=id;
  float* hL=state.data(),*hR=hL+N,*tL=hR+N,*tR=tL+N,*pIn=tR+N,*pL=pIn+past,*pR=pL+N-1,*pS=pR+N-1;
  bool moved=start||X!=x||Y!=y||Z!=z||Amount!=amount;
  if(!start&&(!tinyHistory(pIn,past+2*(N-1))||!std::isfinite(dL)||!std::isfinite(dR)||
     (stereo&&!tinyHistory(pS,past))))return false;
  if(!start&&(!boundedTaps(hL,N)||!boundedTaps(hR,N)))return false;
  if(moved&&(!boundedTaps(targetL,N)||!boundedTaps(targetR,N)))return false;
  initialized=true;tableId=id;
  if(moved){x=X;y=Y;z=Z;amount=Amount;cp(targetL,tL,N);cp(targetR,tR,N);dtL=delayL;dtR=delayR;cp(tL,hL,N);cp(tR,hR,N);}
  dL=dtL;dR=dtR;
  std::fill(pIn,pS+past,0.f);
  std::fill(data,data+2*n,0.f);
  return true;
 }
 bool run(const float* mono,const float* side,float* data,int n,float X,float Y,float Z,float Amount,bool start,int id,const float* targetL,const float* targetR,float delayL,float delayR,const float* sinc,bool zeroSinc=false){
  if(n<=0||n>maxFrames||!mono||!data||!targetL||!targetR||!sinc||delayL<0||delayR<0||delayL>past-12||delayR>past-12)return false;
  if(!initialized||tableId!=id){start=true;initialized=true;tableId=id;}
  float* hL=state.data(),*hR=hL+N,*tL=hR+N,*tR=tL+N,*pIn=tR+N,*pL=pIn+past,*pR=pL+N-1,*pS=pR+N-1;
  bool impulse=Amount==0&&(start||amount==0),moved=start||X!=x||Y!=y||Z!=z||Amount!=amount;
  if(moved){x=X;y=Y;z=Z;amount=Amount;cp(targetL,tL,N);cp(targetR,tR,N);dtL=delayL;dtR=delayR;}
  if(start){cp(tL,hL,N);cp(tR,hR,N);dL=dtL;dR=dtR;std::fill(pIn,pIn+past,mono[0]);std::fill(pL,pL+N-1,mono[0]);std::fill(pR,pR+N-1,mono[0]);std::fill(pS,pS+past,side?side[0]:0.f);moved=false;}
  float* line=scratch.data(),*lineL=line+past+n,*lineR=lineL+N-1+n,*sL=lineR+N-1+n,*sR=sL+N;
  cp(pIn,line,past);cp(mono,line+past,n);cp(pL,lineL,N-1);cp(pR,lineR,N-1);
  const bool nearest=(_mm_getcsr()&_MM_ROUND_MASK)==_MM_ROUND_NEAREST;
  const bool constant=allBits(line,past+n,bits(line[0]))&&std::isfinite(line[0]);
  if(constant&&bits(line[0])==0&&zeroSinc&&nearest&&std::isfinite(dL)&&std::isfinite(dtL)&&std::isfinite(dR)&&std::isfinite(dtR)){
   std::fill(lineL+N-1,lineL+N-1+n,0.f);std::fill(lineR+N-1,lineR+N-1+n,0.f);
  }else{
   if(constant&&zeroSinc&&dL==dtL&&std::isfinite(dL)){delayScalar(line+past,lineL+N-1,1,dL,dtL,sinc);std::fill(lineL+N,lineL+N-1+n,lineL[N-1]);}
   else delay(line+past,lineL+N-1,n,dL,dtL,sinc);
   if(dL==dR&&dtL==dtR)cp(lineL+N-1,lineR+N-1,n);
   else if(constant&&zeroSinc&&dR==dtR&&std::isfinite(dR)){delayScalar(line+past,lineR+N-1,1,dR,dtR,sinc);std::fill(lineR+N,lineR+N-1+n,lineR[N-1]);}
   else delay(line+past,lineR+N-1,n,dR,dtR,sinc);
  }
  // a stereo sound's two channels reach each ear together: the difference is delayed as the sum is
  float* sideLine=sR+N,*sideL=sideLine+past+n,*sideR=sideL+n;
  if(side){
   cp(pS,sideLine,past);cp(side,sideLine+past,n);
   delay(sideLine+past,sideL,n,dL,dtL,sinc);
   if(dL==dR&&dtL==dtR)cp(sideL,sideR,n);else delay(sideLine+past,sideR,n,dR,dtR,sinc);
  }
  dL=dtL;dR=dtR;
  if(moved){float steps=1.f/((n+7)/8);for(int i=0;i<N;i++){sL[i]=(tL[i]-hL[i])*steps;sR[i]=(tR[i]-hR[i])*steps;}}
  // All FIR accumulator streams start at +0. For finite bounded taps
  // (including their exact interpolation) and round-to-nearest, a line
  // of signed zeros always sums to +0. Histories and final taps still
  // advance below, even when the source is moving.
  bool zeroFir=!impulse&&nearest&&n<=32768&&zeroBits(lineL,N-1+n)&&zeroBits(lineR,N-1+n)&&
   boundedTaps(hL,N)&&boundedTaps(hR,N)&&(!moved||(boundedTaps(tL,N)&&boundedTaps(tR,N)));
  bool constantFir=!impulse&&!zeroFir&&allBits(lineL,N-1+n,bits(lineL[0]))&&allBits(lineR,N-1+n,bits(lineR[0]))&&
   (bits(lineL[0])&0x7fffffffu)<=bits(1e6f)&&(bits(lineR[0])&0x7fffffffu)<=bits(1e6f)&&boundedTaps(hL,N)&&boundedTaps(hR,N)&&
   (!moved||(boundedTaps(tL,N)&&boundedTaps(tR,N)));
  if(impulse&&finite(lineL,N-1+n)&&finite(lineR,N-1+n)){impulseStereo(lineL+N-1,lineR+N-1,data,n);}
  else if(zeroFir)std::fill(data,data+2*n,0.f);
  else if(constantFir&&!moved)fillPair(data,n,fir(hL,lineL,N),fir(hR,lineR,N));
  else if(s_avx2&&!moved){
   int end=n&~7;
   if(end)firBlock(hL,hR,lineL,lineR,N,data,end);
   for(int i=end;i<n;i++){data[2*i]=fir(hL,lineL+i,N);data[2*i+1]=fir(hR,lineR+i,N);}
  }else if(s_fma&&moved&&!constantFir&&N==64&&n%8==0){
   WireFirMoving(hL,hR,sL,sR,lineL,lineR,N,data,n);
  }else for(int at=0;at<n;at+=8){int end=std::min(n,at+8);
   if(moved)for(int j=0;j<N;j+=4){_mm_storeu_ps(hL+j,_mm_add_ps(_mm_loadu_ps(hL+j),_mm_loadu_ps(sL+j)));_mm_storeu_ps(hR+j,_mm_add_ps(_mm_loadu_ps(hR+j),_mm_loadu_ps(sR+j)));}
   if(constantFir)fillPair(data+2*at,end-at,fir(hL,lineL+at,N),fir(hR,lineR+at,N));
   else if(s_avx2&&end-at==8)firBlock(hL,hR,lineL+at,lineR+at,N,data+2*at,8);
   else for(int i=at;i<end;i++){data[2*i]=fir(hL,lineL+i,N);data[2*i+1]=fir(hR,lineR+i,N);}
  }
  if(moved){cp(tL,hL,N);cp(tR,hR,N);}
  cp(line+n,pIn,past);cp(lineL+n,pL,N-1);cp(lineR+n,pR,N-1);
  if(side){
   for(int i=0;i<n;i++){data[2*i]+=sideL[i];data[2*i+1]-=sideR[i];}
   cp(sideLine+n,pS,past);
  }else std::fill(pS,pS+past,0.f);
  return true;
 }
};
static inline float expf64(float x){return (float)std::exp((double)x);}
static inline float logf64(float x){return (float)std::log((double)x);}
static inline float loglerp(float a,float b,float t){float la=logf64(a),lb=logf64(b);return expf64(la+(lb-la)*std::min(1.f,std::max(0.f,t)));}
struct Params {
 int rate,flags,airId,entries,earId,taps,past;
 float gain,cutoff,airDist,airBypass,dipDb,dipHz,x,y,z,amount,delayL,delayR;
 const float* airTaps;
 const uint8_t* airCounts;
 const float* hL;const float* hR;const float* sinc;bool zeroSinc=false;
 float top=1.f;
};
enum { Hrtf=1,Stereo=2,Snap=4,Active=8,Callback=16 };
// The muffling filter: two first-order high shelves in a row. Each keeps a one-pole
// low-pass (l) and puts out l + d * (in - l). SpectralPaths.ShelvesFor is the same.
struct Shelves { float a1=1.f,a2=1.f,d1=1.f,d2=1.f; };
// Fitted against Kurze-Anderson edge diffraction at 125 Hz - 16 kHz.
static const double ShelfLow=250.,ShelfHigh=2000.,MidHz=2000.,TopHz=16000.;
// One shelf's pole at one frequency: at depth g it passes A*g*g+B*g+C of the energy.
struct Pole {
 double A,B,C;
 Pole(double hz,double at,double rate){
  double a=1.-std::exp(-2.*3.14159265358979323846*hz/rate);
  double w=2.*3.14159265358979323846*std::min(at,rate*(at>8000.?.45:.49))/rate;
  double br=1.-(1.-a)*std::cos(w),bi=(1.-a)*std::sin(w),q=br*br+bi*bi,re=a*br/q,sq=a*a/q;
  A=1.-2.*re+sq;B=2.*(re-sq);C=sq;
 }
 double power(double g)const{return (A*g+B)*g+C;}
 double depth(double p)const{double g=(-B+std::sqrt(std::max(0.,B*B-4.*A*(C-p))))/(2.*A);return std::min(1.,std::max(0.,g));}
};
// cutoff stands for the energy kept at 2 kHz next to the lows (two one-pole stages at it),
// top is the energy kept at 16 kHz.
static Shelves shelvesFor(float cutoff,float top,int rate){
 Shelves f;if(cutoff>=20000.f&&top>=.999f)return f;
 double mid=1.;
 if(cutoff<20000.f){
  double K=2.*(1.-std::cos(2.*3.14159265358979323846*std::min(MidHz,rate*.49)/rate));
  double a=1.-std::exp(-2.*3.14159265358979323846*std::max(1.f,cutoff)*1.5538/rate),p=a*a/(a*a+(1.-a)*K);mid=p*p;
 }
 double d1=0.,d2=0.,scale=1.;
 const Pole one(ShelfLow,MidHz,rate),two(ShelfHigh,MidHz,rate);
 if(mid<=one.C*two.C){
  // Darker than full-depth shelves reach: both corners move down instead.
  double lo=0.,hi=1.;
  for(int i=0;i<30;i++){double m=(lo+hi)*.5;if(Pole(ShelfLow*m,MidHz,rate).C*Pole(ShelfHigh*m,MidHz,rate).C>mid)hi=m;else lo=m;}
  scale=(lo+hi)*.5;
 }else{
  const Pole oneTop(ShelfLow,TopHz,rate),twoTop(ShelfHigh,TopHz,rate);
  auto topAt=[&](double g){return oneTop.power(g)*twoTop.power(two.depth(mid/one.power(g)));};
  double lo=one.depth(mid),hi=one.depth(std::min(1.,mid/two.C));
  if(top>=topAt(lo))d1=lo;
  else if(top<=topAt(hi))d1=hi;
  else{for(int i=0;i<24;i++){double m=(lo+hi)*.5;if(topAt(m)>top)lo=m;else hi=m;}d1=(lo+hi)*.5;}
  d2=two.depth(mid/one.power(d1));
 }
 f.a1=(float)(1.-std::exp(-2.*3.14159265358979323846*ShelfLow*scale/rate));
 f.a2=(float)(1.-std::exp(-2.*3.14159265358979323846*ShelfHigh*scale/rate));
 f.d1=(float)d1;f.d2=(float)d2;return f;
}
int WireMonoStereoPrefix(const float*,int,bool,float,float,float,float,float,float,float&,float&,float&,float&,float*,float*);
static void filterMonoStereo(const float* data,int n,bool stereo,const Shelves& f,float g0,float g1,float& mono,float& mono2,float& side,float& side2,float* m,float* s){
 const float a1=f.a1,a2=f.a2,d1=f.d1,d2=f.d2;
 float inv=1.f/n,dg=g1-g0;
 // Virtual voices often submit exact zero PCM for thousands of blocks.
 // Within this fallback, skip a recurrence only after its next state
 // is bit-for-bit equal. The caller handles FTZ and inaudible tails.
 if(sameZeroPair(data,n)&&a1>=0.f&&a1<=1.f&&a2>=0.f&&a2<=1.f&&d1>=0.f&&d1<=1.f&&d2>=0.f&&d2<=1.f&&std::isfinite(g0)&&std::isfinite(g1)&&std::isfinite(dg)&&
    std::isfinite(mono)&&std::isfinite(mono2)&&(!stereo||(std::isfinite(side)&&std::isfinite(side2)))){
  float v=(data[0]+data[1])*.5f,w=(data[0]-data[1])*.5f;
  for(int i=0;i<n;i++){
   float pm=mono,pq=mono2,ps=side,pt=side2;
   mono+=a1*(v-mono);float y=mono+d1*(v-mono);mono2+=a2*(y-mono2);
   const float out=mono2+d2*(y-mono2);float sout=0.f;
   if(stereo){side+=a1*(w-side);float t=side+d1*(w-side);side2+=a2*(t-side2);sout=side2+d2*(t-side2);}
   if((i&31)==0&&sameBits(pm,mono)&&sameBits(pq,mono2)&&(!stereo||(sameBits(ps,side)&&sameBits(pt,side2)))){
    if(dg==0.f){
     float gainNow=g0+dg*0.f;
     std::fill(m+i,m+n,out*gainNow);if(stereo)std::fill(s+i,s+n,sout*gainNow);
    }else{
     for(;i<n;i++){float gainNow=g0+dg*(i*inv);m[i]=out*gainNow;if(stereo)s[i]=sout*gainNow;}
    }
    return;
   }
   float gainNow=g0+dg*(i*inv);m[i]=out*gainNow;if(stereo)s[i]=sout*gainNow;
  }
  return;
 }
 if(s_fma&&n>=16&&a1>=.005f&&a1<=1.f&&a2>=.005f&&a2<=1.f&&(_mm_getcsr()&_MM_ROUND_MASK)==_MM_ROUND_NEAREST){
  int i=WireMonoStereoPrefix(data,n,stereo,a1,a2,d1,d2,g0,g1,mono,mono2,side,side2,m,s);
  for(;i<n;i++){
   float gainNow=g0+dg*(i*inv),v=(data[i*2]+data[i*2+1])*.5f;
   mono+=a1*(v-mono);float y=mono+d1*(v-mono);mono2+=a2*(y-mono2);m[i]=(mono2+d2*(y-mono2))*gainNow;
   if(stereo){v=(data[i*2]-data[i*2+1])*.5f;side+=a1*(v-side);y=side+d1*(v-side);side2+=a2*(y-side2);s[i]=(side2+d2*(y-side2))*gainNow;}
  }
  return;
 }
 if(stereo){
   __m128 p=_mm_setr_ps(mono,side,0,0),q=_mm_setr_ps(mono2,side2,0,0);
   const __m128 aa=_mm_set1_ps(a1),bb=_mm_set1_ps(a2),dd=_mm_set1_ps(d1),ee=_mm_set1_ps(d2),half=_mm_set1_ps(.5f);
   for(int i=0;i<n;i++){
     __m128 lr=_mm_castsi128_ps(_mm_loadl_epi64((const __m128i*)(data+2*i)));
     __m128 rl=_mm_shuffle_ps(lr,lr,_MM_SHUFFLE(2,3,0,1));
     __m128 v=_mm_mul_ps(_mm_unpacklo_ps(_mm_add_ps(lr,rl),_mm_sub_ps(lr,rl)),half);
     p=_mm_add_ps(p,_mm_mul_ps(aa,_mm_sub_ps(v,p)));
     __m128 y=_mm_add_ps(p,_mm_mul_ps(dd,_mm_sub_ps(v,p)));
     q=_mm_add_ps(q,_mm_mul_ps(bb,_mm_sub_ps(y,q)));
     float gainNow=g0+dg*(i*inv);
     __m128 out=_mm_mul_ps(_mm_add_ps(q,_mm_mul_ps(ee,_mm_sub_ps(y,q))),_mm_set1_ps(gainNow));
     m[i]=_mm_cvtss_f32(out);s[i]=_mm_cvtss_f32(_mm_shuffle_ps(out,out,0x55));
   }
   mono=_mm_cvtss_f32(p);side=_mm_cvtss_f32(_mm_shuffle_ps(p,p,0x55));
   mono2=_mm_cvtss_f32(q);side2=_mm_cvtss_f32(_mm_shuffle_ps(q,q,0x55));
 }else{
   for(int i=0;i<n;i++){
     float gainNow=g0+dg*(i*inv),v=(data[2*i]+data[2*i+1])*.5f;
     mono+=a1*(v-mono);float y=mono+d1*(v-mono);mono2+=a2*(y-mono2);m[i]=(mono2+d2*(y-mono2))*gainNow;
   }
 }
}

struct Dsp {
 int maxN,maxPast,maxFrames;
 Ear ear;
 float state[173]={};
 float gain=1.f,cutoff=22000.f,top=1.f,airDist=-1.f,airX=0,dipDb=0,dipHz=350.f;
 bool primed=false,airOn=false,dipOn=false,snap=true;
 int airId=0,airGroups=4,dipRate=0;
 float mono=0,mono2=0,side=0,side2=0,glide=0;
 int glideFrames=0,glideRate=0;
 bool idle=false;
 int idleFrames=0;
 Params idleParams{};
 Shelves smooth;float smoothCutoff=-1.f,smoothTop=1.f;
 int smoothRate=0;
 unsigned smoothRound=0;
 bool idleMatches(const Params& p,int n)const{
  const auto& q=idleParams;
  return idle&&primed&&!snap&&!(p.flags&Snap)&&ear.initialized&&n==idleFrames&&
   p.rate==q.rate&&p.flags==q.flags&&p.airId==q.airId&&p.entries==q.entries&&
   p.earId==q.earId&&p.taps==q.taps&&p.past==q.past&&
   p.gain==q.gain&&p.cutoff==q.cutoff&&p.top==q.top&&p.airDist==q.airDist&&p.airBypass==q.airBypass&&
   p.dipDb==q.dipDb&&p.dipHz==q.dipHz&&p.x==q.x&&p.y==q.y&&p.z==q.z&&
   p.amount==q.amount&&p.delayL==q.delayL&&p.delayR==q.delayR&&p.zeroSinc==q.zeroSinc&&
   p.airTaps==q.airTaps&&p.airCounts==q.airCounts&&p.hL==q.hL&&p.hR==q.hR&&p.sinc==q.sinc;
 }
 bool idleOutput(const float* in,float* out,int n,int ch,const Params& p)const{
  if(ch!=2||!idleMatches(p,n)||(_mm_getcsr()&_MM_ROUND_MASK)!=_MM_ROUND_NEAREST||!zeroBits(in,n*2))return false;
  std::fill(out,out+n*2,0.f);return true;
 }
 std::vector<float> scratch;
 Dsp(int n,int p,int f):maxN(n),maxPast(p),maxFrames(f),ear(n,p,f),scratch(2*f){}
 Dsp(int n,int p,int f,std::vector<float>&& st,std::vector<float>&& es,std::vector<float>&& ds):
  maxN(n),maxPast(p),maxFrames(f),ear(n,p,f,std::move(st),std::move(es)),scratch(clearedStorage(std::move(ds),2*f)){}
 float Glide(int n,int rate){if(glideFrames!=n||glideRate!=rate){glideFrames=n;glideRate=rate;glide=1.f-expf64(-n/(.15f*rate));}return glide;}
 bool AirFilter(const Params& p,float g,bool restart){
  airDist=restart||airDist<0?p.airDist:airDist+(p.airDist-airDist)*g;
  if(!p.airTaps||airDist<=p.airBypass){airOn=false;airId=0;return false;}
  if(!airOn||restart){std::fill(state+32,state+152,0.f);airOn=true;}
  float x=std::min(airDist,1000.f)/2.f;
  if(airId==p.airId&&airX==x)return true;
  airId=p.airId;airX=x;int i=std::min((int)x,p.entries-2);float f=x-i;auto a=p.airTaps+i*16;
  for(int k=0;k<16;k++)state[16+15-k]=a[k]+(a[k+16]-a[k])*f;
  airGroups=std::max(p.airCounts[i],p.airCounts[i+1])/4;
  return true;
 }
 bool DipFilter(const Params& p,float g,bool restart){
  float prevDb=dipDb,prevHz=dipHz;bool was=dipOn;
  if(restart){dipDb=p.dipDb;dipHz=p.dipHz;}else{dipDb+=(p.dipDb-dipDb)*g;if(dipHz!=p.dipHz)dipHz=loglerp(dipHz,p.dipHz,g);}
  if(dipDb<.2f){dipOn=false;return false;}
  if(!dipOn||restart){std::fill(state+157,state+173,0.f);dipOn=true;}
  if(was&&dipRate==p.rate&&prevDb==dipDb&&prevHz==dipHz)return true;
  dipRate=p.rate;
  const float pi=3.14159265358979323846f;
  float A=(float)std::pow(10.0,(double)(-dipDb/40.f)),w=2.f*pi*std::min(dipHz,.45f*p.rate)/p.rate;
  float alpha=(float)std::sin((double)w)/(2.f*.7f),cos=(float)std::cos((double)w),a0=1.f+alpha/A;
  state[152]=(1.f+alpha*A)/a0;state[153]=-2.f*cos/a0;state[154]=(1.f-alpha*A)/a0;state[155]=-2.f*cos/a0;state[156]=(1.f-alpha/A)/a0;
  return true;
 }
 static void Dip(float* x,int stride,int n,const float* c,float* s){
  float b0=c[0],b1=c[1],b2=c[2],a1=c[3],a2=c[4],s1=s[0],s2=s[1];
  if(stride==1&&allBits(x,n,bits(x[0]))&&std::isfinite(x[0])&&std::isfinite(s1)&&std::isfinite(s2)){
   float v=x[0];
   for(int i=0;i<n;i++){
    float p1=s1,p2=s2,y=b0*v+s1;s1=b1*v-a1*y+s2;s2=b2*v-a2*y;
    if((i&31)==0&&sameBits(p1,s1)&&sameBits(p2,s2)&&std::isfinite(y)){std::fill(x+i,x+n,y);break;}
    x[i]=y;
   }
  }else for(int i=0,k=0;i<n;i++,k+=stride){float v=x[k],y=b0*v+s1;s1=b1*v-a1*y+s2;s2=b2*v-a2*y;x[k]=y;}
  s[0]=s1;s[1]=s2;
 }
 void Air(float* x,int stride,int n,const float* r,float* history,int groups){
  // The ear workspace is not live until the subsequent Ear::run.
  float* b=ear.scratch.data();cp(history,b,15);if(stride==1)cp(x,b+15,n);else for(int i=0;i<n;i++)b[15+i]=x[i*stride];
  __m128 r0=_mm_loadu_ps(r),r1=_mm_loadu_ps(r+4),r2=_mm_loadu_ps(r+8),r3=_mm_loadu_ps(r+12);
  bool constant=stride==1&&allBits(b,n+15,bits(b[0]))&&std::isfinite(b[0])&&finite(r,16);
  int i=0;
  if(!constant&&s_avx2&&stride==1&&n>=8){
   i=n&~7;WireFirContiguous(b+(16-4*std::max(1,std::min(4,groups))),x,r,i,groups);
  }
  for(;i<n;i++){
   const float* p=b+i;__m128 a;
   if(groups<=1)a=_mm_mul_ps(r3,_mm_loadu_ps(p+12));
   else if(groups==2)a=_mm_add_ps(_mm_mul_ps(r2,_mm_loadu_ps(p+8)),_mm_mul_ps(r3,_mm_loadu_ps(p+12)));
   else if(groups==3)a=_mm_add_ps(_mm_add_ps(_mm_mul_ps(r1,_mm_loadu_ps(p+4)),_mm_mul_ps(r2,_mm_loadu_ps(p+8))),_mm_mul_ps(r3,_mm_loadu_ps(p+12)));
   else a=_mm_add_ps(_mm_add_ps(_mm_add_ps(_mm_mul_ps(r0,_mm_loadu_ps(p)),_mm_mul_ps(r1,_mm_loadu_ps(p+4))),_mm_mul_ps(r2,_mm_loadu_ps(p+8))),_mm_mul_ps(r3,_mm_loadu_ps(p+12)));
   float v=sum4(a);if(constant){std::fill(x,x+n,v);break;}x[i*stride]=v;
  }
  cp(b+n,history,15);
 }
 void Smooth(const Params& p,float g,float& g0,float& g1,Shelves& shelves){
  g0=gain;g1=std::abs(p.gain-gain)<1e-4f?p.gain:gain+(p.gain-gain)*g;if(cutoff!=p.cutoff)cutoff=loglerp(cutoff,p.cutoff,g);gain=g1;
  if(top!=p.top)top=loglerp(std::max(1e-6f,top),std::max(1e-6f,p.top),g);
  unsigned round=_mm_getcsr()&_MM_ROUND_MASK;
  if(smoothRate!=p.rate||smoothCutoff!=cutoff||smoothTop!=top||smoothRound!=round){
   smoothRate=p.rate;smoothCutoff=cutoff;smoothTop=top;smoothRound=round;
   smooth=shelvesFor(cutoff,top,p.rate);
  }
  shelves=smooth;
 }
 bool run(float* data,int n,int ch,const Params& p){
  if(!data||n<=0||n>maxFrames||ch<=0||ch>8||p.rate<=0)return false;
  if((p.flags&Active)==0)return true;
  // Perceptually lossless: single-precision subnormals are below -758 dBFS.
  // Limit FTZ/DAZ to our own sample processor; never change Unity's FP mode.
  #if defined(__aarch64__)
  WireDenormalScope denormals;
  #else
  struct DenormalScope {
   unsigned saved;
   DenormalScope():saved(_mm_getcsr()){if((saved&0x8040)!=0x8040)_mm_setcsr(saved|0x8040);}
   ~DenormalScope(){_mm_setcsr(saved);}
  } denormals;
  #endif
  if(p.flags&Snap)snap=true;
  idle=false;
  float oldTop=top,oldGain=gain,oldCutoff=cutoff,oldAir=airDist,oldDip=dipDb,oldHz=dipHz;
  if((p.flags&Callback)&&gain<1e-4f&&p.gain<1e-4f){std::fill(data,data+n*ch,0.f);gain=p.gain;std::fill(state,state+16,0.f);primed=false;return true;}
  bool restart=snap;
  if(snap){snap=false;gain=p.gain;cutoff=p.cutoff;top=p.top;std::fill(state,state+16,0.f);primed=false;}
  float g=Glide(n,p.rate),g0,g1;Shelves f;
  if((p.flags&Hrtf)&&ch==2){
   Smooth(p,g,g0,g1,f);
   if(!p.hL||!p.hR)return true;
   if(p.taps<8||p.taps%8||p.taps>maxN||p.past<15||p.past>maxPast)return false;
   if(ear.N!=p.taps||ear.past!=p.past){ear.N=p.taps;ear.past=p.past;ear.initialized=false;}
   bool start=!primed,stereo=(p.flags&Stereo)!=0;
   if(start){primed=true;mono=mono2=(data[0]+data[1])*.5f;side=side2=stereo?(data[0]-data[1])*.5f:0.f;}
   float *m=scratch.data(),*s=m+n;
   bool zero=n>=16&&(_mm_getcsr()&_MM_ROUND_MASK)==_MM_ROUND_NEAREST&&
      (bits(mono)&0x7fffffffu)<=bits(1e-20f)&&(bits(mono2)&0x7fffffffu)<=bits(1e-20f)&&
      (!stereo||((bits(side)&0x7fffffffu)<=bits(1e-20f)&&(bits(side2)&0x7fffffffu)<=bits(1e-20f)))&&
      f.a1>=0.f&&f.a1<=1.f&&f.a2>=0.f&&f.a2<=1.f&&f.d1>=0.f&&f.d1<=1.f&&f.d2>=0.f&&f.d2<=1.f&&g0>=1e-4f&&g1>=1e-4f&&g0<=16.f&&g1<=16.f&&
      std::isfinite(g1-g0)&&zeroBits(data,2*n);
   if(zero){
    mono=mono2=0.f;if(stereo)side=side2=0.f;
    // No PCM buffers are materialized until a stage actually needs them.
    // The coefficient updates still execute once, in the original order.
    auto materialize=[&](){std::fill(m,m+n,0.f);if(stereo)std::fill(s,s+n,0.f);zero=false;};
    if(AirFilter(p,g,start)){
     bool settled=tinyHistory(state+32,stereo?30:15)&&boundedTaps(state+16,16);
     if(settled)std::fill(state+32,state+32+(stereo?30:15),0.f);
     if(!settled){materialize();Air(m,1,n,state+16,state+32,airGroups);if(stereo)Air(s,1,n,state+16,state+47,airGroups);}
    }
    if(DipFilter(p,g,start)){
     if(zero){
      // The actual peaking filter is stable. Keep the general path for
      // any unsupported/invalid coefficient set or residual audible tail.
      float a1=state[155],a2=state[156];
      bool stable=boundedTaps(state+152,5)&&std::abs(a2)<1.f&&1.f+a1+a2>1e-6f&&1.f-a1+a2>1e-6f;
      if(stable&&tinyHistory(state+157,stereo?4:2))
       std::fill(state+157,state+157+(stereo?4:2),0.f);
      else materialize();
     }
     if(!zero){Dip(m,1,n,state+152,state+157);if(stereo)Dip(s,1,n,state+152,state+159);}
    }
    if(zero){
     if(ear.advanceZero(data,n,p.x,p.y,p.z,p.amount,start,p.earId,p.hL,p.hR,p.delayL,p.delayR,p.sinc,p.zeroSinc,stereo)){
      // Only a fixed control state qualifies: never freeze a gain/filter
      // glide or a change in direction. Store the complete input key.
      idle=!(p.flags&Snap)&&sameBits(oldGain,gain)&&sameBits(oldCutoff,cutoff)&&sameBits(oldTop,top)&&
       sameBits(oldAir,airDist)&&sameBits(oldDip,dipDb)&&sameBits(oldHz,dipHz);
      if(idle){idleParams=p;idleFrames=n;}
      return true;
     }
     materialize();
    }
   }else{
    filterMonoStereo(data,n,stereo,f,g0,g1,mono,mono2,side,side2,m,s);
    if(AirFilter(p,g,start)){Air(m,1,n,state+16,state+32,airGroups);if(stereo)Air(s,1,n,state+16,state+47,airGroups);}
    if(DipFilter(p,g,start)){Dip(m,1,n,state+152,state+157);if(stereo)Dip(s,1,n,state+152,state+159);}
   }
   return ear.run(m,stereo?s:nullptr,data,n,p.x,p.y,p.z,p.amount,start,p.earId,p.hL,p.hR,p.delayL,p.delayR,p.sinc,p.zeroSinc);
  }
  bool air=AirFilter(p,g,restart),dip=DipFilter(p,g,restart);primed=false;
  if(!air&&!dip&&gain>=.999f&&p.gain>=.999f&&cutoff>=20000.f&&p.cutoff>=20000.f&&top>=.999f&&p.top>=.999f){for(int c=0;c<ch;c++)state[c]=state[c+8]=data[(n-1)*ch+c];return true;}
  Smooth(p,g,g0,g1,f);float inv=1.f/n,dg=g1-g0;
  for(int i=0,k=0;i<n;i++){float gainNow=g0+dg*i*inv;for(int c=0;c<ch;c++,k++){float x=data[k],l1=state[c]+=f.a1*(x-state[c]),y=l1+f.d1*(x-l1);float l2=state[c+8]+=f.a2*(y-state[c+8]);data[k]=(l2+f.d2*(y-l2))*gainNow;}}
  if(air)for(int c=0;c<ch;c++)Air(data+c,ch,n,state+16,state+32+c*15,airGroups);
  if(dip)for(int c=0;c<ch;c++)Dip(data+c,ch,n,state+152,state+157+2*c);
  return true;
 }
};
