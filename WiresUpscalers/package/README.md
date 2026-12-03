# Wire's Upscalers

**NVIDIA® DLSS, AMD FSR™ and Intel® XeSS in Valheim's graphics settings, plus NVIDIA® Reflex.**

![Wire's Upscalers](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresUpscalers/images/banner.jpg)

* **Better anti-aliasing than Valheim's TAA.** Sharper standing still, and it doesn't fall apart when you move.
* **Don't expect more FPS.** Valheim is CPU-bound, so rendering at a lower resolution won't help much unless your GPU is really old. Leave it at Native and enjoy the better picture.
* **NVIDIA Reflex** for lower input latency.
* **Works with RenoDX (HDR) and ReShade,** since DLSS and Reflex run on DirectX 11.
* **No extra menus.** It's all in Valheim's upscaling dropdown. Unlike… the other mod that adds upscaling, no dependencies and no bloated menus.

## Settings

All in Settings → Graphics:

![Settings](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresUpscalers/images/menu.jpg)

* **Upscaling method:** pick one, next to Smooth and Pixelated.
* **3D resolution limit:** Valheim's render scale. Keep it at Native, anything lower upscales.
* **DLSS model:** Transformer 2 (DLSS 4.5), Transformer (DLSS 4) or CNN (DLSS 3).
* **Sharpening:** AMD's RCAS, works with every upscaler. Off by default.
* **NVIDIA® Reflex:** Off, On or On + Boost, under vsync. Off by default.

## What runs where

You only see what your PC supports:

* **NVIDIA® DLSS:** NVIDIA RTX GPUs, DirectX 11 or 12.
* **AMD FSR™ 3:** DirectX 12 only (start Valheim with `-force-d3d12`).
* **AMD FSR™ 4:** DirectX 12 and an AMD Radeon RX 9000 GPU.
* **Intel® XeSS:** DirectX 12 on any GPU, or DirectX 11 on Intel Arc.
* **NVIDIA® Reflex:** NVIDIA GPUs whose driver supports it (GTX 900 and newer), DirectX 11.

FSR and XeSS are untested so far.

## Comparison

Valheim's TAA on the left, native DLAA on the right.

![DLAA and TAA](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresUpscalers/images/comparison.jpg)

Standing still, stairs zoomed in 3x. TAA leaves the edges jagged, DLAA doesn't. In motion the difference is a lot bigger. FSR and XeSS replace TAA the same way.

## Install

Use a mod manager, or put the whole folder in your plugins folder (not just the dll). If you have Wire's DLSS, remove it: this replaces it.

On first launch the mod copies one file, `WiresUpscalersNative.dll`, into `valheim_Data\Plugins\x86_64`: Unity only hands its graphics device to plugins from there. Nothing else outside the mod folder is touched. The upscaler DLLs are packed (`.packed`) to keep the download small and unpack into the mod folder on first start.

Client side only.

## Credits

NVIDIA, RTX and DLSS are trademarks of NVIDIA Corporation. AMD, FidelityFX and FSR are trademarks of Advanced Micro Devices, Inc. Intel and XeSS are trademarks of Intel Corporation. This mod is not affiliated with or endorsed by any of them.

Uses NVIDIA NVAPI for Reflex (MIT licence, `NVIDIA-NVAPI-LICENSE.txt`) and Google's brotli decoder to unpack (MIT licence, `BROTLI-LICENSE.txt`).

Includes NVIDIA DLSS (`nvngx_dlss.dll`), AMD FSR (`amd_fidelityfx_loader_dx12.dll`, `amd_fidelityfx_upscaler_dx12.dll`) and Intel XeSS (`libxess.dll`, `libxess_dx11.dll`), unmodified (packed losslessly, unpacked byte for byte), under their licences: `NVIDIA-DLSS-LICENSE.txt`, `AMD-FSR-LICENSE.txt`, `Intel-XeSS-LICENSE.txt` and `Intel-XeSS-third-party-programs.txt`.

Disclaimer: development is AI assisted. Not fully human or AI.

Donations: [ko-fi.com/krosshair](https://ko-fi.com/krosshair)

![Wire's Upscalers](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresUpscalers/images/footer.jpg)
