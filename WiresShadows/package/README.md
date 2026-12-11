# Wire's Shadows

**Improved visuals and performance. Cached shadows, improved AO and BRDF, contact shadows, indirect rendering, GPU instancing and occlusion culling.**

Windows (DirectX 11), client side.

![Wire's Shadows](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new/shot_basement.jpg)

## Shadows

* **Cached shadows:** every placed light casts shadows, with no limit on how many. Valheim gives them to a few fires only. Each light's shadow is cached and redrawn only when something near it changes; characters, doors and other moving objects cast live shadows from every light.
* **Contact shadows:** small sun and moon shadows for grass, stones, plank edges and other details Valheim's shadow maps miss.
* **Cloud shadows:** clouds cast moving shadows on the ground.

![Light shadows, inside a base](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new/shot_upstairs.jpg)

## Shading

* **Improved AO:** coloured light bounce in corners and creases, built on Valheim's ambient occlusion.
* **Enhanced shading:** Burley diffuse instead of Lambert, for more natural shading of rough and smooth surfaces.
* **Lit weather:** rain and snow catch light according to their orientation.
* **Smooth shading** (optional): removes Valheim's toon lighting steps.
* **Light falloff** (optional, under Look): lights fade the way real light does, brighter right by the flame. A switch plus a Falloff strength slider.

![Ambient occlusion](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new/shot_ao.jpg)

## Rendering

* **GPU instancing and indirect rendering:** compatible building pieces, rocks, vegetation, crops, settled logs, machines and decorations are drawn in batches. The GPU selects visible instances and LODs, retaining their individual material variations.
* **Frustum and Hi-Z occlusion culling:** skips batched geometry outside the view or hidden behind other geometry. Hidden objects can still cast visible shadows.
* **Tiled lighting:** nearby point lights and lit weather are processed together instead of drawing a separate pass for each light.
* **Sun shadow culling:** each of the sun's shadow cascades draws only what can shadow what you see.
* **Flicker culling:** distant and fully off-screen lights stop updating their flicker.

![Lights inside a base](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new/shot_showcase.jpg)

## Performance

![Performance](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new/performance.jpg)

RTX 4090, i5-13600KF, 3440 x 1440. Standing still, same mod setup with Wire's Shadows switched on and off.

* **Inside a base:** 62 -> 75 FPS (+21%, 2.8 ms less per frame).
* **Outside:** 68 -> 80 FPS (+18%, 2.2 ms less per frame).

**Other hardware (rough estimates, not measured):**

* **Older mid-range PC** (processor 1.6x and graphics card 3x slower, e.g. Ryzen 5 3600 with an RTX 3060): about **39 -> 47 FPS in a base, 43 -> 50 outside**. Valheim is processor-bound there, so the mod's CPU savings carry through and its extra GPU work is about what it saves.
* **Weak graphics card, good processor** (6x slower, e.g. a GTX 1060 with a fast CPU): graphics-bound, so the mod can be slower than off. Try disabling Contact shadows, Improved AO and Enhanced shading.

Results depend on the scene. Large crowds near many lights and initial shadow-map generation can cost extra.

## Settings

* **Shadows:** All (default), Limited, not recommended (only the lights Valheim already gives shadows; saves video memory, and fps only with many creatures in your lights' reach), Off (no placed-light shadows).
* **Look:** Enhanced shading, Improved AO, Contact shadows, Cloud shadows and Weather catches light are on by default. Smooth shading is off. Light falloff has its own group and is off by default.
* **Performance:** Flicker culling (on), Flicker distance (15 m).
* **Benchmark:** compares the mod on and off, with the 1% low. Takes under a minute at 40 fps or more. Stand still and keep the same view.

## Compatibility

* Requires BepInEx. Only install on your client; the server and other players do not need it.
* Supports FarLands.
* Incompatible with other replacements for Valheim's lighting shader, such as Badgers Shading Overhaul.

## Sources

* [Bend Studio's screen-space shadows](https://www.bendstudio.com/blog/inside-bend-screen-space-shadows/) (Apache 2.0).
* [Disney's Burley diffuse](https://media.disneyanimation.com/uploads/production/publication_asset/48/asset/s2012_pbs_disney_brdf_notes_v3.pdf).
* [Multi-bounce ambient occlusion, Jimenez et al.](https://blog.selfshadow.com/publications/s2016-shading-course/activision/s2016_pbs_activision_occlusion.pdf). Based on Valheim's Amplify Occlusion (MIT).

Contact shadow and AO licenses are included in the DLL.

Disclaimer: development is AI assisted. Not fully human or AI.

Donations: [ko-fi.com/krosshair](https://ko-fi.com/krosshair)

![Wire's Shadows](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new/footer.jpg)
