# Task for ChatGPT: Wire's Shadows (Valheim BepInEx mod), two open issues

You are the coder. Claude is the manager: follow this plan exactly, keep changes minimal, and report back with a unified diff per file plus a one-line reason per hunk. Do not refactor, rename, or touch anything outside the scope below.

## Context
- C# BepInEx mod for Valheim (Unity 2022, built-in render pipeline). Source in `src/`, shaders in `shaders/`.
- The mod replaces point/spot light shadows with its own cached cube shadow maps, plus a screen-space contact shadow pass (`src/ContactShadows.cs`, based on Bend SSS, see `src/LICENSE_BendSSS.txt`).
- Valheim's building preview ("ghost") is the piece shown before placing. Valheim marks it with `Piece.m_ghost` / `Player.m_placementGhost`, and its renderers usually cast no shadow (`ShadowCastingMode.Off`).
- The mod already leaves ghosts out of its cached light maps: see the `Ghosts` set in `src/ShadowCache.Rendering.cs` (around line 645) and where it is filled (grep `Ghost` in `ShadowCache.Lights.cs`, `ShadowCache.Changes.cs`, `Plugin.cs`).

## House rules (must follow)
- No logs, counters, debug views, or new config options unless asked.
- No numbers picked by feel. Any threshold must come from Valheim or the mod's own math; if you need one, stop and ask.
- No per-frame work unless needed. Lag is CPU: never add per-frame CPU loops over all renderers.
- Code comments short and human-like. No em dashes.
- One change per issue, so each can be tested alone. Deliver Issue 1 and Issue 2 as separate diffs.
- Source files use LF line endings.

## Issue 1: bad shadow under the building preview
Symptom (player report, treat as fact): while placing a stone piece, a dark, wrong-looking shadow appears on the floor beside/under the preview. A placed stone piece gets a correct shadow. The player guesses contact shadows (marked guess).

Plan:
1. Read `src/ContactShadows.cs` fully. Find what it traces against: the camera depth buffer (screen-space). A ghost writes depth like any opaque object, so contact shadows will march into it even though the ghost casts no real shadow. That is the most likely cause.
2. Confirm by reading how Valheim draws the ghost: `ValheimSOURCE\csharp\assembly_valheim\Player.cs` (`SetupPlacementGhost`, `UpdatePlacementGhost`) and `Piece.cs` (`m_ghost`). Note which layer and material it uses (it may switch to `m_placementGhost` layer `ghost` or a transparent ghost material).
3. Fix, in order of preference (pick the first that works, explain why):
   a. If the ghost is on its own layer: exclude that layer from whatever contact shadows read (e.g. if the pass uses a depth texture rendered with a culling mask, or a stencil, or a per-renderer flag).
   b. Otherwise: when contact shadows are evaluated, skip pixels whose depth belongs to the ghost. Cheapest route: the mod already tracks the ghost set (`Ghosts`); mark those renderers once when a ghost is created (not per frame), e.g. via a stencil bit or a MaterialPropertyBlock / renderingLayerMask, and have the contact shadow shader ignore occluders with that mark.
   c. If neither is possible without per-frame work, stop and report what you found instead of coding.
4. Do not change how placed pieces shadow.

## Issue 2: slight lag when placing a piece near lights
Symptom (fact): placing a piece near lights hitches a little. Breaking/placing particle effects were already removed from light shadows (`EffectsCreated` in `src/ShadowCache.Lights.cs` now skips particles whose renderer has `ShadowCastingMode.Off`), so the particle cause is gone.

Plan:
1. Trace what happens on piece placement: Valheim `Player.PlacePiece` -> `Object.Instantiate` -> `WearNTear.Awake/Start`, `Piece.SetCreator`, place effect (`m_placeEffect`). Then find every mod hook that reacts: grep `src/` for `Harmony`, `Postfix`, `Prefix`, `OnEnable`, `Awake` patches on `Piece`, `WearNTear`, `ZNetView`, and the change tracking in `src/ShadowCache.Changes.cs`.
2. List, in order, every piece of CPU work the mod does in the frame a piece appears near a light: dirtying light caches, re-collecting static casters, rebuilding batches (`src/Instancing.cs`), rebuilding merged meshes (`MergeSame` in `src/ShadowCache.MovingBatch.cs`), job scheduling (`src/ShadowCache.Jobs.cs`).
3. Find the step whose cost scales with something other than the one new piece (e.g. re-scanning all renderers in range, redrawing every face of every light in reach, rebuilding a whole batch). That is the suspect.
4. Fix only that step so its cost scales with the one new piece (e.g. redraw only the cube faces whose frustum contains the new piece's bounds; append to a batch instead of rebuilding). Keep results identical.
5. If you cannot prove which step it is from code, do NOT code a fix. Report the ranked list of suspects with evidence and what would confirm each.

## What to send back
- For each issue: what you found (file:line), the cause with proof from code, and the diff. Or, if stopped, why.
- Nothing else changed. No version bump, no changelog edits (Claude writes those).
