# Wire's Enemy HUD: context

Released 1.0.0. His first Valheim mod: enemy nameplates with health, stars and status.

## Known details
- 1.0.0 trimmed nameplate work (health read once for the HP numbers, one hover check for fading).
- Unreleased (2026-12-03): icon PNGs in src/Assets had a 5.7 KB C2PA `caBX` chunk each; stripped (image data byte-identical), DLL 283 KB -> 166 KB. Backup: backup/PNG_STRIP_20261203.
- Store texts rewritten in the wiredesc style (Aldr/Shadows/Upscalers) on 2026-12-03, with 4 new images in `images/` (hero, icons, health, status), cropped from his Oct 19-24 Steam screenshots. Generator script: `_assets/wiredesc_images_20261203` (System.Drawing, Averia Serif Libre). Stars use Aldr's highstarboar.jpg. Old `docs/` images are no longer referenced.
- Rejected as filler: taming bar, colourblind preset, boss summary, resistance icons in armor/mead tooltips (players don't know an enemy's attack type), boss stagger (bosses have m_staggerDamageFactor 0).

## Next
- Images he could supply: player nameplate with status icons (post 0.9.4 groups), an enemy name in noticed/hunting color, a scenic footer.
