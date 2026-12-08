#include <immintrin.h>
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
void WireFirBlock8(const float* hL,const float* hR,const float* xL,const float* xR,int n,float* out,int frames){
 for(int i=0;i<frames;i+=8){
  __m256 l=outputs(hL,xL+i,n),r=outputs(hR,xR+i,n);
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
