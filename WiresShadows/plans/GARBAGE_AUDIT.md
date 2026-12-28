# Garbage audit: what the Wire mods and Valheim allocate while playing (2026-12-24)

Step 1.3 of PLAN.md. Investigation only, nothing changed.

**Result:** on Kajetan's PC our mods make more than Valheim, and almost all of ours is Wire's Shadows. Valheim's four largest sources are already removed there by ValheimCommunityPatch (VCP). Without VCP, Valheim makes about as much as Shadows does without its GI part.

## How the numbers were made
- **What was read:** all 26 installed Wire DLLs, with a scan of the compiled code from every Update, camera callback, coroutine and Harmony patch, then reading each hit. Shadows is the DLL installed 12-24 19:47.
- **Sizes are measured** with a copy of the game's own Mono (64-bit, `mono-2.0-bdwgc.dll`) in a small test program. Examples: boxed number 32 B, delegate 128 B, `params` array of 4 ints 48 B, short string 32 to 48 B.
- **Rates:** once per frame is counted as 80 fps, once per physics step as 50 a second. Other rates come from the profiler capture of 12-24 16:25.
- **Lab:** rows marked "lab" are the Shadows session's own measurement with call stacks in the load lab (12-24, standing), passed on by message. They replace my estimates.
- **Not measured:** total garbage in the running game. The totals below are sums of the rows, not a reading.
- **(guess)** marks a count that I could not get from code or a capture, mostly how many lights are lit.
- `SkyRuntime.cs` (GI) is left out: the Shadows session is removing its garbage now. The installed DLL (19:47) still has it: about 57 to 238 KB/s for the sort in `Step` alone, even when GI is idle.
- Lines are from 12-24 20:13.

## Our mods, ranked by bytes per second
| # | Mod | Where | How often | Bytes each time | Per second | Fix | Risk |
|---|---|---|---|---|---|---|---|
| 1 | Shadows | `ShadowCache.MovingCasters.cs:259` `Parallel.For` in `LateUpdateWork` | Every frame with 100 or more light/caster tests (reached while standing in the lab) | About 3 KB (lab); 2.6 KB for 2 lights to 4.7 KB for 24 in my test | 240 KB | Own waiting worker threads with one kept callback, or run it on the main thread if that costs little | Medium: threading. The main-thread cost must be timed first |
| 2 | Shadows | `Reach.cs:19` `ReachOf`, called by `KeepWalls` (`Reach.cs:59`) and at `ShadowCache.MovingCasters.cs:246` and `:577` | Every frame, 75 calls (lab) | 2.3 KB a frame (lab). The lambda's object is made on entry, even when the method returns at once | 184 KB | Move the part with the `AsyncGPUReadback` lambda into its own method; fixes all callers at once | Very low: same behaviour |
| 3 | Shadows | `Instancing.Sun.cs:332` `Light.GetLights` in `LitPrepare` | Every frame the sun pass is ours, 3 light types | One array per type: 372 B at 40 lights, measured | About 36 KB at 40 lights (guess). **Not in the lab's list**, reason unknown: check there before touching it | Look only when a light was added, removed or changed | Medium: a light from another mod could be missed |
| 4 | Shadows | `Occlusion.cs:250` and `:261` `SetComputeIntParams` | Every second frame, once per level | 0.2 KB a frame (lab), 48 B per level | 16 KB | A kept array, or `SetComputeVectorParam` (needs the shader to read a float4) | Low |
| 5 | Shadows | `ShadowCache.ChooseMovingLights` (`ShadowCache.cs:149`) `Array.Sort` | Every frame with more than 32 lit lights within 60 m | 0.1 KB (lab). Sorting makes a 128 B delegate | 10 KB | Find the 32nd nearest with a small loop of our own; a kept `IComparer` probably does not help (128 B too, measured on `List.Sort`) | Low |
| 6 | Shadows | `Instancing.cs:2846` `GetTag("RenderType")` in the depth camera patch | Once a second (Valheim's default interval; the prefab may differ) | About 48 B per group in the area | 5 to 15 KB (guess: 100 to 300 groups) | Keep the answer per group | Very low |
| 7 | Smooth UI | `MapStatusVisibilitySystem.cs:823` `RemoveWhere(lambda)` | Every frame | 128 B, measured | 10 KB | Keep the predicate in a field | Very low |
| 8 | Acoustics | `OpenPanelArea.cs:60` `KeyOf`, `Room.cs:817` `Furniture`, `Solids.Make` (`Room.cs:984`) | 15, 6 and 21 a second in the capture | 100 to 220 B | About 7 KB | Key by prefab hash and box number instead of by name | Low |
| 9 | Shadows | `Instancing.cs:716` `SetInts` in `Cull` | At most every frame, when the camera moves | 48 B | Up to 3.8 KB | Kept array | Very low |
| 10 | Capes | `Updraft.Refresh`, from each cape's `LateUpdate` | Every frame per cape | 32 B, the lambda's object, made on entry | About 3 KB per cape | Move the sort into its own method | Very low |

**Does not add up yet:** 75 `ReachOf` calls at 48 B would be 3.6 KB, the lab says 2.3 KB. The fix is the same either way.

**Not known:** Lazy Loading `Grounded.cs` (`WearNTear.UpdateSupport` patch) boxes three values per collider box through reflection. It stops for a piece once that piece is found resting on something. The capture has no rate for the pieces where it keeps running.

### Total per mod, standing in the base at 80 fps
| Mod | Per second |
|---|---|
| Shadows, without GI's SkyRuntime | about 460 KB, or 500 KB if row 3 is real |
| Shadows, installed DLL (19:47), GI settled | about 520 to 740 KB |
| Smooth UI | 10 KB |
| Acoustics | 7 KB |
| Capes | 3 KB per cape |
| Aldr, AI, Enemy HUD, Weapon Master, Upscalers, Camera Tweaks, Health Awareness, Sailing Camera, Native Cursor, Notification Overhaul, Helmet Hider, Stackify, Recycler, Forge, Instafill, StandSwap, Weighted Slots, Meisterhau, ComfortInfo, Profiler | About 0. They allocate only on events (a hit, a spawn, an open window) |
| AltBiomeInfo | 0; only while the large map is open |

## Valheim's own, in a big base
| Where | How often | Bytes | Per second | On his PC |
|---|---|---|---|---|
| `Utils.ChebyshevDistance` (`Utils.cs:547`) through `ZDOMan.ReleaseNearbyZDOS` | Every 2 s, once per saved object nearby (host or single player) | 48 B each; 334 KB **in one frame** for Enngard's 6,958 objects | 167 KB | Removed by VCP |
| `Player.UpdateModifiers` (`Player.cs:2550`) reads 11 fields of each worn item by reflection | Every physics step | 32 B each; 2.8 KB with 8 items | Up to 141 KB | Removed by VCP |
| `Player.Update` (`Player.cs:1005`) builds 16 hotbar key names | Every frame | 1.25 KB | 100 KB | Removed by VCP |
| `VisEquipment.UpdateColors` (`VisEquipment.cs:627`) | Every frame per player | About 190 B | 15 KB per player | Removed by VCP while nothing changes |
| `Hud.UpdateFood` (`Hud.cs:1040`) | Every frame | 63 B per food | 15 KB | Still there |
| `Hud.UpdateStatusEffects`, time text | Every frame per timed effect | 95 B | 8 KB per effect | Still there |
| `HitData.DamageModifiers.Clone` in `Player.UpdateEnvStatusEffects` | Every physics step | 128 B | 6 KB | Still there |
| `ZInput.ReadValueDef` (stick reads) | Every physics step, more with a gamepad | 95 B | 5 KB | Still there |
| `HotkeyBar.UpdateIcons` | Every frame | 32 B | 3 KB | Still there |

- **Total:** about 37 to 53 KB a second with VCP (three foods, 1 to 3 timed effects), about 460 to 480 KB without it (8 worn items).
- Hover text also builds strings every frame while you look at a container or station (size not measured).
- VCP: the four patches are in its installed DLL, have no switch in his config, and today's log has no line saying they stood down.
- **Players without VCP** still pay for the first four rows. Four small patches would fix them, but they would have to step aside when VCP is there.
- **Checked, no garbage:** `Enum.HasFlag` in `ZInput.IsGamepadEnabled`. It looks like boxing, but the game's Mono removes it (0 B measured).

## Not covered
- The other mods in the profile (FarLands, My Little UI, Music Overhaul, Jotunn and so on). FarLands uses the most CPU in the capture; its garbage is unknown.
- Memory allocated inside Unity itself, which the garbage collector does not see.

## Suggested order
1. Row 2: a few lines, no change in behaviour, 184 KB/s.
2. Row 1: time the tests on the main thread first, then choose between that and own worker threads.
3. Rows 4 and 5, both small and low risk. Row 3 only if the lab shows it.
