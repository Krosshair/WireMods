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
