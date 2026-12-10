# Graph Report - WiresAcoustics  (2026-12-09)

## Corpus Check
- 159 files · ~186,306 words
- Verdict: corpus is large enough that graph structure adds value.
- Unclassified: 9 file(s) not represented in the graph (top: .bin 3, (none) 2, .tsv 1)

## Summary
- 2072 nodes · 4721 edges · 124 communities (93 shown, 31 thin omitted)
- Extraction: 95% EXTRACTED · 5% INFERRED · 0% AMBIGUOUS · INFERRED: 252 edges (avg confidence: 0.83)
- Token cost: 0 input · 0 output

## Community Hubs (Navigation)
- Plugin Bootstrap & Trace
- Audio Mixer Patches
- Native C++ Runtime
- Interaction & Fades
- Declick Tooling
- Analytic Occlusion
- Filter & Area Tracking
- Native FIR Convolution
- Raycast Batches
- Native Voice Binding
- Mix Trace & Compressor
- Native Install Hook
- Source Renderers & Stations
- Portals & Batches
- World Change & Geometry Trace
- DSP Parameters
- Creature Sounds
- Ears HRTF
- Ambience & AudioMan
- Air Filter Params
- Speech & Animation
- Directions & Workers
- Raycast Commands
- Geometry Events & Doors
- AVX FIR
- Community 25
- Community 26
- Community 27
- Community 28
- Community 29
- Community 30
- Community 32
- Community 33
- Community 34
- Community 35
- Community 36
- Community 37
- Community 38
- Community 39
- Community 41
- Community 42
- Community 43
- Community 44
- Community 45
- Community 46
- Community 47
- Community 48
- Community 49
- Community 50
- Community 51
- Community 52
- Community 53
- Community 54
- Community 55
- Community 56
- Community 57
- Community 58
- Community 59
- Community 60
- Community 61
- Community 62
- Community 63
- Community 64
- Community 65
- Community 66
- Community 67
- Community 68
- Community 69
- Community 70
- Community 71
- Community 72
- Community 73
- Community 75
- Community 76
- Community 77
- Community 78
- Community 79
- Community 80
- Community 81
- Community 82
- Community 83
- Community 84
- Community 85
- Community 86
- Community 87
- Community 88
- Community 89
- Community 90
- Community 91
- Community 92
- Community 93
- Community 94
- Community 95
- Community 96
- Community 98
- Community 99
- Community 100
- Community 101
- Community 102
- Community 103
- Community 104
- Community 105
- Community 106
- Community 107
- Community 108
- Community 109
- Community 110
- Community 111
- Community 112
- Community 113
- Community 114
- Community 115
- Community 116
- Community 117
- Community 118
- Community 119
- Community 120
- Community 121
- Community 122
- Community 123

## God Nodes (most connected - your core abstractions)
1. `AcousticFilter` - 186 edges
2. `NativeAudio` - 75 edges
3. `WiresAcoustics` - 63 edges
4. `Dsp` - 47 edges
5. `Occlusion` - 46 edges
6. `Starts` - 43 edges
7. `Room` - 42 edges
8. `Spots` - 42 edges
9. `BoundVoice` - 39 edges
10. `Batch` - 33 edges

## Surprising Connections (you probably didn't know these)
- `RoomScale 0.5 gameplay compensation` --references--> `Footstep click and source-point worklog (2026-11-10 to 11-12)`  [INFERRED]
  070_RELEASE_GATES_20261121.md → FOOTSTEP_CLICK_AREA_POINT_WORKLOG_20261110.md
- `Component-specific sound placement (smelter, chest, door etc.)` --semantically_similar_to--> `Spots source placement overhaul`  [INFERRED] [semantically similar]
  ACOUSTICS_0512_FAILED_REVERTED_20261116.md → FOOTSTEP_CLICK_AREA_POINT_WORKLOG_20261110.md
- `Nexus description for Wire's Acoustics` --conceptually_related_to--> `HDR mix: SFX adaptive dynamics, logical HDR envelopes, master PeakGuard`  [INFERRED]
  NEXUS_DESCRIPTION.txt → MOD_CONTEXT.md
- `EnvironmentalEmitterField abstraction` --semantically_similar_to--> `SourceVolume.cs volumetric source occlusion`  [INFERRED] [semantically similar]
  WA_070_ENVIRONMENTAL_EMITTER_FIELD_DESIGN_20261123.md → VOLUMETRIC_SOURCE_OCCLUSION_20261122.md
- `Roof continuity and EnvironmentalField.Ready dropout avoidance` --semantically_similar_to--> `WeatherAcoustics.RoofRainPresence overlay (restored)`  [INFERRED] [semantically similar]
  WA_070_ROOF_CONTINUITY_20261123.md → WA_070_ORIGINAL_ROOF_RAIN_SMOOTH_20261123.md

## Import Cycles
- None detected.

## Hyperedges (group relationships)
- **Geometry change invalidation and recheck flow** — 070_occlusion_revision_20261121_immediate_wall_recheck, event_driven_scanning_20261121_remove_idle_raycasts, compatibility_geometry_20261122_safety_refresh_restored, compatibility_geometry_20261122_extra_patches, acoustic_instrumentation_20261122_geometry_in_flight_invalidation, isolated_recheck_20261122_area_invalidate_ancestors [INFERRED 0.85]
- **Fresnel edge and two-pole spectral propagation model** — fresnel_propagation_audit_20261122_half_plane_model, fresnel_incidence_audit_20261122_oblique_distances, fresnel_incidence_audit_20261122_material_transmission_fit, dsp_parity_audit_20261122_two_pole_filter, corner_propagation_audit_20261122_serial_cascade, continuous_propagation_20261121_continuous_edges [INFERRED 0.85]
- **Footstep click investigation chain** — audio_forensics_20261108_travel_hard_restart, audio_forensics_20261108_isolation_protocol, footstep_click_area_point_worklog_20261110_midwave_clip_start, footstep_click_area_point_worklog_20261110_declick_saga, footstep_click_area_point_worklog_20261110_unload_unused_assets [INFERRED 0.85]
- **0.7.0 partial/volumetric occlusion stack** — partial_occlusion_three_ray, volumetric_source_volume_cs, volumetric_volume_fresnel, standard_listener_source_sphere [INFERRED 0.85]
- **Material-based wall transmission pipeline** — material_geometry_steam_presets, material_geometry_open_proxy_exemption, open_panel_ashrae_composite, open_panel_area_cs, release_candidate_engineering_plan_serial_cascade [INFERRED 0.85]
- **0.7.0 rain, wind and weather ambience rework** — continuous_rain_bridge, roof_vs_floor_actual_roof, empirical_wind_fhwa_model, biome_wind_texture_classifier, emitter_field_environmental_emitter_field [INFERRED 0.75]
- **Independent loop audibility fix chain** — wa_070_polyphony_fix_20261122_random_loop_start, wa_070_loop_concurrency_fix_20261122_concurrencydisable_prefix, wa_070_loop_concurrency_callsite_20261122_updateloopingconcurrency_postfix, wa_070_fire_range_loudness_20261122_fireloop_range_gain [EXTRACTED 0.95]
- **Rain model evolution toward EnvironmentalField** — wa_070_rain_doorway_20261122_ambient_clip_rebind, wa_070_rain_field_ws_profiler_20261122_rainfield_sectors, wa_070_rain_ground_sight_20261123_ground_visibility_model, wa_070_rain_open_arch_20261123_arch_fix, wa_070_environmental_field_implementation_20261123_environmentalfield [INFERRED 0.85]
- **Roof rain coloration and smoothing set** — wa_070_roof_impacts_smooth_20261123_field_tau_smoothing, wa_070_removed_synthetic_impacts_20261123_surfaceimpacts_removed, wa_070_original_roof_rain_smooth_20261123_roof_rain_presence_overlay, wa_070_roof_continuity_20261123_roof_ready_continuity [INFERRED 0.85]
- **WA 0.7.0 rain model iterations (window continuity, single source, zero-ray field, virtual source design)** — wa_070_window_continuity_20261123, wa_070_single_source_rain_20261123, wa_070_zero_extra_ray_field_20261123, wa_070_virtual_rain_source_design_20261123 [INFERRED 0.85]
- **Audit to correction flow (function audit, corrections, motion vs world change, analytic visibility)** — wa_complete_function_audit_20261122, wa_audit_corrections_20261122, wa_motion_vs_world_change_audit_20261122, wa_analytic_visibility_audit_20261122 [INFERRED 0.85]

## Communities (124 total, 31 thin omitted)

### Community 0 - "Plugin Bootstrap & Trace"
Cohesion: 0.05
Nodes (5): WiresAcoustics, Frame, Over, Indoor, Paused

### Community 1 - "Audio Mixer Patches"
Cohesion: 0.05
Nodes (16): AudioProvenance, Lava, Random, DestroySites, LocalSites, SpawnSites, Stackify, Active (+8 more)

### Community 2 - "Native C++ Runtime"
Cohesion: 0.06
Nodes (44): Bucket, collect(), EnabledFn, read, release, Entry, dispatchEnabled, hdrMeta (+36 more)

### Community 3 - "Interaction & Fades"
Cohesion: 0.07
Nodes (19): Interaction, Acting, Animated, Fix, Last, Place, Remove, Touch (+11 more)

### Community 4 - "Declick Tooling"
Cohesion: 0.05
Nodes (36): b, best, cuts, fs, hi, I, ib, lo (+28 more)

### Community 5 - "Analytic Occlusion"
Cohesion: 0.10
Nodes (5): Occlusion, Block, Clear, StartResult, HighResponse

### Community 6 - "Filter & Area Tracking"
Cohesion: 0.08
Nodes (23): AcousticFilter, Active, AirDistance, Alive, AuthoredMaxDistance, DistanceGain, DspCutoff, DspGain (+15 more)

### Community 7 - "Native FIR Convolution"
Cohesion: 0.12
Nodes (22): contiguousFir(), WireFirContiguous(), allBits(), bits(), boundedTaps(), cp(), delay(), delayScalar() (+14 more)

### Community 8 - "Raycast Batches"
Cohesion: 0.11
Nodes (3): Job, Ocean, RayJobs

### Community 9 - "Native Voice Binding"
Cohesion: 0.06
Nodes (31): BoundVoice, back, callbackLock, dl, dr, dsp, earId, front (+23 more)

### Community 10 - "Mix Trace & Compressor"
Cohesion: 0.08
Nodes (30): nowTicks(), FlushTrace(), CompressorReadFn, CompressorTap(), MixPacket, channels, disabled, fallback (+22 more)

### Community 11 - "Native Install Hook"
Cohesion: 0.11
Nodes (26): allocateNear(), at(), match(), put(), validate(), WireInstallDescriptorHook(), FlushFn, WireInstallFlushTrace() (+18 more)

### Community 12 - "Source Renderers & Stations"
Cohesion: 0.16
Nodes (3): Area, Shape, Hearing

### Community 13 - "Portals & Batches"
Cohesion: 0.13
Nodes (7): Batch, Req, RequestQueue, Count, Last, Node, this[]

### Community 14 - "World Change & Geometry Trace"
Cohesion: 0.14
Nodes (7): WorldChange, BoxSpace, LiveBox, Snapshot, SourceVolume, Projection, Sample

### Community 15 - "DSP Parameters"
Cohesion: 0.06
Nodes (33): Dsp, airDist, airGroups, airId, airOn, airX, cutoff, dipDb (+25 more)

### Community 16 - "Creature Sounds"
Cohesion: 0.08
Nodes (10): Animated, Follow, Alerted, Chest, ChestPlayback, Count, Created, Felled (+2 more)

### Community 17 - "Ears HRTF"
Cohesion: 0.11
Nodes (5): Ears, Current, Twiddles1024, EarState, PackedResources

### Community 18 - "Ambience & AudioMan"
Cohesion: 0.13
Nodes (4): Ambience, Copy, WindExposure, WeatherAcoustics

### Community 19 - "Air Filter Params"
Cohesion: 0.07
Nodes (26): Params, airBypass, airCounts, airDist, airId, airTaps, amount, cutoff (+18 more)

### Community 20 - "Speech & Animation"
Cohesion: 0.15
Nodes (3): Spots, CanNote, Mask

### Community 21 - "Directions & Workers"
Cohesion: 0.13
Nodes (4): Directions, GroundTerms, PoseCache, WindPropagation

### Community 22 - "Raycast Commands"
Cohesion: 0.19
Nodes (7): RayPlan, Build, Count, Entry, Scheduled, StartRays, Entry

### Community 23 - "Geometry Events & Doors"
Cohesion: 0.13
Nodes (7): GeometryEvents, DoorChanged, MineRockAreaChanged, PatchedInstanceLookup, PatchedPrefabLookup, Swing, TerrainEdited

### Community 24 - "AVX FIR"
Cohesion: 0.18
Nodes (19): convolve(), delaySum(), delayWeights(), fir16(), fir64(), fixed64(), fixed64Fma(), outputs() (+11 more)

### Community 25 - "Community 25"
Cohesion: 0.12
Nodes (3): Voice, Cutoff, Gain

### Community 26 - "Community 26"
Cohesion: 0.17
Nodes (5): AnalyticOcclusion, AnalyticWorker, Input, Meta, Output

### Community 27 - "Community 27"
Cohesion: 0.14
Nodes (4): Diffraction, SpectralPaths, SampleRate, ThreeRayTransmission

### Community 28 - "Community 28"
Cohesion: 0.09
Nodes (20): AirTable, bypass, counts, entries, id, rate, taps, drain() (+12 more)

### Community 30 - "Community 30"
Cohesion: 0.12
Nodes (18): recordVoice(), voiceRead(), VoiceRecord, voiceRecord(), channels, cutoff, frames, gain (+10 more)

### Community 32 - "Community 32"
Cohesion: 0.18
Nodes (7): PointEffects, AttackHit, Collision, ProjectileHit, ProjectileSpawn, Scope, Splash

### Community 33 - "Community 33"
Cohesion: 0.19
Nodes (6): Equip, Dropping, Equipping, PickingUp, Unequipping, Using

### Community 34 - "Community 34"
Cohesion: 0.19
Nodes (6): ContinuousEdges, Corners, Record, Walls, SharedEdges, Entry

### Community 36 - "Community 36"
Cohesion: 0.11
Nodes (17): clearedStorage(), Ear, amount, dL, dR, dtL, dtR, initialized (+9 more)

### Community 37 - "Community 37"
Cohesion: 0.17
Nodes (3): Starts, KeepWorldLoopsAudible, Req

### Community 38 - "Community 38"
Cohesion: 0.15
Nodes (4): AudioMeterHistory, Packet, Budget, ProfilerCounter

### Community 39 - "Community 39"
Cohesion: 0.14
Nodes (4): Plugin, ConfigurationManagerAttributes, IsAdvanced, Order

### Community 44 - "Community 44"
Cohesion: 0.12
Nodes (16): Inputs, airDist, cutoff, dipDb, dipHz, flags, gain, width (+8 more)

### Community 45 - "Community 45"
Cohesion: 0.14
Nodes (16): 0.7.0 local development build and release gates (2026-11-21), Doppler smoothing by elapsed time, Up to four verified opening candidates per source, Haas/precedence weights made continuous, Ocean shielding by sampled shoreline bearings, Sheltered rain floor (0.72 gain, 6500 Hz), RoomScale 0.5 gameplay compensation, Path class distribution (analytic-box-coverage, corner, portal...) (+8 more)

### Community 47 - "Community 47"
Cohesion: 0.21
Nodes (5): PooledSoundOwner, PooledSoundRelay, Armed, Current, PooledSoundRoot

### Community 48 - "Community 48"
Cohesion: 0.17
Nodes (5): EmitterPool, Ready, SceneEnd, SourceBinding, Prefabs

### Community 49 - "Community 49"
Cohesion: 0.22
Nodes (4): Room, Mask, VanillaZone, WindSurveyReady

### Community 50 - "Community 50"
Cohesion: 0.24
Nodes (4): Job, Solids, Info, Placing

### Community 51 - "Community 51"
Cohesion: 0.14
Nodes (13): AcquireFn, Create(), CreateFn, EngineApi, acquire, create, instanceOffset, wake (+5 more)

### Community 52 - "Community 52"
Cohesion: 0.15
Nodes (12): 0.7.0 Occlusion geometry revision (2026-11-21), Looping sounds near walls resample after 8 cm, Removed 0.3 obstruction threshold from multipath routing, Geometry-in-flight invalidation of ray jobs, Continuous propagation architecture experiment (2026-11-21), First entry into unseen wall shadow still needs probes, Continuous-acoustics development build (2026-11-21), Enclosure response and outside ambience vary continuously (+4 more)

### Community 53 - "Community 53"
Cohesion: 0.15
Nodes (8): TraceRing, Busy, count, Slot, data, seq, slots, Words

### Community 54 - "Community 54"
Cohesion: 0.16
Nodes (12): WA 0.7.0 independent gameplay log audit (doc), Audio-thread busy fraction and callback readings, AcousticTrace.Emit trace selection weakness, WA 0.7.0 independent positional loop sources (doc), Vanilla nearest-only looping concurrency, Prefix on ZSFX.ConcurrencyDisable (first fix), WA 0.7.0 Original A_/_A one-audible-loop bug (doc), GetLoopingMaxConcurrency vs UpdateLoopingConcurrency contradiction (+4 more)

### Community 55 - "Community 55"
Cohesion: 0.22
Nodes (14): WA 0.7.0 source-audit corrections, Remove -60 dB hard mute in Budget.Step, Batch.Step first-request-over-budget fix, Remove periodic stationary polling (2 s recast, room, ocean scans), WA 0.7.0 Complete Source Function Audit, Batch.Apply 363-line path solver, Budget.Step muting sweep, FresnelEdge / Diffraction / ContinuousEdges diffraction models (+6 more)

### Community 56 - "Community 56"
Cohesion: 0.22
Nodes (13): Valheim audio forensics (2026-11-08), Audio-thread load 11-15% (1024-frame, 21.33 ms buffer), Budget.cs 0.25 s Full-HRTF quality switching, Audio-thread float[] allocation in Filter.Crossfade, Echo delay-buffer pool ownership race, Travel.cs Stop + PlayDelayed hard restart, Outside-ambience shell model (Arup + Locher), Features stripped or reverted (echo, HRTF LOD, clean mix, own reverb, bounces) (+5 more)

### Community 57 - "Community 57"
Cohesion: 0.17
Nodes (10): NativeMeter, consumed, next, Packet, input, output, samples, version (+2 more)

### Community 58 - "Community 58"
Cohesion: 0.21
Nodes (10): Known wall edges shade the illuminated side (Fresnel), ContinuousEdges cached-edge evaluator, Smooth path-detour weighting of all verified edges, Fresnel physical-geometry and renderer parity (2026-11-22), TestFresnelGeometryParity.ps1 (324 assertions), ITU-R P.526-16 knife-edge diffraction, Material transmission fitted to actual two-pole response, Oblique-incidence Fresnel distances d1,d2 along the path (+2 more)

### Community 61 - "Community 61"
Cohesion: 0.20
Nodes (9): Async 256-command field raycast job, WA 0.7.0 General Environmental Emitter Field (doc), EmitterDomain / EmitterSurface / Patch model, Environmental field gameplay test protocol, Occlusion.Ridge Heightmap.GetHeight ArgumentOutOfRange exception, WA 0.7.0 listener visibility to outdoor ground (doc), WA 0.7.0 Open-arch rain transmission fix (doc), WA 0.7.0 Code review corrections (doc) (+1 more)

### Community 62 - "Community 62"
Cohesion: 0.22
Nodes (10): Audible-path diagnostics and job-invalidation hardening (2026-11-22), AcousticTrace main-thread snapshots, AnalyzeAcousticTrace.ps1 offline parser, Bounded event-history rings (gain changes, geometry edits), Remaining gap: full path simulator, IR reverb, measured HRTF, Offline trace summary report, Possible anomalies: stale generations, meter drops, old path age, DSP parity and diagnostic consistency pass (2026-11-22) (+2 more)

### Community 63 - "Community 63"
Cohesion: 0.20
Nodes (11): Continuous rain: EnvMan target, 2D bridge voice, indirect floor, direct field, RainField directional sector rain, Retire earlier experimental rain code, Sheltered rain inside buildings (0.72 gain floor, 6500 Hz), Finite acceptance gates for 0.7.0 RC, 43 production C# source file inventory, 0.7.0 finite release candidate gate report, 0.5.2 window rain copies matched by direction (+3 more)

### Community 64 - "Community 64"
Cohesion: 0.22
Nodes (3): Built, Removed, SceneryDestroyed

### Community 65 - "Community 65"
Cohesion: 0.22
Nodes (11): Follow proximity-owner bug, Spots source placement overhaul, Full ValheimSOURCE audio coverage audit (2026-11-09), Coverage ledger of 12 audible-source classes, Lava ambience misclassified as 2D (AudioMan parent heuristic), Non-ZSFX AudioSources (ship, shield hum, music), Source lifecycle contract (register to recycle), Sounds keeping place as you turn (2026-11-09) (+3 more)

### Community 66 - "Community 66"
Cohesion: 0.24
Nodes (10): AcousticFilter (Filter.cs) per-sound DSP, Air absorption 16-tap min-phase FIR (ISO 9613-1), Ears.cs HRTF (ku100.bin SADIE II average), Ground effect (ISO 9613-2 table 3), Judgement values list (model choices, not measurements), Nexus description for Wire's Acoustics, Proximity Voice Chat (Azumatt) compatibility, Standards and sources (ISO 9613, ITU-R P.526, FHWA, SADIE II, Steam Audio presets) (+2 more)

### Community 69 - "Community 69"
Cohesion: 0.20
Nodes (6): Dispatch(), energy(), getData, WireBlendCurrent(), WireReadManaged(), observeHdr()

### Community 70 - "Community 70"
Cohesion: 0.18
Nodes (9): PeakGuard, gain, hold, maxPeriod, period, rate, release, sinceRise (+1 more)

### Community 73 - "Community 73"
Cohesion: 0.20
Nodes (10): Ambience.IsWindTexture classifier and wind-texture pan/shelter, WindPropagation.cs FHWA/NCHRP 791 wind tables, Previous hard-coded wind carry model, Ambience.cs outside-through-walls and cave loop handling, Room.cs 64-ray room survey and Eyring reverb, Biome ambience experiment (removed), Cozy pass: reverb send scaled by transmission, AudioProvenance.cs random and lava ambient producer tags (+2 more)

### Community 75 - "Community 75"
Cohesion: 0.20
Nodes (10): EnvironmentalEmitterField abstraction, Valheim EnvMan/EnvSetup rain exposure findings, Multi-window sound transmission, Median-ray all-or-nothing occlusion root cause, ThreeRayTransmission weighted partial occlusion, Portals.cs candidate opening discovery, Symmetrized portal neighbour graph, Two-leg portal validation (listener to portal, portal to source) (+2 more)

### Community 77 - "Community 77"
Cohesion: 0.27
Nodes (3): Doppler, Apply, MachineRamp

### Community 80 - "Community 80"
Cohesion: 0.22
Nodes (8): Ambience.Glide, WA 0.7.0 Original roof-rain coloration restored with smoothing (doc), WA 0.7.0 rejected procedural roof impacts (doc), WA 0.7.0 RC roof continuity (doc), Roof continuity and EnvironmentalField.Ready dropout avoidance, WA 0.7.0 Roof surface impacts + gradual exterior-field response (doc), FieldTau 0.38s field smoothing, SurfaceImpacts roof material provider (later removed)

### Community 81 - "Community 81"
Cohesion: 0.24
Nodes (9): WA 0.7.0 Single-source rain filter, RainField.Access / WindowAccess geometry helper, WeatherAcoustics.BridgeNeeded removal, WA 0.7.0 Rain architecture reset: one virtual point source, In-game acceptance tests (arch, basement, attic, two openings), Obsolete rain path to remove (RainField ground commands, +104 rays), WA 0.7.0 Window Audibility Continuity, Prewarm silent sector voices within 10 m (+1 more)

### Community 82 - "Community 82"
Cohesion: 0.22
Nodes (8): Source geometry cached in owner local space, Geometry change compatibility (2026-11-22), New Harmony patches: TerrainComp, MineRock5, Destructible, Removed idle 1 s room and 2 s loop safety raycasts, ZSFX loops without m_distanceReverb may miss geometry refresh, Architecture verification, isolated pass (2026-11-22), Area.Invalidate must clear ancestor shape caches, GeometryEvents.SceneryDestroyed invalidates shape cache

### Community 83 - "Community 83"
Cohesion: 0.25
Nodes (9): Chest lid sources and terrain raise placement fix, Sound placement (Spots, Animated, WeaponParts, Area.Voice, Equip), Single-edge Fresnel while all rays blocked, Where each sound comes from (placement proposal), Spots.cs / Follow.cs / Area.Voice placement mechanisms, SourceVolume emitting sphere, Tuning setting: Source-volume rays, SourceVolume.cs volumetric source occlusion (+1 more)

### Community 84 - "Community 84"
Cohesion: 0.25
Nodes (9): Batch.cs sound check queue and Tidy, Vorbis codec reserve (128 codecs), Combat/kill audio-hitch investigation 2026-12-05/06, EmitterPool death-effect pooling, Area geometry owner index, Physics write fence from outstanding RaycastCommand jobs, RayPlan.cs shared ray plan, 128 real voices and Budget ranking (+1 more)

### Community 85 - "Community 85"
Cohesion: 0.31
Nodes (4): EnvironmentalField, Cutoff, Gain, Ready

### Community 86 - "Community 86"
Cohesion: 0.25
Nodes (8): One stable world-space virtual rain emitter, WA 0.7.0 narrow-window detection and profiler audit, Room offset-ray pair verification of lone openings (seam vs window), WiresProfiler captures (WA 0.27-0.38 ms/frame), WA 0.7.0 Zero-extra-ray exterior environmental field, EnvironmentalField angular exterior incident sound, Environmental field limitations (narrow oblique openings, first-hit only), Room.Measure 64-ray room integration

### Community 87 - "Community 87"
Cohesion: 0.32
Nodes (7): Footstep click and source-point worklog (2026-11-10 to 11-12), Barron/Eyring reverb levels rejected by ear, Declick attempts (lead-in, ring fit, table, live filter, copies), Clips starting mid-waveform cause the recorded click, Realism pass: standards-based walls, air, diffraction, wind, Source audit of cited papers, Resources.UnloadUnusedAssets reverts in-place clip edits

### Community 90 - "Community 90"
Cohesion: 0.25
Nodes (8): MaxHits saturation fictitious 15 dB wall removed, Ignored broad collider proxies on known open pieces, Steam Audio material presets mapped from WearNTear.MaterialType, OpenPanelArea.cs mesh-projected open fraction, ASHRAE composite partition transmission tau_eff = phi + (1-phi) tau, SpectralPaths Cascade (series) vs Combine (parallel), Serial wall cascade in Occlusion.cs, One wall counts once (REBUILD_ENV)

### Community 91 - "Community 91"
Cohesion: 0.25
Nodes (8): Kinds, Ambient, Menu, Ocean, Other, Outside, Sfx, Voice

### Community 92 - "Community 92"
Cohesion: 0.25
Nodes (7): Batch.PortalTransfer (shared SFX and environment), Nearest-owner resolution (ZNetView/Character/Piece/Container/Fireplace/Destructible/Rigidbody), AnalyticOcclusion (single box wall Fresnel knife-edge), WA 0.7.0 propagation, weather and source-location polish (doc), Rain identification via EnvSetup.m_ambientLoop and active ambient clip, Spots.PieceAt unique-owner attribution, WA 0.7.0 Rain and ambience opening routing correction (doc)

### Community 93 - "Community 93"
Cohesion: 0.25
Nodes (5): WA 0.7.0 world loop lifecycle fades (doc, reverted), WA 0.7.0 RC menu-audio source ownership correction (doc), WA 0.7.0 pre-release audit and candidate (doc), Manifest BepInExPack dependency fix, VerifyReleaseCandidate.ps1 static gate

### Community 94 - "Community 94"
Cohesion: 0.25
Nodes (8): WA 0.7.0 analytic direct-source visibility prototype, AnalyticOcclusion.DiskRectangle / BoxCoverage, Box face selection discrete branch, GeometryEvents world-change hooks, OpenPanelArea seven-prefab open-area table, WA 0.7.0 movement vs world-change transitions, Planned shared continuous frequency-dependent propagation response, FastGeometryResponse flag misuse on motion

### Community 95 - "Community 95"
Cohesion: 0.38
Nodes (6): 0.5.12 failed experiment, reverted (2026-11-16), Component-specific sound placement (smelter, chest, door etc.), Source-bounds occlusion (14 samples), 0.5.12 worklog (failed prototype), Any clear bounds sample clears the source (position unchanged), Smelter ore/fuel sound at the operated switch

### Community 96 - "Community 96"
Cohesion: 0.29
Nodes (3): Spawned, AtDungeonRoom, AtLocation

### Community 101 - "Community 101"
Cohesion: 0.29
Nodes (5): Area.Measure, WA 0.7.0 Restore fire size hierarchy (doc), Debug polyphony log with authoredRange, Invalidate source bounds on new playback, WA 0.7.0 generalized owned source geometry (doc)

### Community 102 - "Community 102"
Cohesion: 0.29
Nodes (6): WeatherAcoustics.OpeningGain and aperture ranking, WA 0.7.0 rain field + WS profiler diagnostic (doc), RainField eight-sector exterior impact proxy, WiresProfiler WS timing capture (Keypad9), WA 0.7.0 Rain Response and Source Geometry audit (doc), WS profiler readings 2026-11-22 (DrawFaceCore)

### Community 103 - "Community 103"
Cohesion: 0.33
Nodes (5): Corner-path spectral architecture pass (2026-11-22), Finite obstacle spectral normalization, Steam Audio / Wwise reference model, Actual two-pole discrete-time filter with 20 kHz bypass, AcousticMath shared interpolation and occlusion helpers

### Community 104 - "Community 104"
Cohesion: 0.40
Nodes (4): HdrWindow, gain, rate, release

### Community 105 - "Community 105"
Cohesion: 0.40
Nodes (4): glide, expf64(), logf64(), loglerp()

### Community 106 - "Community 106"
Cohesion: 0.33
Nodes (6): WA 0.7.0 stutter, nonblocking jobs and analytical worker pass, AcousticTrace 512-entry ring and top-24 transitions, AnalyticWorker (pooled ThreadPool worker), Heightmap.GetHeight ArgumentOutOfRange in Occlusion.Ridge, Complete only finished jobs (Room, Directions), Directions.Step per-frame transform job

### Community 108 - "Community 108"
Cohesion: 0.40
Nodes (5): EmitterDomain, AtmosphericVolume, ExteriorSurface, Shoreline, Vegetation

### Community 109 - "Community 109"
Cohesion: 0.40
Nodes (5): Kind, Ground, Limb, Other, Voice

### Community 111 - "Community 111"
Cohesion: 0.50
Nodes (4): WA 0.7.0 Event-Accurate Source Extents (doc), LocalizedEvent flag, SourceVolume.Project, Halton sampling inside owner box

### Community 112 - "Community 112"
Cohesion: 0.50
Nodes (5): WA 0.7.0 wind-carried world sound respects wind cover, Room.WindSurveyReady guard and 7.3 degree heading refresh, Directions.WindCarryDb scaled by Ambience.WindExposure, Wind gain via AcousticFilter.SourceLevel (not AudioSource.volume), Ambience (wind/rain/portal ambience handling)

### Community 113 - "Community 113"
Cohesion: 0.50
Nodes (3): net472, Microsoft.NETFramework.ReferenceAssemblies (1.0.3), Microsoft.NET.Sdk

### Community 115 - "Community 115"
Cohesion: 0.50
Nodes (4): HDR mix: SFX adaptive dynamics, logical HDR envelopes, master PeakGuard, Deflate-packed embedded resources (0.10.1), Release 0.10.2 prepared, STONE_BURST deep-fried SFX report

### Community 117 - "Community 117"
Cohesion: 0.50
Nodes (4): ku100 human-average HRTF table prompt, ku100.bin (KU4F format HRIR table), SADIE II human subject SOFA HRIRs, AcousticFilter.Spatialize handmade HRTF

### Community 118 - "Community 118"
Cohesion: 0.50
Nodes (4): Occlusion.Run main sound path, Wood wall transmission worklog 2026-11-09, AudioProvenance transpilers verified working, Occlusion wall weights (wood 1.00, timber 1.10, ice 1.00)

### Community 119 - "Community 119"
Cohesion: 0.67
Nodes (3): Same-frame starts and absolute DSP-clock scheduling, Uncapped travel time at 343.4 m/s, Travel.cs PlayWithTravel Harmony transpiler

### Community 121 - "Community 121"
Cohesion: 1.00
Nodes (3): WA 0.7.0 rendered weapon source volume, Spots.Place weapon swing eligibility, WeaponVisual / Area.WeaponOf source shape

## Knowledge Gaps
- **338 isolated node(s):** `OcclusionStrength`, `WindExposure`, `Count`, `Last`, `this[]` (+333 more)
  These have ≤1 connection - possible missing edges or undocumented components. (Counts symbols only; 518 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **31 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `AcousticFilter` connect `Filter & Area Tracking` to `Plugin Bootstrap & Trace`, `Audio Mixer Patches`, `Interaction & Fades`, `Analytic Occlusion`, `Raycast Batches`, `Source Renderers & Stations`, `Portals & Batches`, `World Change & Geometry Trace`, `Creature Sounds`, `Ears HRTF`, `Ambience & AudioMan`, `Directions & Workers`, `Community 26`, `Community 29`, `Community 34`, `Community 37`, `Community 38`, `Community 40`, `Community 42`, `Community 43`, `Community 47`, `Community 48`, `Community 49`, `Community 50`, `Community 59`, `Community 60`, `Community 64`, `Community 68`, `Community 71`, `Community 72`, `Community 76`, `Community 77`, `Community 78`, `Community 79`, `Community 91`, `Community 97`, `Community 116`?**
  _High betweenness centrality (0.122) - this node is a cross-community bridge._
- **What connects `OcclusionStrength`, `WindExposure`, `Count` to the rest of the system?**
  _338 weakly-connected nodes found - possible documentation gaps or missing edges._
- **Should `Plugin Bootstrap & Trace` be split into smaller, more focused modules?**
  _Cohesion score 0.053534660260809885 - nodes in this community are weakly interconnected._
- **Why does `NativeAudio` connect `Community 35` to `Plugin Bootstrap & Trace`, `Community 68`, `Community 37`, `Community 39`, `Community 43`, `Community 116`, `Community 89`, `Community 59`, `Community 25`, `Community 31`?**
  _High betweenness centrality (0.041) - this node is a cross-community bridge._
- **Should `Audio Mixer Patches` be split into smaller, more focused modules?**
  _Cohesion score 0.052600818234950324 - nodes in this community are weakly interconnected._
- **Why does `Room` connect `Community 49` to `Plugin Bootstrap & Trace`, `Community 97`, `Community 99`, `Community 37`, `Analytic Occlusion`, `Raycast Batches`, `Community 43`, `Source Renderers & Stations`, `World Change & Geometry Trace`, `Community 79`, `Ambience & AudioMan`, `Community 50`, `Community 114`, `Community 85`, `Raycast Commands`, `Geometry Events & Doors`, `Community 60`?**
  _High betweenness centrality (0.029) - this node is a cross-community bridge._
- **Should `Native C++ Runtime` be split into smaller, more focused modules?**
  _Cohesion score 0.0647307924984876 - nodes in this community are weakly interconnected._