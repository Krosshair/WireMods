# Wire's AI: context

Released 0.3.3 (2026-11-25); 0.3.4 prepared 2026-11-30, publishing is the publish command. Creature behaviour overhaul (perception, decisions, chase, manoeuvres, individuality, body sizes).

## Architecture (files in src)
- WiresAIPlugin.cs, Mind.cs, Perception.cs, Decisions.cs, Chase.cs, Maneuver.cs, Movement.cs, Turns.cs, Moment.cs, Chains.cs, Physicality.cs, Individual.cs (per-creature variation incl. size), Tuning.cs, ServerSync.cs, Extras.cs.
- RagdollSize.cs (0.3.3): ragdolls keep the living creature's size. Aldr has the same fix for its star scaling.

## Notes
- Detail beyond this wasn't covered in the session that wrote this file; read the source before changing behaviour.

## 0.3.4 (2026-11-30), build 8FB8E00055CBBB3821FD5574222095E254C20E27 before the version bump, not tested in game
- Troll mid-swing spin (Nexus report): `Anticipate` (Moment.cs) called `DoAttack` skipping Valheim's aim check; it now requires `IsLookingAt(m_aiAttackMaxAngle)`, replacing the turn-through-wind-up allowance.
- Bear freeze at a torch (Nexus report, Torch has a Fire EffectArea): `CircleGivesWay` also cancelled fire avoidance's `RandomMovementArroundPoint`; now only when the point is the target's position, and only while Active. Odd torch behaviour was also seen with the mod off, so some of it may be Valheim's.
- Rollback: backup/BEAR_FIRE_20261130 (Restore.cmd, RestoreSource.cmd; README/NEXUS copies there too).
