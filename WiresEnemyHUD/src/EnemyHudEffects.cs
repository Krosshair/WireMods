using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.UI;

namespace EnemyHudRework
{
    // Status effects that change the creature or player itself, other than
    // the damage-over-time ones on the left: right of the health bar, with
    // the game's own icons. Read from the effect's data: it counts if it
    // changes resistances, movement speed, the damage they deal, stagger or
    // armor, or pulls them (harpoon). Wet and tar do; cold, rested and
    // the like (regeneration, stamina) don't. Shared like the others: the
    // machine running the creature works out the list when an effect
    // starts or ends, up to four.
    public sealed partial class EnemyHudReworkPlugin
    {
        private ConfigEntry<bool> _otherEffects;
        private ConfigEntry<bool> _playerEffects;
        private const int MaxOtherEffects = 4;
        private static readonly int[] OtherKeys =
        {
            "wire.enemyhud.se0".GetStableHashCode(), "wire.enemyhud.se1".GetStableHashCode(),
            "wire.enemyhud.se2".GetStableHashCode(), "wire.enemyhud.se3".GetStableHashCode()
        };
        private readonly int[] _otherWork = new int[MaxOtherEffects];

        private static bool AffectsTarget(StatusEffect se)
        {
            if (se == null || se.m_icon == null || StatusBit(se.NameHash()) != 0 || se is SE_Shield) return false;
            if (se is SE_Harpooned) return true;
            SE_Stats s = se as SE_Stats;
            if (s == null) return false;
            HitData.DamageTypes p = s.m_percentigeDamageModifiers;
            return s.m_mods.Count > 0 || s.m_speedModifier != 0f || s.m_damageModifier != 1f ||
                s.m_staggerModifier != 0f || s.m_addArmor != 0f || s.m_armorMultiplier != 0f ||
                p.m_damage != 0f || p.m_blunt != 0f || p.m_slash != 0f || p.m_pierce != 0f || p.m_chop != 0f ||
                p.m_pickaxe != 0f || p.m_fire != 0f || p.m_frost != 0f || p.m_lightning != 0f ||
                p.m_poison != 0f || p.m_spirit != 0f;
        }

        // Creatures use their real resistance/combat-affecting statuses.
        // Players use the broader lifecycle-cached selection in
        // EnemyHudPlayerEffects.cs (six strict player effect groups).
        private bool CountsAsOther(StatusEffect se, Character c)
        {
            if (se == null || se.m_icon == null || StatusBit(se.NameHash()) != 0 ||
                se is SE_Shield) return false;
            if (c is Player) return PlayerEffectGroup(se) >= 0;
            return se.NameHash() == SEMan.s_statusEffectWet || AffectsTarget(se);
        }

        // ---- Owner side: when an effect starts or ends ----

        private void ShareOtherEffects(Character c, ZDO zdo,
            StatusEffect leaving, StatusEffect starting = null)
        {
            if (c is Player player)
            {
                RebuildPlayerEffects(player, zdo, leaving, starting);
                return;
            }
            int n = 0;
            SEMan seman = c.GetSEMan();
            if (seman != null)
                foreach (StatusEffect e in seman.GetStatusEffects())
                {
                    if (e == null || ReferenceEquals(e, leaving) || !CountsAsOther(e, c)) continue;
                    int h = e.NameHash();
                    bool dup = false;
                    for (int i = 0; i < n; i++) if (_otherWork[i] == h) dup = true;
                    if (dup) continue;
                    if (n == MaxOtherEffects) break;
                    _otherWork[n++] = h;
                }
            // StatusEffect.Setup may run before SEMan inserts the effect.
            // Creatures need the same start-event handling as players.
            if (starting != null && !ReferenceEquals(starting, leaving) &&
                CountsAsOther(starting, c) && n < MaxOtherEffects)
            {
                int added = starting.NameHash();
                bool alreadyThere = false;
                for (int i = 0; i < n; i++)
                    if (_otherWork[i] == added) { alreadyThere = true; break; }
                if (!alreadyThere) _otherWork[n++] = added;
            }
            for (int i = 0; i < MaxOtherEffects; i++)
                SetSharedInt(zdo, OtherKeys[i], i < n ? _otherWork[i] : 0);
        }

        // ---- Nameplates ----

        private void UpdateOtherEffects(EnemyUiState state, ZDO zdo, uint revision)
        {
            EffectUi ui = state.Effects;
            if (!_otherEffects.Value || (state.Kind == HudKind.Player && !_playerEffects.Value))
            {
                if (ui != null) ui.TurnOff();
                return;
            }
            // Only when the shared data or the layout changed, also while
            // there's nothing to show (no GameObject until there is).
            if (ui == null) ui = state.Effects = new EffectUi();
            if (ui.Revision == revision && ui.Layout == _layoutVersion) return;
            ui.Revision = revision;
            if (ui.Read(zdo, _layoutVersion, state.Gui.transform))
                ui.Draw(zdo, state.Bar.HealthRect, state.Stars.StarShape(), state.Kind == HudKind.Boss);
        }

    }
}
