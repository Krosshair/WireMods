#pragma once
// ARM64 equivalents of the exact lane operations used by the shared DSP.
// Eight-output vectors consist of two independent four-output NEON lanes.
#include <arm_neon.h>
#include <cstdint>
using __m128=float32x4_t;
using __m128i=int32x4_t;
struct __m256 { __m128 lo,hi; };
struct __m256i { __m128i lo,hi; };
#define _MM_SHUFFLE(a,b,c,d) (((a)<<6)|((b)<<4)|((c)<<2)|(d))
#define _MM_ROUND_MASK 0x6000
#define _MM_ROUND_NEAREST 0
static inline unsigned _mm_getcsr(){
 uint64_t fpcr; asm volatile("mrs %0, fpcr":"=r"(fpcr));
 unsigned r=(fpcr>>22)&3; return ((r==1?2:r==2?1:r)<<13);
}
struct WireDenormalScope {
 uint64_t saved,status;
 WireDenormalScope(){asm volatile("mrs %0, fpcr":"=r"(saved));asm volatile("mrs %0, fpsr":"=r"(status));uint64_t v=saved|(1ull<<24);if(v!=saved)asm volatile("msr fpcr, %0"::"r"(v):"memory");}
 ~WireDenormalScope(){asm volatile("msr fpsr, %0"::"r"(status):"memory");asm volatile("msr fpcr, %0"::"r"(saved):"memory");}
};
static inline __m128 _mm_loadu_ps(const float* p){return vld1q_f32(p);}
static inline void _mm_storeu_ps(float* p,__m128 v){vst1q_f32(p,v);}
static inline __m128 _mm_set1_ps(float v){return vdupq_n_f32(v);}
static inline __m128 _mm_setzero_ps(){return vdupq_n_f32(0);}
static inline __m128 _mm_setr_ps(float a,float b,float c,float d){return (__m128){a,b,c,d};}
static inline __m128 _mm_add_ps(__m128 a,__m128 b){return vaddq_f32(a,b);}
static inline __m128 _mm_sub_ps(__m128 a,__m128 b){return vsubq_f32(a,b);}
static inline __m128 _mm_mul_ps(__m128 a,__m128 b){return vmulq_f32(a,b);}
static inline __m128 _mm_unpacklo_ps(__m128 a,__m128 b){return vzip1q_f32(a,b);}
static inline __m128 _mm_unpackhi_ps(__m128 a,__m128 b){return vzip2q_f32(a,b);}
static inline float _mm_cvtss_f32(__m128 a){return vgetq_lane_f32(a,0);}
template<int I> static inline __m128 wireShuffle(__m128 a,__m128 b){
 return __builtin_shufflevector(a,b,I&3,(I>>2)&3,4+((I>>4)&3),4+((I>>6)&3));
}
#define _mm_shuffle_ps(a,b,i) wireShuffle<i>(a,b)
static inline __m128i _mm_set1_epi32(int a){return vdupq_n_s32(a);}
static inline __m128i _mm_setzero_si128(){return vdupq_n_s32(0);}
static inline __m128i _mm_setr_epi32(int a,int b,int c,int d){return (__m128i){a,b,c,d};}
static inline __m128i _mm_loadu_si128(const __m128i* p){return vreinterpretq_s32_u8(vld1q_u8((const uint8_t*)p));}
static inline __m128i _mm_loadl_epi64(const __m128i* p){return vreinterpretq_s32_u8(vcombine_u8(vld1_u8((const uint8_t*)p),vdup_n_u8(0)));}
static inline __m128i _mm_and_si128(__m128i a,__m128i b){return vandq_s32(a,b);}
static inline __m128i _mm_or_si128(__m128i a,__m128i b){return vorrq_s32(a,b);}
static inline __m128i _mm_cmpeq_epi32(__m128i a,__m128i b){return vreinterpretq_s32_u32(vceqq_s32(a,b));}
static inline __m128i _mm_cmpgt_epi32(__m128i a,__m128i b){return vreinterpretq_s32_u32(vcgtq_s32(a,b));}
static inline __m128i _mm_add_epi32(__m128i a,__m128i b){return vaddq_s32(a,b);}
static inline __m128 _mm_cvtepi32_ps(__m128i a){return vcvtq_f32_s32(a);}
static inline __m128 _mm_castsi128_ps(__m128i a){return vreinterpretq_f32_s32(a);}
static inline int _mm_movemask_epi8(__m128i a){
 const uint8x16_t w={1,2,4,8,16,32,64,128,1,2,4,8,16,32,64,128};
 auto x=vandq_u8(vreinterpretq_u8_s32(a),vdupq_n_u8(128));
 x=vandq_u8(vcgtq_u8(x,vdupq_n_u8(0)),w);
 return vaddv_u8(vget_low_u8(x))|(int(vaddv_u8(vget_high_u8(x)))<<8);
}
static inline __m256 _mm256_setzero_ps(){return {_mm_setzero_ps(),_mm_setzero_ps()};}
static inline __m256 _mm256_set1_ps(float a){return {_mm_set1_ps(a),_mm_set1_ps(a)};}
static inline __m256 _mm256_setr_ps(float a,float b,float c,float d,float e,float f,float g,float h){return {_mm_setr_ps(a,b,c,d),_mm_setr_ps(e,f,g,h)};}
static inline __m256 _mm256_loadu_ps(const float* p){return {vld1q_f32(p),vld1q_f32(p+4)};}
static inline void _mm256_storeu_ps(float* p,__m256 a){vst1q_f32(p,a.lo);vst1q_f32(p+4,a.hi);}
static inline __m256 _mm256_broadcast_ss(const float* p){return _mm256_set1_ps(*p);}
static inline __m256 _mm256_add_ps(__m256 a,__m256 b){return {vaddq_f32(a.lo,b.lo),vaddq_f32(a.hi,b.hi)};}
static inline __m256 _mm256_sub_ps(__m256 a,__m256 b){return {vsubq_f32(a.lo,b.lo),vsubq_f32(a.hi,b.hi)};}
static inline __m256 _mm256_mul_ps(__m256 a,__m256 b){return {vmulq_f32(a.lo,b.lo),vmulq_f32(a.hi,b.hi)};}
static inline __m256 _mm256_fmadd_ps(__m256 a,__m256 b,__m256 c){return {vfmaq_f32(c.lo,a.lo,b.lo),vfmaq_f32(c.hi,a.hi,b.hi)};}
static inline __m128 wireMax(__m128 a,__m128 b){return vbslq_f32(vcgtq_f32(a,b),a,b);}
static inline __m256 _mm256_max_ps(__m256 a,__m256 b){return {wireMax(a.lo,b.lo),wireMax(a.hi,b.hi)};}
static inline __m256 _mm256_unpacklo_ps(__m256 a,__m256 b){return {vzip1q_f32(a.lo,b.lo),vzip1q_f32(a.hi,b.hi)};}
static inline __m256 _mm256_unpackhi_ps(__m256 a,__m256 b){return {vzip2q_f32(a.lo,b.lo),vzip2q_f32(a.hi,b.hi)};}
template<int I> static inline __m256 wirePermute2(__m256 a,__m256 b){
 static_assert(I==0x20||I==0x31,"unsupported lane selection");return I==0x20?__m256{a.lo,b.lo}:__m256{a.hi,b.hi};
}
#define _mm256_permute2f128_ps(a,b,i) wirePermute2<i>(a,b)
template<int I> static inline __m256 wirePermute(__m256 a){return {wireShuffle<I>(a.lo,a.lo),wireShuffle<I>(a.hi,a.hi)};}
#define _mm256_permute_ps(a,i) wirePermute<i>(a)
static inline __m256 _mm256_castps128_ps256(__m128 a){return {a,_mm_setzero_ps()};}
static inline __m128 _mm256_castps256_ps128(__m256 a){return a.lo;}
static inline __m128 _mm256_extractf128_ps(__m256 a,int i){return i?a.hi:a.lo;}
static inline __m256 _mm256_insertf128_ps(__m256 a,__m128 b,int i){if(i)a.hi=b;else a.lo=b;return a;}
static inline __m256i _mm256_castps_si256(__m256 a){return {vreinterpretq_s32_f32(a.lo),vreinterpretq_s32_f32(a.hi)};}
static inline __m256 _mm256_castsi256_ps(__m256i a){return {vreinterpretq_f32_s32(a.lo),vreinterpretq_f32_s32(a.hi)};}
template<int N> static inline __m256i wireShift(__m256i a){
 auto z=vdupq_n_u8(0);
 return {vreinterpretq_s32_u8(vextq_u8(z,vreinterpretq_u8_s32(a.lo),16-N)),vreinterpretq_s32_u8(vextq_u8(z,vreinterpretq_u8_s32(a.hi),16-N))};
}
#define _mm256_slli_si256(a,n) wireShift<n>(a)

