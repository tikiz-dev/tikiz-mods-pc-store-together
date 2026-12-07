using System.Collections.Generic;
using PcStore.Localization;
using PcStore.Parts;
using PcStore.World;
using TMPro;
using UnityEngine;

namespace Tikiz.RackSigns
{
    // A sales display for PCs has a header sign of its own at the top of its back wall ("Custom PCs").
    // There the text of the sign replaces the game's text, in the game's own letters. Without a sign the game's text is back.
    public sealed partial class Plugin
    {
        private sealed class HeaderState
        {
            public TMP_Text text;
            public LocalizedText loc;
            public Color color;
            public bool rich, auto;
            public float size, sizeMin, sizeMax;
            public string shown;
        }

        private readonly Dictionary<int, HeaderState> headers = new Dictionary<int, HeaderState>();

        // true: the sign is shown on the display's own header, no board of ours is needed
        private bool Header(ShelfUnit u, string line, string use)
        {
            ShelfDefinition d = u.Definition;
            if (d == null || !d.customPcDisplay || d.pcStorage) return false;
            int id = u.InstanceId;
            if (!headers.TryGetValue(id, out HeaderState h) || h.text == null)
            {
                TMP_Text t = FindHeader(u.transform);
                if (t == null) return false;
                LocalizedText loc = t.GetComponent<LocalizedText>();
                if (loc == null) loc = t.GetComponentInParent<LocalizedText>();
                h = new HeaderState { text = t, loc = loc, color = t.color, rich = t.richText, auto = t.enableAutoSizing, size = t.fontSize, sizeMin = t.fontSizeMin, sizeMax = t.fontSizeMax };
                headers[id] = h;
            }
            string text = line;
            Color color = h.color;
            int cut = line.LastIndexOf('|');
            if (cut > 0)
            {
                text = line.Substring(0, cut).Trim();
                // a colour of its own only where it can be read on the light header
                if (ColorUtility.TryParseHtmlString(line.Substring(cut + 1).Trim(), out Color c) && 0.299f * c.r + 0.587f * c.g + 0.114f * c.b < 0.55f) color = c;
            }
            string want = text.Replace("<", "‹") + (use.Length > 0 && use != text ? "\n<size=55%>" + use.Replace("<", "‹") + "</size>" : "");
            string key = want + ColorUtility.ToHtmlStringRGB(color);
            if (h.shown == key && h.text.text == want) return true;
            if (h.loc != null && h.loc.enabled) h.loc.enabled = false;
            h.text.richText = true;
            h.text.enableAutoSizing = true;
            h.text.fontSizeMax = h.auto ? h.sizeMax : h.size;
            h.text.fontSizeMin = Mathf.Min(h.text.fontSizeMax, h.auto ? h.sizeMin : h.size * 0.3f);
            h.text.color = color;
            h.text.text = want;
            h.shown = key;
            return true;
        }

        private static void Restore(HeaderState h)
        {
            if (h == null || h.text == null) return;
            h.text.richText = h.rich; h.text.enableAutoSizing = h.auto; h.text.fontSize = h.size; h.text.fontSizeMin = h.sizeMin; h.text.fontSizeMax = h.sizeMax; h.text.color = h.color;
            if (h.loc != null) { h.loc.enabled = true; h.loc.Apply(); }
        }

        private void RestoreHeaders(HashSet<int> keep)
        {
            foreach (int id in new List<int>(headers.Keys))
            {
                if (keep != null && keep.Contains(id)) continue;
                Restore(headers[id]);
                headers.Remove(id);
            }
        }

        // The game names it "Shelf Sign Text". Failing that: the highest text with a translation key that is not a price tag or a spec card.
        private static TMP_Text FindHeader(Transform root)
        {
            Transform s = Deep(root, "Shelf Sign Text");
            if (s != null) { TMP_Text t = s.GetComponentInChildren<TMP_Text>(true); if (t != null) return t; }
            TMP_Text best = null;
            float high = 1.2f;
            foreach (TMP_Text t in root.GetComponentsInChildren<TMP_Text>(true))
            {
                if (t.GetComponentInParent<LocalizedText>() == null || t.name.StartsWith("Slot") || t.name.StartsWith("Spec") || t.transform.parent != null && t.transform.parent.name == "Tikiz rack sign") continue;
                float y = root.InverseTransformPoint(t.transform.position).y;
                if (y > high) { high = y; best = t; }
            }
            return best;
        }

        private static Transform Deep(Transform root, string name)
        {
            if (root.name == name) return root;
            foreach (Transform c in root) { Transform f = Deep(c, name); if (f != null) return f; }
            return null;
        }
    }
}
