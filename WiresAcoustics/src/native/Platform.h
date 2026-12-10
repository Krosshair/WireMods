#pragma once
#include <cstdint>
#ifdef _WIN32
#define NOMINMAX
#include <windows.h>
struct WireCallbackLock { SRWLOCK value=SRWLOCK_INIT; void lock(){AcquireSRWLockExclusive(&value);} void unlock(){ReleaseSRWLockExclusive(&value);} };
static inline int64_t wireTicks(){LARGE_INTEGER q;QueryPerformanceCounter(&q);return q.QuadPart;}
#else
#include <mutex>
#include <chrono>
using WireCallbackLock=std::mutex;
// Native Unix diagnostics use 100 ns units; the managed bridge converts to Stopwatch.Frequency.
static inline int64_t wireTicks(){return std::chrono::duration_cast<std::chrono::nanoseconds>(std::chrono::steady_clock::now().time_since_epoch()).count()/100;}
#endif
