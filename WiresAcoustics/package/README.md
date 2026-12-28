# Wire's Acoustics

**Ray-traced sound for Valheim. Realistic acoustics, spatial audio and HDR mixing: hear the room you're in, the walls around you and the world outside.**

![Wire's Acoustics](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresAcoustics/images/hero.jpg)

In short:

* **Every space sounds like itself.** A stone hall rings, a log cabin sounds warm, a cave sounds like a cave and open ground is dry.
* **Walls finally matter.** The fight outside is muffled until you open the door, and you hear it through the window it really comes through.
* **You know where things are.** Front, back, up and down, not just left and right. Best with headphones.
* **The world gets bigger.** Far sounds arrive late, lose their highs and carry with the wind instead of abruptly cutting off at their original range.
* **Rain, wind and sea respond to your shelter,** coming through openings and changing with the materials around you.

Vanilla will sound flat once you go back.

Inspired by [Physically-based audio: why most games sound fake](https://www.youtube.com/watch?v=oN4NZ0sDqKQ) (Voxel Devlog #31). A showcase video is coming later.

## How it works

Rays go out from your character's head in every direction, the way light is traced in a renderer. They find out how big the space is, how closed in, what it's made of and where the openings are. Positional sounds are then shaped by that survey and by their own paths through the world. The mod combines direct transmission, diffraction and alternative paths through openings; it is a real-time acoustic approximation, not a full wave simulation.

Direction follows the camera, as you see it. Distance, travel time, Doppler and obstruction are measured from your character's head, so moving the third-person camera does not move your acoustic listener away from your character.

## Features

* **Reverb from the real space:** worked out from its size, shape and materials. Furniture, rugs and curtains make a room softer, windows and doors let sound out.
* **Walls by material:** stone keeps out more than wood, a grate hardly anything. The next room is muffled, not silent.
* **Sound finds a way:** through windows, doors and roof holes, round corners and over half walls. Direct and indirect paths blend in level, tone and direction rather than switching abruptly. Open or close a door, build or remove a wall, and the acoustics adapt.
* **Muffling by frequency:** lows, mids and highs are worked out on their own through walls, round corners and over edges. The highs drop as far as the path calls for and then level off, so what is behind a doorframe, a corner or a wall keeps its detail and is easier to recognise. Materials differ in how much of the top end they let through, and outdoor ambience, sea and rain on your roof are muffled the same way.
* **Volumetric occlusion:** known emitting areas use their actual rotated and scaled geometry. Rays sample how much of a source is visible, so a large fire or machine can be partly hidden behind a wall instead of suddenly becoming muffled. Localized impacts and other point events keep their exact positions. Modded see-through pieces are measured for their open area too.
* **Hills, rocks and trees** block sound by their size: a trunk barely matters, a boulder takes the highs off, a hill takes a lot.
* **Distance, propagation and Doppler:** natural distance attenuation and travel at the speed of sound for the temperature, without the old half-second delay cap. Approaching and departing sounds change pitch with their relative motion. Eligible positional one-shots are scheduled on the audio DSP clock, and local timed effects are kept alive long enough for their delayed sound to play.
* **Air and ground:** frequency-dependent air absorption changes with distance and temperature, and combines with wall muffling. Soft ground can reduce the low mids of distant sounds; hard surfaces and nearby sounds are largely unaffected.
* **Temperature and humidity:** every biome has its own, changing with the hour, rain, blizzards and heat storms, with dungeons different from the open, blending smoothly from one biome to the next and toward the sea along coasts. Rain, mist and dungeons are saturated, deserts dry. They set how much the air dulls far sounds, and the temperature how fast sound travels. On clear, calm nights sound carries farther; under a high sun it falls short sooner. Out at sea it carries like a clear night all day. Shelters and rooms warmed by a fire or hearth have their own air, so a sound inside a warm shack in the cold doesn't get the cold air.
* **Wind:** changes how far positional sounds carry according to wind direction, distance, ground and shelter. Ambient wind follows the weather, with gusts and lulls and reduced level and highs in sheltered areas.
* **Weather and sea:** exterior ambience responds to the openings and materials around you. Rain uses the original Valheim recording, shaped by real overhead roof coverage and material; the sea is heard from the nearby shoreline, with partial obstruction.
* **Precise sound placement:** weapon swings follow the moving weapon, kicks come from the foot, creature calls from the head, death sounds follow the body, and equipment sounds come from the part being equipped. Chests, doors, ships, fires and crafting machines have localized emitting points or areas; interaction sounds come from the part you actually use.
* **Footsteps:** Every foot sounds when and where it lands, four-legged creatures and all, with turns and shuffles counted, a gentle step is quieter than a firm one and a heavy creature's is louder than yours. They carry as far as any other sound. The sounds are Valheim's own for the ground underfoot. Creatures without feet, swimming and landing from a jump are as before.
* **Independent world sounds:** several fires and machines can be heard at their own positions rather than suppressing one another just because they use the same looping sound. Random loop phases avoid artificial synchronization without affecting music, UI or ambient tracks.
* **255 sounds at once:** Up to 255 sounds play at once instead of Valheim's 32, so in a busy base or a big fight a new sound no longer silences one that's still playing. On Linux and macOS, Valheim's recorded sounds stay at 32.
* **HRTF (headphones):** measured human head-related transfer functions from SADIE II provide directional tone, level and interaural delay for positional sounds. Directions blend smoothly as you turn, including front, back, above and below. Known larger sources can have spatial width.
* **HDR audio:** a Wwise-inspired dynamic loudness window follows the loudest active sound, using its authored radius, cached measured clip normalization and live processed audio level. Loud effects retain their prominence while ordinary sounds retain their normal baseline level. Unrecognized clips use live measurements without a cached normalization.
* **Adaptive master peak protection:** limits extreme peaks in the master mix and adapts to repeated overloads to reduce bass distortion when many loud sounds overlap. It uses linked channel gain to preserve the stereo image and adds no lookahead buffer or playback latency.
* **Extras:** a portal's hum carries through with you, the Mistlands mist no longer lowers the pitch, and the main menu gets the HRTF too.

## Headphones or speakers

Headphones are best. Turn off Windows Sonic, Dolby Atmos for Headphones and other headphone spatializers while using HRTF, so the sound is not spatialized twice. For stereo speakers, turn HRTF off. On multichannel surround output (such as 5.1 or 7.1), the mod uses the game's own panning; room and propagation effects remain available.

## Works with

* **Proximity Voice Chat (Azumatt):** voices come from the speaker's head and get walls, openings and HRTF.
* **Wire's Stackify:** its chest sounds come from each chest.

## Performance

Physics raycasts are batched on worker threads, and sample processing runs on the audio thread. Identical propagation queries can share results, known source geometry is cached, and the room survey is reused until movement or geometry changes require another check, with periodic maintenance.

On compatible 64-bit player builds, native SIMD DSP operates inside Valheim's existing audio graph. It uses vectorized HRTF convolution, fractional delays, air absorption and muffling filters. Settled silent voices skip unnecessary processing, and inaudible filter tails are handled efficiently without deliberately truncating audible tails or delaying reactivation. Audio buffers and eligible emitters are reused to reduce allocation and startup overhead.

New sounds are normally prepared within the same game update and begin with their initial acoustic settings already calculated. The mod does not add a separate DSP processing buffer; intentional sound travel time and the game's own audio buffering still apply.

Native SIMD DSP builds are available for Windows x64, Linux x64 and macOS (Intel and Apple Silicon). On Linux, macOS and unrecognized Windows engine builds, processing uses Unity's managed audio callback. Direct FMOD processing, HDR mixing and master peak protection require compatible Windows engine and mixer hooks. The original managed DSP remains available if the native library cannot be used. Actual performance depends on the scene, hardware and settings.

## Settings

* **General:** Enabled (master switch), Room reverb, Realistic distance, Muffling, HRTF (headphones), Travel time, Doppler (requires Realistic distance), Air, Wind, Sound placement, Voice chat and Random loop start.
* **Tuning:** Reverb strength (0-2), HRTF strength (0-1), Muffling strength (0-1.5).
* **Advanced tuning:** Source-volume rays (0, 4, 8, 16 or 32 additional rays; default 16, adapted to source size and distance), Unshaped source sphere radius (0-3 m; default 0 for point sources), Dynamic mix, Adaptive dynamics and Master peak protection. The last three are enabled by default where compatible mixer hooks are available.

## Installation and compatibility

Requires BepInExPack for Valheim. Install on the client through your mod manager, or place WiresAcoustics.dll in the BepInEx/plugins folder. No server installation is required. Configuration: BepInEx/config/wire.valheim.acoustics.cfg (also editable through a compatible configuration manager).

## Sources

Wherever I could, the numbers come from measurements and standards instead of being made up:

* **Walls:** the material presets of Valve's [Steam Audio](https://valvesoftware.github.io/steam-audio/doc/capi/scene.html); see-through pieces by how open they are (area-weighted, as ASHRAE does).
* **Edges of walls:** Fresnel knife-edge diffraction ([ITU-R P.526](https://www.itu.int/rec/R-REC-P.526)).
* **Corners, hills and obstacles:** Maekawa's barrier formula as [Kurze and Anderson](https://doi.org/10.1016/0003-682X%2871%2990024-7) wrote it (1971), capped at 20 dB as in [ISO 9613-2](https://www.iso.org/standard/20649.html).
* **Air:** [ISO 9613-1](https://www.iso.org/standard/17426.html).
* **Temperature and humidity:** estimates for each biome, started from the climate normals of [Dallol](https://en.wikipedia.org/wiki/Dallol_(ghost_town)), [Szeged](https://en.wikipedia.org/wiki/Szeged), [Bergen](https://en.wikipedia.org/wiki/Bergen), [Tórshavn](https://en.wikipedia.org/wiki/T%C3%B3rshavn), [Oulu](https://en.wikipedia.org/wiki/Oulu), [Sodankylä](https://en.wikipedia.org/wiki/Sodankyl%C3%A4), [Zugspitze](https://en.wikipedia.org/wiki/Zugspitze) and [Ny-Ålesund](https://en.wikipedia.org/wiki/Ny-%C3%85lesund); the day's humidity from a steady dew point (Magnus formula); rain by Stull's wet-bulb formula (2011).
* **Ground between you and a sound:** [ISO 9613-2](https://www.iso.org/standard/20649.html), table 3.
* **Wind:** the NCHRP Report 791 results in the [FHWA Noise Measurement Handbook](https://www.fhwa.dot.gov/Environment/noise/measurement/handbook.cfm).
* **Surfaces:** [Sengpiel](https://sengpielaudio.com/calculator-RT60Coeff.htm), the [pyroomacoustics database](https://pyroomacoustics.readthedocs.io/en/stable/pyroomacoustics.materials.database.html), [heyizhou.net](https://heyizhou.net/notes/absorption-coefficients) (steel, and heavy wood from Vorländer); tree bark from [Li et al., 2020](https://doi.org/10.1016/j.apacoust.2020.107328).
* **Ground:** the Nord2000 classes ([d&b NoizCalc white paper](https://www.dbaudio.com/assets/products/downloads/software/noizcalc/dbaudio-noizcalc-technical-white-paper-1.6-en.pdf)) with [Delany and Bazley's model](https://doi.org/10.1016/0003-682X%2870%2990031-9) (1970).
* **Room reverb:** [Eyring's formula](https://en.wikipedia.org/wiki/Reverberation) with the mean free path (4V/S) and the [critical distance](https://strutt.arup.com/help/Electroacoustics/DCritical.htm).
* **Outside sounds indoors:** checked against [Locher et al., 2018](https://doi.org/10.3390/ijerph15010149).
* **Direction round walls:** the [precedence effect](https://en.wikipedia.org/wiki/Precedence_effect) (Haas 1951, Blauert 1983).
* **HRTF:** the average of 18 real people's measured HRTFs, subjects H3 to H20 of the [SADIE II database](https://www.york.ac.uk/sadie-project/database.html) (Armstrong, Thresh and Kearney, University of York, 2018; [paper](https://doi.org/10.3390/app8112029); Apache License 2.0, included). Stored as 64-tap minimum-phase filters and per-ear fractional delays on a grid of 24 elevations and 72 azimuths (48 kHz reference), interpolated between directions and adapted to the output sample rate, following the representation used by [OpenAL Soft](https://openal-soft.org). Of the colour both ears hear together only the broad shape is kept (see below), so Valheim still sounds like Valheim.
* **Sea as a line source:** [Hong Kong EPD](https://www.epd.gov.hk/epd/noise_education/web/ENG_EPD_HTML/m1/intro_6.html).

Model choices and tuning values (not measurements or universal physical laws):

* **Rooms:** heard at half their built size and as furnished homes (Valheim builds are about twice real size and bare), the reverb's loudness and tone, 3 dB softer first reflections and 4 dB darker reverb indoors, how much trees close a space in, what props absorb.
* **Wind:** 12 dB less and down to 800 Hz in the lee of things, gusts up to 4 dB either way, up to 2 dB louder side-on and 3 dB quieter with your back to it, full wind taken as 12 m/s.
* **Frequency bands:** lows, 2 kHz and 16 kHz stand for the whole range, each worked out on its own, and where the highs level off.
* **In the way:** how much soft obstacles muffle, a wall counting once however many pieces it's built from, the two rays 8 cm beside every line, where the mod looks for a way round a wall (up to 5.5 m along it).
* **Distance:** inverse-distance attenuation (6 dB per doubling) anchored to Valheim's authored full-volume distance, fires scaled by their authored range, and local ground used as an approximation of the ground along the path. The speed of sound follows the temperature where you are.
* **Temperature and humidity:** each biome's day and night temperature, humidity and dungeon temperature are estimates, with the sea having its own, colder beside the Deep North; every biome, the sea included, blends into the next over 150 m; coldest at sunrise, warmest at 14:00; blizzards one daily swing colder; heat storms 3.4 C hotter; dungeons 100% humid and following the weather outside by 10%; walls hold the daily mean; night bending sound like a 2.4 m/s wind toward you, a high sun like one away (over the open sea the day counts as night), neither in rain, snow or wind of 6 m/s and up.
* **Footsteps:** how high a foot has to rise to count as a step (5 cm), how close to the ground counts as touching it (1 cm), where a step sound's thud begins (the rise to half its loudest), and loudness following how fast the foot falls, with a usual walking step or harder as Valheim's own level. A creature's steps get louder with the square root of its weight against yours.
* **Placing:** random bird and insect calls 1 m above whatever is at their spot and not on buildings within 10 m of you (moved out 4 m at a time), your unplaced sounds made placed with a near distance of at least 1 m, a door's sounds 15 cm in from its hinge.
* **HRTF:** how broad that shape is (2 octaves): the narrow peaks and dips of real ears made everything sound like worse headphones.
* **Openings:** how big a gap must be to count as an opening (a sphere with 10 cm radius).
* **HDR and peak protection:** a source-driven loudness window inspired by Wwise, with a 2:1 logical level ratio and 80 ms release. Clip normalization, radius weighting and master peak recovery are tuned for Valheim; this is not Wwise middleware or authored Wwise HDR metadata.

Disclaimer: development is AI assisted. Not fully human or AI.

Donations: [ko-fi.com/krosshair](https://ko-fi.com/krosshair)
