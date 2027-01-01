using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using PcStore.Bench;
using PcStore.Frontend;
using PcStore.Interaction;
using PcStore.Parts;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.PcXray
{
    // Look at a PC and a card shows what is inside, without opening it. The card lists what is fitted and what is missing, never what is
    // broken: finding the fault stays the job of the player. Reads only, so it works for every player of a room.
    [BepInPlugin("tikiz.pcxray", "Tikiz PC X-Ray", "1.6.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private const float Reach = 3.2f, Width = 430f, Pad = 18f, RowH = 44f;
        private static readonly PartCategory[] Order = { PartCategory.Cpu, PartCategory.CpuCooler, PartCategory.Motherboard, PartCategory.Ram, PartCategory.Gpu, PartCategory.Storage, PartCategory.Psu, PartCategory.CaseFan };

        private static ManualLogSource L;
        private static ConfigEntry<bool> hold, specs, left, sale;
        private static ConfigEntry<Key> key;

        private sealed class Row { public RectTransform Root; public TMP_Text Kind, Name, Spec; }
        private struct Entry { public string Kind, Name, Spec; public bool Missing; }

        private readonly RaycastHit[] hits = new RaycastHit[32];
        private readonly List<Entry> entries = new List<Entry>();
        private readonly List<Row> rows = new List<Row>();
        private Canvas canvas;
        private RectTransform panel;
        private TMP_Text title, sub, foot;
        private PcMobility target;
        private string shown;
        private float next, planNext, besideAt = 28f;
        private PcAssembly saleOf;
        private int saleAt;
        private float saleNext;
        private bool saleReady;
        private string saleText = "";

        private void Awake()
        {
            L = Logger;
            hold = Config.Entry("Card", "OnlyWhileHeld", false, "Nur bei gedrückter Taste", "Only while the key is held", help: "Aus: Die Karte erscheint, sobald du einen PC ansiehst. An: nur, solange du die Taste hältst.|Off: the card appears as soon as you look at a PC. On: only while you hold the key.");
            key = Config.Entry("Card", "Key", Key.LeftAlt, "Taste", "Key", needs: "OnlyWhileHeld");
            specs = Config.Entry("Card", "Specs", true, "Technische Daten", "Specifications", help: "Zweite Zeile unter jedem Teil: Sockel, Watt, Speicher.|Second line below each part: socket, watts, capacity.");
            left = Config.Entry("Card", "LeftSide", true, "Karte links", "Card on the left", help: "Aus: Die Karte steht rechts im Bild.|Off: the card is on the right of the screen.");
            sale = Config.Entry("Card", "Sale", true, "Bereit zum Verkauf?", "Ready for sale?", help: "Letzte Zeile bei eigenen PCs: verkaufsbereit, oder was dafür noch fehlt.|Last line for your own PCs: ready for sale, or what is still left to do.");
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz PC X-Ray ready");
        }

        private static PlayerController Me { get { StoreCareer c = StoreCareer.Instance; return c != null && c.Initialized ? c.LocalPlayer : null; } }

        private void Update()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.1f;
            try
            {
                target = Wanted() ? Aimed() : null;
                if (target == null) { Hide(); return; }
                Fill(target, target.Assembly);
            }
            catch (Exception e) { next = Time.unscaledTime + 5f; Hide(); L.LogWarning("Card: " + (e.InnerException ?? e).Message); }
        }

        private static bool Wanted()
        {
            PlayerController p = Me;
            if (p == null || p.UiCaptured || p.InBenchMode || p.InTerminalMode || p.InCardEntry || SettingsPanel.BlocksInput) return false;
            if (!hold.Value) return true;
            Keyboard k = Keyboard.current;
            return k != null && k[key.Value].isPressed;
        }

        // The nearest PC on the line of sight. Shelves and glass in front of it do not count, walls do.
        private PcMobility Aimed()
        {
            Camera cam = Camera.main;
            if (cam == null) return null;
            int n = Physics.RaycastNonAlloc(cam.transform.position, cam.transform.forward, hits, Reach, ~0, QueryTriggerInteraction.Collide);
            PcMobility best = null;
            float at = Reach + 1f, wall = Reach + 1f;
            for (int i = 0; i < n; i++)
            {
                Collider c = hits[i].collider;
                if (c == null) continue;
                PcMobility m = c.GetComponentInParent<PcMobility>();
                if (m != null)
                {
                    if (!m.IsCarried && m.Assembly != null && m.Assembly.IsDocumentReady && hits[i].distance < at) { at = hits[i].distance; best = m; }
                }
                else if (!c.isTrigger && hits[i].distance < wall && c.GetComponentInParent<ShelfUnit>() == null && c.GetComponentInParent<PlayerController>() == null) wall = hits[i].distance;
            }
            return best != null && at <= wall + 0.25f ? best : null;
        }

        // ---------------------------------------------------------------- What is inside
        private void Read(PcAssembly a)
        {
            entries.Clear();
            foreach (PartCategory c in Order)
            {
                int free = 0, slots = 0, first = entries.Count;
                foreach (SlotInfo s in a.Slots)
                {
                    if (s.Category != c) continue;
                    slots++;
                    PartDefinition p = a.GetInstalledIn(s.Id);
                    if (p == null) { free++; continue; }
                    int same = -1;
                    for (int i = first; i < entries.Count; i++) if (Base(entries[i].Name) == p.displayName) { same = i; break; }
                    if (same >= 0) { Entry e = entries[same]; e.Name = Count(e.Name) + 1 + "x " + p.displayName; entries[same] = e; }
                    else entries.Add(new Entry { Kind = entries.Count == first ? Game.Kind(c) : "", Name = p.displayName, Spec = WorkshopParts.Specs(p) });
                }
                if (slots == 0) continue;
                if (entries.Count == first) entries.Add(new Entry { Kind = Game.Kind(c), Name = c == PartCategory.CaseFan || c == PartCategory.Gpu ? T("keine", "none") : T("fehlt", "missing"), Spec = "", Missing = true });
                else if (free > 0 && (c == PartCategory.Ram || c == PartCategory.Storage))
                {
                    Entry e = entries[entries.Count - 1];
                    string more = free == 1 ? T("1 Platz frei", "1 free slot") : free + T(" Plätze frei", " free slots");
                    e.Spec = string.IsNullOrEmpty(e.Spec) ? more : e.Spec + " · " + more;
                    entries[entries.Count - 1] = e;
                }
            }
        }

        private static int Times(string name, out int cut)
        {
            cut = name.IndexOf("x ", StringComparison.Ordinal);
            if (cut > 0 && cut < 3 && int.TryParse(name.Substring(0, cut), out int n)) return n;
            cut = -2;
            return 1;
        }

        private static int Count(string name) { return Times(name, out int _); }

        private static string Base(string name) { Times(name, out int cut); return name.Substring(cut + 2); }

        // ---------------------------------------------------------------- Ready for sale?
        // Only for PCs of the shop. The rule comes from the game (PcAssembly.ReadyForSale), looked at once a second or when the PC changed.
        // The test counts only when the desktop was reached with the case closed, which the game does not say. A broken part is not named.
        private string Sale(PcMobility pc, PcAssembly a)
        {
            if (!sale.Value || pc.IsCustomerPc || a.RepairJobId != 0 || (bool)a.IsShopPc || a.IsEmptyShell) return "";
            if (saleOf == a && saleAt == a.DocumentVersion && Time.unscaledTime < saleNext) return saleText;
            saleOf = a; saleAt = a.DocumentVersion; saleNext = Time.unscaledTime + 1f;
            saleReady = a.ReadyForSale;
            if (saleReady) return saleText = T("Verkauf: bereit", "Sale: ready");
            string why = a.SaleReadinessIssue ?? "";
            if (why.StartsWith("Replace the faulty", StringComparison.Ordinal))   // the game names the part. Its own line without the name, so other languages have it too
                why = T("Ersetze das defekte Teil und starte den PC.", BuildSheetText.T("sheet.swapCheck"));
            else if (why.StartsWith("Test this PC", StringComparison.Ordinal))
                why = T("Auf der Werkbank mit geschlossenem Gehäuse einschalten und warten, bis der Desktop da ist.", "Switch it on at a workbench with the case closed and wait for the desktop.");
            else why = StoreText.Resolve(why);
            return saleText = T("Verkauf: ", "Sale: ") + why;
        }

        // ---------------------------------------------------------------- Card
        private void Fill(PcMobility pc, PcAssembly a)
        {
            Read(a);
            CaseDefinition box = a.InstalledCase;
            string head = a.DisplayBuildName, body = box != null ? T("Gehäuse: ", "Case: ") + box.displayName : "";
            var b = new System.Text.StringBuilder(head).Append('|').Append(body).Append(specs.Value).Append(left.Value).Append(Beside());
            foreach (Entry e in entries) b.Append('|').Append(e.Kind).Append(e.Name).Append(e.Spec);
            string last = Sale(pc, a);
            b.Append('|').Append(last);
            string state = b.ToString();
            if (canvas == null) Build();
            if (state != shown)
            {
                shown = state;
                title.text = head; sub.text = body;
                while (rows.Count < entries.Count) rows.Add(Make());
                float h = specs.Value ? RowH : 28f, y = 82f;
                for (int i = 0; i < rows.Count; i++)
                {
                    bool on = i < entries.Count;
                    rows[i].Root.gameObject.SetActive(on);
                    if (!on) continue;
                    Entry e = entries[i];
                    bool two = specs.Value && !string.IsNullOrEmpty(e.Spec);
                    float my = two ? h : 28f;
                    rows[i].Root.anchoredPosition = new Vector2(Pad, -y);
                    rows[i].Kind.text = e.Kind; rows[i].Name.text = e.Name; rows[i].Spec.text = two ? e.Spec : "";
                    rows[i].Name.color = e.Missing ? TerminalUi.Theme.Accent : TerminalUi.Theme.Text;
                    y += my;
                }
                foot.text = last;
                foot.color = saleReady ? TerminalUi.Theme.TextMuted : TerminalUi.Theme.Accent;
                foot.gameObject.SetActive(last.Length > 0);
                if (last.Length > 0)
                {
                    float fh = saleReady ? 24f : 44f;
                    foot.rectTransform.anchoredPosition = new Vector2(Pad, -(y + 6f));
                    foot.rectTransform.sizeDelta = new Vector2(Width - Pad * 2f, fh);
                    y += fh + 6f;
                }
                panel.sizeDelta = new Vector2(Width, y + 14f);
                float side = left.Value ? 0f : 1f;
                panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(side, 0.5f);
                panel.anchoredPosition = new Vector2(left.Value ? Beside() : -Beside(), 0f);
            }
            if (!canvas.gameObject.activeSelf) canvas.gameObject.SetActive(true);
        }

        // The plan of the Branch Manager can stand on the same side: then the card stands beside it, not on it
        private float Beside()
        {
            if (Time.unscaledTime < planNext) return besideAt;
            planNext = Time.unscaledTime + 1f; besideAt = 28f;
            GameObject plan = GameObject.Find("Tikiz plan");
            RectTransform back = plan != null ? plan.transform.Find("Back") as RectTransform : null;
            if (back != null && (back.pivot.x < 0.5f) == left.Value) besideAt = Mathf.Abs(back.anchoredPosition.x) + back.sizeDelta.x + 14f;
            return besideAt;
        }

        private void Build()
        {
            canvas = StoreUi.Canvas("Tikiz PC X-Ray", 40);
            panel = StoreUi.Rect("Card", canvas.transform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(Width, 100f), new Vector2(28f, 0f));
            Color back = TerminalUi.Theme.Surface; back.a = 0.94f;
            StoreUi.Surface(panel, back);
            title = Label(panel, 22, true, Pad, 14f, Width - Pad * 2f, 30f);
            sub = Label(panel, 16, false, Pad, 44f, Width - Pad * 2f, 24f);
            sub.color = TerminalUi.Theme.TextMuted;
            foot = Label(panel, 16, false, Pad, 82f, Width - Pad * 2f, 44f);
            foot.textWrappingMode = TextWrappingModes.Normal;
            shown = null;
        }

        private Row Make()
        {
            var r = new Row { Root = StoreUi.Rect("Part", panel, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(Width - Pad * 2f, RowH), Vector2.zero) };
            r.Kind = Label(r.Root, 15, false, 0f, 1f, 104f, 24f); r.Kind.color = TerminalUi.Theme.TextMuted;
            r.Name = Label(r.Root, 17, true, 110f, 0f, Width - Pad * 2f - 110f, 24f);
            r.Spec = Label(r.Root, 14, false, 110f, 21f, Width - Pad * 2f - 110f, 19f); r.Spec.color = TerminalUi.Theme.TextMuted;
            return r;
        }

        private static TMP_Text Label(RectTransform parent, int size, bool bold, float x, float y, float w, float h)
        {
            TMP_Text t = StoreUi.Text("Text", parent, "", size, bold);
            RectTransform r = t.rectTransform;
            r.anchorMin = r.anchorMax = r.pivot = new Vector2(0f, 1f);
            r.anchoredPosition = new Vector2(x, -y); r.sizeDelta = new Vector2(w, h);
            t.margin = Vector4.zero; t.alignment = TextAlignmentOptions.MidlineLeft; t.richText = false; t.raycastTarget = false; t.color = TerminalUi.Theme.Text;
            t.enableAutoSizing = true; t.fontSizeMax = size; t.fontSizeMin = 11f; t.overflowMode = TextOverflowModes.Ellipsis;
            return t;
        }

        private void Hide() { if (canvas != null && canvas.gameObject.activeSelf) canvas.gameObject.SetActive(false); }

        private void OnSwitch(bool on) { Hide(); next = 0f; planNext = 0f; }
    }
}
