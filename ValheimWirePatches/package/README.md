# Valheim Wire Patches

Fixes for vanilla Valheim bugs I've found. No gameplay changes.

This mod is meant to be temporary. The fixes are here so people can have them now, and I'm hoping they get added to [Valheim Community Patch](https://thunderstore.io/c/valheim/p/MidnightMods/ValheimCommunityPatch/) ([GitHub](https://github.com/MidnightsFX/Valheim-Community-Patch)).

Source code: https://github.com/Krosshair/WireMods/tree/main/ValheimWirePatches

Every fix has its own setting. Client-side.

## Fixes

### Low FPS while building

Holding a building piece in a big base costs a lot of FPS, even standing still.

Cause: every frame, the search for something to snap to goes through every piece within 10 m, often over a thousand in a big base, though pieces only snap from half a metre away.

Fix: only pieces close enough to snap to are looked at. They snap as before.

### Build menu lag

Opening the build menu causes a lag spike, and so does going back to All in it.

Cause: closing the menu switches all of it off, hundreds of buttons, and opening switches every one back on. Each time it also shuffles which button shows which piece, forces its layout to be rebuilt on the spot for controller navigation (also with mouse and keyboard), and translates every piece's search words again.

Fix: the menu stays switched on while closed, just not drawn and with everything in it paused. Buttons keep their pieces, controller navigation is set up only when you use a controller, and search words are remembered. It looks and searches the same.

## In Valheim Community Patch now

Valheim Community Patch has these too. They're still in this mod, but off. You can turn them on in the settings.

### Black flecks in Ashlands grass

The grass flickers black here and there as it sways.

Cause: a small texture that tints the grass across the world has a few black pixels in one corner.

Fix: those pixels are painted white, like the rest of it. Done once when you join a world.

### Floating rugs

Rugs and carpets hover a few centimetres above the floor.

Cause: the rug models sit a few centimetres above the point they're placed at.

Fix: each model is moved down until its edges touch the floor. Its shape and collision stay the same. Most surfaces are drawn a little above or below where things are placed, so each rug then settles on top of what you see under it: ground bumps, raised stones, planks.

### Double click sound

Inventory tabs and buttons (Craft, Upgrade, Skills, Trophies, Achievements...) play the click sound twice. More noticeable when the game is lagging, like at a big base.

Cause: the inventory's button handlers call `InventoryGui.SetActiveGroup` with the default `playSound: true`, so `m_setActiveGroupEffects` (the sound for switching panels with a controller's bumpers) plays on top of the button's own `ButtonSfx` click.

Fix: those calls pass `playSound: false`. The gamepad switching paths and the recipe list (which has no `ButtonSfx`, so that sound is its only click) keep the sound.

### Lighting breaking after teleporting

After going through a portal, a dungeon entrance or exit, or loading in, the lighting looks right, then breaks (flat, orange, like everything is lit by the sky) and comes back a few seconds later in a wave spreading out from you.

Cause: lighting and reflections come from two realtime reflection probes (`ReflectionUpdate`), re-rendered one at a time every 3 seconds where you stand. Anywhere outside both of them falls back to the skybox, which is the broken look. Several things leave you outside both after a teleport:

* The probes are children of an object that follows the player. When a teleport ends, that object jumps to the destination, and a probe that was just rendered at the destination jumps along with it, thousands of meters away. Once the other probe gets re-rendered, nothing covers you until it has grown back.
* Probes keep being rendered during the teleport, before the destination has loaded.
* Short teleports (dungeon doors) end in the same physics step as the player moves, before the reference position (where probes are rendered) has caught up, so the arrival render happens back at the door.

Fix: the probes no longer follow the player (their position is set on every render anyway). No probe renders during a teleport. On arrival one renders where the player stands and shows at once, and another once the distant terrain is rebuilt for the new place.

### Lighting stuck on lightning flashes

If a probe renders during a lightning flash, the flash stays baked into the lighting until the next one.

Fix: a render that would land during a flash waits until the flash is over.

## Performance

Nothing runs every frame, apart from the snap search while you hold a building piece, which gets cheaper, a quick check while rugs load in or you move a rug's build preview, and one for a controller while the build menu is open. The fixes only act when you click a button, join a world, change the rug setting, teleport, spawn, or when lightning flashes, and during a teleport the game renders fewer probes than it normally would.



Disclaimer: the code is AI-assisted since I barely know C#. Not fully AI nor human.



https://ko-fi.com/krosshair
