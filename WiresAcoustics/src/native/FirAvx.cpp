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
