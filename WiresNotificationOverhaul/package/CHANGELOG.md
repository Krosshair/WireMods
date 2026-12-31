## 1.2.1

- Compact mode: putting fuel, ore, food or ammunition into something now reads "Added".
- Fixed: putting food in an oven or on a cooking station now also shows its message with center notifications left where Valheim shows them.

## 1.2.0

- Notifications now start higher, where Valheim shows its own message. A position you set yourself stays as it is.
- Putting food in an oven or on a cooking station now shows a notification.
- Pickups now read "Picked up" instead of "Added".
- Messages that name an item, such as smelters, kilns and ovens taking it or not having any, now show its icon.
- Food notifications now show the food's icon; several foods take turns.
- Eating, fuelling and smelter messages now show the icon of the food, fuel or smelter.
- Running out of ammunition shows your weapon.
- Compact mode: plus and minus now only mean items entering or leaving your inventory. Fuelling reads "Fueled", filling a machine "Filled kiln", and loading the ballista "Loaded ballista".
- Compact mode now shortens grouped unlocks ("12 new (Forge)"), running out of items or ammunition, and more eating, pickup and smelter messages.
- Fixed: with Pickup Notifications Only on, unlock and potion notices now stay where Valheim shows them.
- Fixed: a new notification no longer overlaps older ones that are still sliding into place.

## 1.1.12

- Notifications now fade individually, with eased departure and smooth stack movement. Repeated notifications refresh only their own entry instead of resetting the whole list.
- Fixed: items supplied to ovens and other machines now show a negative quantity in Compact mode instead of a pickup.

## 1.1.11

- Fixed: a stutter on skill level-ups (with FortifySkillsRedux): finding the inventory's blue to tint the level searched every object in memory, and again on later level-ups if it found none. It only looks in the inventory now, once.

## 1.1.10

- Added contextual icons to hammer repair notifications using the actual building piece, with compact "Repaired" and "No repair needed" messages.
- Repair notifications now use yellow text.
- Snapping notifications now display the selected build piece's icon and only the snapping type, without the "Snapping:" prefix.
- Expanded Compact mode for common vanilla building and placement errors, including blocked placements, invalid locations, private areas, biome and terrain requirements.
- Individual repairs, unsuccessful repair attempts, and snapping-mode changes no longer merge into earlier identical notifications. Countable notifications, such as item pickups, retain their grouping.
- Existing equipment repair notifications also remain separate rather than being merged.
