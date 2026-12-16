#if defined(__aarch64__)
#include "NeonCompat.h"
#else
#include <immintrin.h>
#endif
// Eight consecutive outputs, same eight accumulator streams and reduction
// order as the scalar-output SSE kernel. No FMA or reassociation.
static inline __m256 outputs(const float* h,const float* x,int n){
 __m256 a0=_mm256_setzero_ps(),a1=a0,a2=a0,a3=a0,a4=a0,a5=a0,a6=a0,a7=a0;
 #define O(K) a##K=_mm256_add_ps(a##K,_mm256_mul_ps(_mm256_set1_ps(h[j+K]),_mm256_loadu_ps(x+j+K)));
 for(int j=0;j<n;j+=8){O(0) O(1) O(2) O(3) O(4) O(5) O(6) O(7)}
 #undef O
 __m256 b=_mm256_add_ps(_mm256_add_ps(a0,a4),_mm256_add_ps(a1,a5));
 b=_mm256_add_ps(b,_mm256_add_ps(a2,a6));return _mm256_add_ps(b,_mm256_add_ps(a3,a7));
}
static inline __m256 fixed64(const float* h,const float* x){
 __m256 a0=_mm256_setzero_ps(),a1=a0,a2=a0,a3=a0,a4=a0,a5=a0,a6=a0,a7=a0;
 #define O(J,K) a##K=_mm256_add_ps(a##K,_mm256_mul_ps(_mm256_set1_ps(h[J+K]),_mm256_loadu_ps(x+J+K)));
 #define R(J) O(J,0) O(J,1) O(J,2) O(J,3) O(J,4) O(J,5) O(J,6) O(J,7)
 R(0) R(8) R(16) R(24) R(32) R(40) R(48) R(56)
 #undef R
 #undef O
 __m256 b=_mm256_add_ps(_mm256_add_ps(a0,a4),_mm256_add_ps(a1,a5));
 b=_mm256_add_ps(b,_mm256_add_ps(a2,a6));return _mm256_add_ps(b,_mm256_add_ps(a3,a7));
}

void WireFirBlock8(const float* hL,const float* hR,const float* xL,const float* xR,int n,float* out,int frames){
 for(int i=0;i<frames;i+=8){
  __m256 l=n==64?fixed64(hL,xL+i):outputs(hL,xL+i,n),r=n==64?fixed64(hR,xR+i):outputs(hR,xR+i,n);
  __m256 lo=_mm256_unpacklo_ps(l,r),hi=_mm256_unpackhi_ps(l,r);
  _mm256_storeu_ps(out+2*i,_mm256_permute2f128_ps(lo,hi,0x20));
  _mm256_storeu_ps(out+2*i+8,_mm256_permute2f128_ps(lo,hi,0x31));
 }
}

#include <algorithm>
static inline void delayWeights(float f,const float* table,__m128& a,__m128& b){
 float p=f*128.f;int r=(int)p;if(r>=128)r=127;__m128 t=_mm_set1_ps(p-r);const float* w=table+r*8;
 a=_mm_loadu_ps(w);b=_mm_loadu_ps(w+4);
 a=_mm_add_ps(a,_mm_mul_ps(_mm_sub_ps(_mm_loadu_ps(w+8),a),t));
 b=_mm_add_ps(b,_mm_mul_ps(_mm_sub_ps(_mm_loadu_ps(w+12),b),t));
}
static inline float delaySum(__m128 v){float x[4];_mm_storeu_ps(x,v);return ((x[0]+x[1])+x[2])+x[3];}
// For slow changes, eight adjacent outputs often use the same integer
// delay and interpolation row. Keep the exact scalar reduction order.
// Row or integer crossings use the original per-output arithmetic.
static inline __m256 convolve(const float* q,const float* w,__m256 t){
 __m256 v[8];
 for(int j=0;j<8;j++){
  __m256 a=_mm256_set1_ps(w[j]),b=_mm256_set1_ps(w[j+8]);
  __m256 h=_mm256_add_ps(a,_mm256_mul_ps(_mm256_sub_ps(b,a),t));
  v[j]=_mm256_mul_ps(_mm256_loadu_ps(q+j),h);
 }
 __m256 s=_mm256_add_ps(v[0],v[4]);s=_mm256_add_ps(s,_mm256_add_ps(v[1],v[5]));
 s=_mm256_add_ps(s,_mm256_add_ps(v[2],v[6]));return _mm256_add_ps(s,_mm256_add_ps(v[3],v[7]));
}
void WireDelayMoving(const float* x,float* o,int n,float from,float to,const float* table){

 float step=(to-from)/n;
 int i=0;
 for(;i+8<=n;){
  float d0=from+step*(i+1),d7=from+step*(i+8);
  if(d0<0)d0=0;if(d7<0)d7=0;
  int whole=(int)d0,whole7=(int)d7;
  float p0=(1.f-(d0-whole))*128.f,p7=(1.f-(d7-whole7))*128.f;
  int row=std::min(127,(int)p0),row7=std::min(127,(int)p7);
  if(whole==whole7&&row==row7){
   __m256 d=_mm256_add_ps(_mm256_set1_ps(from),_mm256_mul_ps(_mm256_set1_ps(step),_mm256_setr_ps(float(i+1),float(i+2),float(i+3),float(i+4),float(i+5),float(i+6),float(i+7),float(i+8))));
   d=_mm256_max_ps(d,_mm256_setzero_ps());
   __m256 t=_mm256_sub_ps(_mm256_mul_ps(_mm256_sub_ps(_mm256_set1_ps(1.f),_mm256_sub_ps(d,_mm256_set1_ps(float(whole)))),_mm256_set1_ps(128.f)),_mm256_set1_ps(float(row)));
   _mm256_storeu_ps(o+i,convolve(x+i-3-whole-1-3,table+row*8,t));i+=8;
  }else{
   float d=d0;const float* q=x+i-3-whole-1;__m128 a,b;delayWeights(1.f-(d-whole),table,a,b);
   o[i]=delaySum(_mm_add_ps(_mm_mul_ps(_mm_loadu_ps(q-3),a),_mm_mul_ps(_mm_loadu_ps(q+1),b)));i++;
  }
 }
 for(;i<n;i++){float d=from+step*(i+1);if(d<0)d=0;int whole=(int)d;const float* q=x+i-3-whole-1;__m128 a,b;delayWeights(1.f-(d-whole),table,a,b);o[i]=delaySum(_mm_add_ps(_mm_mul_ps(_mm_loadu_ps(q-3),a),_mm_mul_ps(_mm_loadu_ps(q+1),b)));}
}

// Eight outputs in parallel, four accumulation streams, exactly the
// existing scalar-output grouping and reduction. No FMA/reassociation.
template<int Groups> static void contiguousFir(const float* x,float* out,const float* h,int n){
 constexpr int first=16-Groups*4;
 __m256 c[Groups*4];
 for(int j=0;j<Groups*4;j++)c[j]=_mm256_set1_ps(h[first+j]);
 for(int i=0;i<n;i+=8){
  __m256 a[4];
  for(int j=0;j<4;j++)a[j]=_mm256_mul_ps(c[j],_mm256_loadu_ps(x+i+j));
  for(int g=1;g<Groups;g++)
   for(int j=0;j<4;j++)a[j]=_mm256_add_ps(a[j],_mm256_mul_ps(c[g*4+j],_mm256_loadu_ps(x+i+g*4+j)));
  _mm256_storeu_ps(out+i,_mm256_add_ps(_mm256_add_ps(_mm256_add_ps(a[0],a[1]),a[2]),a[3]));
 }
}
void WireFirContiguous(const float* x,float* out,const float* h,int n,int groups){
 if(groups<=1)contiguousFir<1>(x,out,h,n);
 else if(groups==2)contiguousFir<2>(x,out,h,n);
 else if(groups==3)contiguousFir<3>(x,out,h,n);
 else contiguousFir<4>(x,out,h,n);
}

// Explicit fused operations; original grouping and 64 taps retained.
static inline __m256 outputsFma(const float* h,const float* x,int n){
 __m256 a0=_mm256_setzero_ps(),a1=a0,a2=a0,a3=a0,a4=a0,a5=a0,a6=a0,a7=a0;
 #define O(K) a##K=_mm256_fmadd_ps(_mm256_set1_ps(h[j+K]),_mm256_loadu_ps(x+j+K),a##K);
 for(int j=0;j<n;j+=8){O(0) O(1) O(2) O(3) O(4) O(5) O(6) O(7)}
 #undef O
 __m256 b=_mm256_add_ps(_mm256_add_ps(a0,a4),_mm256_add_ps(a1,a5));
 b=_mm256_add_ps(b,_mm256_add_ps(a2,a6));return _mm256_add_ps(b,_mm256_add_ps(a3,a7));
}
static inline __m256 fixed64Fma(const float* h,const float* x){
 __m256 a0=_mm256_setzero_ps(),a1=a0,a2=a0,a3=a0,a4=a0,a5=a0,a6=a0,a7=a0;
 #define O(J,K) a##K=_mm256_fmadd_ps(_mm256_set1_ps(h[J+K]),_mm256_loadu_ps(x+J+K),a##K);
 #define R(J) O(J,0) O(J,1) O(J,2) O(J,3) O(J,4) O(J,5) O(J,6) O(J,7)
 R(0) R(8) R(16) R(24) R(32) R(40) R(48) R(56)
 #undef R
 #undef O
 __m256 b=_mm256_add_ps(_mm256_add_ps(a0,a4),_mm256_add_ps(a1,a5));
 b=_mm256_add_ps(b,_mm256_add_ps(a2,a6));return _mm256_add_ps(b,_mm256_add_ps(a3,a7));
}

void WireFirBlock8Fma(const float* hL,const float* hR,const float* xL,const float* xR,int n,float* out,int frames){
 for(int i=0;i<frames;i+=8){
  __m256 l=n==64?fixed64Fma(hL,xL+i):outputsFma(hL,xL+i,n),r=n==64?fixed64Fma(hR,xR+i):outputsFma(hR,xR+i,n);
  __m256 lo=_mm256_unpacklo_ps(l,r),hi=_mm256_unpackhi_ps(l,r);
  _mm256_storeu_ps(out+2*i,_mm256_permute2f128_ps(lo,hi,0x20));
  _mm256_storeu_ps(out+2*i+8,_mm256_permute2f128_ps(lo,hi,0x31));
 }
}


// Four successive outputs in each 128-bit lane. Prefix expansion of
// y[i]=a*x[i]+(1-a)*y[i-1]. The second stage consumes the first shelf.
// No change to the transfer function, gain ramp, sample alignment or latency.
static inline __m256 prefix4(__m256 x,__m256 previous,__m256 a,__m256 b,__m256 b2,__m256 powers){
 __m256 v=_mm256_mul_ps(x,a);
 v=_mm256_fmadd_ps(b,_mm256_castsi256_ps(_mm256_slli_si256(_mm256_castps_si256(v),4)),v);
 v=_mm256_fmadd_ps(b2,_mm256_castsi256_ps(_mm256_slli_si256(_mm256_castps_si256(v),8)),v);
 return _mm256_fmadd_ps(powers,previous,v);
}
struct Pole { __m256 a,b,b2,powers; };
static inline Pole pole(float a){
 float b=1.f-a,b2=b*b,b3=b2*b,b4=b2*b2;__m128 pow=_mm_setr_ps(b,b2,b3,b4);
 return {_mm256_set1_ps(a),_mm256_set1_ps(b),_mm256_set1_ps(b2),_mm256_insertf128_ps(_mm256_castps128_ps256(pow),pow,1)};
}
int WireMonoStereoPrefix(const float* data,int n,bool stereo,float a1,float a2,float d1,float d2,float g0,float g1,
 float& mono,float& mono2,float& side,float& side2,float* m,float* s){
 int count=n&~3;float inv=1.f/n,dg=g1-g0;
 const Pole one=pole(a1),two=pole(a2);const __m256 dd=_mm256_set1_ps(d1),ee=_mm256_set1_ps(d2);
 __m256 p=_mm256_setr_ps(mono,mono,mono,mono,side,side,side,side),q=_mm256_setr_ps(mono2,mono2,mono2,mono2,side2,side2,side2,side2);
 const __m128 half=_mm_set1_ps(.5f),gbase=_mm_set1_ps(g0),delta=_mm_set1_ps(dg),iv=_mm_set1_ps(inv);
 __m128i idx=_mm_setr_epi32(0,1,2,3);
 for(int i=0;i<count;i+=4){
  __m128 v0=_mm_loadu_ps(data+i*2),v1=_mm_loadu_ps(data+i*2+4);
  __m128 l=_mm_shuffle_ps(v0,v1,_MM_SHUFFLE(2,0,2,0)),r=_mm_shuffle_ps(v0,v1,_MM_SHUFFLE(3,1,3,1));
  __m128 mid=_mm_mul_ps(_mm_add_ps(l,r),half);
  __m128 sd=stereo?_mm_mul_ps(_mm_sub_ps(l,r),half):_mm_setzero_ps();
  __m256 v=_mm256_insertf128_ps(_mm256_castps128_ps256(mid),sd,1);
  p=prefix4(v,p,one.a,one.b,one.b2,one.powers);
  __m256 y=_mm256_fmadd_ps(dd,_mm256_sub_ps(v,p),p);
  q=prefix4(y,q,two.a,two.b,two.b2,two.powers);
  __m256 out=_mm256_fmadd_ps(ee,_mm256_sub_ps(y,q),q);
  __m128 gain=_mm_add_ps(gbase,_mm_mul_ps(delta,_mm_mul_ps(_mm_cvtepi32_ps(idx),iv)));
  idx=_mm_add_epi32(idx,_mm_set1_epi32(4));
  _mm_storeu_ps(m+i,_mm_mul_ps(_mm256_castps256_ps128(out),gain));
  if(stereo)_mm_storeu_ps(s+i,_mm_mul_ps(_mm256_extractf128_ps(out,1),gain));
  p=_mm256_permute_ps(p,0xff);q=_mm256_permute_ps(q,0xff);
 }
 mono=_mm_cvtss_f32(_mm256_castps256_ps128(p));mono2=_mm_cvtss_f32(_mm256_castps256_ps128(q));
 if(stereo){side=_mm_cvtss_f32(_mm256_extractf128_ps(p,1));side2=_mm_cvtss_f32(_mm256_extractf128_ps(q,1));}
 return count;
}

// Reuse each broadcast coefficient for sixteen consecutive output samples.
// Four independent accumulators per vector avoid a long dependency chain.
static inline void fir16(const float* h,const float* x,__m256& lo,__m256& hi){
 __m256 a[4]={},b[4]={};
 for(int j=0;j<64;j+=4){
  #define P(K) {__m256 c=_mm256_broadcast_ss(h+j+K);a[K]=_mm256_fmadd_ps(c,_mm256_loadu_ps(x+j+K),a[K]);b[K]=_mm256_fmadd_ps(c,_mm256_loadu_ps(x+j+K+8),b[K]);}
  P(0) P(1) P(2) P(3)
  #undef P
 }
 lo=_mm256_add_ps(_mm256_add_ps(a[0],a[1]),_mm256_add_ps(a[2],a[3]));
 hi=_mm256_add_ps(_mm256_add_ps(b[0],b[1]),_mm256_add_ps(b[2],b[3]));
}
static inline void storeStereo8(float* out,__m256 l,__m256 r){
 __m256 lo=_mm256_unpacklo_ps(l,r),hi=_mm256_unpackhi_ps(l,r);
 _mm256_storeu_ps(out,_mm256_permute2f128_ps(lo,hi,0x20));
 _mm256_storeu_ps(out+8,_mm256_permute2f128_ps(lo,hi,0x31));
}
void WireFirWide(const float* hL,const float* hR,const float* xL,const float* xR,int n,float* out,int frames){
 int i=0;
 if(n==64)for(;i+16<=frames;i+=16){
  __m256 l0,l1,r0,r1;fir16(hL,xL+i,l0,l1);fir16(hR,xR+i,r0,r1);
  storeStereo8(out+2*i,l0,r0);storeStereo8(out+2*i+16,l1,r1);
 }
 if(i<frames)WireFirBlock8Fma(hL,hR,xL+i,xR+i,n,out+2*i,frames-i);
}
// Keep the exact existing eight-sample interpolation schedule, but
// update both coefficient arrays and convolve inside one AVX2 function.
void WireFirMoving(float* hL,float* hR,const float* sL,const float* sR,const float* xL,const float* xR,int n,float* out,int frames){
 for(int i=0;i<frames;i+=8){
  for(int j=0;j<n;j+=8){
   _mm256_storeu_ps(hL+j,_mm256_add_ps(_mm256_loadu_ps(hL+j),_mm256_loadu_ps(sL+j)));
   _mm256_storeu_ps(hR+j,_mm256_add_ps(_mm256_loadu_ps(hR+j),_mm256_loadu_ps(sR+j)));
  }
  __m256 l=n==64?fixed64Fma(hL,xL+i):outputsFma(hL,xL+i,n),r=n==64?fixed64Fma(hR,xR+i):outputsFma(hR,xR+i,n);
  storeStereo8(out+2*i,l,r);
 }
}

// Wider stationary FIR, coefficient reuse across eight output vectors.
static inline void fir64(const float* h,const float* x,__m256* v){
 __m256 a[8]={};
 for(int j=0;j<64;j++){
  __m256 c=_mm256_broadcast_ss(h+j);
  #define P(K) a[K]=_mm256_fmadd_ps(c,_mm256_loadu_ps(x+j+8*K),a[K]);
  P(0) P(1) P(2) P(3) P(4) P(5) P(6) P(7)
  #undef P
 }
 for(int k=0;k<8;k++)v[k]=a[k];
}
void WireFirWide64(const float* hL,const float* hR,const float* xL,const float* xR,int n,float* out,int frames){
 int i=0;
 if(n==64)for(;i+64<=frames;i+=64){
  __m256 l[8],r[8];fir64(hL,xL+i,l);fir64(hR,xR+i,r);
  for(int k=0;k<8;k++)storeStereo8(out+2*i+16*k,l[k],r[k]);
 }
 if(i<frames)WireFirWide(hL,hR,xL+i,xR+i,n,out+2*i,frames-i);
}

