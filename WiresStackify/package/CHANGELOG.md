## 1.0.2

- Fixed: swapping an item to the hotbar with a number key made a loud click on top of the item move sound. It now sounds like moving an item by hand.

## 1.0.1

- Fixed: the rename box no longer suggests another keyword once the name already connects to something.
- Changed: pictures of things you haven't discovered are see-through shadows instead of solid black.

## 1.0.0

- Changed: "Smelting" chests feed the charcoal kiln too.
- Added: craft, build, refuel and load machines from chests you name. Wire's Balanced Craft From Nearby Chests is now part of Stackify, and your settings carry over.
- Added: while naming a chest, the rest of a name is filled in greyed and Tab takes it. Only names with something in the chest's reach are offered, taking turns group by group. The right of the box shows the chest, an arrow and pictures of what the name connects it to. For a name with nothing in reach you see every kind it could be, black for the undiscovered ones, and a ? if it connects to nothing. An empty box takes turns every second; typing the same letters again offers the next name. Left alone for 3 seconds, it takes turns again. The arrow lights up once what you typed connects. Works with My Little UI's renaming too.
- Changed: swapping an item to the hotbar with a number key makes the item move sound.
- Changed: the config is in numbered sections, each station, tool and machine has one line of names separated by commas, and old leftover lines are cleared. Your values carry over.
- Fixed: quick stack and restock could use the Obliterator and your gravestone.
- Added: when a quick stack or restock moves nothing, a message says why.
- Added: undo. Right click a pouch to take your last quick stack back out of the chests, Ctrl + right click to put your last restock back. Chests have to be in reach.
- Changed: chest sounds come from the chest itself.
- Changed: a station, machine or chest you look at shows its crafting links only while your inventory is open.
- Changed: a tool's links run from the chests to you.
- Changed: quick stack and restock now go to the nearest chests first.
- Changed: the equipment and quick slots of any inventory mod are left alone by quick stack and sort, not just Equipment and Quick Slots'.

## 0.2.4
- Added: holding a stack, right click outside the inventory drops one of it on the ground (left click still drops the whole stack, as in the game).

## 0.2.3
- Added: Ctrl + scroll down over an item drops one of it on the ground, from your inventory or an open container (favorites stay).

## 0.2.2
- Performance: nothing runs every frame any more. Dragging over slots, the wheel and the hotbar numbers are told by the slot the pointer is on instead of being checked each frame; the numbers are only looked at while the pointer is over a slot.

## 0.2.1
- Fixed: holding Ctrl+left click on a slot could move it twice, taking along what landed in that slot during the hold.
## 0.2.0

* Added improved inventory controls.
* Ctrl + left click drops a stack or moves it into an open container; holding Ctrl + left click moves each non-favorited stack you pass over.
* Right click while holding a stack places one item; drag across slots to distribute one each. Shift + right click while holding places half instead.
* Shift + right click directly on a stack picks up half without a dialog, except while holding W, A, S or D, when normal item use is preserved.
* Double left click gathers matching items into the held stack. Press hotbar keys 1â€“8 over an item to swap it with the hotbar slot, including favorites.
* Scroll down transfers one item to the other open inventory; scroll up restocks one matching item from it.
* Mouse interactions use the game's own inventory methods and sounds.

## 0.1.9

* Sorting supports every available inventory row, while leaving Equipment and Quick Slots' own slots untouched.
* The inventory pouch is anchored midway between armor and weight, including with inventory upgrades.
* Favorited items now prefer empty favorited inventory slots when picked up or added automatically.

## 0.1.8

* Sorting a container sorts your favorited items too, but they always come first, so your favorites gather together at the start of the container. In your inventory, favorited items and slots still stay where they are.

## 0.1.7

* Items can be favorited in containers too: hold the favorite key and left click. Favorited slots stay exclusive to your inventory.
* A favorited item keeps its frame while you hold it on the cursor.

## 0.1.6

* Favorited items stay where they are when you sort a container too.
* The pouch's rings and tooltip update right away when anything changes while you hover it, including containers coming into or out of range as you walk. No need to hover off and back on.

## 0.1.5

* UI sounds use the game's GUI audio channel and bypass environmental reverb.
* Carts, ships and other containers without their own opening sounds now play the vanilla chest sounds when used by Stackify.
* Favorited items and items in favorited slots cannot be dropped, including with MouseTweaks' Ctrl + click. They can still be moved between inventories.
* Favorited items show their inner frame in containers. Favorited slots remain exclusive to your inventory.
* Favorite frames now refresh when inventories change or slots are created, without per-frame UI hooks.

## 0.1.4

* Middle click sorting now only reacts to the click itself, nothing runs every frame anymore.

## 0.1.3

* Picked up items skip favorited slots and go to the next free slot. They still stack onto what's already in a favorited slot, favorited items can still go there, and if nothing else is free a favorited slot is used.

## 0.1.2

* did a oopsie dw bout it

## 0.1.1

* New controls: left click quick stacks, shift + left click restocks, middle click sorts by type, shift + middle click by weight. Every click can be changed in the new Controls section of the config.
* Shift + right click does everything at once: quick stack, restock, then sort your inventory and every container it just used.
* Middle click almost anywhere sorts again: the top of the screen sorts your inventory, the bottom an open container.
* Click your pouch while holding an item to quick stack every stack of it, or a container's pouch to top up your stacks of it from that container. A pouch opens when it can do something with it.
* The pouch opens for a moment whenever it quick stacks or restocks something.
* The pouch no longer has a drop shadow, like the armor and weight icons next to it.
* Hovering the pouch shows what it would do: a yellow ring on stacks a quick stack would take, a blue inner ring on stacks a restock would top up.
* Blue sparks for a restock.
* The tooltip says how many containers a quick stack or restock would use, and how much weight it would take off or add.
* Restocking never takes you past what you can carry.
* The inventory pouch always works with the open container and the containers around you; the container's pouch is for that container. The "With a chest open" settings are gone.
* Every click gives the empty-bag rustle right away, with the action's own sound after it.
* The yellow messages are gone, the sounds say enough.
* Hand cursor over the pouch with Wire's Native Cursor Support 0.3.3.
* Everything says container instead of chest, since it works with every kind. The Nearby Chests settings are now Nearby Containers and keep your values.
* Tooltips say which pouch is which: "Stackify" for yours, "Stackify (Container)" for a container's, which only works with that container.

## 0.1.0

First release: quick stack, restock and sort from a pouch next to your armor and weight, with favorites.

