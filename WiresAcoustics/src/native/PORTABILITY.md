# Native DSP portability (0.10.4)

The same DSP and ownership registry are compiled on all supported platforms.
Windows retains the validated engine hooks and the 0.10.3 native DLL.
Linux x64 and macOS x64/ARM64 use the native core through the managed callback.
Windows uses SRWLOCK; Unix uses std::mutex. Unix timing uses 100 ns units.
ARM64 uses paired NEON vectors with the same lane ordering, explicit FMA,
coefficient interpolation and 64-tap convolution. The FPCR/FPSR state is
restored after the scoped denormal handling. No Windows engine offsets are
used on Unix. Original managed DSP is retained if loading/ABI validation fails.

## Builds

BuildPortable.ps1 takes a checksum-verified Zig executable, SourceDir and
OutputDir. Zig 0.15.2 targets glibc 2.17 on Linux x64 and macOS 10.15 x64 /
11.0 ARM64. It strips unused symbols, sets library identity, and combines
the two Mach-O slices into a universal dylib. Copy the two resulting
WireNativeBinding-linux-x64.so and WireNativeBinding-macos.dylib to src.
Windows BuildNative.cmd is unchanged. The managed Release build embeds all
three resources; missing portable libraries fail the build.

Alternatively build natively with CMake, one CPU architecture per build.
Set WIRE_BUILD_PROBE=ON to build VerifyPortable; run it with the absolute
path to the target native library. For macOS, combine separate x64 and ARM64
dylibs with lipo -create when building on Apple hardware.

## Deterministic native probe

99 voices, 48 blocks, 1024 frames, five modes: continuous, mixed, burst,
mixed channels/enable transitions, plain (non-HRTF). Synthetic deterministic
inputs and HRTF/air tables exercise the same algorithms, not recorded game
audio. Also verifies meter/timing, 10,000 sequential owner reuses and live
readers during concurrent registry churn. Prints a hash of every output
sample per mode and optionally writes every 8191st sample to an f32 file.
Compare on like SIMD paths (do not compare an old SSE CPU to FMA).

| Mode | AVX2/FMA reference | SSE2 reference |
| --- | --- | --- |
| 0 | 49d8262d586dae30 | c67d2a1b30032058 |
| 1 | fba72a1cf9cd2b70 | d3fe58b9ae61617c |
| 2 | 935f82cb977bdcd9 | 73f91d903322b4af |
| 3 | c9596f45feff33a3 | c88b377684a78722 |
| 4 | 4d29db790f6e91a7 | 4d29db790f6e91a7 |

Expected total: 52,346,880 samples. Windows MSVC and native Linux Clang
builds match these hashes for both AVX2/FMA and forced SSE2. Sparse sample
SHA256: FMA D0F15D0C03ED1B90BE77A8CA3E9E2BF5B79C1F8433911C77AAE6BF7581FABCA5,
SSE2 A6CBD8883CC168722B98C5CEAB1DF3CA90103BDA0E89B5E91104A0242C5DBC93.
Actual Linux release artifact was cross-compiled and its ELF exports and
dependencies inspected; the native Linux probe used a separately compiled
copy of the same core source. macOS both slices compile and export the
24 managed ABI symbols, but macOS execution and actual Unity/Linux/macOS
integration are not yet verified. A runtime test on each target is required
before claiming full parity. Windows Mono bridge tested both P/Invoke and
the Unix delegate ABI with a test-only Win32 loader substitution. No game
settings or game launch involved in offline tests.

