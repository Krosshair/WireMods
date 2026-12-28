# Our batches as the only renderer from the start (plan step 3.1, study, 2026-12-24)

Nothing was built, run or changed. Line numbers are of today's source, which another session is editing.
Every number says where it comes from. "Guess" marks what is not proven.

## Short answer
- The drawing is already ours from an object's first frame. `Piece.Awake` queues it, `RegisterPending` takes everything queued before the main camera is culled (`Instancing.cs:648`, `:1399`). Valheim only draws a batchable part first when its model isn't read back yet. So "replace the rendering" saves no draws at load.
- What is left of Valheim's renderer is: copying it with the prefab, our mod reading it, whatever Unity does with it while hidden, and destroying it.
- Largest known part: **our own reading**, about 89 us an object. Copying the models is 1 to 49 us an object, not known better than that yet.
- Recommendation: first register from a list kept per type instead of asking each renderer (design 1). It keeps every renderer, so nothing breaks, and removing the models later (design 2) needs it anyway. Decide on design 2 after the test in part 4.

## 1. What they cost today

### How many there are
Counted from the exported prefabs for all 6,958 saved objects of Enngard (`WiresGI/proto/bases/Enngard.json`: 6,684 pieces, 274 trees and rocks).

| Per object | Count |
|---|---|
| GameObjects | 16.95 |
| MeshRenderers (and as many MeshFilters) | 8.11 |
| of those, switched on in the prefab | 2.04 (14,201 in all) |
| LODGroups | 2.50 |
| of those, switched on | 0.97 (6,774 in all) |
| Unity objects of every sort (GameObjects + components) | 58.0 |
| of those, removable with the models | 25.8 (44%) |

Three of four renderers are the worn, broken and snow looks: copied each time, never seen on a healthy piece. "Removable" = objects holding only a model that no script points at, model components on the objects that must stay, and LODGroups. Snow models are not in it, since `WearNTear.m_snow` points at them.

### At creation
- One object: 119 to 136 us in the editor (lab `vanilla.txt`: 10 and 100 a frame). All 6,958 at once: 905 and 1,051 ms.
- Unity's copying is most of it: `Instantiate.Copy` 405 ms + `Instantiate.Produce` 302 ms for 7,025 objects, about 100 us each. `WearNTear.Awake` is 10 us (`vanilla.txt`, own time under the profiler).
- The models' share was never measured. Two estimates from the per-kind times in `vanilla.txt`:
  - all seven listed kinds: 1.2 to 1.9 us per Unity object, so 31 to 49 us an object. Weak: the kinds with more models also have more scripts.
  - only the four with the same three scripts (stone walls, stone floor, beam): 0.03 to 0.66 us, so 1 to 17 us.
  - Guess: the truth is nearer the lower one.
- Our mod reading them, while the base came in (load lab note, 12-24): GI `Track` 367 ms, batching 168 ms, shadows' `PieceAwake` 82 ms. That is 617 ms, 89 us an object. It agrees with the frame times: 10 objects a frame cost 3.5 ms without and 4.5 ms with the mod. How much of it is asking renderers and how much is adding to batches and voxels is not known.
- GI is off by default, so for most players it is 250 ms, 36 us an object.

### When it leaves
Valheim alone 167 to 209 ms for the whole base in one frame (`vanilla.txt`), with the mod 243 (lab note). If destroying costs the same for every Unity object (guess), the models are up to 44% of it, 75 to 90 ms. Streaming.cs already spreads this over about 10 s.

### Per frame while hidden
- **No measurement exists.** The 12-09 benchmark (batching saves 2.36 ms a frame) compares drawn with not drawn, not hidden with absent. `WireHiddenCost` is about creatures and grass behind a wall.
- Known: `isVisible` is false for a batched part (`Instancing.Still.cs`, comment at `Seen`), so Unity drops it at or before culling.
- Not known: whether Unity still tests about 13,700 hidden renderers (14,201 less the 447 casters the lab counted as still drawn by Unity) and 6,774 LODGroups for each camera and shadow pass, or skips them earlier. The switched off ones (42,206) are not in the scene and should cost nothing per frame (guess, from how Unity handles inactive objects).

## 2. Who still needs them

### Valheim
| Who | Where | What it does without them |
|---|---|---|
| Highlight with the hammer | `WearNTear.cs:470`, through `MaterialMan.cs:26` | no colour. Also today every hovered piece leaves the batches and comes back 0.2 s later |
| Ashlands burn glow | `WearNTear.cs:379` | no glow |
| Colour variation (`_UVOffset`) | `RandomMaterialValues.cs:80` | our batches learn it from the renderers (`Instancing.cs:2935`), so they would miss it |
| Wear stages | `WearNTear.cs:1096` | fine if the New/Worn/Broken objects stay: it only switches those. In 29 kinds (1,554 objects) that object is itself the model |
| Snow | `WearNTear.cs:789`, `m_snow` | snow models have to stay |
| Lava damage | `WearNTear.cs:713`, used at `:656` | **gameplay:** height above ground is read from the renderers. None: 9999, so lava never burns the piece |
| Breaking into chunks | `WearNTear.cs:1329` to `Destructible.cs:254` | no chunks |
| Build preview | `Player.cs:3489`, `:3607` | copies the prefab itself, so the prefab must keep its models. Its red tint: `Piece.cs:466` |
| Newly built pieces | `Player.cs:3094` | same, copies the prefab |
| Ore | `MineRock5.cs:95-140`, `:265`, `MineRock.cs:44` | errors: it builds its model from them |
| Regrowing trees | `TreeBase.cs:81` | copies the trunk, so nothing to see growing |
| Far objects fading in | `LodFadeInOut.cs:16` | checked for null, fine |
| Wards, portals, shield generator, item stands, cooking stations, boss stones | `PrivateArea.cs:38`, `TeleportWorld.cs:27`, `ShieldGenerator.cs:163`, `CookingStation.cs:429`, `BossStone.cs:20` | need their own, leave these kinds alone |

### Our mod
| Who | Where | Needs |
|---|---|---|
| Registering | `Instancing.cs:1682` | everything: on, active, model, materials, block, box, matrix |
| Identity of a part | `Instancing.cs:544`, `:2087`, `:2123` | the renderer is the key, and a missing one means "gone" |
| Letting go of a piece | `Instancing.cs:1992` | switches the original back on |
| Benchmark, mod off while playing | `Bench.cs:63` to `Instancing.cs:614`, `:966` | **all originals at once** |
| Rain mask | `Instancing.cs:2788`, `:2827` | Piece and Rock are drawn from batches; about 345 other originals are lent (count from `SUN_SHADOW_LIST.md`) |
| Reflection probe | `Instancing.cs:2882` | nothing, already from batches |
| Cached light maps | `ShadowCache.Rendering.cs:841`, `OnePass.cs:206-235`, `:723`, `:800` | parts not taken from batches: **flattened stone walls** (`OnePass.cs:379`, 2,016 of Enngard's 6,958 objects), thin sheets, far models |
| Light map changes | `ShadowCache.Add.cs:32`, `ShadowCache.Lights.cs:573`, `:623`, `ShadowCache.Changes.cs:328`, `ShadowCache.Damage.cs:83` | boxes and parts of what was built, broken or opened |
| Occlusion | `Occlusion.cs:329` | the box of a piece going away |
| GI | `Sky.cs:338`, `:370`, `SkyRuntime.cs:246`, `:301` | model, materials, matrix |
| Marble | `Reflections/Marble.cs`, `Frame` | only parts Valheim draws |
| FarLands link | `FarLandsLink.cs:42` | hides by renderer |

### Other mods in his profile
- **FarLands** `PieceHider.cs:444`: hides an instance's renderers where it draws its own copy. With none, it hides nothing and we draw the piece as well: doubled far pieces, unless our link hides by object. `PrefabParts.cs:51-168`, `PieceLods.cs:77`, `PieceTypes.cs:238` and `GameLooks.cs:252` read the prefab: fine as long as that stays whole.
- **Wire's Acoustics** `OpenPanelArea.cs:101-118`: measures how open a grate or panel is from the instance's models. With none it counts as solid, so sound would change. `Area.cs:353` and `WeaponParts.cs:40` are weapons, `Spots.cs:571` a ship's sail: not touched.
- **Valheim Community Patch** `FloatingRugPatch.cs:905`: top of the piece under a rug, from its renderers. Its own piece batching is off in his game (FarLands turns it off, log line 1552).
- **Wire's AI** `Movement.cs:145`: creatures only.
- Jotunn, EitrMagicExtended and Equipment and Quick Slots mention renderers in their DLLs; not looked into.

## 3. The designs

| | At load | Per frame | Breaks | Code |
|---|---|---|---|---|
| **1. Keep them, stop reading them** | up to 89 us an object with GI, 36 without (upper limit, not all of it is reading) | 0 | nothing known | `Instancing.Register`, `Parts.cs`, `Sky.Track`, `SkyRuntime.Add`, `ShadowCache.PieceAwake` |
| **2. Copy a prefab without models, make models when needed** | 1 to 49 us on top of 1, plus up to 75-90 ms less when the whole base leaves | unknown, test 2 | most of part 2 | 1, plus about 12 readers in our mod, 5 Valheim patches, both links, one shader |
| **3. Remove only the LODGroups** | 2.5 of 58 Unity objects, about 4% of the copy | unknown, test 2 | an original switched back on shows all its distances at once | small, but needs its own fallback |
| **4. `enabled = false` instead of `forceRenderingOff`** | 0 | unknown, test 2 | everything that asks `r.enabled`: our maps and GI, Acoustics, Community Patch | small |
| **5. Strip Valheim's prefab itself** | as 2 | as 2 | build preview, new pieces, FarLands | rejected |

### 1. Keep them, stop reading them
- `Parts.Recipe` already keeps LODs and batches per type. Add each part's place relative to the root, its box, cast mode and layer. Registering is then the root's matrix times each part's, with no question per renderer.
- What can differ between two copies has to be asked still: which wear, snow, open/closed objects are on, a property block, scale. Those are a few objects, not 8 renderers.
- Falls back to today's reading for any type that differs from its list (`Parts.Fits` does this now) and for doors, ore and machines.
- `forceRenderingOff` still has to be set on the 2 switched on parts.
- Same picture as now.

### 2. Without models, made when needed
- A second copy of each prefab under a switched off parent, without models and LODGroups, same name. `ZNetScene.CreateObject` copies that one. The original stays as it is, so preview, building and FarLands' prefab reading keep working. Community Patch does this for ruins and dungeon rooms (`ModelTemplatePatch.cs`), so the method works in this game.
- Only plain building pieces whose every part is batched. Out: ore, trees, machines, stands, portals, wards, doors at first.
- Needed before it can start:
  1. design 1;
  2. parts known by object and number instead of by renderer;
  3. stone walls into the light maps from batches (29% of Enngard's objects otherwise keep their models);
  4. the rest of the rain mask from batches (plan step 2.4), or only Piece and Rock materials.
- Fallback: put the models back on that one object, from the original prefab, then tell MaterialMan. For an unknown block, breaking into chunks (just before `RPC_CreateFragments`), and mods that ask for it.
- Highlight and burn glow should not use the fallback: one tint per part in the batch, as `_UVOffset` has now. Needs a shader change and a bundle, and also ends today's leaving and rejoining on each hover.
- Lava: the lowest point has to come from the type's list, or damage changes.
- Mod off while playing and the benchmark need all models back at once: roughly the copy time saved, up to about 0.4 s for Enngard (guess, 44% of 905 to 1,051 ms). The benchmark's Valheim part would only be honest after that.
- Risk that stays: a mod we don't know that looks for renderers on a building piece finds none.

### Not looked at further
Pieces without any GameObject until needed: Valheim's support, damage, colliders and every mod work on the object itself.

## 4. The test that decides
In `%LOCALAPPDATA%\Temp\WireLoadLab`, one run at a time, by whoever holds the lab. Lab only, no change to the mod. Tests 1 and 3 decide between designs 1 and 2, test 2 adds the per frame side.

Check first: `lab.txt` has no exception from WiresShadows, `State` says about 6,450 pieces batched and 0 waiting, and nothing is pink (`LAB_LOOK=1`). The lab batches almost no trees or rocks ("world 5"), so results count for buildings only.

### Test 1: copying (first)
`LabRun.Go`, without the mod, new switch `LAB_STRIP=1`, right after `m_namedPrefabs` is filled in `Lab.Go`.
1. Take the kinds with `Piece` and `WearNTear` and no Animator, `MineRock`, `MineRock5`, `TreeBase`, `ItemStand`, `Door`, `Smelter`.
2. Under one switched off parent make four copies of each, same name as the original:
   - A: untouched (shows whether a copy of a copy costs the same as the asset);
   - B: no LODGroups;
   - C: B, and no MeshRenderer or MeshFilter, except those `m_snow`, `m_snowWorn`, `m_snowBroken` point at;
   - D: C, and no objects left empty by it that no script field points at.
   - O is the original asset.
3. A round puts one version into `m_namedPrefabs`, then makes the same 2,000 objects through `ZNetScene.CreateObject`, 100 a frame, drops them all with `Drop` and waits 5 frames. `GC.Collect()` before each round.
4. Order O A B C D, D C B A O, and so on, 8 rounds each, first two thrown away.
5. Write per version: us an object for `CreateObject` alone (Stopwatch round the call), the frame after, and the destroying frame; median, lowest and highest. Also per kind for the 8 most common.
6. The same once more in a built player if the difference is small: the editor adds checks of its own (`GetComponentNullErrorMessage`, `CheckAllowDestructionRecursive` in `vanilla.txt`).

Reads: O - D is all design 2 can save on copying and destroying. O - B is design 3.

### Test 2: standing still
`LAB_WALK=1`, mod on, after the walk in, all light maps ready, `Time.timeScale = 0`, camera still, at the three places of `LAB_ONE` (basement, outside, yard).
1. Collect the renderers in `s_byRenderer` and the LODGroups above them.
2. Turns of 30 frames, first 7 thrown away, 900 frames in all, as `LAB_TIME` does: (a) as it is, (b) those renderers `enabled = false`, (c) b and the LODGroups off, (a) again.
3. Then destroy those renderers, filters and LODGroups for good and time 300 frames (d), next to the last (a).
4. Main thread ms and whole frame ms with the readback, median and 1 in 10. The two (a) give the noise.
5. The picture has to be the same in a, b, c and d. If not, something still needed a renderer and the timing doesn't count.

Reads: a - d is what design 2 saves per frame, a - b design 4, b - c design 3.
Watch out: b and d make our light maps think parts are gone (`Instancing.cs:2123`), so no light may be redrawing.

### Test 3: our reading
1. `LabRun.Parts` with the current DLL: `Track`, `RegisterPending`, `PieceAwake` again, with GI on and off. The 617 ms are from earlier today.
2. In the lab only, on the same objects: time just the questions `Register` asks (`GetComponentsInChildren`, `enabled`, `activeInHierarchy`, `HasPropertyBlock`, `sharedMesh`, `GetSharedMaterials`, `bounds`, both matrices), then time one root matrix times N kept ones plus the box.

Reads: the difference is what design 1 saves. The rest of the 617 ms is adding to batches, light lists and voxels, and stays.

### What the results mean
- Test 3 shows a saving beyond the noise: build design 1, whatever the others say.
- O - D and a - d both within the noise: design 2 is dropped.
- Otherwise he picks design 2 with its real numbers against the list in part 2.
- Only b - c shows something: design 3 or 4 is the cheap way to it.

## Recommendation
Run tests 1 and 3 first. Then design 1 as one build. Design 2 only if test 1 or 2 shows a gain he finds worth the needs listed there, and then in steps: stone walls and rain mask from batches (wanted anyway by the instancing rule), tint per part, then the copy without models for walls, floors, beams and roofs.
