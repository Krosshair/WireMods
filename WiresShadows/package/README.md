# Wire's Shadows

![Comparison screenwipe gif](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new2/comparison.gif)

**Improved shadows, reflections, lighting and materials, with a faster rendering pipeline.**

Windows (DirectX 11), client side.

## Shadows

![Cached shadows in a smithy](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new2/cachedshadows.jpg)

* **Better point light shadows:** Every placed light casts shadows, with no limit on how many. Shadows are cached and only redrawn when something near the light changes.
* **Moving shadows:** Moving objects cast live shadows from the 32 lights nearest you.
* **Screen-space contact shadows:** Fills in small shadows missed by the sun and moon shadow maps (grass, stones, plank edges).
* **Cloud shadows:** Clouds cast shadows on the world below.

## Rendering

This is where most of the speed comes from.

* **GPU instancing and indirect rendering:** Building pieces, rocks, vegetation, crops, logs, machines and decorations are drawn together in batches on the GPU.
* **Occlusion culling:** Skips objects outside your view or hidden behind other objects, while keeping their shadows.
* **Tiled lighting:** Nearby lights are drawn together instead of one pass each.
* **Sun shadow culling:** Each shadow cascade only renders objects that can cast visible shadows.
* **Flicker culling:** Distant and off-screen lights stop flickering.
* **Spread loading:** Spreads the loading of objects, crypt rooms and terrain across frames to reduce stutters. Distant areas are unloaded gradually.

![Performance](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new2/performance.png)

## Light and materials

![Contact shadows in the forest](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new2/contactshadowsandmaterials.jpg)

* **Global illumination** (off by default): Light and colour bounce off nearby surfaces instead of relying on static ambient lighting. Also improves lighting on particles.
* **Coloured GTAO:** Bright and coloured surfaces retain more of their colour in corners and creases.
* **Burley diffuse:** More natural shading on rough and smooth surfaces.
* **Specular highlights:** Sun and moon glints only appear where their light reaches the surface, taking shadows, haze and cloud cover into account.
* **Remove toon ramp** (optional): Light fades smoothly instead of in steps.
* **Inverse-square falloff** (optional): More realistic light falloff (0 = vanilla, 100 = realistic, 50 recommended).
* **Rain streak variation** (optional): Rain streaks vary in size and brightness.

## Reflections and water

![Reflections and caustics](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new2/reflectionsandcaustics.jpg)

All off by default. The Reflections setting enables the first four features together.

* **Water SSR:** Water reflects objects visible on screen, including reflections in forge coolers and bathtubs.
* **Object SSR:** Reflective surfaces reflect their surroundings instead of just the sky.
* **Real-time water sky reflection:** Water reflects the current sky, clouds and Yggdrasil.
* **Water details:** Separate settings for rain ripples and sun and moon glints. Glints only appear where direct light reaches the water.
* **Caustics:** Moving patterns of light on surfaces under water.
* **Depth-based refraction:** Water refraction changes with depth.

## Settings

Five presets are available:

* **Pure performance**
* **Performance+**
* **Default**
* **Default+**
* **Full**

Features can also be configured individually, with tooltips explaining their visual impact and performance cost.

## Compatibility

* DirectX 11 only. Vulkan support would require substantial extra work.
* Requires BepInEx. Only install on your client; the server and other players do not need it.
* Supports FarLands.
* Conflicting Valheim Community Patch optimizations are automatically disabled or replaced with compatible implementations.
* Incompatible with other replacements for Valheim's lighting shader, such as Badger's Shading Overhaul. Its functionality is already included.

## Sources

* [Bend Studio's screen-space shadows](https://www.bendstudio.com/blog/inside-bend-screen-space-shadows/) (Apache 2.0).
* [Disney's Burley diffuse](https://media.disneyanimation.com/uploads/production/publication_asset/48/asset/s2012_pbs_disney_brdf_notes_v3.pdf).
* [Multi-bounce ambient occlusion, Jimenez et al.](https://blog.selfshadow.com/publications/s2016-shading-course/activision/s2016_pbs_activision_occlusion.pdf). Based on Valheim's Amplify Occlusion (MIT).

Contact shadow and AO licenses are included in the DLL.

Source code: [WiresShadows on GitHub](https://github.com/Krosshair/WireMods/tree/main/WiresShadows/src)

Development is AI-assisted.

Donations: [ko-fi.com/krosshair](https://ko-fi.com/krosshair)

![Ashlands at night](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresShadows/images/new2/AshlandsNight.jpg)