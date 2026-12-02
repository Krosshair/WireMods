## 0.2.0
- Added: a Sharpening slider in the graphics settings, for every upscaler (AMD's RCAS on the upscaled picture, before bloom and the rest of the post-processing at 100% render scale). It replaces the FSR sharpness setting, and your FSR value carries over.

## 0.1.4
- Improved: at 100% render scale (DLAA and the like) the upscaler now works on the scene before bloom, depth of field, tonemapping and grain, where upscalers expect it, instead of on the finished picture. Less shimmer and temporal blur.

## 0.1.3
- Fixed: the mod reported itself as 0.1.0 in the log and in config managers.
- Performance: the depth and motion textures are looked up by ID instead of by name every frame.

## 0.1.1
- Performance: below 100% render scale, the upscaled picture is no longer searched for in the whole scene every frame (once is enough).

## 0.1.0
- First release: NVIDIA DLSS, AMD FSR 3 and 4 and Intel XeSS in the game's graphics settings (the Smooth/Pixelated row), at the game's render scale, with DLSS model and FSR sharpness settings. Replaces Wire's DLSS.
