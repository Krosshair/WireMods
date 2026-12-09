# What is not batched (2026-12-09, from code and Valheim's exported prefabs)
Piece prefabs: 928. Mesh shaders only. Method: node scripts over ExportedProject prefabs, list in unbatched_pieces_20261209.tsv (name, mesh shaders, skip reasons).

Batched path (packed shaders): Custom/Piece, Custom/StaticRock (not _FRESNEL_ON), Custom/Vegetation (not _USEMETALMAP_ON), Custom/Creature (0.8.2, see below). Instancing.cs BatchShader.
Other shaders on a static piece: not drawn from batches on screen. Their shadows are already taken from batches (faceOnly).

Piece prefabs with a mesh shader outside the batched ones: Creature 96 (now batched, see below), Rug 26 (10 vanilla rugs/carpets, rest locations), Standard TwoSided 36 (fire pit, braziers, oven, bathtub, cloth door, garland), Blob 26, Flow 23, Water 23, Bonemass 7, Trilinearmap 7, Grass 4, InteriorSide 1. Snow Mesh is on 432 pieces but is the inactive Snow child (WearNTear, Deep North snow buildup), the main mesh is Custom/Piece.
Skip reasons in RegisterPiece (prefabs with that component): Animator 109, Door 79, Pickable 72 (handled as harvestable), Skinned 42, RandomMaterialValues 24 (only _UVOffset allowed), Smelter 15, ItemStand 6, ArmorStand 6, Ship 5, Vagon 4, TeleportWorld 3, Windmill 2, Turret 2, ShieldGenerator 2, MaterialVariation 1.
Rigid backend (original shader, instanced): items, logs, machine parts, moving casters only. Per-frame CPU per source, so not for static pieces. Needs material.enableInstancing.
Not measured: how many of each are on screen in a real base.

Creature (0.8.2, WireCreature.shader): placed food, mead, feasts and other unskinned MeshRenderer parts. Of the 33 Creature materials on the 96 prefabs none uses hue/saturation/value, noise glow, snow cover or styles except the two ship sail materials (styles; ships are skipped anyway). Batched: albedo, normal map (+ two-sided), metal mask/gloss map, emission, rain, cull off. A material with NOISEGLOW, _UseStyles, _SnowCover, _Hue, _Saturation or _Value not 0 stays on Valheim's renderer (Instancing.CreatureBatchable). Skinned parts are not MeshRenderers and never enter. Parity (WireLive, dev/creature_20261209): 115 prefabs x 3 views, 3.14M lit px; G-buffers 0, 1 and 3 identical, G-buffer 2 differs by one half step in 121 px; lit image 23 px by one 8-bit level (max 0.0023 linear). Perceptually lossless, not bit-identical. Needs the new bundle (shader added to LightRework BuildWireLightBundle.cs); without it the DLL batches nothing new.

## Status 2026-12-09 (merged into src, builds, not installed beyond food)
Merged by hand into the working tree: WireCreature (food, mead), WireRug, WireTwoSided (cutout only), doors (Instancing.Doors.cs), four more machine housings. Backup before the merge: backup/BEFORE_BATCH_MERGE_20261209 (RestoreSource.cmd). Bundle list in shaders/BuildWireLightBundle.cs has the three new shaders. Source branches: wire/batch-{doors-1cb065,smelters-d1b70c,rugs-91de57,twosided-50edcb}. Not tested in game.
