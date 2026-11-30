# Wire's AI: context

Released 0.3.3 (2026-11-25). Creature behaviour overhaul (perception, decisions, chase, manoeuvres, individuality, body sizes).

## Architecture (files in src)
- WiresAIPlugin.cs, Mind.cs, Perception.cs, Decisions.cs, Chase.cs, Maneuver.cs, Movement.cs, Turns.cs, Moment.cs, Chains.cs, Physicality.cs, Individual.cs (per-creature variation incl. size), Tuning.cs, ServerSync.cs, Extras.cs.
- RagdollSize.cs (0.3.3): ragdolls keep the living creature's size. Aldr has the same fix for its star scaling.

## Notes
- Detail beyond this wasn't covered in the session that wrote this file; read the source before changing behaviour.

## Open reports (2026-11-30, Nexus, from code only; no code changed, nothing tested in game)
- Troll punch turns 60-180 degrees mid-swing: the mod can cause it. `Anticipate` (Moment.cs) calls `DoAttack` directly, skipping Valheim's `IsLookingAt(m_aiAttackMaxAngle)` check (troll_punch 10 deg), and allows runTurnSpeed x m_speedFactorRotation x hit time of turning (troll punch factor 1, speedFactor 0). Only on approach swings (target just out of reach). Valheim itself does not lock punch rotation by data; it just starts nearly aimed. Candidate fix: require `IsLookingAt` in Anticipate (cost: fewer early swings at an angle).
- Bears freeze at a torch: Kajetan saw the same with the mod on and off. Code still has a path: `CircleGivesWay` (Moment.cs) prefixes `RandomMovementArroundPoint`, which Valheim's fire avoidance uses (Bjorn m_avoidFire 1); with the target in reach and an attack ready it cancels that movement, and UpdateAI has already returned, so no attack either. It has no `Active` check and disabling via config keeps existing brains, so a config toggle does not remove it from loaded creatures. Candidate fix: give way only in the circling branch, never in AvoidFire; add the Active check.
