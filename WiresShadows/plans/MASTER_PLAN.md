# Wire's Shadows: master plan (optimization + VBAO + cloud shadows + contact shadow upgrades)

Written 2026-12-08 by Opus for execution by a later model. Read this whole file, then the linked plan for the step you do.
Detail plans: SUN_SHADOW_LIST.md (built, staged), VBAO.md, CLOUD_SHADOWS.md. Ledger and rejected ideas: ../workflow.md.

## Status 2026-12-09 (shipped in 0.8.0/0.8.1; the older status blocks below are history)
| Step | Result |
|---|---|
| A1 sun view cut | In the build, default on (proven identical in WireLive, N=200 and 700, Assets/Editor/WireSunViewCutTest.cs) |
| A2 default selection | Done: "Sun cascade selection" default on |
| A3, A4 | Rejected (see below) |
| A5 contact skip | In the build (mask floor in ContactShadows.cs, shader in the embedded bundle) |
| A6 idle overhead, A7 shared depth pyramid | Not done; no code-proven cause for A6, A7 is about .02-.05 ms |
| A8, A9 moving shadows, tiled lights | In the build; not re-ranked |
| B1 VBAO | Dropped for good (he wants Valheim's AO look); the "Bitmask ambient occlusion" line in old config files is an orphan |
| B2 cloud shadows | In the build, default on |
| B3a derived trace length | Not wanted: the map texel is about a centimetre, so it would shorten the reach to a few pixels |
| B3b writer ownership | Skipped: needs an R32_UINT target (about 4x memory, est. .05 ms on a 4090, .2 ms on a 1070) for a fix nobody saw; overlaps only near the sun's screen position |
| B3c point-light contact shadows | Not started, needs his go |
| B1b hybrid AO (prototype, WireLive 2026-12-09) | Structures (batched pieces, marked in G-buffer 2 alpha) get the bitmask, everything else keeps Valheim's GTAO. Distance from ray traced on structures .198 -> .137 (half size .133), foliage unchanged. Looks different from Valheim on 30-40% of structure pixels (his call: he likes it). Cost, RTX 4090, 3440x1440, occlusion pass only: GTAO half .09-.17 ms, bitmask 1x8 half .19-.23 ms, full .85 ms (lab shader, not the mip-optimised one). Needs: WirePiece writes alpha 0, one Amplify occlusion shader with both branches (GTAOReference.shader is the port), his bundle build. Files: plans/hybrid_ao_report.txt, hybrid_ao_cost.txt, hybrid_ao_sheet.jpg |
Open idea: contact reach as a fixed world length (a number he must give; close-up needs more than 188 samples, so a bigger kernel).
Release lesson: never embed or load a native binary (0.8.0 was held back by Thunderstore and Hexium for WireGpuProbe.dll). GPU per-pass timing is gone with it.

## Status 2026-12-08: track A, WireLive tests done
- Valheim/LightRework are Unity 6000.0.75f1 (not 2022.3); CGIncludes are local.
- A2: the cut already exists in the experimental selection. Open: whether that setting defaults on (his call).
- A3: REJECTED (WireLive WireSunFadeProbe/WireSunPastProbe). Deferred shadows end exactly at view depth = shadowDistance, but the screen mask still holds shadows past it, so readers that do not fade would change; the cut would only cover a thin band of cascade 3.
- A4: REJECTED. WireLive (Assets/Editor/WireSunMaskProbe.cs): forward opaque objects read the sun mask changed at AfterScreenspaceMask, so applying contact only in the deferred sun pass changes the picture. Same for B2: put clouds into the mask, not only the deferred pass.
- A5: BUILT, staged in backup/CONTACT_SKIP_20261208 (includes all of SUN_REGION). WireLive proof (WireContactSkipProof.cs, writer race made order independent): 45 views/suns/strengths, old vs new 0 differing pixels; about 60% of contact shadow texels were already map shadowed there. GPU saving unmeasured.
- A6: nothing worth a batch; forest .14 ms unexplained.

## Status: cloud shadows (B2) BUILT, staged
- backup/CLOUD_SHADOWS_20261208/Install.cmd (includes CONTACT_SKIP and SUN_REGION). Setting Look > Cloud shadows, default off.
- Valheim bundles are Unity 6000.0.85f2. Custom/Clouds math read from its DXBC: layers uv = (xz - _CloudOffset.xz*2500|1731)*_UVScale + refraction wobble, alpha = product*_Opacity, rain layer over it; _Speed unused. Dome = half ellipsoid from mesh bounds, follows the camera in xz.
- Applied in the deferred sun pass after the distance fade. Forward-drawn objects get no cloud shadow.
- WireLive: against the real shader on the real dome, 600 rays, mean difference .0029, worst .105 (low sun).
- Strength = the cloud opacity you see. Cost 3 texture reads per sunlit pixel, 5 in rain; unmeasured.

## Status: VBAO (B1) BUILT, not staged
- backup/VBAO_20261208: shader-candidate/{WireVBAO.shader, BuildWireLightBundle.cs (adds the new shader)}, source-candidate/{AmbientOcclusion.cs, Plugin.cs (on top of CLOUD_SHADOWS)}. Setting Look > "Bitmask ambient occlusion", default off. C# build passed.
- Replaces Amplify passes 18/22/26/30 only; same samples, fade, output. Thickness 2 m.
- Raw error vs ray traced AO (before blur/temporal): house .0674 vs Valheim .0764; thin posts .1483 vs .2037. Synthetic scenes, Valheim reference is a port of its disassembly; GPU cost unmeasured.
- Next: after CLOUD_SHADOWS is installed, write installer (new shader file: restore moves it to _removed) and stage into LightRework. Crease + overall radius not built.

## 0. Rules for whoever executes (all from CLAUDE.md / workflow.md, do not skip)
- Never start Valheim or Unity, never touch his settings or PlayerPrefs. He builds the Unity bundle (LightRework, Wire > Build Light Occlusion bundle) and runs installers with the game closed.
- Before every change: backup/<NAME>_<date>/ with source-before, shader-before, Gale.dll, Restore.cmd, RestoreSource.cmd, Install.cmd (copy to .new, then move). Copy the newest pending transaction's layout (backup/SUN_REGION_20261208) and REBASE on it: SUN_REGION is not installed yet, its candidates are the baseline for anything that touches the same files.
- Never overwrite the staged editor shaders in C:/Users/kajet/LightRework/Assets/Shaders with canonical shaders/ copies. Stage candidates there and in the transaction.
- Lossless for track A: same picture, LODs, fades, ray/sample counts, timing, readiness. Prove it (native D3D11 fixture, JS port of the math, or exact reasoning from Unity/Valheim source) and say what the proof does not cover.
- No numbers by feel. Every threshold/radius/length comes from Valheim source, prefabs, Unity source, the mod's math or a measurement; write where it came from in a code comment.
- No logs/debug views asked of him. No release, version, package or changelog-for-release work. Python is a Windows stub: use node for scripts. fxc for shader compile checks (see SUN_REGION/fixture for how).
- Track B items are features: each needs his go before building (he gave a general go for planning only). One feature per test build.
- He tests only when the batch credibly reaches >=1 ms (track A) or for a feature's visual test (track B). Do not ask for anything else.
- Replies minimal, no em dashes. Keep workflow.md and MOD_CONTEXT.md (<60 lines) current.

## 1. Where the time goes (evidence, backup/LIVE_CHECKPOINT_20261207_1855/live.log)
| Part (left out for a moment) | House | Forest |
|---|---|---|
| Whole mod vs Shadows off | saves 3.94 ms | costs .16 ms |
| Look (AO, contact, enhanced shading, weather light) | costs .61 | costs .16 |
| Moving shadows | costs .49 | none |
| Batching | saves 3.57 | none |
| Occlusion culling | saves .06 | costs .06 |
| Lights in one pass | costs .08 | none |
| Light shadows vs Valheim's | saves .63 | costs .14 (zero lights there) |
| Sun cascade selection (exp.) | saves .06 | saves .07 |
GPU scopes: house directional ~1.61 ms, forest ~1.13 ms vs .72 ms batching off; moving maps .363 ms; cull .022 ms.
Not yet measured live: AO, contact, tiled shade split (scopes are installed, no run since). Valheim AO settings (_GameMain.prefab): SampleCount Medium, PerPixelNormals GBuffer, Radius 3 fading to 50 over 20..120 m, PowerExponent 3, Thickness 0, half res (Downsample + FilterDownsample), CacheAware depth mips, blur r2 x1, temporal filter on.

## 2. Track A: lossless optimization, in execution order
Estimates are labelled guesses unless marked measured. Sum of guesses below is roughly .5-.9 ms forest, .4-.8 ms house: the 1 ms target is NOT proven. Say so when reporting; the next benchmark (with the installed CPU/GPU scopes) is what ranks the rest.

### A1. Sun view cut (DONE, staged): backup/SUN_REGION_20261208. Waits for his bundle build + test.

### A2. Sun cut for the default path, not only the experimental selection
- Today the view cut only applies with "Sun cascade selection (experimental)" on. The default path still draws the whole list in all 4 cascades (WireOffCascade collapse per vertex).
- If his A1 test is clean: propose making selection the default (his call, it is a setting default). If he keeps it off: move the same SunUnseen test into Cull (WirePieceCull.compute) behind a separate sun span bit, keeping the probe list and Unity-shadowed point lights on today's rule (SUN_SHADOW_LIST.md check B: Instancing.ProbeDraw draws FirstShadow; RenderMeshIndirect ShadowsOnly lands in every Unity shadow map). Planes come from Instancing.Sun.SunView already; sun direction must enter the re-cull test (check C) or Cull runs each frame (measured .022 ms, acceptable).
- Proof: reuse fixture/region.js (already covers the plane math); add a test that the probe/point-light lists are byte-identical to today's.
- Guess: forest .2-.35 ms, house .1-.3 ms (VS per cascade 2.2-3.2M vs Unity's .1-2M).

### A3. Sun far bound (check A)
- Capture Unity's real fade values at AfterScreenspaceMask (unity_ShadowFadeCenterAndType, _LightShadowData.zw) into the existing sun capture buffer (WireSunProjection.shader writes [17],[18] today: extend to 21) and add a far plane to SunView at the distance where fade reaches 1 (plus the margin). Needs Unity 2022.3 builtin_shaders (UnityShadowLibrary.cginc, UnityCG.cginc) downloaded from Unity's official archive into a scratch folder to confirm UnityComputeShadowFade; cite the version Valheim ships (check UnityPlayer.dll version in the game folder, read only).
- Guess: small in house, more on open ground (cascade 3 covers to 150 m).

### A4. One sun-mask pass instead of three (contact apply + clouds + mask)
- Today after Unity's screenspace shadow collect: contact Clear dispatch (full screen R8), contact trace, contact apply Blit (BlendOp Min into the mask, WireContactApply.shader). The mask is only read by the deferred sun pass (WireToonDeferredShading DIRECTIONAL path via UnityDeferredCalculateLightParams). Verify that no other reader exists (grep shaders for _ShadowMapTexture; forward objects in Valheim use their own sampling) before changing.
- Change: drop the apply Blit; the deferred sun pass reads _WireContactShadow directly and does atten = min(atten, lerp(1, contact, shadowStrength)), the exact apply math. Same for cloud transmittance later (B2): it lands in the same line, so clouds cost one sample, no pass.
- Contact Clear: remove by having early-out groups write 1... NOT lossless (CONTACT_WRITER_PROOF: overlapping writers; a late 1 could overwrite a shadow). Keep Clear unless done with a per-frame parity tag (R16_UINT: low 8 bits = the exact R8 value, bit 8 = frame parity; reader treats stale parity as 1). Only worth it if measured Clear cost > .02 ms.
- Proof: native fixture comparing old (blit min into mask, then read) vs new (read both, min) at 3440x1440: exact R8 quantization must match (the R8 RT stores round(v*255); do the min on the same quantized values).
- Guess: .03-.06 ms at 3440x1440 (one full-screen read+write blend removed).

### A5. Contact shadows skip what the map already shadows
- In EarlyOutPixel add: skip where the screenspace mask already holds full sun shadow. The mask is the active target at AfterScreenspaceMask; first check whether SetComputeTextureParam accepts BuiltinRenderTextureType.CurrentActive there (Unity docs). If the docs do not confirm it, or it can only be read through a copy, drop A5: a full-screen copy costs about what it saves.
- Lossless only for the final image: min(mask, contact) = mask where mask is already at full shadow (atten = 1 - shadowStrength). A line of 64 pixels stops only when all its pixels are skipped (existing group logic). Overlapping writers do not change the result where every writer's pixel is skipped.
- Guess: forest canopy and house interiors are mostly map-shadowed: up to .05-.1 ms of the contact trace. Needs the contact scope from the next benchmark to size.

### A6. Fixed per-frame overhead with nothing to do (forest: light shadows cost .14 ms with zero lights)
- Audit every per-frame entry for work done when nothing changed, by reading code (no logs): ShadowCache.MovingCasters LateUpdate (SearchRead, LightsTogether, LateUpdateWork: Reassign on turn/move, SeenRead, UpdateStandHandoffs, the characters loop), Update (fade loop), RunFrameCore (UploadDynPhysical, PrepareReceiverProjection, UploadLightPositions, TiledFrame, LitFrame, Occlusion.Frame, Instancing.Frame), ContactShadows.Frame (rebuilds its command buffer every frame: only the dispatch list depends on the sun's screen position; parameters could be set once and only changed values updated), AmbientOcclusion per-frame sets, Instancing.Rigid onPreCull for other cameras, ProbeDraw.
- Each must early-out when its inputs did not change (CLAUDE.md: no per-frame work unless needed). Record each finding with the code line and what proves it unchanged.
- Measure with the existing Timing parts in the next benchmark; until then, report only code-proven removals.
- Guess: up to .14 ms forest (the measured gap), less in house.

### A7. One depth pyramid for HiZ, AO and VBAO
- Occlusion.cs builds a quarter-res min/max RGFloat pyramid every other frame at AfterEverything. Amplify (CacheAware) builds an RFloat mip chain (passes 36/35) every frame BeforeLighting/BeforeReflections. VBAO needs the same mips.
- Read Amplify's occlusion shader (MIT, AmplifyOcclusion GitHub; must match Valheim's version: compare pass count/indices 32-36 with AmplifyOcclusionEffect.cs) for what passes 35/36 store. If it is a plain downsample of linear depth, build both pyramids in one compute dispatch chain at Amplify's event and let Occlusion read it (HiZ built from opaque depth before lighting: forward-opaque occluders drawn later are missing, so it culls less, never wrongly: conservative).
- Guess: .02-.05 ms. Do it together with B1 if he wants VBAO; alone it is micro.

### A8. Moving shadows (.49 ms house, .363 GPU): pending MOVING_DIRECT_DEPTH (in SUN_REGION install). After his benchmark, rank its CPU parts (Timing parts Late/Frame/moving) before touching more.

### A9. Lights in one pass: pending TILED_ZERO_LIGHT + TILED_SHADOW_PRODUCT (in SUN_REGION install). Nothing new planned until measured.

### Rejected, do not retry (workflow.md "Where to continue" 5 has the full list)
- Caching sun cascades across frames: the sun turns 0.3 deg/s and the camera moves, so maps change every frame; quantizing the sun changes timing. Not lossless.
- Shadow LOD reductions, fewer rays/samples, spatial group splitting, per-instance cascade masks, radix-4 prefix, depth tile guards, slab lists.

## 3. Track B: features (his go each, one per test build)
### B1. VBAO replaces Amplify's GTAO pass (VBAO.md)
New facts since that plan:
- Swap point: Amplify's static m_occlusionMat (shader "Hidden/Amplify Occlusion/Occlusion"), passes indexed num = SampleCount * PerPixelNormalSourceCount + PerPixelNormals (+16 with CacheAware); 32 combine, 33 motion intensity, 34 ..., 35/36 depth mips. The mod already swaps m_applyOcclusionMat the same way (AmbientOcclusion.Apply). Our shader must keep every pass index and output format; only the occlusion passes change.
- Reference math (authors' blog, cdrinmatane.github.io/posts/ssaovb-code, no license stated: reimplement from the paper, do not copy): 32 sectors; per sample front/back angle from deltaPos and deltaPos - V*thickness; map to [0,1] relative to the slice normal; bits = ceil((max-min)*32) set from floor(min*32); AO per slice = 1 - countbits/32, averaged; no falloff and no cosine weighting on that path.
- Valheim's Thickness is 0 and radius grows to 50 m far away: VBAO's thickness must be derived (plan step 4), and the far radius stays Valheim's.
- Crease + overall from one march (two channels) as planned. Optional: bent normal for the deferred ambient (later, separate go).
- Cost: same march as GTAO per the paper (+0.01-0.02 ms at 1080p). Not a speed-up; sell it as quality.

### B2. Cloud shadows (CLOUD_SHADOWS.md)
New facts:
- Reference mods: Ivvty ValheimVisuals (CloudShadows, Strength 0.7, off by default, through the sun shadows, limited to the sun shadow range ~300 m with its own raised distance, fades in rain) and Pumpkin ValheimVisualEnhanced (own XZ pattern with wind, not Valheim's clouds, attenuates direct light before fog, fades at night/low sun/rain/snow/under roofs). No license on either page: take no code, only the idea.
- Ours, better: Valheim's actual clouds (same texture, scroll _CloudOffset, opacity, rain blend) applied in the deferred sun pass (A4 line), so it also reaches past the shadow distance and costs one sample in a pass that already runs.
- Cloud plane: cloud_plane_upper_downside in _GameMain.prefab, local position y 60, scale 1200 x 1500 x 1200, material guid 72e084162db558d4686b6a7df175d957, has a MonoBehaviour (fileID 114424950403230607: find which script, probably camera-following). Parent transform 4767489182121086: trace its chain to know the world height.
- Blocker: Clouds.shader in the export is a stub. Extract the compiled Custom/Clouds from the game's asset files with an offline tool (AssetRipper or AssetStudio, run on a copy in scratch, never in his game folder) and read the DXBC disassembly for the UV math. If it cannot be read exactly: say "I don't know" and stop; do not approximate.
- Fade rules to derive, not pick: night (sun below horizon: sun pass is the moon then; check EnvMan for moon light), rain via the same _Rain value the clouds use; under roofs comes for free (the sun is already shadowed there).

### B3. Contact shadow upgrades
- B3a Derived trace length (replaces the picked 45 deg / 60-188 samples): with the captured cascade VP (WireSunProjection) the texel size of the cascade covering a pixel is known. Contact only needs to reach the distance the map cannot resolve: (filter footprint + normal bias) in world units, projected to screen. Trace length per frame = that distance for the nearest cascade, converted to samples. Likely shorter on high sun (cheaper) and exactly long enough at dusk. Visual change: his go, show before/after.
- B3b Writer ownership: overlapping writers disagree (CONTACT_WRITER_PROOF: 31698 pixels at 3440x1440). Deterministic fix: each pixel takes the min of all writers (InterlockedMin on R32_UINT) or the writer whose ray starts nearest. Visual decision: his.
- B3c Contact shadows from strong point lights (hearth, braziers, torches): Bend supports point lights (w != 0 projection). Dispatch per light only over the light's screen rect (range sphere), top N lights by screen coverage, N derived from a cost measurement. Feeds the tiled pass as a per-light screen mask (needs a slot in WireTiledLights). Big feature; cost per light must be measured in a native fixture first.
- B3d (A5) skip already-shadowed pixels: optimization, track A.

### B4. Later, only on request
- VBAO bent normal / directional ambient in WireToonDeferredShading.
- Screen-space indirect diffuse from the VBAO march (paper Sec. 4.3, ~1.2 ms at 1080p full res): expensive.

## 4. Suggested batches
1. Now: he builds the bundle and installs SUN_REGION (A1 + pending tiled/moving). Optional test with the part benchmark (GPU diagnostic on) gives the first AO/contact/tiled/CPU numbers that size A4-A7.
2. Track A batch: A2 (or selection default), A3, A4, A5, A6 in one transaction, each with its proof. Only then the next benchmark.
3. Track B, each on his go and alone: B2 clouds (smallest, uses the A4 line), B1 VBAO (+A7), B3a, B3b, B3c.
