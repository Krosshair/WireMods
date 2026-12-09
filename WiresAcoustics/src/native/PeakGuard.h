// Linked sample-peak protection, without lookahead or added latency.
// Below the knee it is unity gain, except during recovery from a peak.
// Separate from spatial DSP and the SFX bus's sustained-energy controller.
struct PeakGuard {
 double gain=1.,release=0.;
 int rate=0;unsigned hold=0,period=0,sinceRise=0,maxPeriod=0;bool strongBefore=false;
 void run(const float* in,float* out,unsigned n,int ch,int hz){
  constexpr float knee=.89f, ceiling=.98f, span=ceiling-knee;
  if(rate!=hz){rate=hz;gain=1.f;hold=period=0;maxPeriod=std::max(1u,(unsigned)((hz+39)/40));sinceRise=maxPeriod+1;strongBefore=false;release=1.f-std::exp(-1000.f/(hz*3.f));}
  unsigned first=0;
  if(gain==1.){
   unsigned k=0, len=n*(unsigned)ch;
   while(k<len&&std::abs(in[k])<=knee)++k;
   first=k/(unsigned)ch;
   if(first){sinceRise=std::min(maxPeriod+1,sinceRise+first);strongBefore=false;}
   if(first&&in!=out)memcpy(out,in,(size_t)first*ch*sizeof(float));
   if(first==n)return;
  }
  for(unsigned i=first;i<n;i++){
   float peak=0.f;
   for(int c=0;c<ch;c++)peak=std::max(peak,std::abs(in[i*ch+c]));
   double want=1.;
   if(peak>knee){
    float x=peak-knee;
    want=(knee+(x/(span+x))*span)/peak;
   }
   // A single transient keeps the original response. On successive
   // over-full-scale peaks, hold the gain for their measured period
   // instead of recovering within each bass half-cycle.
   bool strong=peak>1.f;
   if(strong&&!strongBefore){
    period=sinceRise<=maxPeriod?sinceRise:0;
    sinceRise=0;
   }
   strongBefore=strong;
   if(sinceRise<=maxPeriod)++sinceRise;
   if(strong&&period)hold=period;
   if(want<gain)gain=want;
   else if(!hold)gain=std::min(want,gain+(1.f-gain)*release);
   if(hold)--hold;
   if(want==1.&&gain>1.-1e-8)gain=1.f;
   for(int c=0;c<ch;c++)out[i*ch+c]=(float)(in[i*ch+c]*gain);
  }
 }
};
