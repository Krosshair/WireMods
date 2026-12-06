// Bounded diagnostics: never allocate or wait on the mixer thread.
template<class Record,uint64_t N> struct TraceRing {
 static_assert(sizeof(Record)%8==0,"packet alignment");
 static constexpr size_t Words=sizeof(Record)/8;
 static constexpr uint64_t Busy=UINT64_MAX;
 struct Slot {std::atomic<uint64_t> seq{0};std::atomic<uint64_t> data[Words]{};};
 std::atomic<Slot*> slots{nullptr};
 // Allocation is confined to the caller that turns diagnostics on.
 bool prepare(){
  if(slots.load(std::memory_order_acquire))return true;
  auto p=new(std::nothrow) Slot[N];
  if(!p)return false;
  Slot* expected=nullptr;
  if(!slots.compare_exchange_strong(expected,p,std::memory_order_release,std::memory_order_relaxed))delete[] p;
  return true;
 }
 ~TraceRing(){delete[] slots.load(std::memory_order_relaxed);}
 std::atomic<uint64_t> count{0};
 void publish(const Record& r){
  Slot* storage=slots.load(std::memory_order_acquire);if(!storage)return;
  uint64_t q=count.fetch_add(1,std::memory_order_relaxed)+1;
  auto& slot=storage[(q-1)%N];uint64_t before=slot.seq.load(std::memory_order_relaxed);
  // A preempted writer must never overwrite a later generation.
  if(before==Busy||before>=q||!slot.seq.compare_exchange_strong(before,Busy,std::memory_order_acq_rel))return;
  uint64_t bits[Words];memcpy(bits,&r,sizeof r);
  for(size_t i=0;i<Words;i++)slot.data[i].store(bits[i],std::memory_order_relaxed);
  slot.seq.store(q,std::memory_order_release);
 }
 bool read(uint64_t q,Record& r)const{
  Slot* storage=slots.load(std::memory_order_acquire);if(!q||!storage)return false;auto& slot=storage[(q-1)%N];
  if(slot.seq.load(std::memory_order_acquire)!=q)return false;
  uint64_t bits[Words];for(size_t i=0;i<Words;i++)bits[i]=slot.data[i].load(std::memory_order_relaxed);
  std::atomic_thread_fence(std::memory_order_acquire);
  if(slot.seq.load(std::memory_order_acquire)!=q)return false;
  memcpy(&r,bits,sizeof r);return true;
 }
};
