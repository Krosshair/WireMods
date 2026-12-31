# Wire's Acoustics



**Ray-traced acoustics, realistic sound propagation, precise sound positioning and HRTF spatial audio.**

![Wire's Acoustics](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresAcoustics/images/hero.jpg)

Windows, Linux and macOS, client side. Headphones recommended.

## Acoustics

Rays are cast from your character's head to measure the surrounding space. Each sound also accounts for the paths it can take to reach you.

* **Dynamic reverb:** Calculated from the size, shape and materials of your surroundings.
* **Echo:** Sounds echo off what's around you, from its side: trees, buildings and hills.
* **Muffling:** Obstacles absorb different frequencies depending on their size and material.
* **Diffraction:** Sound travels around corners, over obstacles and through openings.
* **Volumetric sound sources:** Larger objects emit sound across their surface and can be partially obstructed.

## Sound propagation

* **Realistic distance:** Sounds fall off like real sound and end at their vanilla range.
* **Travel time:** Accounts for distance and temperature.
* **Doppler effect**
* **Air and ground absorption**
* **Climate:** Each biome has its own temperature and humidity, changing with the weather and time of day.
* **Wind:** Affects how far sound carries in each direction.

## Sound placement

* **Precise positioning:** Sounds originate from the exact limb or part producing them and follow it as it moves.
* **Weather and ambience:** Rain and wind respond to shelter, openings and building materials.
* **Sea:** Waves are heard from the nearby shoreline.

## Audio rendering

* **HRTF:** 3D headphone audio based on measurements from 18 people.
* **Simultaneous sounds:** Up to 255 instead of vanilla's 32 on supported Windows builds.
* **Independent sounds:** Multiple instances of the same looping sound no longer silence one another.
* **Full detail mixing:** Loud sounds no longer suppress quieter ones.
* **Adaptive peak protection:** Limits clipping and distortion when many loud sounds overlap.

## Performance

* **Multithreading:** Raycasts run in batches across multiple CPU threads. Audio processing runs on the audio thread.
* **Caching:** Room measurements are reused until movement or changes to the environment require recalculation.
* **Shared calculations:** Identical sound propagation queries share their results.
* **Native SIMD processing:** Processes multiple audio samples simultaneously.
* **Silent sounds:** Inaudible sounds skip unnecessary processing.

No additional audio buffering. Intentional sound travel time still applies.

## Settings

Individual feature toggles and adjustable reverb, HRTF and muffling strength, source radius and ray count.

## Compatibility

* Requires BepInEx. Only install on your client. The server and other players do not need it.
* **Headphones:** Enable HRTF and disable other spatial audio software.
* **Stereo speakers:** Disable HRTF.
* **Surround speakers:** Uses Valheim's own directional panning.
* Native audio processing available on Windows x64, Linux x64 and macOS (Intel and Apple Silicon).
* Linux and macOS retain vanilla's 32 simultaneous recorded sounds.
* Echo, full detail mixing and master peak protection require compatible Windows builds.
* **Proximity Voice Chat (Azumatt):** Voices use the same acoustics and spatial positioning.
* **Wire's Stackify:** Chest sounds originate from each individual chest.

Configuration: `BepInEx/config/wire.valheim.acoustics.cfg`

Inspired by [Physically-based audio: why most games sound fake](https://www.youtube.com/watch?v=oN4NZ0sDqKQ) (Voxel Devlog #31).

## Sources

Wherever possible, values are based on real measurements and standards.

* **Walls:** Material presets from Valve's [Steam Audio](https://valvesoftware.github.io/steam-audio/doc/capi/scene.html), with openings weighted by area as in ASHRAE.
* **Diffraction:** Fresnel knife-edge diffraction ([ITU-R P.526](https://www.itu.int/rec/R-REC_P.526)).
* **Obstacles:** Maekawa's barrier formula by [Kurze and Anderson](https://doi.org/10.1016/0003-682X%2871%2990024-7) (1971), capped at 20 dB as in [ISO 9613-2](https://www.iso.org/standard/20649.html).
* **Air absorption:** [ISO 9613-1](https://www.iso.org/standard/17426.html).
* **Climate:** Biome estimates based on climate normals from [Dallol](https://en.wikipedia.org/wiki/Dallol_(ghost_town)), [Szeged](https://en.wikipedia.org/wiki/Szeged), [Bergen](https://en.wikipedia.org/wiki/Bergen), [Tórshavn](https://en.wikipedia.org/wiki/T%C3%B3rshavn), [Oulu](https://en.wikipedia.org/wiki/Oulu), [Sodankylä](https://en.wikipedia.org/wiki/Sodankyl%C3%A4), [Zugspitze](https://en.wikipedia.org/wiki/Zugspitze) and [Ny-Ålesund](https://en.wikipedia.org/wiki/Ny-%C3%85lesund). Magnus formula for humidity and Stull's wet-bulb formula (2011) for rain.
* **Ground absorption:** [ISO 9613-2](https://www.iso.org/standard/20649.html), table 3.
* **Wind:** NCHRP Report 791 results in the [FHWA Noise Measurement Handbook](https://www.fhwa.dot.gov/Environment/noise/measurement/handbook.cfm).
* **Surface absorption:** [Sengpiel](https://sengpielaudio.com/calculator-RT60Coeff.htm), [pyroomacoustics](https://pyroomacoustics.readthedocs.io/en/stable/pyroomacoustics.materials.database.html), [heyizhou.net](https://heyizhou.net/notes/absorption-coefficients), Vorländer and [Li et al., 2020](https://doi.org/10.1016/j.apacoust.2020.107328).
* **Ground materials:** Nord2000 classes ([d&b NoizCalc white paper](https://www.dbaudio.com/assets/products/downloads/software/noizcalc/dbaudio-noizcalc-technical-white-paper-1.6-en.pdf)) with [Delany and Bazley's model](https://doi.org/10.1016/0003-682X%2870%2990031-9) (1970).
* **Room reverb:** [Eyring's formula](https://en.wikipedia.org/wiki/Reverberation), mean free path (4V/S) and [critical distance](https://strutt.arup.com/help/Electroacoustics/DCritical.htm).
* **Outdoor sounds indoors:** Checked against [Locher et al., 2018](https://doi.org/10.3390/ijerph15010149).
* **Sound direction around obstacles:** [Precedence effect](https://en.wikipedia.org/wiki/Precedence_effect) (Haas 1951, Blauert 1983).
* **HRTF:** Average of subjects H3–H20 from the [SADIE II database](https://www.york.ac.uk/sadie-project/database.html) (Armstrong, Thresh and Kearney, University of York, 2018, [paper](https://doi.org/10.3390/app8112029)). Apache License 2.0, included. Filter representation based on [OpenAL Soft](https://openal-soft.org).
* **Sea as a line source:** [Hong Kong EPD](https://www.epd.gov.hk/epd/noise_education/web/ENG_EPD_HTML/m1/intro_6.html).

## Implementation and tuning

The following are approximations and tuning decisions.

* **Rooms:** Half-scale acoustic dimensions to account for Valheim's oversized buildings. Furnished room assumptions, 3 dB softer first reflections and 4 dB darker indoor reverb.
* **Wind:** Up to 12 dB attenuation and an 800 Hz low-pass filter in sheltered areas. Gusts vary by ±4 dB. Full wind assumed at 12 m/s.
* **Frequency bands:** Lows, 2 kHz and 16 kHz represent the frequency spectrum, calculated independently.
* **Obstacles:** A continuous wall counts once regardless of piece count. Additional rays are offset by 8 cm. Alternative paths are searched up to 5.5 m along walls.
* **Distance:** Inverse-distance attenuation brought to silence at Valheim's range, as loud over that range as Valheim's own. Local ground approximates the ground along the sound path.
* **Climate:** Biomes blend over 150 m. Temperature peaks at 14:00 and reaches its minimum at sunrise. Dungeons have 100% humidity and follow outdoor weather by 10%.
* **Atmospheric refraction:** Clear nights approximate a 2.4 m/s favourable wind, with the opposite effect under a high sun. Disabled during rain, snow and winds of 6 m/s or more.
* **Footsteps:** 5 cm minimum foot lift and 1 cm ground contact threshold. Volume depends on foot velocity and the square root of relative creature weight.
* **HRTF:** 64-tap minimum-phase filters with per-ear fractional delays, 24 elevations and 72 azimuths at a 48 kHz reference rate. Common spectral features are smoothed over two octaves to preserve Valheim's original sound.
* **Openings:** Minimum clearance of a 10 cm radius sphere.
* **Peak protection:** Custom threshold, ceiling and release timing.

Source code: [WiresAcoustics on GitHub](https://github.com/Krosshair/WireMods/tree/main/WiresAcoustics/src)

Development is AI-assisted.

Donations: [ko-fi.com/krosshair](https://ko-fi.com/krosshair)