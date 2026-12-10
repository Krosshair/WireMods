# Graph Report - ValheimWirePatches  (2026-12-10)

## Corpus Check
- Corpus is ~2,896 words - fits in a single context window. You may not need a graph.

## Summary
- 108 nodes · 163 edges · 11 communities (5 shown, 6 thin omitted)
- Extraction: 98% EXTRACTED · 2% INFERRED · 0% AMBIGUOUS · INFERRED: 4 edges (avg confidence: 0.95)
- Token cost: 0 input · 0 output

## Community Hubs (Navigation)
- Lighting After Teleport
- Plugin And Settings
- Source Files And Imports
- Floating Rugs
- Double Click Sound
- Documented Fixes
- Lightning Flashes
- Package Manifest
- Distant Terrain Hooks
- Build Project
- Teleport Phases

## God Nodes (most connected - your core abstractions)
1. `ReflectionSnapshots` - 31 edges
2. `Plugin` - 9 edges
3. `RugFloor` - 9 edges
4. `DoubleClickSound` - 7 edges
5. `ValheimWirePatches` - 5 edges
6. `README: Valheim Wire Patches` - 5 edges
7. `Phase` - 4 edges
8. `DoFlash` - 3 edges
9. `Fix: double click sound` - 3 edges
10. `Fix: lighting breaking after teleporting` - 3 edges

## Surprising Connections (you probably didn't know these)
- `RugFloor` --implements--> `Fix: floating rugs`  [INFERRED]
  src/RugFloor.cs → package/README.md
- `DoubleClickSound` --implements--> `Fix: double click sound`  [INFERRED]
  src/DoubleClickSound.cs → package/README.md
- `ReflectionSnapshots` --implements--> `Fix: lighting stuck on lightning flashes`  [INFERRED]
  src/ReflectionSnapshots.cs → package/README.md
- `ReflectionSnapshots` --implements--> `Fix: lighting breaking after teleporting`  [INFERRED]
  src/ReflectionSnapshots.cs → package/README.md
- `Changelog` --references--> `README: Valheim Wire Patches`  [EXTRACTED]
  package/CHANGELOG.md → package/README.md

## Import Cycles
- None detected.

## Communities (11 total, 6 thin omitted)

### Community 0 - "Lighting After Teleport"
Cohesion: 0.13
Nodes (7): ReflectionSnapshots, On, OnSpawned, RebuildAllHeightmaps, ReflectionUpdateStart, ResetCloth, TeleportTo

### Community 5 - "Documented Fixes"
Cohesion: 0.38
Nodes (7): Fix: double click sound, Fix: lighting stuck on lightning flashes, Fix: floating rugs, Fix: lighting breaking after teleporting, Changelog, README: Valheim Wire Patches, Valheim Community Patch

### Community 7 - "Package Manifest"
Cohesion: 0.33
Nodes (5): dependencies, description, name, version_number, website_url

### Community 9 - "Build Project"
Cohesion: 0.50
Nodes (3): net472, Microsoft.NETFramework.ReferenceAssemblies (1.0.3), Microsoft.NET.Sdk

### Community 10 - "Teleport Phases"
Cohesion: 0.50
Nodes (4): Phase, None, Teleporting, WaitingForTerrain

## Knowledge Gaps
- **8 isolated node(s):** `None`, `Teleporting`, `WaitingForTerrain`, `On`, `net472` (+3 more)
  These have ≤1 connection - possible missing edges or undocumented components. (Counts symbols only; 33 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **6 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `ReflectionSnapshots` connect `Lighting After Teleport` to `Plugin And Settings`, `Source Files And Imports`, `Floating Rugs`, `Documented Fixes`, `Lightning Flashes`, `Distant Terrain Hooks`, `Teleport Phases`?**
  _High betweenness centrality (0.570) - this node is a cross-community bridge._
- **Are the 2 inferred relationships involving `ReflectionSnapshots` (e.g. with `Fix: lighting stuck on lightning flashes` and `Fix: lighting breaking after teleporting`) actually correct?**
  _`ReflectionSnapshots` has 2 INFERRED edges - model-reasoned connections that need verification._
- **What connects `None`, `Teleporting`, `WaitingForTerrain` to the rest of the system?**
  _8 weakly-connected nodes found - possible documentation gaps or missing edges._
- **Should `Lighting After Teleport` be split into smaller, more focused modules?**
  _Cohesion score 0.12615384615384614 - nodes in this community are weakly interconnected._
- **Why does `RugFloor` connect `Floating Rugs` to `Source Files And Imports`, `Double Click Sound`, `Documented Fixes`?**
  _High betweenness centrality (0.115) - this node is a cross-community bridge._
- **Why does `DoubleClickSound` connect `Double Click Sound` to `Source Files And Imports`, `Documented Fixes`?**
  _High betweenness centrality (0.102) - this node is a cross-community bridge._