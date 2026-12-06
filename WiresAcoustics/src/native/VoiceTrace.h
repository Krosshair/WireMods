// Per-source signal telemetry only; no waveform samples retained.
struct VoiceRecord {
 uint64_t qpc,token;
 uint32_t owner,source,frames,channels;
 float input,output,gain,cutoff;
 uint32_t result,reserved;
};
static_assert(sizeof(VoiceRecord)==56,"voice record layout");
constexpr uint64_t VoiceN=262144;
static TraceRing<VoiceRecord,VoiceN> voiceRing;
static auto& voiceWrite=voiceRing.count;
static void voiceRecord(const VoiceRecord& r){voiceRing.publish(r);}
static bool voiceRead(uint64_t q,VoiceRecord& r){return voiceRing.read(q,r);}
EXPORT void WireTraceSource(Entry* e,int source){
 if(e)e->sourceId.store(source,std::memory_order_relaxed);
}
EXPORT int WireSaveVoiceTrace(const wchar_t* path){
 if(!path)return 0;FILE* f=nullptr;if(_wfopen_s(&f,path,L"wb")||!f)return 0;
 LARGE_INTEGER hz;QueryPerformanceFrequency(&hz);
 const uint64_t header[]={0x3152545657ull,(uint64_t)hz.QuadPart,sizeof(VoiceRecord)};
 if(fwrite(header,sizeof header,1,f)!=1){fclose(f);return 0;}
 uint64_t end=voiceWrite.load(std::memory_order_acquire),first=end>VoiceN?end-VoiceN+1:1;
 int n=0;
 for(uint64_t q=first;q<=end;q++){VoiceRecord r{};if(!voiceRead(q,r))continue;if(fwrite(&r,sizeof r,1,f)!=1)break;++n;}
 return fclose(f)==0?n:0;
}
static void recordVoice(Entry* e,uint64_t t,unsigned n,int ch,float before,const float* out,bool ok){
 VoiceRecord r{};r.qpc=t;r.token=e->token;r.owner=(uint32_t)e->id;r.source=(uint32_t)e->sourceId.load(std::memory_order_relaxed);
 r.frames=n;r.channels=ch;r.input=before;r.output=ok?(float)(energy(out,(int)n*ch)/(n*ch)):0.f;
 r.gain=e->voice.observedGain.load(std::memory_order_relaxed);r.cutoff=e->voice.observedCutoff.load(std::memory_order_relaxed);r.result=ok?1:0;
 voiceRecord(r);
}
