# Plan: replace GTAO with VBAO (visibility bitmask AO)

Status 2026-12-08: first version rejected by him; rebuilt and staged, see workflow.md. Notes below are the old plan.
New facts (Amplify pass layout, authors' code post, Valheim AO settings) are in MASTER_PLAN.md B1.

## Source (verified)
"Screen Space Indirect Lighting with Visibility Bitmask", O. Therrien, Y. Levesque, G. Gilet, arXiv 2301.11376 (Jan 2023; The Visual Computer). Read from https://arxiv.org/html/2301.11376v2.
- Same per-slice horizon march as GTAO, but instead of two horizon angles each slice keeps a 32-bit mask (one bit per sector, centred on the projected normal). 128 bits cost ~5-10% more.
- Each depth sample gives a front angle and a back angle; the back angle comes from a constant thickness t (sample offset toward the viewer). Covered sectors are set in O(1): bits `(2^b - 1) << a`.
- AO per slice = 1 - countbits(mask)/32. Several separate occluders count correctly; light passes behind thin objects. GTAO without falloff = infinite thickness, which over-occludes thin things and gives halos (poles, fences: paper Fig. 3, 10).
- Also gives directional ambient (unoccluded sectors weight ambient samples) and screen-space indirect diffuse (GI) from the same march.
- Weak spots per the paper: leaks at depth discontinuities with fixed thickness (Fig. 5), banding with too few sectors/samples (jitter fixes), screen-space only. Per-pixel thickness is future work there.
- No reference code linked from the paper (authors extended Unity's GTAO). Public ports not checked yet.

## His claims checked
- Better quality, larger radius without halos, thin detail: supported by the paper.
- "Runs better": not per the paper. Table 1 (1080p, RTX 2080, sampling pass only): GTAO vs bitmask 0.49 vs 0.51 ms (8 samples), 0.75 vs 0.77 (12), 0.95 vs 0.97 (16), 1.12 vs 1.13 (r2/16). Same cost, ~0.01-0.02 ms more. Any saving would come from our own setup (e.g. fewer samples for the same quality), which needs measuring.
- "2 passes (creases + overall)" and "multiple layers": his design, not in the paper. Plan below does both in one march so the cost stays one pass.

## What we have now
- Valheim's AO = Amplify Occlusion (GTAO), `AmplifyOcclusionEffect`. The mod swaps only the apply shader (`src/AmbientOcclusion.cs`, `shaders/WireAO/WireAOApply.shader`: multi-bounce coloured by albedo) and holds the temporal directions fixed (shimmer on swaying foliage). Method, radius, strength and tint stay Valheim's.
- AO GPU cost: diagnostic scopes installed (AO compute/blur/combine, temporal/apply) but no live numbers yet. Get them from the next benchmark before sizing this.

## Design
1. Keep Amplify's pipeline (half/full res, blur, temporal filter, apply, settings); replace only its occlusion pass shader, the same way the apply shader is swapped. Least code, keeps Valheim's tint/strength/fade.
2. One march, one 32-bit mask, two outputs: crease AO from the sectors set by samples within the small radius, overall AO from the whole mask. Store both (two channels); apply mixes them (crease strength, overall strength). Same samples, so ~one pass of cost.
3. "Layers": the bitmask already handles multiple occluders along a slice. True thickness would need a second depth layer (back faces); the mod has none for the screen (WireShadowFrontBack is for light maps), and an extra scene depth pass is a big CPU/GPU cost. Start with constant thickness growing with distance (paper's option); propose a back-face layer only if he wants it after seeing it.
4. Thickness and radius: derive, not feel. Thickness from Valheim's thin geometry (fence posts, branches, beams widths from prefabs); radius from current Amplify settings first, then his pick.
5. Temporal: keep his fixed-direction fix; the paper jitters slices over frames, which brings back shimmer on swaying foliage. Test fixed vs jittered.
6. Later, separate step: screen-space indirect diffuse from the same march (paper Sec. 4.3, ~1.2 ms at 1080p for 8 samples full res, ~4x less at half res). Big cost; only on request.

## Steps
1. Read Amplify's occlusion shader and C# (Valheim's assembly / bundle) for its pass layout, inputs (depth, normals, half-res), outputs and the material to swap.
2. Look for a public VBAO/bitmask implementation (Shadertoy, GitHub) to cross-check the math; credit and license if used.
3. Native fixture at 3440x1440: Amplify GTAO pass vs VBAO pass, same sample count; GPU time and images side by side (house, forest, fence, tree trunk).
4. Config: AO method (GTAO / bitmask), crease and overall strength. His call on defaults.
5. Bundle build by him, then his visual test.

## Risks
- Leaks at depth edges, banding: from the paper; tune sector count/jitter.
- Fixed-direction temporal fix might show banding with the bitmask; check.
