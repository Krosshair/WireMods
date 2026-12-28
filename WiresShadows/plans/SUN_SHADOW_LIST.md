# Plan: forest sun shadow overhead (shadow list region cut)

Status 2026-12-08: BUILT, staged in backup/SUN_REGION_20261208 (not installed). Built differently from the design below:
- The cut lives in the experimental sun selection (SunTiles, Instancing.Sun.SunView), not in Cull. Only the sun passes use it, so check B (probe, other lights) needs nothing; planes are set every frame, so check C needs no re-cull.
- Check A avoided: no shadow-distance bound (Unity fade params not provable from local source). Later step if wanted: capture them at AfterScreenspaceMask.
- Cascade 3 is selected too. Setting stays default OFF; the part benchmark tests it.
- Live 18:55 forest, old selection (c0-2): .17/.20/.32 -> .11/.145/.255 ms. Gain of the view cut and cascade 3 is unmeasured.
- Proof: fixture/region.js+log (39M points in rejected boxes, none reach the view); kernels and capture shader compile with fxc.

## Evidence (what is proven)
- Log: `backup/LIVE_CHECKPOINT_20261207_1855/live.log`, forest run, lines 1956-2216, `[sun gpu] ... measured cascade N`.
- Batching ON, every cascade processes about the same geometry: VS/frame 2.14M, 2.16M, 2.22M, 2.31M (IA 4.98M-5.44M).
- Batching off (Valheim's renderers, Unity culls per cascade): VS/frame c0 0.098M, c1 0.16M, c2 0.29M, c3 0.52M.
- Time ON about .17 / .20 / .32 / .35 ms (sum ~1.05); batching off .049 / .28 / .23 / .16 ms (sum ~.72). c0 alone wastes ~.12 ms.
- So the batched list is ~4x bigger than what Unity draws even into cascade 3, the widest one. Most of the list can never land in any cascade.
- Cause in code: `shaders/WirePieceCull.compute` `Cull`: `if (it.flags & 2) v |= 2;` for every casting part whose LOD band is in range. No view, shadow-distance or light test (header comment: "Shadows get every piece in LOD range"). Unity then draws each group's whole shadow list into all 4 cascades (`g.RpShadow.worldBounds` = whole group box, `Instancing.SetBounds`). `WireOffCascade` (`WireBatch.cginc`) collapses off-cascade parts per vertex, but only after vertex fetch and two buffer reads, for every vertex, in every cascade.
- The experimental per-cascade selection (default OFF) cut c0-c2 VS but saved only ~.05 ms per cascade, and c3 still gets the full list (`Instancing.Sun.cs` `SunRecordBefore`: `if(pass==3)return;`, comment "Fourth cascade generally retains almost the entire list"; the forest log contradicts that: 2.32M vs Unity's 0.52M).

## Fix: cut the shadow list to the region that can shadow anything seen
In `Cull`, set bit 2 only when the part's box, swept away from the sun, can reach a pixel that samples the sun shadow map:
1. Receiver region = main camera frustum, far side bounded by where sun shadows still apply (see check A).
2. For each frustum plane with inward normal n: if `dot(n, -sunDir) <= 0` (sweeping moves the box away from or parallel to the plane) and the box is fully outside the plane by more than the margin, the part is out. Planes with `dot(n, -sunDir) > 0` never reject. This is conservative: it never drops a part whose sweep reaches the region.
3. Margin = cascade-3 filter footprint in world units (PCF kernel radius in texels x cascade-3 texel size) + Unity's normal bias offset. Derive both from `QualitySettings.shadowDistance`, shadow resolution and Unity's built-in shadow sampling code, not by feel.

### Checks before it counts as lossless
- A. Far bound. Sun shadow on receivers is faded by `UnityComputeShadowFadeDistance` / `UnityComputeShadowFade` (`WireToonDeferredShading.shader` line ~116/171, and Unity's screenspace shadow collect). Read Unity 2022 built-in shader source for `unity_ShadowFadeCenterAndType` and `_LightShadowData.zw` and prove the distance past which fade = 1 (no shadow). If not provable, use the camera far plane (safe, saves less: then only the side/near planes cut).
- B. Other users of the shadow list must keep their geometry:
  - Reflection probe: `Instancing.ProbeDraw` (Instancing.cs ~2565) draws `FirstShadow` as the "everything around" list. It must keep the uncut list: give casting groups a separate sun span (new vis bit 4), or point the probe at a list that keeps today's rule. Cost: one more span per casting group (memory, compact work).
  - Unity-shadowed point/spot lights: `RenderMeshIndirect` with ShadowsOnly is drawn into every Unity shadow map, not only the sun's (deferred shader reads Unity cube maps through `WireUnityCube`). The region must also include the range sphere of each light Unity renders shadows for (box-sphere test per such light), or those lights use the uncut list.
  - Experimental selection (`SunInit`/`SunTiles`, `_WireSunSource` = `s_listBuf`) reads the same span; keep it consistent.
  - Point light cached maps use `FaceCull` from `_WireItems`, not this list (verify again before building).
- C. Re-cull trigger. `Instancing.Frame` re-culls only when view/projection, HiZ or fades change. The sun turns every frame: `EnvMan.cs:840`, 360 degrees per `m_dayLengthSec` = 1200 s, i.e. 0.3 deg/s, and its position follows the camera (line 848). Either pass sun direction into the change test (re-cull every frame; GPU cull is ~.022 ms, CPU submit small) or derive an angular slack from that rate and widen the sweep by it so a re-cull is needed only every N frames. Measure CPU of a per-frame cull before choosing.

## Expected gain (estimate, labelled)
- Forest: the ~.33-.4 ms batching overhead is mostly this extra vertex work, so most of it should go; c0 should approach Unity's .05 ms. House: cascades also carry 2.4-3.2M VS each against Unity's 0.12-1.96M, so some gain there too. Not proven until his benchmark; not 1 ms alone.
- Makes the per-cascade selection cheaper too (smaller list to scan); re-measure it only after this lands.

## Build steps
1. Backup (Restore.cmd / RestoreSource.cmd) under `backup/SUN_REGION_<date>/`.
2. C#: per cull, send 6 camera planes (far replaced per check A), sun direction (`EnvMan.instance.m_dirLight.transform.forward`), margin, and the Unity-shadowed light spheres. Add sun direction to the cull change test (check C).
3. Compute: region test in `Cull` behind bit 2; probe keeps its list (check B).
4. Native fixture: old vs new shadow list over recorded forest/house layouts; assert every part that passes the old per-cascade `WireOffCascade` for any captured cascade VP is still in the new list (with the margin). That is the lossless proof.
5. Pending transaction: rebase on `backup/MOVING_DIRECT_DEPTH_20261207` (it touches different files, but the bundle build is shared: WirePieceCull.compute goes in the same Unity bundle build).
6. His test: house + forest benchmark; look at long evening shadows from trees behind/beside the camera while turning, shadows at the shadow-distance edge, reflections on water/metal, a Unity-shadowed point light.

## Draw the sun's geometry once (his idea, 2026-12-24; design, nothing built)
- In-game GPU cost of the sun shadow pass at Enngard (BepInEx\WiresShadows\master_20261209_*, four normal runs; 132419 ran at 8 fps, ignore): mod 1.08-1.77 ms, Valheim 2.97-5.35 ms. Older than SunSeen. The lab's 0.3-0.65 ms is too low: no terrain, few trees.
- Same runs: cloud shadows no measurable cost (within .04 ms), contact shadow trace .12-.28 ms.
- His rule: the shadows come from the geometry already rendered for the picture, not four more renders. The picture lacks casters off screen or hidden, and anything's thickness.
- Options for those: one map of everything, drawn once, or the GI grid (cells .25/.5/1/2 m, only with GI on).
- Forest, 12-07: cascades .17/.20/.32/.35 ms, so the widest alone is a third.
- 12-24 built and installed (BEFORE_SUNONCE_20261224): SunSeen marks a surface only in the cascade read there (SunBefore: the previous split sphere, centre on the camera axis at radius / corner tangent, checked in 56 views by proto Run.Spheres). Switch: Instancing.SunOnce. StableFit only.
- Lab, Enngard with Valheim's shader files (before 12-24 the lab's materials were all missing-shader pink and nothing batched, so older lab draw timings are invalid): shadow mask identical to noise in 12 views. Basement parts 754-1056 to 93-142, about .05-.2 ms saved. Outside parts 13-17k to 10-15k (each counted once: 5-6k), no time saved.
- 12-24 whole cost, same lab, frame ms with no sun shadows / one map / four maps: basement noon 3.88/4.54/4.76, evening 3.85/4.53/4.60; outside noon 5.05/5.31/6.01, evening 5.14/5.52/6.47. CPU outside 4.02/4.59/5.35 and 4.12/4.80/5.65. So a second to fourth map costs .7-.95 ms outside, mostly CPU per map. One map alone is much coarser near the camera; not built.
- 12-24 built and installed, one set of draws (BEFORE_SUNINSTANCED_20261224; his idea: instance what the shadows get): each cascade notes matrix, bias and atlas square (WireSunProjection, 28 words); after the last one SunAll lists part + cascade (top two bits) and CastDraws draws the whole atlas once, keyword WIRE_SUN_ALL, clip distances at the square's edges, depth offset 1, 1 (what Unity uses). Proven in a built player first (%LOCALAPPDATA%\Temp\WireSunOne): worst difference 7 of 255; a point light the same way: identical.
- Other lights Unity shadows (carried torch, lightning, gas flames, effects, all with Shadows off) get their own draws hung on the light. Sent the old way, Unity put them in the sun's maps too and a torch cost 1.1 ms more.
- 12-24 built and installed, point lights in one set too (BEFORE_MOVINGLIGHT_20261224; his rule: everything on instancing and indirect draws): each cube side notes its matrix, after PointlightNegativeZ LitAll picks part + side (top three bits), keyword WIRE_LIT_ALL, the vertex shader picks the slice (SV_RenderTargetArrayIndex). It replaced per-side lists that were made again every 1/8 range (.7 ms each).
- The editor ignores SetRenderTarget(CurrentActive, all slices) there: every side lands on the last one. A player does it right (WireSunOne: 0 pixels off Unity, one and two lamps, every threading mode). So LAB_LIT binds the sides one by one with the mod's own picks and draws: 10 torch views and a spot light within Unity's own noise. A second directional light: 550 of 5M pixels over 8, the same as the build before. The whole mod has not run in a player.
- 12-24 then localized (BEFORE_LITLOCAL_20261224, he asked): Instancing.Near counts each batch's parts per 8 m cell (add, remove, move: no search), a light draws only batches in the cells it reaches, recorded again when that set changes. Batches drawn: basement ~190 of 222, yard ~47. Cells of 4, 8, 16 m time the same. Lab ms, torch moving 7 m/s, before the six-side draw vs now: basement 6.06-6.18 vs 5.38-5.41, outside 6.15 vs 6.04-6.14, yard 5.93-6.03 vs 5.93-6.03. Shadows compared again: within Unity's noise.
- Before that, all batches for every light, torch standing still, lab ms (two runs each; timed in the editor, so all sides on one): basement 5.56 vs 6.10-6.15, outside 6.19-6.28 vs 6.12-6.14, yard 6.22-6.27 vs 6.06-6.09. Outdoors the fixed 222 draws are more than the few near the torch.
- Unity still draws ground, creatures and unbatched rocks into those maps (.05-.1 ms in the lab), so replacing its maps as well isn't worth it.
- Never bind _WireList, unity_IndirectDrawArgs or the command id as globals: they stay set and break every later RenderMeshIndirect. It looked faster because things were missing.
- Lab, new vs before, frame ms with sun shadows: outside noon 5.9 vs 6.2-6.4, low sun 6.1 vs 6.5-7.0, yard 6.0 vs 6.2-7.1; torch: basement 5.8-6.0 vs 6.1-6.2, outside 6.1 vs 6.2-6.5, yard 5.8 vs 6.3-7.1. Basement without a torch: 4.9-5.0 vs 4.8-5.0, low sun .1-.2 slower, main thread .3 faster. Main thread outside .6-.8 less. Shadow mask: at most about 1,200 of 5M pixels more than Unity against itself. The basement mask is all dark, so it proves little.

## One draw for everything solid (12-24, built and installed, BEFORE_CASTMERGE_20261224)
- His rule: everything that touches instanced objects goes through instancing and indirect draws, no more draws than needed. Empty draws (Enngard lab): view 43 of 262 have anything in the basement, 134 outside, 112 in the yard; sun 28, 122, 40 of 222. D3D11 has the CPU send them before the card knows. Skipping them all is worth .5-.9 ms. View direction on the CPU rules out almost none outside (256 of 262 in view); the rest is occlusion, known only to the card. Reading its answer back a few frames late: he rejected it (same frame or nothing).
- Instancing.Cast: solid piece-shader batches (least alpha of the texture >= cutoff, read once by TextureHoles) go into one DrawProceduralIndirect per vertex layout and cull mode; CastExpand cuts what SunAll/LitAll picked this frame into 64-triangle clusters. 120 of 222 sun draws gone, ~100 of ~190 for a torch in the basement.
- Merged draws can't share vertices between triangles: all 152 solid batches merged saves the same CPU but no time outside at low sun (1.6M triangles). Swept 4k/8k/16k/32k/all triangles x copies: 8k (CastTriangles) keeps 3/4 of the triangles in their own draws.
- Lab, before vs now, ms: basement 4.82-4.91 vs 4.57-4.63, outside 5.73-6.01 vs 5.37-5.61, yard 5.83-6.05 vs 5.29-5.41; torch basement 5.23-5.39 vs 5.21-5.25, outside 6.01-6.09 vs 5.50-5.53, yard 5.86-5.99 vs 5.82-5.84. CPU .2-.5 less. Shadows within Unity's noise.
- Left: the view's own 262 draws (materials matter there), the 70 casters with holes or other shaders; marble reflections list every piece and draw parts one by one (2-3.6 ms a listing); rain mask uses ~345 original renderers; reflection probe and spot lights draw all batches.
- On his pile, not started: Shadows' own CPU (~2 ms in his profiler; Valheim 3-4 before instancing, 2.5 with it).

## 12-24 evening: it never ran in his game, and merging is out
- `Shader.Find("Standard")` for the stand-in caster is null in Valheim, so SunPrepare failed once and Unity's draws stayed (his log: "[sun shadows] fallback"). Every build with this drawing before a1e56fb7 did that. Now a ShadowCaster pass of WireSunProjection.
- The lab now also runs as a standalone program (`. bld.sh; bld`, `playrun`), with Shader.Find returning nothing. All sun and torch views match Unity's there, six torch sides at once included.
- Standalone, frame ms, Unity's draws / ours apart / merged at 8k: basement 2.86/2.67/2.68, torch 3.44/2.94/3.02; outside 3.05/2.98/3.11, torch 3.26/3.04/3.28, sun 8 up 3.13/3.24/3.54; yard 3.01/2.87/2.97, torch 3.39/3.03/3.15. Main thread .2 ms more than Unity's, merging takes back .05-.1 of it.
- So merging (CastAll) is removed: slower or equal everywhere, only the editor made it look good. Code in _removed/merged_shadow_draws_20261224.
