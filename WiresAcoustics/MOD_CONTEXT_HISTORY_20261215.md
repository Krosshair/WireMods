# Wire's Acoustics: context
Ray traced sound: reverb from the real room, muffling by material, sound through openings, distance, air, ground, wind, temperature, HRTF. Released 0.10.4; 0.11.0 prepared 2026-12-15 (changelog heading set, source Version still 0.10.4: Publish.ps1 rewrites it). He runs `publish WiresAcoustics -Version 0.11.0`. Full dev history of 0.9 to 0.10 lives in `backup/*/workflow.md` and git, not here.
Knowledge graph: `graphify query "<question>"` from this folder (`.graphifyignore` skips backups). A hook blocks broad grep here: graph first, then one named file.

## Architecture
- `Filter.cs` (AcousticFilter): per-sound OnAudioFilterRead on the audio thread: gain, two high shelves (250/2000 Hz), air FIR, ground dip, then `Spatialize` (HRTF) on stereo only. Budget turns work on/off with a flag, never component enable (stalls Unity's mixer). DSP runs native (SIMD, `src/native/*`, embedded resource) with managed fallback; `NativeDsp.cpp shelvesFor` must match `SpectralPaths.ShelvesFor`.
- Paths carry three bands: lows, 2 kHz (`Tone.Cut`), 16 kHz (`Tone.Top`). Diffraction vs Kurze-Anderson 0.57 dB RMS. Ambient bed, ocean, rain take tone from Room.WallTone / RoofTone.
- Air: 16-tap min-phase FIR per 2 m (ISO 9613-1), table keyed by whole degree and 2% humidity (`AcousticFilter.Key`). Ground: ISO 9613-2 dip, G from `Room.GroundPorous`, 4 Hz in `Directions.Ground`.
- `Climate.cs` (4 Hz, from Directions.Step slow block, only while sounds are pending): biome blended from Valheim's 12 m biome grid (150 m rollover, sea included, Deep North sea by `IsDeepnorth`), his own per-biome day/night temperature, humidity and dungeon values, hour curve, dew point, wet bulb in rain, storms, dungeons (y>3000) saturated. Feeds air tables, `Doppler.Speed`, and thermal refraction as an equivalent wind (+-2.4 m/s) in the FHWA wind lookup.
- Per-path air (0.11.0): global air is the open air. `PathLength(distance, sameSpace)` converts the inside stretch to open-air length with `AirRatio` (ISO least squares over 1 to 16 kHz). Inside air = open air kept from its day swing by cover (`Room.Closed`), warmed to 20 C by cover if an `EffectArea` Heat area covers you (`HeatedAt`, 4 Hz, no rays), humidity keeps its vapour (5..100%). Same space = no wall on that sound's path (`f.Walls.Near`); else only `Room.Reach` next to you. Effect is small (Deep North warm shack ~0.5 dB at 16 kHz per 10 m); only own space modelled.
- `Ears.cs`: HRTF from `src/ku100.bin` (SADIE II average, 24 x 72 directions, 64-tap min-phase + delay). Room.cs: 64 rays, Eyring reverb, tone by ear. Distance: inverse-distance, 6 dB per doubling past range, fires exempt; speed 343.4 m/s equivalent via `Doppler.Speed`, no travel cap.
- Batch.cs/Starts.cs: queued ray checks, shared ray plan, Tidy drops stale probe pieces. Ambience.cs: AudioMan's ambient loop as "outside through the walls"; in caves/dungeons it is the place's own, left alone.

## Sound placement (Spots, Animated, WeaponParts, Area.Voice)
- Spots.Place moves a character's sounds by kind: Voice to head, Limb to the swinging part (SwingPoint trail weighted speed^6), shots to the weapon, kick to LeftFoot, creature claw table (measured offline, tools/armmid.js, limbs.js). Animated.cs handles animation events; pieces: fire loops to the nearest light, smelter machines to rig joints, sail sound mid sail.
- Fine as Valheim has them: bellows, kilns, windmill, spinning wheel, cart, fishing float, saddle. Bow draw not following the bow: cause unknown.

## Tried and dropped (don't re-propose without a new reason)
- HRTF: raw average, medoid person (front heard behind), flat EQ. Reverb: sourced material tone and directional early reflections (`_removed/session_20261126`). Air as one low-pass (over-cut 4-8 kHz). Cliff echoes (0.4.0, cost on every sound). Camera tilt counts as head tilt (yaw-only unsettled). Per-sound 17-ray cover and heat refresh (`_removed/Space.cs.20261215`, too costly for a barely audible gain).

## Rules of this mod
- He can't A/B barely audible changes: prove by numbers and code, not by play tests. Benchmarks: offline fixtures only; never launch Valheim under his account (shared PlayerPrefs reset his settings).
- Check the Gale DLL hash against source before trusting what he heard. Install via `.new` copy while Valheim is closed. Backups in `backup/<NAME>_<date>` with Restore.cmd and RestoreSource.cmd; latest RELEASE_0110_20261215.
- Filter, Ears, Directions, Occlusion, Room, Batch are LF; check others for CRLF before scripted edits. Write .cmd files with the Write tool (printf eats `\v`).
- README "judgement values" list must stay current (it now holds the biome temperature, humidity and sea values, his own estimates).

## Not built (nothing approved)
- Sea thermal bending (shift the day lapse toward the night inversion by the sea share), ground classes (lava, water, per-spot snow, cobble), turbulence on distant sounds, source directivity, forest reverb (Koli, Shelley DAFx 2013), phase/interference/room modes (hybrid wave solver study, offline first).
- Known nits: `NeedsWork` ignores the gliding 16 kHz level (needs a native readback and all three binaries rebuilt), diffraction/Fresnel use a fixed 343.4 m/s, air-filter caches are never pruned.
