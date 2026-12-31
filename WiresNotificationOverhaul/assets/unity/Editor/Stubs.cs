// The parts of the game the mod's notification code touches, just enough for it to run outside it.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class Localization
{
    public static Localization instance = new Localization();
    readonly Dictionary<string, string> words = File.ReadAllLines("Assets/loc.tsv")
        .Select(l => l.Split('\t')).ToDictionary(p => p[0], p => p[1]);
    public string Localize(string text) => Regex.Replace(text, @"\$\w+", m => words.TryGetValue(m.Value, out var w) ? w : m.Value);
    public string Localize(string text, params string[] values)
    {
        text = Localize(text);
        for (int i = 0; i < values.Length; i++) text = text.Replace("$" + (i + 1), Localize(values[i]));
        return text;
    }
    public string GetSelectedLanguage() => "English";
}

public class MessageHud : MonoBehaviour
{
    public enum MessageType { TopLeft = 1, Center }
    public static MessageHud instance;
    public TMP_Text m_messageText, m_messageCenterText;
    public int m_maxLogMessages = 50;
    readonly List<string> log = new List<string>();
    public List<string> GetLog() => log;
    public void ShowMessage(MessageType type, string text, int amount = 0, Sprite icon = null, bool showDespiteHiddenHUD = false) { }
}

public class Hud
{
    public static Hud instance = null;
    public Image m_crosshair = null;
    public Component m_staggerProgress = null, m_staggerAnimator = null;
    public RectTransform m_healthBarRoot = null;
    public GameObject m_rootObject = null;
    public static bool IsUserHidden() => false;
}

public class InventoryGui
{
    public static InventoryGui instance = null;
    public Transform m_inventoryRoot = null;
    public static bool IsVisible() => false;
    public T[] GetComponentsInChildren<T>(bool all) => new T[0];
}

public class StoreGui { public static bool IsVisible() => false; }

public class InventoryElement : MonoBehaviour
{
    public Color HighlightOriginalColor = default;
    public GameObject m_selected = null;
}

public class Skills
{
    public enum SkillType { None, Swords, Knives, Clubs, Polearms, Spears, Blocking, Axes, Bows, WoodCutting = 13 }
    public class SkillDef { public SkillType m_skill; public Sprite m_icon; }
}

public class ItemDrop : MonoBehaviour
{
    public class ItemData
    {
        public class SharedData { public string m_name; public Sprite[] m_icons; }
        public SharedData m_shared = new SharedData();
        public Sprite GetIcon() => m_shared.m_icons[0];
    }
    public ItemData m_itemData = new ItemData();
}
public class Player
{
    public static Player m_localPlayer = null;
    public ItemDrop.ItemData GetCurrentWeapon() => null;
}
public class StatusEffect { public Sprite m_icon; }
public class ObjectDB
{
    public static ObjectDB instance = new ObjectDB();
    public StatusEffect resting = new StatusEffect();
    public List<GameObject> m_items = new List<GameObject>();
    public StatusEffect GetStatusEffect(int hash) => resting;
}
public static class Hashes { public static int GetStableHashCode(this string s) => s.GetHashCode(); }

namespace WiresNotificationOverhaul
{
    // stands in for UnityEngine.Time, which does not move while frames are posed by hand
    internal static class Time { public static float unscaledTime; }

    internal static class WiresNotificationOverhaulPlugin
    {
        internal enum Toggle { Off, On }
        internal enum PositionPreset { Default, NearCrosshair, BottomRight }
        internal enum TextAlignment { Left, Right }
        internal class Entry<T> { public T Value; public Entry(T value) { Value = value; } }

        // the mod's defaults, with XP gain notifications switched on
        internal static readonly Entry<PositionPreset> Placement = new Entry<PositionPreset>(PositionPreset.Default);
        internal static readonly Entry<TextAlignment> NotificationAlignment = new Entry<TextAlignment>(TextAlignment.Left);
        internal static readonly Entry<float> IconSize = new Entry<float>(28f);
        internal static readonly Entry<Toggle> CompactMode = new Entry<Toggle>(Toggle.Off);
        internal static readonly Entry<float> NotificationDuration = new Entry<float>(4f);
        internal static readonly Entry<int> MaxVisibleNotifications = new Entry<int>(5);
        internal static readonly Entry<Toggle> PickupNotificationsOnly = new Entry<Toggle>(Toggle.Off);
        internal static readonly Entry<Vector2> NotificationsPosition = new Entry<Vector2>(new Vector2(12f, -12f));
        internal static readonly Entry<float> NotificationsFontSize = new Entry<float>(18f);
        internal static readonly Entry<Color> NotificationTextColor = new Entry<Color>(Color.white);
        internal static readonly Entry<Toggle> MoveCenterNotifications = new Entry<Toggle>(Toggle.On);
        internal static readonly Entry<Toggle> PreserveCenterMessageColor = new Entry<Toggle>(Toggle.On);
        internal static readonly Entry<Toggle> XpProgressNotifications = new Entry<Toggle>(Toggle.Off);
        internal static readonly Entry<Toggle> XpProgressPercent = new Entry<Toggle>(Toggle.On);
        internal static void CompleteLegacyPresetMigrationWhenReady() { }
    }

    internal static class UnlockCapture { internal static bool Enabled => true; }

    internal static class ContextIconCapture
    {
        internal static Sprite CurrentStationIcon => null;
        // set by the clip around the messages of eating and fuelling, as the mod's patches do
        internal static Sprite Subject;
        internal static string Deposit;
        internal static bool TryTakeFishIcon(string raw, string localized, out Sprite sprite) { sprite = null; return false; }
    }

    internal static class StatusMessageFormatter
    {
        internal static bool TryResolve(string raw, string localized, out string compact, out Sprite icon) { compact = null; icon = null; return false; }
    }
}
