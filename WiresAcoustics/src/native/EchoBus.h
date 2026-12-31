// The surroundings' echo: each return is a delayed, filtered copy of the sound effects' mix, from its
// own side. The mod works the returns out (Echo.cs); this only plays them. No Valheim or Windows in it.
#include <atomic>
#include <algorithm>
#include <cmath>
#include <cstring>
#include <vector>
struct EchoTap{float delay,gain,low,high,pan;}; // seconds, amplitude, Hz, Hz, -1 left to 1 right
constexpr int EchoTaps=16;
// written by the game thread, read by the mixer's: odd while being written
static std::atomic<unsigned> echoVersion{0};
static EchoTap echoTaps[EchoTaps]{};
static void echoSet(const EchoTap* taps){
 echoVersion.fetch_add(1,std::memory_order_acq_rel);
 std::memcpy(echoTaps,taps,sizeof(echoTaps));
 echoVersion.fetch_add(1,std::memory_order_release);
}
struct EchoBus{
 static constexpr unsigned Size=1u<<18,Mask=Size-1; // 5.4 s at 48 kHz: hills half a kilometre off and more
 struct Return{int delay=0;float left=0,right=0,low=1,high=0,a=0,b=0;};
 std::vector<float> line;
 Return now[EchoTaps],next[EchoTaps];
 unsigned write=0,seen=0;int rate=0;bool changing=false,clear=true;
 void ready(){line.assign(Size,0.f);} // off the audio thread
 void stop(){if(!clear){std::fill(line.begin(),line.end(),0.f);for(Return& r:now)r=Return{};seen=0;clear=true;}}
 void take(int hz){
  unsigned v=echoVersion.load(std::memory_order_acquire);
  if((v==seen&&hz==rate)||(v&1))return;
  EchoTap t[EchoTaps];std::memcpy(t,echoTaps,sizeof(t));
  if(echoVersion.load(std::memory_order_acquire)!=v)return; // changed while copied: next block
  seen=v;rate=hz;changing=true;
  const float step=-6.2831853f/hz;
  for(int i=0;i<EchoTaps;i++){
   Return& r=next[i];
   float pan=std::min(1.f,std::max(-1.f,t[i].pan)),gain=std::max(0.f,t[i].gain);
   r.delay=(int)std::min((float)(Size-40000),std::max(0.f,t[i].delay*hz));
   r.left=gain*std::sqrt(1.f-pan);r.right=gain*std::sqrt(1.f+pan); // equal power, unity in the middle
   r.low=1.f-std::exp(step*std::max(20.f,t[i].low));
   r.high=t[i].high>0.f?1.f-std::exp(step*t[i].high):0.f;
   r.a=now[i].a;r.b=now[i].b;
  }
 }
 float sample(Return& r,unsigned at){
  float x=line[(at-(unsigned)r.delay)&Mask];
  r.a+=r.low*(x-r.a);
  float y=r.a-r.b;r.b+=r.high*y; // high = 0 leaves b at nothing: no low cut
  return y;
 }
 // in: the dry mix. The echoes of it, times scale, are added to out (which may be in itself).
 void run(const float* in,float* out,unsigned frames,int ch,int hz,float scale){
  if(line.empty()||frames>32768u)return;
  take(hz);clear=false;
  for(unsigned n=0;n<frames;n++)line[(write+n)&Mask]=ch>1?(in[n*ch]+in[n*ch+1])*.5f:in[n];
  for(int i=0;i<EchoTaps;i++){
   Return& r=now[i];
   bool silent=r.left==0.f&&r.right==0.f;
   if(!changing&&silent)continue;
   Return to=changing?next[i]:r;
   // a change is faded over the block, both read: a moved echo doesn't bend the pitch
   for(unsigned n=0;n<frames;n++){
    float y=silent?0.f:sample(r,write+n);
    float left=y*r.left,right=y*r.right;
    if(changing){
     float t=(n+1.f)/frames,z=sample(to,write+n);
     left+=(z*to.left-left)*t;right+=(z*to.right-right)*t;
    }
    left*=scale;right*=scale;
    if(ch>1){out[n*ch]+=left;out[n*ch+1]+=right;}else out[n]+=(left+right)*.5f;
   }
   if(changing)r=to;
  }
  changing=false;write=(write+frames)&Mask;
 }
};
