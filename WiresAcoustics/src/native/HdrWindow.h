// Wwise-style window: loudest active source envelope, not summed bus level.
// 2:1 logical level ratio above -6 dBFS, exponential 80 ms release.
// Offline clip reference and vanilla radius define logical gain; heard PCM supplies the live envelope.
static thread_local float hdrVoicePeak=0.f;
static thread_local unsigned hdrVoiceCount=0;
static thread_local unsigned hdrCachedCount=0;
static void observeHdr(const float* samples,unsigned count,float scale=1.f,bool cached=false){
 const __m128 sign=_mm_set1_ps(-0.f);
 __m128 p=_mm_setzero_ps();unsigned i=0;
 for(;i+4<=count;i+=4)p=_mm_max_ps(p,_mm_andnot_ps(sign,_mm_loadu_ps(samples+i)));
 alignas(16) float v[4];_mm_store_ps(v,p);
 float peak=std::max(std::max(v[0],v[1]),std::max(v[2],v[3]));
 for(;i<count;i++)peak=std::max(peak,std::abs(samples[i]));
 if(std::isfinite(peak)){hdrVoicePeak=std::max(hdrVoicePeak,peak*scale);++hdrVoiceCount;if(cached)++hdrCachedCount;}
}
struct HdrWindow {
 double gain=1.,release=0.;
 int rate=0;
 static double target(float peak){
  constexpr double threshold=.5011872336272722;
  return peak>threshold?std::sqrt(threshold/peak):1.;
 }
 void run(const float* in,float* out,unsigned n,int ch,int hz,float peak){
  if(rate!=hz){rate=hz;gain=1.;release=1.-std::exp(-1000./(hz*80.));}
  const double wanted=target(peak);
  constexpr float makeup=1.20226443f;
  if(gain==1.&&wanted==1.){
   for(unsigned i=0;i<n*(unsigned)ch;i++)out[i]=in[i]*makeup;
   return;
  }
  // Attack at the current block, not a delayed lookahead buffer.
  gain=std::min(gain,wanted);
  for(unsigned i=0;i<n;i++){
   gain+= (wanted-gain)*release;
   if(wanted==1.&&gain>1.-1e-8)gain=1.;
   float g=(float)gain*makeup;
   for(int c=0;c<ch;c++)out[i*ch+c]=in[i*ch+c]*g;
  }
 }
};
