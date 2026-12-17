using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace WiresStackify.Crafting
{
    // While naming a chest, the rest of a name is filled in greyed inside the box and
    // Tab takes it. Only names with something to connect to within this chest's reach
    // are offered, group by group, each group with its next name every time round.
    // An empty box takes turns through them; what you type holds its name (and typing the
    // same again gives the next one) until you have left it alone for a few seconds. At the right of the box: the chest, an arrow
    // and pictures of what the name connects it to; with none of those in reach, every
    // kind it could be, shadowed for the ones you haven't discovered. The arrow lights up
    // once what is typed already connects to something in reach. Our rename and My
    // Little UI's both use Valheim's text box, so this serves both.
    internal static class StackifyRenameGhost
    {
        private const float Turn = 1f, Idle = 3f; // a switch; how long typed text holds its name
        private static readonly Color Unknown = new Color(0f, 0f, 0f, 0.5f); // not discovered yet
        private static Ghost _ghost;

        [HarmonyPatch(typeof(TextInput), "Show")]
        private static class ShowPatch
        {
            private static void Postfix(TextInput __instance, string topic)
            {
                // chests are renamed with "$hud_rename <chest>", pets with just "$hud_rename"
                bool chest = StackifyModConfig.Enabled != null && StackifyModConfig.Enabled.Value &&
                             topic != null && topic.StartsWith("$hud_rename ", StringComparison.Ordinal);
                if (_ghost == null && chest) _ghost = Ghost.Make(__instance);
                if (_ghost != null) _ghost.Open(chest);
            }
        }

        [HarmonyPatch(typeof(TextInput), "Hide")]
        private static class HidePatch
        {
            private static void Postfix()
            {
                if (_ghost != null) _ghost.Open(false);
            }
        }

        // Tab takes the name; without this it would open or close the inventory as well.
        [HarmonyPatch(typeof(InventoryGui), "Update")]
        private static class TabPatch
        {
            private static void Prefix()
            {
                if (_ghost != null && _ghost.gameObject.activeSelf && ZInput.GetKeyDown(KeyCode.Tab))
                    ZInput.ResetButtonStatus("Inventory");
            }
        }

        private static readonly AccessTools.FieldRef<InventoryGui, Container> Opened =
            AccessTools.FieldRefAccess<InventoryGui, Container>("m_currentContainer");

        // The chest being named: the one looked at, or else the one open.
        private static Container Naming()
        {
            GameObject hover = Player.m_localPlayer != null ? Player.m_localPlayer.GetHoverObject() : null;
            Container chest = hover != null ? hover.GetComponentInParent<Container>() : null;
            if (chest == null && InventoryGui.instance != null) chest = Opened(InventoryGui.instance);
            return chest;
        }

        // A station, machine or tool there is a picture of.
        private struct Thing
        {
            internal Sprite Icon;
            internal bool Known;
        }

        // Names that mean the same thing, and what it is they mean.
        private sealed class Group
        {
            internal string[] Keys;
            internal readonly List<StackifyRouteDefinition> Routes = new List<StackifyRouteDefinition>();
        }

        private static void Groups(List<Group> into)
        {
            into.Clear();
            foreach (StackifySharedRouteGroup shared in StackifySharedRouteRegistry.All)
            {
                var group = new Group { Keys = Named(shared.Keywords) };
                foreach (StackifyRouteDefinition route in StackifyRouteRegistry.All)
                    if (Array.IndexOf(shared.RouteIds, route.Id) >= 0 ||
                        (shared.Includes != null && shared.Includes(route)))
                        group.Routes.Add(route);
                into.Add(group);
            }
            foreach (StackifyRouteDefinition route in StackifyRouteRegistry.All)
            {
                var group = new Group { Keys = Named(route.Keywords) };
                group.Routes.Add(route);
                into.Add(group);
            }
        }

        private static string[] Named(string[] keywords) =>
            Array.FindAll(keywords, k => !string.IsNullOrWhiteSpace(k));

        // What of a route's is in reach of the chest right now; a tool, if you carry it.
        private static void Near(Container chest, StackifyRouteDefinition route, List<Thing> into)
        {
            Player player = Player.m_localPlayer;
            if (route.Kind == StackifyRouteKind.Tool)
            {
                string tool = route.Id.Substring(route.Id.IndexOf(':') + 1);
                ItemDrop.ItemData held = player != null ? player.GetInventory().GetAllItems()
                    .Find(i => i.m_dropPrefab != null && i.m_dropPrefab.name == tool) : null;
                if (held != null) Add(into, held.GetIcon(), true);
                return;
            }
            if (chest == null) return;
            if (route.Kind == StackifyRouteKind.Refill)
            {
                foreach (Component machine in StackifyRefillTargetRegistry.GetTargets(route))
                    if (Within(chest, machine, StackifyRangeProvider.GetSharedStationRadius()))
                    {
                        Piece built = machine.GetComponentInParent<Piece>();
                        if (built != null) Add(into, built.m_icon, true);
                    }
                return;
            }
            string name = route.Id.Substring(route.Id.IndexOf(':') + 1);
            foreach (CraftingStation station in CraftingStation.Instances)
                if (station != null && station.m_name == name &&
                    Within(chest, station, station.GetStationBuildRange()))
                {
                    Piece built = station.GetComponent<Piece>();
                    if (built != null) Add(into, built.m_icon, true);
                }
        }

        private static bool Within(Container chest, Component at, float range)
        {
            Vector3 d = at.transform.position - chest.transform.position;
            d.y = 0f;
            return d.sqrMagnitude <= range * range;
        }

        // Every kind there is of a route's, discovered or not.
        private static void Every(StackifyRouteDefinition route, List<Thing> into)
        {
            Player player = Player.m_localPlayer;
            if (player == null || ObjectDB.instance == null) return;
            int colon = route.Id.IndexOf(':');
            if (colon < 0) return;
            string name = route.Id.Substring(colon + 1);
            if (route.Kind == StackifyRouteKind.Tool)
            {
                GameObject item = ObjectDB.instance.GetItemPrefab(name);
                if (item == null) return;
                ItemDrop.ItemData data = item.GetComponent<ItemDrop>().m_itemData;
                Add(into, data.GetIcon(), player.IsKnownMaterial(data.m_shared.m_name));
                return;
            }
            foreach (GameObject item in ObjectDB.instance.m_items)
            {
                ItemDrop drop = item != null ? item.GetComponent<ItemDrop>() : null;
                PieceTable table = drop != null ? drop.m_itemData.m_shared.m_buildPieces : null;
                if (table == null) continue;
                foreach (GameObject prefab in table.m_pieces)
                {
                    Piece piece = prefab != null ? prefab.GetComponent<Piece>() : null;
                    if (piece == null) continue;
                    bool match;
                    if (route.Kind == StackifyRouteKind.Refill)
                    {
                        Component machine = StackifyRefillTargetRegistry.FindInChildren(prefab);
                        StackifyRouteDefinition its = machine != null ? StackifyRefillRouting.Resolve(machine) : null;
                        match = its != null && its.Id == route.Id;
                    }
                    else
                    {
                        CraftingStation station = prefab.GetComponent<CraftingStation>();
                        match = station != null && station.m_name == name;
                    }
                    if (match) Add(into, piece.m_icon, player.IsRecipeKnown(piece.m_name));
                }
            }
        }

        private static void Add(List<Thing> things, Sprite icon, bool known)
        {
            if (icon != null && !things.Exists(t => t.Icon == icon))
                things.Add(new Thing { Icon = icon, Known = known });
        }

        // What a chest of that name would connect to, worked out the way the chest
        // itself does it.
        private static readonly HashSet<string> Routes = new HashSet<string>();
        private static void Reached(Container chest, string title, List<Thing> into)
        {
            into.Clear();
            Routes.Clear();
            string main = StackifyRouteRegistry.ClassifyTitle(title);
            if (!string.IsNullOrEmpty(main)) Routes.Add(main);
            StackifySharedRouteRegistry.AddMatchingRoutes(title, Routes);
            foreach (string id in Routes)
            {
                StackifyRouteDefinition route = StackifyRouteRegistry.Get(id);
                if (route != null) Near(chest, route, into);
            }
        }

        // Those in reach, or else every kind there is.
        private static void Targets(Container chest, string title, List<Thing> into)
        {
            Reached(chest, title, into);
            if (into.Count > 0) return;
            foreach (string id in Routes)
            {
                StackifyRouteDefinition route = StackifyRouteRegistry.Get(id);
                if (route != null) Every(route, into);
            }
        }

        private static Sprite _arrow;

        // Drawn here: Valheim's font has no arrow.
        private static Sprite Arrow()
        {
            if (_arrow != null) return _arrow;
            const int Size = 32;
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    bool shaft = x >= 4 && x < 18 && y >= 14 && y <= 17;
                    bool head = x >= 16 && x <= 28 && Mathf.Abs(y - 15.5f) <= (28 - x) * 0.75f;
                    texture.SetPixel(x, y, shaft || head ? Color.white : Color.clear);
                }
            texture.Apply();
            _arrow = Sprite.Create(texture, new Rect(0, 0, Size, Size), new Vector2(0.5f, 0.5f));
            return _arrow;
        }

        // Where in the text the word being typed starts, for a keyword: the longest
        // end of the text, from a word's start, that the keyword starts with. -1: none.
        private static int Fits(string text, string keyword)
        {
            for (int i = 0; i < text.Length; i++)
            {
                if (char.IsWhiteSpace(text[i]) || (i > 0 && !char.IsWhiteSpace(text[i - 1]))) continue;
                int typed = text.Length - i;
                if (typed < keyword.Length &&
                    string.Compare(keyword, 0, text, i, typed, StringComparison.OrdinalIgnoreCase) == 0) return i;
            }
            return -1;
        }

        private sealed class Ghost : MonoBehaviour
        {
            private TextInput _input;
            private TextMeshProUGUI _words;
            private readonly List<Group> _groups = new List<Group>(), _offered = new List<Group>();
            private readonly List<List<string>> _fits = new List<List<string>>();
            private readonly List<Thing> _targets = new List<Thing>(), _probe = new List<Thing>();
            private Container _naming;
            private string _shown; // the name the pictures are of
            private GameObject _pictures;
            private Image _chest, _sign, _target;
            private Color _faint, _solid;
            private bool _works;
            private int _turn, _held, _from, _pictured;
            private float _since;
            private readonly Dictionary<string, int> _seen =
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // times each text was typed
            private TextMeshProUGUI _none;
            private float _room;
            private bool _narrowed;
            private string _typed;
            private string _full; // what Tab would make of the box
            private string _written, _writtenFull; // what the grey text was made from

            internal static Ghost Make(TextInput input)
            {
                // over the field's own text, so it sits and scrolls with it
                TMP_Text like = input.m_inputField.textComponent;
                var go = new GameObject("WireStackifyGhost", typeof(RectTransform));
                go.transform.SetParent(like.transform, false);
                var rect = (RectTransform)go.transform;
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
                var ghost = go.AddComponent<Ghost>();
                ghost._input = input;
                TextMeshProUGUI words = go.AddComponent<TextMeshProUGUI>();
                words.font = like.font;
                words.fontSharedMaterial = like.fontSharedMaterial;
                words.fontSize = like.fontSize;
                words.fontStyle = like.fontStyle;
                words.fontWeight = like.fontWeight;
                words.characterSpacing = like.characterSpacing;
                words.color = like.color;
                words.alignment = like.alignment;
                words.margin = like.margin;
                words.textWrappingMode = TextWrappingModes.NoWrap;
                words.raycastTarget = false;
                ghost._words = words;
                ghost.MakePictures(input.m_inputField, like);
                return ghost;
            }

            // chest -> target, inside the box at its right end
            private void MakePictures(TMP_InputField field, TMP_Text like)
            {
                float size = ((RectTransform)field.transform).rect.height * 0.75f;
                _pictures = new GameObject("WireStackifyConnects", typeof(RectTransform));
                _pictures.transform.SetParent(field.transform, false);
                var rect = (RectTransform)_pictures.transform;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0.5f);
                rect.anchoredPosition = new Vector2(-8f, 0f);
                _room = size * 2.7f;
                rect.sizeDelta = new Vector2(_room, size);
                _chest = Slot(rect, size, 0f);
                Image arrow = Slot(rect, size * 0.7f, size);
                arrow.sprite = Arrow();
                Color grey = like.color;
                grey.a *= 0x70 / 255f; // as faint as the filled in text
                arrow.color = grey;
                _sign = arrow;
                _faint = grey;
                _solid = like.color;
                _target = Slot(rect, size, size * 1.7f);
                _none = new GameObject("None", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
                _none.transform.SetParent(rect, false);
                Place(_none.rectTransform, size, size * 1.7f);
                _none.font = like.font;
                _none.fontSharedMaterial = like.fontSharedMaterial;
                _none.fontSize = like.fontSize;
                _none.fontStyle = like.fontStyle;
                _none.color = like.color;
                _none.alignment = TextAlignmentOptions.Center;
                _none.text = "?";
                _none.raycastTarget = false;
            }

            private static void Place(RectTransform rect, float size, float left)
            {
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 0.5f);
                rect.anchoredPosition = new Vector2(left, 0f);
                rect.sizeDelta = new Vector2(size, size);
            }

            private static Image Slot(Transform on, float size, float left)
            {
                var image = new GameObject("Picture", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
                image.transform.SetParent(on, false);
                Place(image.rectTransform, size, left);
                image.raycastTarget = false;
                image.preserveAspect = true;
                return image;
            }

            // Typed text stops short of the pictures; the box is shared with other things,
            // so it gets its width back.
            private void Narrow(bool on)
            {
                RectTransform view = _input.m_inputField.textViewport;
                if (view == null || on == _narrowed) return;
                _narrowed = on;
                view.offsetMax += new Vector2(on ? -_room : _room, 0f);
            }

            internal void Open(bool open)
            {
                gameObject.SetActive(open);
                _pictures.SetActive(open);
                Narrow(open);
                if (!open) return;
                _naming = Naming();
                Piece piece = _naming != null ? _naming.GetComponentInParent<Piece>() : null;
                _chest.enabled = piece != null;
                if (piece != null) _chest.sprite = piece.m_icon;
                // only names with something in reach are offered; a chest doesn't move
                Groups(_groups);
                _offered.Clear();
                foreach (Group group in _groups)
                {
                    _probe.Clear();
                    foreach (StackifyRouteDefinition route in group.Routes) Near(_naming, route, _probe);
                    if (group.Keys.Length > 0 && _probe.Count > 0) _offered.Add(group);
                }
                _typed = _shown = _written = null;
                _turn = _held = _from = _pictured = 0;
                _seen.Clear();
                _target.sprite = null;
            }

            private void Update()
            {
                TMP_InputField field = _input.m_inputField;
                string text = field.text ?? "";
                if (text != _typed)
                {
                    // back to an empty box, it goes on from the one after
                    if (_typed != null && _typed.Length == 0) _from = _turn + 1;
                    _typed = text;
                    _since = Time.unscaledTime;
                    _pictured = 0;
                    if (text.Length > 0)
                    {
                        _seen.TryGetValue(text, out _held);
                        _seen[text] = _held + 1;
                    }
                    Reached(_naming, text, _probe);
                    _works = _probe.Count > 0;
                    // a name that already connects gets nothing added: another word wouldn't count
                    if (_works) _fits.Clear();
                    else Fit(text);
                }
                _sign.color = _works ? _solid : _faint;
                float since = Time.unscaledTime - _since;
                int beat = (int)(since / Turn);
                // typed text left alone takes turns again
                int idle = since < Idle ? 0 : 1 + (int)((since - Idle) / Turn);
                if (text.Length == 0) _turn = _from + beat;
                else
                {
                    _turn = _held + idle;
                    if (idle > 0) _seen[text] = _turn + 1;
                }
                int picture = beat;
                _full = null;
                if (_fits.Count > 0)
                {
                    // group by group, each with its next name every time round
                    int visit = _turn / _fits.Count;
                    List<string> names = _fits[_turn % _fits.Count];
                    _full = names[visit % names.Count];
                    // and its next picture, from where it left them
                    picture = visit;
                }
                bool grey = _full != null && _full.Length > text.Length;
                // the box's own hint would be underneath
                if (_input.m_inputField.placeholder != null)
                    _input.m_inputField.placeholder.canvasRenderer.SetAlpha(grey ? 0f : 1f);
                // put together again only when it would read differently
                if (!ReferenceEquals(text, _written) || !ReferenceEquals(_full, _writtenFull))
                {
                    _written = text;
                    _writtenFull = _full;
                    _words.text = !grey ? "" :
                        "<alpha=#00><noparse>" + text + "</noparse><alpha=#70>" + _full.Substring(text.Length);
                }

                string title = _full ?? text;
                // timed switches: the empty box, typed text left alone, or nothing to offer
                int step = text.Length == 0 || _full == null ? beat : idle;
                bool turned = step != _pictured;
                if (title != _shown || turned)
                {
                    if (title != _shown) Targets(_naming, title, _targets);
                    _shown = title;
                    _pictured = step;
                    _target.enabled = _targets.Count > 0;
                    if (_target.enabled)
                    {
                        int i = picture % _targets.Count;
                        // a new beat never shows the picture that was just there
                        if (turned && _targets[i].Icon == _target.sprite) i = (i + 1) % _targets.Count;
                        _target.sprite = _targets[i].Icon;
                        _target.color = _targets[i].Known ? Color.white : Unknown;
                    }
                }
                _none.enabled = _targets.Count == 0;
                if (_full != null && ZInput.GetKeyDown(KeyCode.Tab))
                {
                    _input.m_inputField.text = _full;
                    _input.m_inputField.ActivateInputField();
                    _input.m_inputField.caretPosition = _full.Length;
                }
            }

            // Everything the box could become from here, group by group.
            private void Fit(string text)
            {
                _fits.Clear();
                int limit = _input.m_inputField.characterLimit;
                foreach (Group group in _offered)
                {
                    var names = new List<string>();
                    foreach (string keyword in group.Keys)
                    {
                        int at = text.Length == 0 ? 0 : Fits(text, keyword);
                        if (at < 0) continue;
                        // keeping what was typed, in the case it was typed
                        string full = text + keyword.Substring(text.Length - at);
                        if ((limit <= 0 || full.Length <= limit) && !names.Contains(full)) names.Add(full);
                    }
                    if (names.Count > 0) _fits.Add(names);
                }
            }
        }
    }
}
