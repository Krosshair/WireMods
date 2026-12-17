# Wire's Stackify

**Quick stacking, restocking, sorting and the like all in one, inventory mouse control tweaks, and a whitelist-like system for crafting from nearby containers.** Yeah, I know there's a million of these mods but trust, you might wanna check this one out (no bias for sure). Here's my take on it.

![Links around a food preparation table](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresStackify/images/hero.jpg)

## Chests are awesome now

Name a chest (*Shift + E*) and it feeds your crafting and fuel. Chest names use keywords. A container can only have one output type: if you have multiple keywords in a chest's name, it'll just use the first one. Keywords are very configurable and can be changed to whatever. The keywords in the mod are server-enforced if installed on the server. There are keywords for individual stations (*Workbench*) and for entire groups that are often in the same area or have a similar input type (*Crafting*). Both single-output and multi-output keywords have alternatives in the mod, and you can add more to any of them, but the Forge and Workbench (for example) can't share a single output keyword, for that use the multi-output ones (*Crafting, Forging*).

Multi-output keyword examples (Keywords are in bold and are configurable, the rest can be whatever):
* Awesome re**fuel**ing chest -> sconces, jack-o-turnips, campfires, hearths, etc.
* **Crafting** container for the fellas -> Workbench, Forge, Black Forge, Galdr Table, etc.
* **Smelting** Chest 3 -> Smelter, Blast Furnace, Charcoal Kiln
* **Kitchen** cabinet -> Cauldron, Mead Cauldron, Food Preparation Table

Single-output keyword examples:
* **Workbench** or **Work Bench** -> Workbench
* The **Forge** Chest -> Forge
* **Eitr Refinery** or **Refinery** -> Eitr Refinery
* **Mead Cauldron** -> Mead Cauldron
* **Hammer** or **Building** -> Hammer
* **Cultivator** or **Farming** -> Cultivator
* **Smelter** -> Smelter

## Additional notes
* **Name a chest** with Shift + E. Example: Workbench -> connects the chest to a workbench.
* **The text field suggests keywords** that connect to something in reach, cycling between options every second. Pressing Tab will fill in what it is suggesting.
* **Reach:** usually 20 meters, more for an upgraded crafting station.
* **See the connections:** keep your inventory open while looking at a container or machine. Particle connections show everything that's connected (it's the same particles vanilla uses for station upgrade connections).

![Connecting a reinforced chest to my Eitr Refinery](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresStackify/images/rename.jpg)

## Inventory management with the highest quality pouch a dead Viking has ever seen

Sorting can also be used without hovering directly on the pouch.
Things that will be quick stacked are outlined in yellow and things that will be restocked are outlined in blue when hovering over the pouch.

* **Left click:** quick stack
* **Shift + left click:** restock
* **Middle click:** sort by type
* **Shift + middle click:** sort by weight
* **Shift + right click:** quick stack, restock, sort all used
* **Right click:** undo last quick stack
* **Ctrl + right click:** undo last restock
* **Click while holding an item:** quick stack held item type
* **Hover it** to see what would move, in how many chests, and the weight. The items are outlined.
* **After a move,** each chest used answers with sound and sparks. If nothing moved, you're told why.
* **Range:** 10 m, adjustable. You can also change what each click does.
* **With a container open:** it has its own pouch, for that chest only.
* **Sorting with a chest open:** the top of the screen sorts you and the bottom sorts the chest.
* **Favorites:** Alt + left click an item, Alt + right click a slot. They're never quick stacked, your inventory sort leaves them alone, and pickups avoid favorite slots.
* **From Quick Stack Store?** Your favorites come with you.

Note: sorting does not touch favorited items/slots, the hotbar or modded quickslots. One limitation of that is that modded expanded inventories will not be sorted either, but Valheim's inventory upgrades will.

![The pouch's tooltip and item favoriting rings](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresStackify/images/pouch.jpg)

## Other inventory mouse control tweaks

* **Ctrl + left click:** drop a whole stack, or move it across with a chest open. Drag for more. Favorites are protected.
* **Scroll down on an item:** send one to the other inventory. **Scroll up:** bring one back.
* **Right click while holding a stack:** place one. Drag to place one in each slot.
* **Shift + right click a stack:** pick up half, while you're not holding W, A, S or D.
* **Shift + right click while holding:** place half.
* **Double left click:** gather matching items into the stack you're holding.
* **Number keys 1 to 8 over an item:** swap it with that hotbar slot.

![Blue sparks after a restock](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresStackify/images/burst.jpg)

Disclaimer: development is AI assisted. Not fully human or AI.

Donations: [ko-fi.com/krosshair](https://ko-fi.com/krosshair)

![Misty cliffs](https://raw.githubusercontent.com/Krosshair/WireMods/main/WiresAldr/images/footer.jpg)
