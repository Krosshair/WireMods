# Wire's Shadows: the plan (2026-12-24)
Built from our chats and what the changelog says is built; replaces the to-dos in MASTER_PLAN.md (that one is history).
One change per test build, each with a backup, its cost and a before/after. Everything instanced goes through instanced indirect draws, near things only, decided the same frame.

## 1. Slow frames (1% lows), averages along the way
1. DONE 12-24 (BEFORE_MARBLE_20261224). Marble reflections: the batches mark marble as they draw it, so no walking every piece (was a 2-3.6 ms spike each refresh), no extra draws or full-screen buffer. Lab: 156 parts, 9 views, nothing missed.
2. Walk through Enngard in the load lab, list what every slow frame was doing. Found 12-24, running at 7 m/s: garbage collection (2-5 ms each), GI redrawing the edge of its grid (CPU 1-2 ms; the graphics card's part is still there, frames of 9-10 ms where an ordinary one is 3), Unity's particle noise (rare). Not in the lab: saves, creatures, other mods; his capture of 12-24 shows single calls of 51 ms in Aldr, 41 in FarLands, 19 in ShadowCache.LateUpdate, 15 in VCP's spawn check.
   - DONE 12-24 (BEFORE_GIEDGE_20261224): the edge search looks only at 16 m patches near the strip, not at every object in the world; same grid cell for cell. GI's setting of its shaders makes no garbage any more. Lab: collections 9 -> 1 in 4,400 frames, slowest 1% about 1 ms less, CPU -.13 ms.
   - DONE 12-24 (BEFORE_GISPREAD_20261224): the graphics card's part. One ring moves a frame; a new strip is traced with its first ray set at once and the other three on the frames after (KeepOut keeps cached passes off rays not traced yet); lamps are worked out again only for the strip and 2 probes beside it (Edge, Own), not for whole chunks. Standalone, running: mean 3.7-3.95 -> 3.35-3.55 ms, 1 in 10 over 6.7-7.0 -> 4.5-4.9, slowest 1% 9.7-11.5 -> 7.7-9.1. Fully settled the light is the same within .14%.
   - Left in the slowest frames: drawing a strip's walls and floors into the grid (up to 2.6 ms in one frame) and its first rays.
3. DONE 12-24. Garbage: GARBAGE_AUDIT.md. Rows 1, 2, 4, 5, 9 and the GI part gone: lab, running, 28-31 -> 1.4 KB a frame. The moving-things check runs on one thread again: only the sides a thing falls on, arithmetic instead of trig (same answer in 6M random tries), as fast as the threads were and without their 3 ms stalls. Row 3 (GetLights) doesn't show in the lab. gc-max-time-slice stays 3. Smooth UI, Acoustics, Capes rows: small, own mods, not touched.
4. Loading by time instead of by number of objects, if step 2 shows it. Spreading the count over frames, spreading unloading and skipping idle looks are already in.
5. Wire's Aldr: its one 51 ms search for Wire's AI. Needs his go (own mod).

## 2. Shadows' own work, CPU and GPU
Time it in the standalone lab (playrun), not the editor: the editor makes draws look dearer than they are.
0. Our sun shadows, main thread .2 ms over Unity's (standalone, 12-24): it is the 222 draws, .85 us each. Tested one by one and not the cause: buffers, property block, number of properties (small shaders with the same pass, in _removed/small_shadow_shaders_20261224: no gain), switching materials, culling from the material, mesh data, lighting constants. A test shader reading all of those still costs half. At most .08 ms left there: stopped. Low sun outside: .05-.08 ms slower than Unity's, same draws.
1. Judge by the run: 228 m through Enngard at 7 m/s, things loading, 16 pieces placed and 16 broken by Valheim's own calls ($TEMP/rn.sh, LAB_RUN=1; his wish: standing still is no benchmark). All tables from before 12-24 night are void (Valheim's torches were off, gates swung forever, and the timer let the graphics card run dry). Mean frame / main thread / graphics card, ms: without the mod 2.13 / 1.84 / 1.68; older parts only (GI, Reflections, Caustics, Refraction off) 2.08-2.21 / 2.07-2.20 / 1.76; all on 4.14 / 4.13 / 2.78 (before depth first). 1 in 10 over: 3.36 / 2.45-2.68 / 6.29. Frames with a piece placed or broken: 4.07 without, 5.3 with, all on 7.0.
   - DONE 12-24 (BEFORE_MAINCPU_20261224): a light not due for its moving shadows isn't tested any more (same number of redraws): LateUpdate .20 -> .125 basement, .13 -> .08 yard. Stand-in for the cascades .032 -> .005. Basement main thread .945 -> .875.
   - Tested, not worth it: skipping the view's empty draws perfectly saves .01-.035 ms.
   - Main thread, timed in place 12-25 (86 lights): choose moving .006, gather .003, walls .001, send slots .015, tiled gather .020 ms a frame. Merging the light loops would save ~.01 ms: not done. Earlier per-job figures (.03-.06 each) were the method-patching clock. Every entry into the mod timed by stopwatch ($TEMP/g26.mjs, g27.mjs): .29 ms a frame, older parts, on the run. Batch drawing .071 (issuing 258 draws .04, doors/sort/bounds .028), moving shadows .082, streaming .048, tiled lights .030, sun .016, slot upload .016, contact .006. He wants even .01 ms savings. DONE 12-25 (BEFORE_SLOTS_20261225): light data compared number by number before building, .0144 -> .0106, identical over 18,000 frames (128 slots, .5 change a frame). Doors/sort/bounds step split 12-25 ($TEMP/g29.mjs): .019 ms without the world load (the .028 included it), registering new objects .005, every check under .004, 22 of 15,500 registrations were repeats. Then, his wish (tiny ones too), 12-25 BEFORE_TINY: group bounds from six floats (13x, 5.2 -> .40 ms for all 264 groups, .14 mm rounding), moved-door matrix compare by number (.08 -> .026 us), log pose in one read; ~.0024 ms a frame. Then the stutter ($TEMP/g31.mjs: frames over 8 ms): GI Fill in nearly all, RedrawNow 6.5-8 ms on breaks. 12-25 BEFORE_GIFILL: box tests by six floats, ground columns one zone lookup and kept per tile until the ground changes (63% reused, 0 differing), .225 -> .098 ms a fill. BEFORE_PASSES: UploadSlots reuses the tiled pass position (.0032 -> .0022), texture mip limit read once + one texture a frame. Walk distance in C# was 7x slower than Unity call: not taken. Loose-part sorting not built (saved list can go stale). Break redraw split 12-25 ($TEMP/g37.mjs): 1.7 ms a redraw, ~6 sides; execute 28%, walk 19% (213 entries a light, 25 kept), list rebuild 14% (lights that lost their slot and kept their map), gather 11%, cull 10%. BEFORE_BREAK: FacesFor/Outside without Mathf calls (76 -> 25 ns, 40 -> 33, 0 differing), reference compare in walk; ~.05 ms a break. Tighter side test would skip 2% of draws: not built (wavy parts at a side edge). BEFORE_LISTS (his idea, keep it in memory): a kept map keeps its list, valid while ReuseKept finds no change in reach; 0 differences in 60 reuses against a fresh search (parts in reach), searches in break redraws 6 -> 0 (4.7 -> .3 ms of list work over 29 breaks). BEFORE_KEPTEDIT (his idea): a change near a kept map edits its list and marks sides (EditKept), no more change log; forced test: kept = in-use against a whole rebuild, untouched kept 0 differences. CLOSED walltorch side: not the break. The ground (Custom/Heightmap) draws differently into a map when the camera is over ~90 m away (only _WorldSpaceCameraPos changed: 2223 px at 130 m, 0 at 3-90 m); mostly lower or missing by under 2 cm. Not fixed. Cheaper redraws, to make other sources' breaks instant too (his idea): DONE 12-25 fixed housings (BEFORE_HOUSINGBATCH) and stone walls' flattened shape (BEFORE_WALLBATCH, shadow-only batches keep their material when rippled) into face batches; break redraw 1.51 -> 1.20 ms CPU (stopwatch in the redraw). Same pixels but rounding (98.6% of differing under 0.1% depth; same build twice 0). Left: execute 0.47 ms (indirect draws ~66/side), flat batches .18, gather .17; doors, skinned stations, portal, terrain still one by one. Then: make other sources' breaks instant (now = own breaks and ground only).
   - Breaking a piece, 12-25 (BEFORE_BREAKPATCH_20261225): any broken piece now records its size, so only the patch is redrawn. Same pixels (46 sides compared), but CPU per side only .70 -> .64 ms: no single part of a side is dear. Sorting loose parts by side was timed and not built: the walk is .05 ms warm, .11 cold per light (the 650-part, .3 ms figures were one big light and the clocked run's own overhead), so at most ~.1 ms a break. Break frames stay ~2 ms over Valheim (8.4 against 6.2).
2. GPU (LAB_DEV, LAB_BACKLOG=60 so the card never waits for the processor, $TEMP/ab.sh). Whole frame without / before / now, older parts: basement 2.02 / 2.46 / 2.17, outside 1.76 / 2.05 / 1.99, yard 1.46 / 2.03 / 1.75.
   - DONE 12-24 (BEFORE_DEPTHFIRST_20261224): depth first. Batches aren't drawn nearest first, so hidden walls were shaded: the solid pieces' depth goes first (Instancing.Depth, WirePiece WIREDEPTH). Solid.cs proves per texture at world load that nothing is cut (70 of 92 materials); those skip the lookup in the sun and cached shadows too. Frozen frame with and without: 0 pixels differ.
   - Left over Valheim's: sun on screen +.1 (contact shadows, Valheim has none), sun map +.05-.1 (deciding costs .22 for .05 of drawing in the basement), yard surfaces. ClipMaterial (cached shadows of single models) could use Solid as well. Rocks have no depth pass yet.
   - Not a cost: moving shadows. .09 ms, the .5 seen before was the timer.
   - DONE 12-24 (BEFORE_WATERONLY_20261224): water passes run only while water really shows, counted on the GPU the same frame (WireWaterCopy.compute, Shows; indirect draws). Every zone has water under it, so it ran everywhere. Basement .25 -> .12, where water shows +0 to +.05.
   - After that: the water's rays, .88 ms outside with the lake in view, .27 yard (leaving dropped pixels early: no gain); SSR.
3. Trees and rocks aren't batched in the lab's full area (27 of them against 6,617 pieces): find out if that is so in the game too.
4. Rest of the instancing rule: items and moving things in torch shadows, rain and snow mask (~345 renderers), reflection probe, spot lights.
5. Carried torch with GI: twice its cost of 12-22, find why.
6. (Dropped 12-25: stale, he is at about 77 in his usual spot.)

## 3. Loading
1. Our renderer from the start: studied in OWN_RENDERER.md. Batches already draw from an object's first frame; what is left is copying, reading and destroying the renderers. First: register from a list kept per type (same picture). Dropping the renderers only after its lab test, his pick.
2. GI: keep areas already visited instead of filling them again.

## 4. Picture
1. Fog indoors: none inside a closed room, still there through a door or window (he said yes, on hold).
2. Reeds in water take the wrong ambient colour: needs his F8.
3. Smart probe relocation, without the dark blob it had.
4. Reflections, "it is but... not done": go through what is left with him.
5. Nights less cold with GI on: measured, NIGHT_COLOUR.md, his guess is right (78-95% of the blue was the floor). Option A (the part of the ambient the drawn sky does not account for keeps Valheim's ambient colour; C# only, no cost) waits for his pick.
6. Radiance cascades: only if 2.2 shows GI's quality or cost needs it.

## 5. Release
1. His test of what is installed: 32 lights for moving shadows, menu GI, particle GI, leaves, ground colours, loading, sun and torch shadows.
2. Fix what he finds.
3. README and Nexus text for GI, Reflections, Caustics, Refraction; decide on the F8 capture key; changelog heading; old backups to _removed.
4. Version is his pick, publishing is his.

## Not doing
Late readback for culling, one sun map (blur), cloud shadow rework (no measurable cost), VBAO, a brightness floor, raising gc-max-time-slice.

- 12-25: fixed: trees/rocks/bushes appearing after a light was drawn now redraw it (Scenery.cs Appearing). Lab: matches rebuild.
- Asked: one universal change finder (build/change/destroy), replacing ~30 per-cause hooks. Measured: one look check of 10383 objects / 64784 renderers = 4.73 ms (on/off, material, mesh; no transforms, no ground). Awaiting his pick. Redraw cost cut not made yet (pooled flat draw is the biggest piece).
- 12-25: built the single change finder (src/Finder.cs: ZDO data writes/receives + appearing; look compare). Replaces Swapped.cs (moved to _removed) and the Appearing hook. Kept: piece place/break, scenery removal, doors, ground, item stands, MineRock. Lab: fire, wear, picked bush = one change each, match a rebuild; grown tree no missing pixels. Cost 0.02-0.05 ms/frame settled, spikes to 5.8 ms once while loading. Untested: crops (none in lab), other players' changes (Deserialize path). Backup BEFORE_FINDER_20261225.
- 12-25 Deep North snow (no spoilers to him): Valheim casts its shadow. It is a snow model per building piece, switched on above 25% buildup, then only thickened by its shader (_SnowLevel). Carried lights (Unity shadows) and sun cast it regardless. Asked: A) out of cached shadows, B) also into moving maps for placed lights, C) leave. Awaiting pick.
- 12-25: all appear/destroy/door/mining patches moved into src/Finder.cs, one per Valheim method (Piece.Awake/OnDestroy had 2-3 each). Still separate: ground edits, item stands, dropped items, lights. Lab: build/destroy/change match a rebuild; clean run 7726 frames, 7 collections. Backup BEFORE_ONEPLACE_20261225.

## Snow on building pieces (2026-12-25, done)
Valheim/Snow Mesh has no shadow pass, so vanilla snow casts nothing (rendered check: ground under it is as bright either way).
CastsShadow now needs a shadow pass, so snow is in no light list and settling/melting queues no redraw. The add-snow-on-top idea is dropped.

## Slow frames, measured 12-25 (build 839a09c29fcd, standalone run; ms = mean / slowest 1%)
Without the mod 2.1-2.3 / 5.9-7.9; shadows only 2.26 / 6.35; + Reflections 2.8 / 7.0; + GI 3.4 / 10.2; all 4.4-4.6 / 11.9-12.1.
GI's grid fill: over 1.5 ms in 121 of 7,755 frames; those average 10.8 boxes and 10,350 models: CPU walk 1.14, ground .42, upload .14, rest .27. Worst: ground read 6.5 (once), walk 4.2 (once).
Correction: the heavy frames are NOT strips (strip about 1 box, .33 ms). They are queued refills: Dirty() grows one box round every change in a frame. Lab run: 26.8 M probes refilled where per-tile boxes need 137 k. Proposed: Dirty queues each change per tile. Not built.
Editor profile: `labrun Mod` (Go is without the mod).

## GI refills only round each change (12-25, installed; back: backup/BEFORE_DIRTYTILES_20261225)
Dirty() keeps a box per 16 m patch instead of one round everything. Lab run: mean 4.4-4.6 -> 3.85 ms, slowest 1% 11.7 -> 9.5.
Cost: GI's light is on average 1.5% off a full refill (old .03%), under 1.5% of probes by more than .05: rays not traced again that the big box had been redoing by luck. Cause not found.
Grid comparisons need the world held still (the lab does that now), or late-made objects look like stale cells.

## Break redraw measured (12-25, build 9ddc4cb37d10, nothing changed)
A redraw: 1.46 ms processor (worst 5.4), 7.4 sides, 15 redraws for 29 breaks: execute .57, single draws .34, batches .22, rippled .10, rest .2.
Break frames are about 9 ms against 6 without the mod, but ordinary frames differ by 1.6 too: only about 1 ms is the break itself.
Occlusion skip: 18% of objects (15% of vertices) in redrawn patches are behind something nearer than the broken piece (coarse 32x32 map). Saves about .1-.2 ms a redraw on the processor; the test must run on the card.

## GI cost by job, moving (12-25, lab, two runs, noise about .04 ms)
Full GI 3.09, all compute jobs off 2.385, no GI 2.345, screen pass off 2.96. One job off: rays (Step) 2.36, bounce 2.90, bake 2.93, sun relight 3.07 (lab sun doesn't move, so relight is not measured).
So the ray jobs are about .7 ms; bounce and bake (.17 each) follow from them. Tick's own script time is .07 ms.
Ray jobs split (same dispatches, one thread group each): 2.635, so issuing them is about .27 ms (processor) and running them about .45 (graphics card; FrameTiming's gpu number barely shows it).
Budget 16 -> 8 changes nothing (3.07/3.10): a frame's work is usually under 8 chunks.

## His in-game simple benchmark (12-25, build dab522bb052d, standing, his spot): on / off / saves, ms
All on 11.94 / 12.35 / 0.41. GI off 11.88 / 12.69 / 0.82. Reflections off (GI on) 11.41 / 13.30 / 1.89.
Off differs by 1 ms between presses, so costs are ranges: GI .06-.4, Reflections .5-1.5.
Frame-to-frame spread is higher with the mod on in all three (1.88-2.02 vs 1.31-1.54): not from GI or Reflections.
The mod saves in game; the lab's "slower than no mod" was wrong.
GI and Reflections both off: 12.49 / 13.66 / 1.17, but ON frames vary 19.09 ms (runs 12.04 and 12.93): very long frames in the ON runs, not yet explained or repeated.
Off has risen with every press (12.35, 12.69, 13.30, 13.66): compare on/off only within one press.
The 19 ms spread run: he says ignore it (outlier). Next: time Reflections' steps, then propose cuts.

## His in-game runs with Smooth Motion off (12-25): on / off / saves, ms
All on 10.98 / 13.21 / 2.23. Only cached + moving shadows 9.15 / 13.06 / 3.91 (spread .88 vs 1.26).
New visual features off 10.61 / 13.01 / 2.40. Only GI off 10.51 / 12.90 / 2.39.
So the earlier runs were held by a frame limit (his guess, confirmed). Older visual effects cost about 1.5 ms; the new ones about .2-.4 there.
Reflections is not the big cost in his spot (the .5-1.5 came from the limited runs).

## Effect costs, lab 3440x1440 standing basement (12-25; lab's cloud dome added, it had none)
Cloud shadows ~.05 (not worth a cloud map), contact shadows .24, multi-bounce AO and Burley within noise.
Low sun (10 deg): cloud shadows still ~0, contact ~.25, all visuals ~1.1; the sun's own shadows cost ~1.1 ms against ~.6 at 50 deg.
He picked the 1% lows next (12-25).

## 1% lows, slowest 1% while moving, lab player (ms; repeats within .2)
Shadows only 6.50, + GI 8.35, + Reflections 9.50. GI with: rays off 6.74, rays issued but empty 7.40, bounce off 7.95, bake off 8.22, screen pass off 8.20, Budget 8 instead of 16 7.90 (mean unchanged).
Proposed: Budget 16 -> 8. Awaiting his pick. Editor LAB_SLOW is mostly editor noise (profiler, logging, GetComponent garbage): not usable for this.
Result (12-25): Budget 8 built and timed against the installed build, alternating, full config. Slowest 1%: old 10.10 / 9.38 / 9.03, new 9.20 / 9.31 / 9.03: no gain shown (the earlier .4 was one-sided noise). Not installed, source reverted.

## Ray-free GI idea (12-25, discussed; not built, not asked for yet)
Keep the voxel grid and lit surface points; pass light probe to probe (as Crytek's light propagation volumes) instead of gathering by rays. Sky shade needs its own pass (sweeps).
Each probe link gets an openness 0..1 from the wall cells between the two probes, only near solids, redone when the grid is refilled (his idea). Relocation keeps probes out of walls.
Cheaper step with today's look: re-march only rays a change crosses (rays-from-memory ceiling: .45 ms mean, .85 slowest 1%).

### Ray-free GI prototype (12-25, offline only; WiresGI/proto/Assets/SweepTest, audit build)
26-direction probe-to-probe gathering, link openness from 16 traced lines. 9 spots: off today's by 1.0-2.5 levels of 255 (run noise 0.1-1.6, GI off 4-14).
Speed, moving, slowest 1% / mean: today 9.6 / 3.14; prototype 10.0 / 3.24; links never traced 7.4 / 2.65 (best case). The traced lines are the cost.
Open: openness read from wall cells without tracing; sweeps so light crosses the grid at once (prototype moves one probe per update); water reflection and moving lights not handled.

### His shbench runs (12-25, ~91 fps, GPU 90%+; ms on / off)
Basement: all 10.97/11.43 (saves .46); shadows 10.81/12.61 (saves 1.80); reflections 11.01/10.09 (costs .92).
Water: reflections 11.47/9.32 (costs 2.15); caustics 11.78/11.75 (free). Outside water+base: all 11.94/11.35 (costs .59, 1% low 67/50).
GI while building: 16.61/15.43, inside run noise; 1% low 31/38. Clouds 10.96/11.00 (free).
Morning "all" saved 2.23 with the same mod-on time (10.98); this time Valheim's side was faster (11.43 vs 13.21), cause unknown.
Reflections is the biggest cost.

### Instancing triangle count (12-25, lab dev player, 9 views, LAB_TRIS)
Main view: non-instanced + instanced view list = Valheim's count to the triangle. The depth pre-pass (Instancing.Depth) redraws it (+.12 to .52M).
Main + sun per frame, Valheim -> mod: basement 1.09 -> .93M, outside 2.34 -> 2.58, yard 2.76 -> 3.11, up4 2.24 -> 3.41 (worst).
Too few triangles to explain his GPU going 60 -> 90%+: cause not found. Next: GPU time per part, instancing on/off.
Card time per part (12-25, lab, 3440x1440, backlog 60, LAB_PART, 5 views; with minus without, ms): instancing whole -.11 to +.12; depth pre-pass -.04 to -.26 (saves, keep); card culling 0 (within .07); mod's sun draws -.23 to +.06.
Lab does not show his 60 -> 90% GPU: lab card frame 3-4 ms vs ~10 in game. Settle in game: shbench word for instancing alone, read GPU load on/off (proposed).
His call 12-25: refraction and toon ramp cost is negligible. Per-part costs left unmeasured: rain on surfaces only.

## To-do as of 12-25 evening, his words (older lists above are not current)
1. Fix GI visuals: bias darkness towards blue.
2. Better SSR fill on edge cases, head-on views and undersides: better, or none.
3. Solid reflections that actually work: wood has none at all, not even diffuse. Now it is water, metal or nothing; he wants the range from clear to diffuse.
4. Performance, from benchmarks and known causes of lag.
Bug: the old "Surface SSR" is still named as if it were a feature. It is not one.
