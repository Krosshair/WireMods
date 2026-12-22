using UnityEngine;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        private static readonly HarmonyLib.AccessTools.FieldRef<Humanoid, ItemDrop> UnarmedWeapon =
            HarmonyLib.AccessTools.FieldRefAccess<Humanoid, ItemDrop>("m_unarmedWeapon");

        // Bare fists: the game's unarmed "weapon", however it reaches us (the
        // prefab's own item, a copy of it, or a hand with nothing usable in it).
        internal static bool BareHands(Player local, ItemDrop.ItemData weapon)
        {
            if (weapon == null || weapon.m_shared == null) return true;
            ItemDrop unarmed = local != null ? UnarmedWeapon(local) : null;
            ItemDrop.ItemData fists = unarmed != null ? unarmed.m_itemData : null;
            if (fists == null) return false;
            return ReferenceEquals(weapon, fists) || ReferenceEquals(weapon.m_shared, fists.m_shared) ||
                (fists.m_shared != null && weapon.m_shared.m_name == fists.m_shared.m_name) ||
                (weapon.m_dropPrefab != null && weapon.m_dropPrefab == unarmed.gameObject);
        }

        // Which damage types you can deal with what you're holding.
        private static class WeaponInHand
        {
            internal static int Mask(Player local)
            {
                if (local == null) return 0;
                ItemDrop.ItemData weapon = local.GetCurrentWeapon();
                // Fists don't count: they'd mark blunt for every fight.
                if (BareHands(local, weapon)) return 0;

                int mask = MaskOf(weapon.GetDamage());
                string ammoType = weapon.m_shared.m_ammoType;
                ItemDrop.ItemData ammo = local.GetAmmoItem();
                if (!string.IsNullOrEmpty(ammoType) && ammo != null && ammo.m_shared.m_ammoType == ammoType &&
                    local.GetInventory() != null && local.GetInventory().ContainsItem(ammo))
                    mask |= MaskOf(ammo.GetDamage());
                return mask;
            }

            internal static int MaskOf(HitData.DamageTypes d)
            {
                int m = 0;
                if (d.m_blunt > 0f) m |= 1 << (int)DamageKind.Blunt;
                if (d.m_slash > 0f) m |= 1 << (int)DamageKind.Slash;
                if (d.m_pierce > 0f) m |= 1 << (int)DamageKind.Pierce;
                if (d.m_fire > 0f) m |= 1 << (int)DamageKind.Fire;
                if (d.m_frost > 0f) m |= 1 << (int)DamageKind.Frost;
                if (d.m_lightning > 0f) m |= 1 << (int)DamageKind.Lightning;
                if (d.m_poison > 0f) m |= 1 << (int)DamageKind.Poison;
                if (d.m_spirit > 0f) m |= 1 << (int)DamageKind.Spirit;
                if (d.m_pickaxe > 0f) m |= 1 << (int)DamageKind.Pickaxe;
                if (d.m_chop > 0f) m |= 1 << (int)DamageKind.Chop;
                return m;
            }
        }
    }
}
