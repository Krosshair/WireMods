using System.IO;
using UnityEngine;

namespace EnemyHudRework
{
    public sealed partial class EnemyHudReworkPlugin
    {
        // The damage type pictures: ours, and the ones found in Valheim for
        // the "Game icons" style.
        internal static class DamageArt
        {
            internal static readonly string[] Asset =
                { "blunt", "slash", "pierce", "fire", "frost", "lightning", "poison", "spirit", "pickaxe", "chop" };

            // Like the star: a 32 px shape tinted black behind (outline), a
            // 16 px shape tinted in color on top.
            internal static readonly Sprite[] Back = new Sprite[DamageKinds];
            internal static readonly Sprite[] Fill = new Sprite[DamageKinds];
            private static bool _spritesLoaded;

            // The game's own icons for "Game icons" style, found once they exist
            // (skills come with your character, status effects and items with
            // the object database).
            private static readonly Sprite[] _game = new Sprite[DamageKinds];

            internal static Sprite FindGameIcon(int kind)
            {
                if (_game[kind] != null) return _game[kind];
                Sprite found = null;
                Skills.SkillType skill = Skills.SkillType.None;
                string effect = null;
                switch ((DamageKind)kind)
                {
                    case DamageKind.Blunt: skill = Skills.SkillType.Clubs; break;
                    case DamageKind.Slash: skill = Skills.SkillType.Swords; break;
                    case DamageKind.Pierce: skill = Skills.SkillType.Spears; break;
                    case DamageKind.Pickaxe: skill = Skills.SkillType.Pickaxes; break;
                    case DamageKind.Chop: skill = Skills.SkillType.Axes; break;
                    case DamageKind.Fire: effect = "Burning"; break;
                    case DamageKind.Frost: effect = "Frost"; break;
                    case DamageKind.Lightning: effect = "Lightning"; break;
                    case DamageKind.Poison: effect = "Poison"; break;
                    case DamageKind.Spirit: break; // ectoplasm, below
                }
                if (skill != Skills.SkillType.None)
                {
                    Skills skills = Player.m_localPlayer != null ? Player.m_localPlayer.GetSkills() : null;
                    if (skills != null && skills.m_skills != null)
                        foreach (Skills.SkillDef def in skills.m_skills)
                            if (def != null && def.m_skill == skill) { found = def.m_icon; break; }
                }
                else if (ObjectDB.instance != null)
                {
                    StatusEffect se = effect != null ? ObjectDB.instance.GetStatusEffect(effect.GetStableHashCode()) : null;
                    found = se != null ? se.m_icon : null;
                    // Spirit's own status icon is one you never see on yourself,
                    // so it uses ectoplasm.
                    if (kind == (int)DamageKind.Spirit)
                    {
                        GameObject ecto = ObjectDB.instance.GetItemPrefab("Ectoplasm");
                        ItemDrop drop = ecto != null ? ecto.GetComponent<ItemDrop>() : null;
                        if (drop != null && drop.m_itemData.m_shared.m_icons != null && drop.m_itemData.m_shared.m_icons.Length > 0)
                            found = drop.m_itemData.m_shared.m_icons[0];
                    }
                }
                _game[kind] = found;
                return found;
            }

            // ImageConversion.LoadImage, looked up once (only used at load).
            private static readonly System.Reflection.MethodInfo LoadImage =
                System.Type.GetType("UnityEngine.ImageConversion, UnityEngine.ImageConversionModule")
                    ?.GetMethod("LoadImage", new[] { typeof(Texture2D), typeof(byte[]), typeof(bool) });

            internal static void Load()
            {
                if (_spritesLoaded) return;
                _spritesLoaded = true;
                for (int i = 0; i < DamageKinds; i++)
                {
                    Back[i] = LoadSprite(Asset[i]);
                    Fill[i] = LoadSprite(Asset[i] + "_16");
                }
            }

            private static Sprite LoadSprite(string name)
            {
                try
                {
                    using (Stream s = typeof(EnemyHudReworkPlugin).Assembly.GetManifestResourceStream("EnemyHudRework.Assets." + name + ".png"))
                    {
                        if (s == null) return null;
                        byte[] data = new byte[s.Length];
                        int read = 0;
                        while (read < data.Length) { int n = s.Read(data, read, data.Length - read); if (n <= 0) break; read += n; }
                        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                        if (LoadImage == null || !(bool)LoadImage.Invoke(null, new object[] { tex, data, true })) return null;
                        tex.filterMode = FilterMode.Bilinear;
                        tex.wrapMode = TextureWrapMode.Clamp;
                        tex.hideFlags = HideFlags.HideAndDontSave;
                        Sprite sp = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
                        sp.hideFlags = HideFlags.HideAndDontSave;
                        return sp;
                    }
                }
                catch (System.Exception e)
                {
                    Debug.LogWarning("[EnemyHUD] Could not load icon " + name + ": " + e.Message);
                    return null;
                }
            }
        }
    }
}
