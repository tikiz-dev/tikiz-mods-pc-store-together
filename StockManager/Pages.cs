using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using PcStore.Audio;
using PcStore.Economy;
using PcStore.Localization;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.StockManager
{
    // The pages lie over the game's own table and use the game's own building blocks, the game's page itself stays untouched.
    internal sealed class Pages : MonoBehaviour
    {
        private const float RowH = 64f, HeadH = 44f, BarH = 84f, HintH = 60f;
        // Pages with fewer columns leave the last ones empty (width 0)
        private const int Cols = 7;

        private sealed class Line
        {
            internal RectTransform Root, Well;
            internal Image Picture;
            internal TMP_Text Name, Sub;
            internal readonly TMP_Text[] Cell = new TMP_Text[Cols];
            internal Button Less, More;
            internal TMP_InputField Input;
            internal Entry Shown;
        }

        private sealed class Entry
        {
            internal int Id;
            internal PartDefinition P;
            internal string Name, Sub;
            internal readonly string[] Cell = new string[Cols];
            internal readonly Color[] Ink = new Color[Cols];
            internal readonly double[] Key = new double[Cols];
            internal int Price;
        }

        private static readonly AccessTools.FieldRef<StockManagerApp, CommerceWorkspace> Space = AccessTools.FieldRefAccess<StockManagerApp, CommerceWorkspace>("workspace");
        private static readonly AccessTools.FieldRef<StockManagerApp, RectTransform> Header = AccessTools.FieldRefAccess<StockManagerApp, RectTransform>("header");
        private static readonly AccessTools.FieldRef<StockManagerApp, TMP_Text> AppLine = AccessTools.FieldRefAccess<StockManagerApp, TMP_Text>("appLine");
        private static readonly AccessTools.FieldRef<StockManagerApp, TMP_Text> AppTitle = AccessTools.FieldRefAccess<StockManagerApp, TMP_Text>("appName");

        private StockManagerApp app;
        private CommerceWorkspace space;
        private readonly Button[] tabs = new Button[6];
        private RectTransform root, bar, table, viewport, content, track;
        private ScrollRect scroll;
        private TMP_Text head, empty, info;
        private readonly TMP_Text[] heads = new TMP_Text[Cols];
        private readonly List<Line> lines = new List<Line>();
        private readonly List<Entry> entries = new List<Entry>();
        private Button lessAll, moreAll, main, second, groupLess, groupMore;
        private TMP_Text allLabel, allValue, groupValue;
        private readonly float[] colW = new float[Cols], colX = new float[Cols];
        private readonly bool[] colOn = new bool[Cols];
        private string[] titles = new string[Cols];
        private Dictionary<int, int> undo;
        private int page, first = -1, group = -1, shown;
        private bool dark, busy;
        private string code, notice = "";
        private float next, noticeUntil, width, productW;
        // Hint strip: the product the game sends customers to (unsold the longest) is above the market price
        private RectTransform hint;
        private TMP_Text hintText;
        private Button hintFix;
        private bool marked, hinted;
        // Extra width the columns of a page would like. Only headers that would not be readable want it (Spanish, French).
        private readonly float[][] extra = new float[6][];

        internal static Pages For(StockManagerApp a)
        {
            Pages p = a.GetComponent<Pages>();
            if (p == null) { p = a.gameObject.AddComponent<Pages>(); p.app = a; }
            return p;
        }

        internal void Switched() { if (root == null) return; page = 0; root.gameObject.SetActive(false); Arrange(); }

        private bool Allowed(int i) { return Plugin.I.enabled && Page(i); }

        private static bool Page(int i) { return i == 0 || (i == 1 && Plugin.reorder.Value) || (i == 2 && Plugin.prices.Value) || (i == 3 && Plugin.lost.Value) || (i == 4 && Plugin.history.Value) || (i == 5 && Plugin.customers.Value); }

        private static string Tab(int i)
        {
            switch (i)
            {
                case 1: return T("Nachbestellen", "Reorder");
                case 2: return T("Preise", "Prices");
                case 3: return T("Verlorene Verkäufe", "Lost sales");
                case 4: return T("Verlauf", "History");
                case 5: return T("Kundschaft", "Customers");
                default: return T("Übersicht", "Overview");
            }
        }

        internal void Build()
        {
            space = Space(app);
            dark = ShopPage.Dark; code = Loc.CurrentCode;
            lines.Clear(); first = -1;
            Array.Clear(extra, 0, extra.Length);
            for (int i = 0; i < tabs.Length; i++)
            {
                int n = i;
                if (tabs[i] != null) Destroy(tabs[i].gameObject);
                tabs[i] = ShopPage.Pill(Header(app), "Tikiz tab " + i, Tab(i), delegate { Open(n); }, ShopOs.Tone.Quiet, null, 18);
            }
            if (root != null) Destroy(root.gameObject);
            root = CommerceWorkspace.Rect("Tikiz pages", app.transform);
            Image ground = root.gameObject.AddComponent<Image>();
            ground.color = ShopPage.Ground; ground.raycastTarget = true;
            bar = CommerceWorkspace.Rect("Bar", root);
            ShopPage.Card(bar);
            allLabel = Label(bar, "All label", 18, ShopPage.Muted, true, TextAlignmentOptions.MidlineLeft);
            lessAll = ShopPage.Pill(bar, "All less", "−", delegate { StepAll(-1); }, ShopOs.Tone.Quiet, null, 22);
            allValue = Label(bar, "All value", 22, ShopPage.Text, true, TextAlignmentOptions.Center);
            moreAll = ShopPage.Pill(bar, "All more", "+", delegate { StepAll(1); }, ShopOs.Tone.Quiet, null, 22);
            groupLess = ShopPage.Pill(bar, "Group less", "‹", delegate { StepGroup(-1); }, ShopOs.Tone.Quiet, null, 22);
            groupValue = Label(bar, "Group value", 20, ShopPage.Text, true, TextAlignmentOptions.Center);
            groupMore = ShopPage.Pill(bar, "Group more", "›", delegate { StepGroup(1); }, ShopOs.Tone.Quiet, null, 22);
            info = Label(bar, "Info", 18, ShopPage.Muted, false, TextAlignmentOptions.MidlineLeft);
            info.textWrappingMode = TextWrappingModes.Normal;
            second = ShopPage.Pill(bar, "Second", "", Undo, ShopOs.Tone.Quiet, null, 18);
            main = ShopPage.Pill(bar, "Main", "", Main, ShopOs.Tone.Primary, null, 20);
            // Like the game's own notice in its stock list (StockListView "Notice"): warm fill, bold dark warm text
            hint = CommerceWorkspace.Rect("Hint", root);
            ShopPage.Round(hint.gameObject.AddComponent<Image>(), ShopPage.WarnFill).raycastTarget = false;
            hintText = ShopPage.Label(hint, "Text", "", 18, ShopPage.WarnInk, true, TextAlignmentOptions.MidlineLeft);
            hintText.richText = false; hintText.textWrappingMode = TextWrappingModes.Normal; hintText.overflowMode = TextOverflowModes.Ellipsis;
            ShopPage.Shrink(hintText);
            hintFix = ShopPage.Pill(hint, "Fix", "", FixPrices, ShopOs.Tone.Primary, null, 18);
            hint.gameObject.SetActive(false);
            table = CommerceWorkspace.Rect("Table", root);
            ShopPage.Card(table);
            head = Label(table, "Head", 18, ShopPage.Muted, true, TextAlignmentOptions.MidlineLeft);
            for (int c = 0; c < Cols; c++) { heads[c] = Label(table, "Head " + c, 18, ShopPage.Muted, true, TextAlignmentOptions.MidlineRight); Clickable(heads[c], c); }
            Clickable(head, -2);
            viewport = CommerceWorkspace.Rect("Rows", table);
            viewport.gameObject.AddComponent<RectMask2D>();
            Image catcher = viewport.gameObject.AddComponent<Image>();
            catcher.color = new Color(0f, 0f, 0f, 0f); catcher.raycastTarget = true;
            content = CommerceWorkspace.Rect("List", viewport);
            content.anchorMin = new Vector2(0f, 1f); content.anchorMax = Vector2.one; content.pivot = new Vector2(0.5f, 1f);
            scroll = viewport.gameObject.AddComponent<ScrollRect>();
            scroll.content = content; scroll.viewport = viewport; scroll.horizontal = false; scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped; scroll.scrollSensitivity = 40f;
            scroll.onValueChanged.AddListener(delegate { Show(false); });
            track = CommerceWorkspace.Rect("Scrollbar", table);
            ShopPage.Round(track.gameObject.AddComponent<Image>(), ShopPage.Raised, 4f, false);
            RectTransform handle = CommerceWorkspace.Rect("Handle", track);
            Image face = handle.gameObject.AddComponent<Image>();
            ShopPage.Round(face, ShopPage.RaisedHover, 4f, false);
            Scrollbar sb = track.gameObject.AddComponent<Scrollbar>();
            sb.handleRect = handle; sb.targetGraphic = face; sb.direction = Scrollbar.Direction.BottomToTop;
            sb.navigation = new Navigation { mode = Navigation.Mode.None };
            scroll.verticalScrollbar = sb; scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            empty = Label(table, "Empty", 22, ShopPage.Muted, false, TextAlignmentOptions.Center);
            Stamp(root); foreach (Button b in tabs) Stamp((RectTransform)b.transform);
            root.gameObject.SetActive(page != 0);
            Arrange();
        }

        private static TMP_Text Label(Transform parent, string name, int size, Color color, bool bold, TextAlignmentOptions align)
        {
            TMP_Text t = ShopPage.OneLine(ShopPage.Label(parent, name, "", size, color, bold, align));
            t.richText = false;
            return t;
        }

        private void Stamp(RectTransform r)
        {
            foreach (Transform t in r.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = gameObject.layer;
        }

        private void Open(int n)
        {
            page = n; undo = null; notice = ""; next = 0f; group = -1; first = -1;
            root.gameObject.SetActive(n != 0);
            root.SetAsLastSibling();
            scroll.StopMovement(); content.anchoredPosition = Vector2.zero;
            Refresh();
            Arrange();
        }

        internal void Arrange()
        {
            if (root == null) return;
            if (page != 0 && !Allowed(page)) { page = 0; root.gameObject.SetActive(false); }
            var own = (RectTransform)app.transform;
            float full = own.rect.width, high = own.rect.height;
            width = Mathf.Min(full - 56f, 1760f);
            float left = (full - width) * 0.5f;
            int n = 0;
            for (int i = 0; i < tabs.Length; i++) if (Allowed(i)) n++;
            float w = Mathf.Clamp((width - 420f) / Mathf.Max(1, n) - 8f, 96f, 210f), x = width - 20f - n * (w + 8f) + 8f;
            AppTitle(app).rectTransform.sizeDelta = new Vector2(Mathf.Max(60f, x - 120f), 40f);
            AppLine(app).rectTransform.sizeDelta = new Vector2(Mathf.Max(60f, x - 144f), 30f);
            for (int i = 0; i < tabs.Length; i++)
            {
                tabs[i].gameObject.SetActive(n > 1 && Allowed(i));
                if (!Allowed(i)) continue;
                ShopPage.Place((RectTransform)tabs[i].transform, x, 24f, w, 48f);
                // The prices tab turns warm while the longest unsold product is above the market price
                if (i == page) ShopPage.Style(tabs[i], ShopOs.Tone.Accent);
                else if (i == 2 && marked) ShopPage.Style(tabs[i], ShopOs.Tone.Accent, ShopPage.Warn);
                else ShopPage.Style(tabs[i], ShopOs.Tone.Quiet);
                x += w + 8f;
            }
            if (page == 0) return;
            ShopPage.Place(root, 0f, 134f, full, high - 134f);
            ShopPage.Place(bar, left, 10f, width, BarH);
            Bar();
            float top = 10f + BarH + 20f;
            hint.gameObject.SetActive(hinted);
            if (hinted)
            {
                float bw = Mathf.Min(320f, width * 0.3f);
                ShopPage.Place(hint, left, top - 8f, width, HintH);
                ShopPage.Place(hintText.rectTransform, 16f, 4f, width - bw - 48f, HintH - 8f);
                ShopPage.Place((RectTransform)hintFix.transform, width - bw - 12f, 8f, bw, HintH - 16f);
                top += HintH + 6f;
            }
            float h = Mathf.Max(180f, high - 134f - top - 28f);
            ShopPage.Place(table, left, top, width, h);
            Columns();
            ShopPage.Place(viewport, 0f, HeadH, width - 16f, h - HeadH - 8f);
            ShopPage.Place(track, width - 12f, HeadH + 8f, 6f, h - HeadH - 24f);
            ShopPage.Place(empty.rectTransform, 24f, HeadH, width - 48f, h - HeadH);
            first = -1;
            Show(true);
        }

        private static string GroupName(int g) { return g < 0 ? T("Alle Warengruppen", "All product groups") : Loc.CategoryPlural((PartCategory)g); }

        // Width of a text at the full size of its label. The label shows it afterwards, so the caller puts the right text in.
        private static float Wide(TMP_Text label, string text) { label.text = text; return label.GetPreferredValues(text).x; }

        // One line as long as the text fits at the smallest size of its label, otherwise two lines in the same field
        private static void Fit(TMP_Text label, string text, float field)
        {
            bool two = Wide(label, text) * label.fontSizeMin / label.fontSizeMax > field - 2f;
            label.textWrappingMode = two ? TextWrappingModes.Normal : TextWrappingModes.NoWrap;
        }

        // A header that had to go below size 14, with the arrow of the sorting, gets a wider column for size 16
        private float[] Extra(float[] w)
        {
            if (extra[page] != null) return extra[page];
            var more = new float[Cols];
            float all = 0f;
            for (int c = 0; c < Cols; c++)
            {
                if (w[c] <= 0f || titles[c].Length == 0) continue;
                float full = Wide(head, titles[c] + " ↓");
                all += full;
                if (full * 14f / 18f > w[c] - 12f) more[c] = Mathf.Clamp(Mathf.Ceil(full * 16f / 18f) + 14f - w[c], 0f, 80f);
            }
            if (all > 0f) extra[page] = more;
            return more;
        }

        private void Bar()
        {
            bool step = page == 1 || page == 2, choose = page == 2;
            // In the docked window "Set prices" and "Undo" would lie over the minus and plus, so everything on the prices page moves closer
            bool tight = page == 2 && width < 1076f;
            foreach (Component c in new Component[] { lessAll, moreAll, allValue }) c.gameObject.SetActive(step);
            allLabel.gameObject.SetActive(step && !tight);
            foreach (Component c in new Component[] { groupLess, groupMore, groupValue }) c.gameObject.SetActive(choose);
            main.gameObject.SetActive(step);
            second.gameObject.SetActive(page == 2 && undo != null);
            float groupW = tight ? 160f : 190f, mainW = tight ? 180f : 260f, undoW = tight ? 118f : 160f, gap = tight ? 6f : 12f;
            float x = 20f;
            if (choose)
            {
                ShopPage.Place((RectTransform)groupLess.transform, x, 18f, 44f, 48f);
                ShopPage.Place(groupValue.rectTransform, x + 48f, 18f, groupW, 48f); groupValue.alignment = TextAlignmentOptions.Center;
                ShopPage.Place((RectTransform)groupMore.transform, x + 52f + groupW, 18f, 44f, 48f);
                x += 116f + groupW;
            }
            if (step)
            {
                float lw = page == 1 ? 200f : 110f;
                ShopPage.Place(allLabel.rectTransform, x, 18f, lw, 48f); allLabel.alignment = TextAlignmentOptions.MidlineLeft;
                if (!tight) x += lw + 6f;
                ShopPage.Place((RectTransform)lessAll.transform, x, 18f, 44f, 48f);
                ShopPage.Place(allValue.rectTransform, x + 48f, 18f, 80f, 48f); allValue.alignment = TextAlignmentOptions.Center;
                ShopPage.Place((RectTransform)moreAll.transform, x + 132f, 18f, 44f, 48f);
                x += 196f;
            }
            float right = width - 20f;
            if (step) { right -= mainW; ShopPage.Place((RectTransform)main.transform, right, 16f, mainW, 52f); }
            if (page == 2 && undo != null) { right -= undoW + gap; ShopPage.Place((RectTransform)second.transform, right, 18f, undoW, 48f); }
            info.gameObject.SetActive(right - x - 16f >= 60f);
            ShopPage.Place(info.rectTransform, x, 8f, Mathf.Max(40f, right - x - 16f), BarH - 16f); info.alignment = TextAlignmentOptions.MidlineLeft;
            allLabel.text = page == 1 ? T("Reserve für alle", "Reserve for all") : T("Markt", "Market");
            allValue.text = page == 1 ? Store.Reserve.ToString() : (Store.Percent >= 0 ? "+" : "−") + Math.Abs(Store.Percent) + " %";
            if (choose) Fit(groupValue, GroupName(group), groupW);
        }

        private void Columns()
        {
            // keep: lower number stays longer when the window is narrow
            int[] keep; float[] w;
            if (page == 1)
            {
                titles = new[] { T("7 Tage", "7 days"), T("Regal", "Shelf"), T("Lager", "Storage"), T("Unterwegs", "Incoming"), T("Reserve (Kartons)", "Reserve (cartons)"), T("Bestellen", "Order"), "" };
                w = new[] { 90f, 120f, 170f, 120f, 210f, 150f, 0f }; keep = new[] { 4, 2, 3, 5, 0, 1, 9 };
            }
            else if (page == 2)
            {
                // Days without sale: the game's own count (ShopGoals.DaysSinceSale), the one it sends customers by
                titles = new[] { T("Einkauf", "Cost"), T("Marktpreis", "Market price"), T("Dein Preis", "Your price"), T("zum Markt", "vs market"), T("Gewinn je Stück", "Profit each"), T("7 Tage", "7 days"), T("Tage ohne Verkauf", "Days without sale") };
                w = new[] { 120f, 130f, 170f, 120f, 160f, 90f, 190f }; keep = new[] { 5, 3, 0, 1, 4, 6, 2 };
            }
            else if (page == 5)
            {
                titles = new[] { T("Stand", "Now"), T("Kunden je Tag", "Customers a day"), T("Nächster Kunde", "Next customer"), "", "", "", "" };
                w = new[] { 220f, 180f, 380f, 0f, 0f, 0f, 0f }; keep = new[] { 1, 0, 2, 9, 9, 9, 9 };
            }
            else if (page == 4)
            {
                titles = new[] { T("Im Regal seit", "On shelf since"), T("Heute", "Today"), T("7 Tage", "7 days"), T("30 Tage", "30 days"), T("Je Tag", "Per day"), T("Bewertung", "Rating"), T("Tage ohne Verkauf", "Days without sale") };
                w = new[] { 180f, 90f, 100f, 110f, 110f, 190f, 190f }; keep = new[] { 2, 5, 0, 4, 6, 1, 3 };
            }
            else
            {
                titles = new[] { T("Grund", "Reason"), T("Heute", "Today"), T("7 Tage", "7 days"), T("Dein Preis", "Your price"), T("Regal", "Shelf"), T("Lager", "Storage"), "" };
                w = new[] { 260f, 100f, 100f, 170f, 100f, 130f, 0f }; keep = new[] { 0, 2, 1, 3, 4, 5, 9 };
            }
            float room = width - 52f, sum;
            float[] more = Extra(w);
            for (int c = 0; c < Cols; c++) { colW[c] = w[c]; colOn[c] = w[c] > 0f; }
            while (true)
            {
                sum = 0f; int worst = -1;
                for (int c = 0; c < Cols; c++) if (colOn[c]) { sum += colW[c]; if (worst < 0 || keep[c] > keep[worst]) worst = c; }
                if (room - sum >= 280f || worst < 0) break;
                colOn[worst] = false;
            }
            // Long headers get only what the product column can spare, no column goes away for them
            float want = 0f;
            for (int c = 0; c < Cols; c++) if (colOn[c]) want += more[c];
            float part = want > 0f ? Mathf.Clamp01((room - sum - 280f) / want) : 0f;
            for (int c = 0; c < Cols; c++) if (colOn[c]) { colW[c] += more[c] * part; sum += more[c] * part; }
            productW = Mathf.Max(120f, room - sum);
            float x = 24f + productW;
            for (int c = 0; c < Cols; c++)
            {
                colX[c] = x;
                heads[c].gameObject.SetActive(colOn[c]);
                if (!colOn[c]) continue;
                ShopPage.Place(heads[c].rectTransform, x, 0f, colW[c] - 12f, HeadH);
                bool mid = Stepper(c) || Field(c);
                heads[c].alignment = mid ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineRight;
                Fit(heads[c], Marked(titles[c], c), colW[c] - 12f);
                heads[c].color = sortCol[page] == c ? ShopPage.Text : ShopPage.Muted;
                x += colW[c];
            }
            ShopPage.Place(head.rectTransform, 24f, 0f, productW - 12f, HeadH); head.alignment = TextAlignmentOptions.MidlineLeft;
            head.text = Marked(page == 3 ? T("Artikel oder Warengruppe", "Product or group") : page == 5 ? T("Was Kunden bringt", "What brings customers") : T("Artikel", "Product"), -2);
            head.color = sortCol[page] == -2 ? ShopPage.Text : ShopPage.Muted;
        }

        private bool Stepper(int c) { return page == 1 && c == 4; }

        private bool Field(int c) { return page == 2 && c == 2; }

        private Line Make()
        {
            var l = new Line { Root = CommerceWorkspace.Rect("Line " + lines.Count, content) };
            l.Root.anchorMin = l.Root.anchorMax = l.Root.pivot = new Vector2(0f, 1f);
            l.Well = CommerceWorkspace.Rect("Picture", l.Root);
            ShopPage.Round(l.Well.gameObject.AddComponent<Image>(), ShopPage.PaperWell).raycastTarget = false;
            RectTransform art = CommerceWorkspace.Rect("Art", l.Well);
            art.offsetMin = new Vector2(4f, 4f); art.offsetMax = new Vector2(-4f, -4f);
            l.Picture = art.gameObject.AddComponent<Image>(); l.Picture.preserveAspect = true; l.Picture.raycastTarget = false;
            l.Name = Label(l.Root, "Name", 20, ShopPage.Text, true, TextAlignmentOptions.Left);
            l.Sub = Label(l.Root, "Sub", 18, ShopPage.Muted, false, TextAlignmentOptions.Left);
            for (int c = 0; c < Cols; c++) l.Cell[c] = Label(l.Root, "Cell " + c, 20, ShopPage.Text, false, TextAlignmentOptions.MidlineRight);
            l.Less = ShopPage.Pill(l.Root, "Less", "−", delegate { Step(l, -1); }, ShopOs.Tone.Quiet, null, 22);
            l.More = ShopPage.Pill(l.Root, "More", "+", delegate { Step(l, 1); }, ShopOs.Tone.Quiet, null, 22);
            RectTransform box = CommerceWorkspace.Rect("Price", l.Root);
            Image face = box.gameObject.AddComponent<Image>(); face.color = Color.white;
            l.Input = box.gameObject.AddComponent<TMP_InputField>(); l.Input.targetGraphic = face;
            RectTransform clip = CommerceWorkspace.Rect("Viewport", box);
            clip.offsetMin = new Vector2(10f, 4f); clip.offsetMax = new Vector2(-10f, -4f); clip.gameObject.AddComponent<RectMask2D>();
            TMP_Text text = CommerceWorkspace.Text(clip, "Text", "", 20, true);
            text.color = ShopPage.Text; text.richText = false; text.alignment = TextAlignmentOptions.Center; text.textWrappingMode = TextWrappingModes.NoWrap;
            l.Input.textViewport = clip; l.Input.textComponent = (TextMeshProUGUI)text; l.Input.characterLimit = 10; l.Input.lineType = TMP_InputField.LineType.SingleLine; l.Input.richText = false;
            l.Input.onValidateInput = (string t, int at, char ch) => ch >= '0' && ch <= '9' ? ch : ((ch == '.' || ch == ',') && !t.Contains(".") && !t.Contains(",") ? ch : '\0');
            l.Input.onEndEdit.AddListener(delegate { Typed(l); });
            ShopPage.StyleInput(l.Input);
            RectTransform rule = CommerceWorkspace.Rect("Rule", l.Root);
            rule.anchorMin = new Vector2(0f, 1f); rule.anchorMax = Vector2.one; rule.pivot = new Vector2(0.5f, 1f);
            rule.anchoredPosition = new Vector2(0f, -(RowH - 1.5f)); rule.sizeDelta = new Vector2(0f, 1.5f);
            Image ri = rule.gameObject.AddComponent<Image>(); ri.color = ShopPage.Rule; ri.raycastTarget = false;
            Stamp(l.Root);
            lines.Add(l);
            return l;
        }

        private void Show(bool again)
        {
            if (root == null || page == 0 || viewport == null) return;
            int at = Mathf.Clamp(Mathf.FloorToInt(content.anchoredPosition.y / RowH), 0, Mathf.Max(0, entries.Count - 1));
            int n = entries.Count == 0 ? 0 : Mathf.Min(entries.Count - at, Mathf.CeilToInt(viewport.rect.height / RowH) + 1);
            if (!again && at == first) return;
            first = at;
            while (lines.Count < n) Make();
            for (int i = 0; i < lines.Count; i++)
            {
                bool on = i < n;
                if (lines[i].Root.gameObject.activeSelf != on) lines[i].Root.gameObject.SetActive(on);
                if (on) Bind(lines[i], entries[at + i], at + i);
            }
            CommerceWorkspace.ContentChanged(content);
        }

        private void Bind(Line l, Entry e, int at)
        {
            bool other = l.Shown == null || l.Shown.Id != e.Id;
            if (other && l.Input.isFocused) l.Input.DeactivateInputField();
            l.Shown = e;
            l.Root.anchoredPosition = new Vector2(0f, -at * RowH);
            l.Root.sizeDelta = new Vector2(width - 16f, RowH);
            ShopPage.Place(l.Well, 24f, 10f, 44f, 44f);
            Sprite s = e.P != null ? RetailAisles.ShopFloorPicture(e.P) : null;
            l.Picture.sprite = s; l.Picture.enabled = s != null;
            // The customers page has no products: no empty picture box, the text starts further left
            bool pictures = page != 5;
            l.Well.gameObject.SetActive(pictures);
            float tx = pictures ? 80f : 24f;
            ShopPage.Place(l.Name.rectTransform, tx, 6f, productW - tx + 12f, 28f);
            ShopPage.Place(l.Sub.rectTransform, tx, 32f, productW - tx + 12f, 28f);
            l.Name.text = e.Name; l.Sub.text = e.Sub;
            for (int c = 0; c < Cols; c++)
            {
                l.Cell[c].gameObject.SetActive(colOn[c] && !Field(c));
                if (!colOn[c]) continue;
                ShopPage.Place(l.Cell[c].rectTransform, colX[c], 0f, colW[c] - 12f, RowH);
                l.Cell[c].alignment = Stepper(c) ? TextAlignmentOptions.Center : TextAlignmentOptions.MidlineRight;
                l.Cell[c].text = e.Cell[c] ?? ""; l.Cell[c].color = e.Ink[c];
            }
            bool step = page == 1 && colOn[4], field = page == 2 && colOn[2];
            l.Less.gameObject.SetActive(step); l.More.gameObject.SetActive(step); l.Input.gameObject.SetActive(field);
            if (step)
            {
                ShopPage.Place((RectTransform)l.Less.transform, colX[4] + 8f, 10f, 44f, 44f);
                ShopPage.Place((RectTransform)l.More.transform, colX[4] + colW[4] - 64f, 10f, 44f, 44f);
            }
            if (field)
            {
                ShopPage.Place((RectTransform)l.Input.transform, colX[2] + 8f, 10f, colW[2] - 28f, 44f);
                if (!l.Input.isFocused) l.Input.SetTextWithoutNotify(e.Price > 0 ? ((decimal)e.Price / 100m).ToString("F2", Loc.Culture) : "");
            }
        }

        private void Update()
        {
            if (root == null || space == null) return;
            if (dark != ShopPage.Dark || code != Loc.CurrentCode) { Build(); next = 0f; }
            if (!space.Sitting || space.ActiveAppName != StockManagerApp.AppName || Time.unscaledTime < next) return;
            if (page == 0)
            {
                // On the game's own page only the prices tab gets marked
                next = Time.unscaledTime + 2f;
                Unsold.Look(Watch);
                Mark();
                return;
            }
            next = Time.unscaledTime + 0.5f;
            Refresh();
        }

        private static bool Watch { get { return Plugin.I.enabled && Plugin.unsold.Value && Plugin.prices.Value; } }

        private void Mark()
        {
            bool blocked = Unsold.Blocked.Count > 0, show = blocked && (page == 2 || page == 4);
            if (show) HintText();
            if (blocked == marked && show == hinted) return;
            marked = blocked; hinted = show;
            Arrange();
        }

        private void HintText()
        {
            List<PartDefinition> list = Unsold.Blocked;
            PartDefinition p = list[0];
            string days = Unsold.Text(Unsold.Top) + (Unsold.Top == 1 ? T(" Tag). ", " day). ") : T(" Tage). ", " days). "));
            hintText.text = list.Count == 1
                ? CommerceText.Product(p) + T(" liegt am längsten unverkauft (", " has gone unsold the longest (") + days
                    + T("Das Spiel schickt Kunden gezielt dorthin, aber nur bis zum Marktpreis von ", "The game sends customers there on purpose, but only up to the market price of ") + CommerceText.Money(p.basePrice)
                    + T(". Dein Preis: ", ". Your price: ") + CommerceText.Money(Stock.Shop.SellPriceCents(p)) + "."
                : list.Count + T(" Artikel liegen am längsten unverkauft (", " products have gone unsold the longest (") + days
                    + T("Das Spiel schickt Kunden gezielt dorthin, aber nur bis zum Marktpreis. Deine Preise liegen darüber, z. B. ", "The game sends customers there on purpose, but only up to the market price. Your prices are above it, e.g. ") + CommerceText.Product(p) + ".";
            Caption(hintFix, T("Auf Marktpreis setzen", "Set to market price") + (list.Count > 1 ? " (" + list.Count + ")" : ""));
            hintFix.interactable = !busy;
        }

        // The suggestion of the hint: the longest unsold products above the market price go down to it (undo on the prices page)
        private void FixPrices()
        {
            if (busy || !Stock.Ready || Unsold.Blocked.Count == 0) return;
            Click();
            StartCoroutine(ToMarket(new List<PartDefinition>(Unsold.Blocked)));
        }

        private IEnumerator ToMarket(List<PartDefinition> list)
        {
            busy = true;
            var old = new Dictionary<int, int>();
            int n = 0;
            foreach (PartDefinition p in list)
            {
                if (!Stock.Ready) break;
                int now = Stock.Shop.SellPriceCents(p);
                if (now <= p.basePrice || !Stock.Shop.ValidateSetPrice(p.partId, p.basePrice, out _)) continue;
                old[p.partId] = now;
                Stock.Shop.RequestSetPrice(p.partId, p.basePrice);
                if (++n % 8 == 0) yield return null;
            }
            if (old.Count > 0) undo = old;
            busy = false;
            GameSound();
            Say(n + " " + T("Preise auf Marktpreis gesetzt.", "prices set to the market price."));
            Unsold.Again();
        }

        // What "Set prices" puts in: the market price with the percentage, but at most the market price for the longest unsold
        // products while that is on, otherwise the game would stop sending customers there
        private static int Want(PartDefinition p)
        {
            int m = Stock.Market(p, Store.Percent);
            return m > p.basePrice && Unsold.Pool.Contains(p.partId) ? p.basePrice : m;
        }

        private static string Note(bool blocked)
        {
            return blocked ? T("Am längsten unverkauft, aber über Marktpreis: keine Kunden", "Unsold the longest, but above market price: no customers") : T("Am längsten unverkauft: Das Spiel schickt Kunden hin", "Unsold the longest: the game sends customers here");
        }

        // Days without sale for a row; marks the longest unsold products and returns true if they are above the market price
        private bool Days(Entry e, PartDefinition p, int price)
        {
            int days = Unsold.Days(p.partId);
            bool pool = Unsold.Pool.Contains(p.partId), blocked = pool && price > p.basePrice;
            Set(e, 6, Unsold.Text(days), blocked ? ShopPage.Bad : pool ? ShopPage.Warn : days == 0 ? ShopPage.Muted : ShopPage.Text, days);
            if (pool) e.Sub = Note(blocked);
            return blocked;
        }

        private void Set(Entry e, int c, string text, Color ink, double key = 0) { e.Cell[c] = text; e.Ink[c] = ink; e.Key[c] = key; }

        // ---------------------------------------------------------------- Sorting by the column headers
        // First click: that column, highest first (names A to Z). Second click: the other way round. Third click: as before.
        // -1 = the page's own order, -2 = product name, 0.. = column. Each page remembers its own.
        private readonly int[] sortCol = { -1, -1, -1, -1, -1, -1 };
        private readonly bool[] sortUp = new bool[6];
        private readonly Dictionary<int, int> lastPos = new Dictionary<int, int>();

        private void SortBy(int c)
        {
            if (page == 0) return;
            Click();
            bool name = c == -2;
            if (sortCol[page] != c) { sortCol[page] = c; sortUp[page] = name; }
            else if (sortUp[page] == name) sortUp[page] = !name;
            else sortCol[page] = -1;
            lastPos.Clear();
            scroll.StopMovement(); content.anchoredPosition = Vector2.zero;
            Refresh();
        }

        private bool Editing() { foreach (Line l in lines) if (l.Input != null && l.Input.isFocused) return true; return false; }

        private void Order()
        {
            // While a reserve or a price is being changed the rows stay where they are
            if ((Time.unscaledTime < holdUntil || Editing()) && lastPos.Count > 0)
            {
                var keep = new List<Entry>(entries);
                keep.Sort((a, b) => Pos(a, keep).CompareTo(Pos(b, keep)));
                entries.Clear(); entries.AddRange(keep);
            }
            else if (sortCol[page] != -1)
            {
                int c = sortCol[page]; bool up = sortUp[page];
                var start = new Dictionary<Entry, int>();
                foreach (Entry e in entries) start[e] = start.Count;
                entries.Sort((a, b) =>
                {
                    int r = c == -2 ? string.Compare(a.Name ?? "", b.Name ?? "", StringComparison.CurrentCultureIgnoreCase) : a.Key[c].CompareTo(b.Key[c]);
                    if (!up) r = -r;
                    return r != 0 ? r : start[a].CompareTo(start[b]);
                });
            }
            lastPos.Clear();
            foreach (Entry e in entries) lastPos[e.Id] = lastPos.Count;
        }

        private int Pos(Entry e, List<Entry> all) { return lastPos.TryGetValue(e.Id, out int n) ? n : 100000 + all.IndexOf(e); }

        private string Marked(string title, int c) { return sortCol[page] == c ? title + (sortUp[page] ? " ↑" : " ↓") : title; }

        private void Clickable(TMP_Text t, int c)
        {
            t.raycastTarget = true;
            Button b = t.gameObject.GetComponent<Button>() ?? t.gameObject.AddComponent<Button>();
            b.transition = Selectable.Transition.None; b.targetGraphic = t;
            b.navigation = new Navigation { mode = Navigation.Mode.None };
            b.onClick.RemoveAllListeners();
            b.onClick.AddListener(delegate { SortBy(c); });
        }

        private void Say(string text) { notice = text; noticeUntil = Time.unscaledTime + 12f; next = 0f; }

        private void Refresh()
        {
            if (page == 0) return;
            entries.Clear();
            ShopOsBootstrap os = space.Os;
            Unsold.Look(Watch);
            if (Stock.Collect(os != null ? os.Deliveries : null, os != null ? os.Cart : null))
            {
                if (page == 1) Reorder(); else if (page == 2) Prices(); else if (page == 4) HistoryPage(); else if (page == 5) Customers(); else LostSales();
                Order();
                Columns();
            }
            Mark();
            if (notice.Length > 0 && Time.unscaledTime < noticeUntil) info.text = notice; else notice = "";
            empty.gameObject.SetActive(entries.Count == 0);
            empty.text = page == 4 ? T("Noch kein Verlauf. Gezählt wird ab heute, jede Minute.", "No history yet. Counting starts today, every minute.") : page == 3 ? T("Noch keine verlorenen Verkäufe gezählt.", "No lost sales counted yet.") : T("Noch keine Artikel mit Regalplatz.", "No products with a shelf place yet.");
            content.sizeDelta = new Vector2(0f, entries.Count * RowH);
            if (shown != entries.Count) { shown = entries.Count; first = -1; }
            Bar();
            Show(true);
        }

        private Entry New(PartDefinition p)
        {
            var e = new Entry { Id = p.partId, P = p, Name = CommerceText.Product(p), Sub = p.brand ?? "" };
            entries.Add(e);
            return e;
        }

        private void Reorder()
        {
            var list = new List<Row>();
            foreach (Row r in Stock.Rows.Values) if (Stock.Orderable(r)) list.Add(r);
            list.Sort((a, b) => { int c = b.Order.CompareTo(a.Order); if (c == 0) c = b.Week.CompareTo(a.Week); return c != 0 ? c : string.Compare(CommerceText.Product(a.P), CommerceText.Product(b.P), StringComparison.CurrentCulture); });
            // A row must not jump away while its reserve is being changed
            if (order != null && Time.unscaledTime < holdUntil) list.Sort((a, b) => Place(a).CompareTo(Place(b)));
            else { order = new Dictionary<int, int>(); foreach (Row r in list) order[r.P.partId] = order.Count; }
            int cartons = 0; long cost = 0;
            foreach (Row r in list)
            {
                Entry e = New(r.P);
                Set(e, 0, r.Week.ToString(Loc.Culture), r.Week > 0 ? ShopPage.Text : ShopPage.Muted, r.Week);
                Set(e, 1, r.Shelf + " / " + r.Cap, r.Shelf == 0 ? ShopPage.Bad : ShopPage.Text, r.Cap > 0 ? (double)r.Shelf / r.Cap : 0);
                Set(e, 2, r.Units == 0 ? "0" : r.Units + " (" + r.Cartons + " " + T("Kart.", "ctn") + ")", r.Units > 0 ? ShopPage.Text : ShopPage.Muted, r.Units);
                Set(e, 3, r.Incoming == 0 ? "-" : r.Incoming.ToString(Loc.Culture), r.Incoming > 0 ? ShopPage.Text : ShopPage.Muted, r.Incoming);
                Set(e, 4, r.Reserve.ToString(Loc.Culture), ShopPage.Text, r.Reserve);
                Set(e, 5, r.Order > 0 ? r.Order + " " + T("Kart.", "ctn") + (r.InCart > 0 ? " +" + r.InCart : "") : r.InCart > 0 ? T("im Korb: ", "in cart: ") + r.InCart : "-", r.Order > 0 ? ShopPage.Warn : ShopPage.Muted, r.Order * 1000 + r.InCart);
                cartons += r.Order; cost += r.Order * Stock.Shop.SupplierBoxCostCents(r.P);
            }
            int unwanted = 0;
            foreach (Row r in Stock.Rows.Values) if (r.Unwanted && r.Cap > 0) unwanted++;
            info.text = T("Fehlen: ", "Missing: ") + cartons + " " + T("Kartons, etwa ", "cartons, about ") + CommerceText.Money(cost)
                + (unwanted > 0 ? T(" (", " (") + unwanted + T(" Artikel aus den Vorschlägen genommen, die bleiben weg)", " products taken out of the suggestions stay out)") : "")
                + "\n" + T("Freie Lagerfächer: ", "Free storage bays: ") + Stock.FreeBays + " / " + Stock.Bays + (Stock.Waiting + Stock.Coming > 0 ? T(", davon verplant: ", ", already spoken for: ") + (Stock.Waiting + Stock.Coming) : "");
            Caption(main, T("In den Warenkorb", "Add to cart"));
            main.interactable = cartons > 0 && !busy;
        }

        private Dictionary<int, int> order;
        private float holdUntil;

        private int Place(Row r) { return order.TryGetValue(r.P.partId, out int n) ? n : int.MaxValue; }

        private readonly List<int> groups = new List<int>();

        private void Prices()
        {
            var list = new List<PartDefinition>();
            groups.Clear();
            foreach (PartDefinition p in Stock.Shop.Parts.Parts)
            {
                // Everything with a licence that already has a place, stock or a price
                if (p == null || p.basePrice <= 0 || !Stock.Sold(p) || (!Stock.Rows.ContainsKey(p.partId) && !Stock.Shop.HasCustomPrice(p.partId))) continue;
                if (!groups.Contains((int)p.Category)) groups.Add((int)p.Category);
                if (group < 0 || (int)p.Category == group) list.Add(p);
            }
            groups.Sort();
            if (group >= 0 && !groups.Contains(group)) group = -1;
            list.Sort((a, b) => { int c = a.Category.CompareTo(b.Category); if (c == 0) c = a.basePrice.CompareTo(b.basePrice); return c != 0 ? c : a.partId.CompareTo(b.partId); });
            int change = 0, capped = 0;
            foreach (PartDefinition p in list)
            {
                Entry e = New(p);
                e.Sub = Loc.CategoryPlural(p.Category);
                e.Price = Stock.Shop.SellPriceCents(p);
                int cost = Stock.Shop.WholesaleCents(p);
                Set(e, 0, CommerceText.Money(cost), ShopPage.Text, cost);
                Set(e, 1, CommerceText.Money(p.basePrice), ShopPage.Text, p.basePrice);
                e.Key[2] = e.Price;
                bool blocked = Days(e, p, e.Price);
                float off = e.Price > 0 ? (e.Price * 100f / p.basePrice) - 100f : 0f;
                Set(e, 3, e.Price > 0 ? (off >= 0f ? "+" : "−") + Mathf.RoundToInt(Mathf.Abs(off)) + " %" : "-", blocked ? ShopPage.Bad : off > 30f ? ShopPage.Warn : ShopPage.Text, e.Price > 0 ? off : -1e9);
                Set(e, 4, e.Price > 0 ? (e.Price < cost ? "−" : "") + CommerceText.Money(Math.Abs(e.Price - cost)) : "-", e.Price > 0 && e.Price < cost ? ShopPage.Bad : ShopPage.Text, e.Price > 0 ? e.Price - cost : -1e12);
                Row r; int week = Stock.Rows.TryGetValue(p.partId, out r) ? r.Week : 0;
                Set(e, 5, week.ToString(Loc.Culture), week > 0 ? ShopPage.Text : ShopPage.Muted, week);
                int want = Want(p);
                if (want != Stock.Market(p, Store.Percent)) capped++;
                if (e.Price != want) change++;
            }
            info.text = (change == 0 ? T("Alle Preise stehen schon so.", "All prices are already set like this.") : change + " " + T("von ", "of ") + list.Count + " " + T("Preisen würden sich ändern.", "prices would change."))
                + (capped > 0 ? T(" Am längsten Unverkauftes bekommt höchstens den Marktpreis.", " Products unsold the longest get at most the market price.") : "");
            Caption(main, T("Preise setzen (", "Set prices (") + change + ")");
            Caption(second, T("Rückgängig", "Undo"));
            main.interactable = change > 0 && !busy; second.interactable = !busy;
        }

        // Game update of 16.12.2026: how many shoppers come a day (CareerBalance.RetailVisitors, CustomerSpawner.PlannedVisitorBudget):
        // starter + (reputation level - 1) / 3 + expansion / 2 + depth + range / 20 + decor / 12 (+ cashier from level 22), times
        // 1.15 for every further player with a till of their own, at least 8, scaled to the opening hours. "Range" counts only
        // products with a price set by the player (ShopProgress.RetailRangeSize, HasCustomPrice), "decor" each kind of
        // decoration once, never the seasonal ones (ShopGoals.Facts, shelf ids 901 to 964).
        private void Customers()
        {
            ShopProgress shop = Stock.Shop;
            CustomerSpawner spawner = PcStore.SceneLookup.First<CustomerSpawner>();
            StoreCareer career = StoreCareer.Instance;
            int starter = shop.Ladder != null ? shop.Ladder.starterVisitors : 16;
            int level = shop.StoreReputationLevel, steps = Math.Max(0, level - 1);
            int expansion = shop.RetailExpansionLevel, depth = shop.DepthExpansionLevel;
            int range = shop.RetailRangeSize();
            int decor = 0;
            ShopGoals goals = career != null ? career.Goals : null;
            if (goals != null && goals.IsReady) decor = (int)goals.Facts().Decor;
            bool cashier = career != null && spawner != null && career.CashierOnTill(spawner.Runner);
            int tills = 0, players = 0;
            foreach (CheckoutStation c in CheckoutStation.AllStations()) if (c != null && c.IsDocumentReady && !c.IsTechSupport && (spawner == null || c.Runner == spawner.Runner)) tills++;
            if (shop.Runner != null) foreach (var p in shop.Runner.ActivePlayers) players++;
            int extra = Math.Min(Math.Max(0, players - 1), Math.Max(0, tills - 1));

            int fromLevel = steps / 3, nextLevel = 3 * (fromLevel + 1) + 1;
            Row(1, T("Grundwert", "Base"), T("So viele kommen in jeden Laden.", "This many come to every shop."), "", starter, "-", ShopPage.Muted);
            Row(2, T("Ladenruf", "Reputation"), T("Alle 3 Stufen ein Kunde mehr.", "One more customer every 3 levels."),
                T("Stufe ", "Level ") + level, fromLevel, T("ab Stufe ", "from level ") + nextLevel, ShopPage.Text);
            Row(3, T("Ladenausbau", "Shop expansion"), T("Jede zweite Erweiterung der Fläche und jede Erweiterung der Tiefe.", "Every second floor expansion and every depth expansion."),
                T("Fläche ", "Floor ") + expansion + T(", Tiefe ", ", depth ") + depth, expansion / 2 + depth,
                expansion % 2 == 1 ? T("mit der nächsten Flächen-Erweiterung", "with the next floor expansion") : T("mit der nächsten Tiefen-Erweiterung", "with the next depth expansion"), ShopPage.Text);
            int needRange = 20 - range % 20;
            Row(4, T("Sortiment", "Range"), T("Je 20 Produkte ein Kunde. Es zählen nur Produkte, denen du einen Preis gegeben hast.", "One customer per 20 products. Only products you gave a price count."),
                range + T(" Produkte", " products"), range / 20, T("noch ", "") + needRange + T(" Produkte mit Preis", " more products with a price"), ShopPage.Warn);
            int needDecor = 12 - decor % 12;
            Row(5, T("Deko", "Decoration"), T("Je 12 verschiedene Deko-Arten ein Kunde. Jede Art zählt einmal, Weihnachtsdeko nie.", "One customer per 12 different kinds of decoration. Each kind counts once, Christmas decoration never."),
                decor + T(" Arten", " kinds"), decor / 12, T("noch ", "") + needDecor + T(" neue Deko-Arten", " more new kinds"), ShopPage.Warn);
            int fromCashier = cashier ? Math.Max(0, steps - 20) / 4 : 0;
            // (level - 21) / 4: the first one at level 25, then every 4 levels
            Row(6, T("Kassierer", "Cashier"), T("Mit Kassierer an der Kasse ab Ladenruf 25 alle 4 Stufen einer mehr.", "With a cashier on the till, from reputation 25 one more every 4 levels."),
                cashier ? T("an der Kasse", "on the till") : T("keiner", "none"), fromCashier,
                (!cashier ? T("Kassierer an die Kasse, ", "cashier on the till, ") : "") + T("ab Stufe ", "from level ") + (21 + 4 * (fromCashier + 1)), ShopPage.Text);
            int sum = starter + fromLevel + expansion / 2 + depth + range / 20 + decor / 12 + fromCashier;
            int total = Math.Max(8, (int)Math.Round(sum * (1.0 + 0.15 * extra), MidpointRounding.AwayFromZero));
            Row(7, T("Mitspieler", "Co-op"), T("Je weiterem Spieler mit eigener Kasse 15 % mehr.", "15 % more for every further player with a till of their own."),
                players + T(" Spieler, ", " players, ") + tills + T(" Kassen", " tills"), total - sum, players > tills ? T("noch eine Kasse aufstellen", "set up another till") : "-", ShopPage.Text);
            int planned = spawner != null ? spawner.PlannedVisitorBudget : total;
            int together = spawner != null ? spawner.RetailConcurrentLimit : 0;
            info.text = T("Etwa ", "About ") + planned + T(" Kunden heute (", " customers today (") + total + T(" bei 7 Stunden Öffnung)", " for 7 opening hours)")
                + (together > 0 ? T(", höchstens ", ", at most ") + together + T(" gleichzeitig im Laden.", " in the shop at once.") : ".")
                + "\n" + T("Am schnellsten mehr Kunden: ", "Quickest way to more customers: ")
                + (needRange * 12 <= needDecor * 20 ? needRange + T(" Produkte mit Preis ins Sortiment", " products with a price") : needDecor + T(" neue Deko-Arten", " new kinds of decoration"));
        }

        private void Row(int id, string name, string sub, string now, int count, string next, Color nextInk)
        {
            var e = new Entry { Id = id, Name = name, Sub = sub };
            Set(e, 0, now.Length > 0 ? now : "-", ShopPage.Muted, id);
            Set(e, 1, (count > 0 ? "+" : "") + count.ToString(Loc.Culture), count > 0 ? ShopPage.Text : ShopPage.Muted, count);
            Set(e, 2, next, nextInk, id);
            entries.Add(e);
        }

        private static string Reason(SaleMiss r)
        {
            switch (r)
            {
                case SaleMiss.NoStock: return T("nicht da", "not in stock");
                case SaleMiss.Unpriced: return T("kein Preis", "no price");
                case SaleMiss.TooDear: return T("zu teuer", "too expensive");
                case SaleMiss.Inaccessible: return T("Regal nicht erreichbar", "shelf out of reach");
                case SaleMiss.Queue: return T("Schlange zu lang", "queue too long");
                case SaleMiss.Budget: return T("Geld reichte nicht", "not enough money");
                default: return T("wollte etwas Besseres", "wanted something better");
            }
        }

        private void LostSales()
        {
            int day = Store.Day, all = 0, now = 0;
            var sum = new Dictionary<string, int[]>();
            foreach (KeyValuePair<string, int> l in Store.Lost)
            {
                int cut = l.Key.IndexOf(' '), d = int.Parse(l.Key.Substring(0, cut));
                if (d <= day - 7 || d > day) continue;
                string key = l.Key.Substring(cut + 1);
                if (!sum.TryGetValue(key, out int[] n)) sum[key] = n = new int[2];
                n[1] += l.Value; all += l.Value;
                if (d == day) { n[0] += l.Value; now += l.Value; }
            }
            var list = new List<KeyValuePair<string, int[]>>(sum);
            list.Sort((a, b) => { int c = b.Value[1].CompareTo(a.Value[1]); return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key); });
            foreach (KeyValuePair<string, int[]> l in list)
            {
                string[] f = l.Key.Split(' ');
                var reason = (SaleMiss)int.Parse(f[0]); var kind = (PartCategory)int.Parse(f[1]);
                PartDefinition p = Stock.Shop.Parts.GetOrNull(int.Parse(f[2]));
                string groupName = kind == PartCategory.None ? T("Kasse", "Checkout") : Loc.CategoryPlural(kind);
                var e = new Entry { Id = entries.Count + 1, P = p };
                // Only a price or a shelf belongs to one product. For the rest the customer looked for a kind of product, and this is the one they had in mind.
                bool exact = reason == SaleMiss.TooDear || reason == SaleMiss.Unpriced || reason == SaleMiss.Inaccessible;
                e.Name = p == null ? groupName : CommerceText.Product(p);
                e.Sub = p == null ? "" : exact ? groupName : groupName + ", " + T("in dieser Preisklasse gesucht", "looked for in this price class");
                Set(e, 0, Reason(reason), ShopPage.Text, (int)reason);
                Set(e, 1, l.Value[0].ToString(Loc.Culture), l.Value[0] > 0 ? ShopPage.Text : ShopPage.Muted, l.Value[0]);
                Set(e, 2, l.Value[1].ToString(Loc.Culture), ShopPage.Text, l.Value[1]);
                int price = p != null ? Stock.Shop.SellPriceCents(p) : 0;
                Set(e, 3, price > 0 && p.basePrice > 0 ? CommerceText.Money(price) + " (" + (price >= p.basePrice ? "+" : "−") + Mathf.RoundToInt(Mathf.Abs(price * 100f / p.basePrice - 100f)) + " %)" : "-", ShopPage.Muted, price);
                Row r = null; bool has = p != null && Stock.Rows.TryGetValue(p.partId, out r);
                Set(e, 4, has ? r.Shelf.ToString(Loc.Culture) : "-", has && r.Shelf == 0 ? ShopPage.Bad : ShopPage.Muted, has ? r.Shelf : -1);
                Set(e, 5, has ? r.Units.ToString(Loc.Culture) : "-", ShopPage.Muted, has ? r.Units : -1);
                entries.Add(e);
            }
            info.text = T("Heute ", "Today ") + now + ", " + T("in 7 Tagen ", "in 7 days ") + all + ". " + T("Gezählt wird, seit die Mod läuft.", "Counted since the mod is running.");
        }

        // Every product on a sales shelf: since when, how much it sold, and the rule from the wish on Nexus 19 (after 7 days on the
        // shelf: under "slow" sales in 7 days a slow seller, from "fast" a best seller)
        private void HistoryPage()
        {
            int day = Store.Day, slowN = Plugin.slow.Value, fastN = Plugin.fast.Value, slowCount = 0, fastCount = 0;
            foreach (KeyValuePair<int, int> f in History.First)
            {
                PartDefinition p = Stock.Shop.Parts.GetOrNull(f.Key);
                if (p == null || !Stock.Rows.TryGetValue(p.partId, out Row r) || r.Cap <= 0) continue;
                Entry e = New(p);
                e.Sub = Loc.CategoryPlural(p.Category);
                int since = f.Value, days = Math.Max(1, day - since + 1);
                bool earlier = History.Earlier.Contains(f.Key);
                // Already on the shelf when counting began: the game's own seven days are there from the start, so it is judged at once
                if (earlier) days = Math.Max(days, 7);
                Set(e, 0, (earlier ? "≤ " : "") + T("Tag ", "Day ") + since + " (" + days + ")", ShopPage.Muted, -since);
                int today = History.Units(p.partId, day, day), week = History.Units(p.partId, day - 6, day), month = History.Units(p.partId, day - 29, day);
                Set(e, 1, today.ToString(Loc.Culture), today > 0 ? ShopPage.Text : ShopPage.Muted, today);
                Set(e, 2, week.ToString(Loc.Culture), week > 0 ? ShopPage.Text : ShopPage.Muted, week);
                Set(e, 3, month.ToString(Loc.Culture), month > 0 ? ShopPage.Text : ShopPage.Muted, month);
                // Per day over the counted days on the shelf, at most the last 30
                int counted = Math.Min(days, 30);
                float per = (float)History.Units(p.partId, day - counted + 1, day) / counted;
                Set(e, 4, per.ToString(per < 10f ? "0.0" : "0", Loc.Culture), ShopPage.Text, per);
                string rate; Color ink; double key;
                if (days < 7) { rate = T("neu, noch ", "new, ") + (7 - days) + T(" Tage", " days to go"); ink = ShopPage.Muted; key = 1; }
                else if (week < slowN) { rate = T("Ladenhüter", "Slow seller"); ink = ShopPage.Bad; key = 0; slowCount++; }
                else if (week >= fastN) { rate = T("Renner", "Best seller"); ink = ShopPage.Good; key = 3; fastCount++; }
                else { rate = T("läuft", "sells"); ink = ShopPage.Text; key = 2; }
                Set(e, 5, rate, ink, key);
                Days(e, p, Stock.Shop.SellPriceCents(p));
            }
            // Slow sellers first, then by sales in 7 days
            entries.Sort((a, b) => { int c = a.Key[5].CompareTo(b.Key[5]); if (c == 0) c = a.Key[2].CompareTo(b.Key[2]); return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture); });
            info.text = T("Ladenhüter: ", "Slow sellers: ") + slowCount + ", " + T("Renner: ", "best sellers: ") + fastCount + ". " + T("Gezählt wird, seit diese Version läuft. „≤“: stand schon vorher im Regal.", "Counted since this version runs. \"≤\": was on the shelf before that.");
        }

        private static void Caption(Button b, string text) { TMP_Text t = b.GetComponentInChildren<TMP_Text>(true); if (t != null && t.text != text) t.text = text; }

        private void Click() { if (space.Os != null) space.Os.PlayClick(); }

        private void Step(Line l, int d)
        {
            if (l.Shown == null || l.Shown.P == null) return;
            Click();
            holdUntil = Time.unscaledTime + 6f;
            Store.SetReserve(l.Shown.P.partId, Store.ReserveOf(l.Shown.P.partId) + d);
            Refresh();
        }

        private void StepAll(int d)
        {
            Click();
            if (page == 1) Store.SetAll(Store.Reserve + d); else Store.SetPercent(Store.Percent + d);
            Refresh();
        }

        private void StepGroup(int d)
        {
            Click();
            int i = group < 0 ? 0 : groups.IndexOf(group) + 1;
            i = (i + d + groups.Count + 1) % (groups.Count + 1);
            group = i == 0 ? -1 : groups[i - 1];
            scroll.StopMovement(); content.anchoredPosition = Vector2.zero;
            Refresh();
        }

        private void Typed(Line l)
        {
            if (page != 2 || l.Shown == null || l.Shown.P == null || !Stock.Ready) return;
            PartDefinition p = l.Shown.P;
            int old = Stock.Shop.SellPriceCents(p);
            if (!MoneyFormat.TryParseDollars(l.Input.text, out int cents) || cents == old) { next = 0f; return; }
            if (!Stock.Shop.ValidateSetPrice(p.partId, cents, out string why)) { Say(Loc.ResolvePriceMessage(why)); return; }
            undo = new Dictionary<int, int>(); if (old > 0) undo[p.partId] = old; else undo = null;
            Stock.Shop.RequestSetPrice(p.partId, cents);
            GameSound();
            Say(CommerceText.Product(p) + ": " + CommerceText.Money(cents));
        }

        private static void GameSound() { try { GameFeedbackAudio.ConfirmPrice(); } catch (Exception) { } }

        private void Main()
        {
            if (busy || !Stock.Ready) return;
            Click();
            if (page == 1) Cart(); else if (page == 2) StartCoroutine(SetPrices());
        }

        private void Cart()
        {
            ShopOsBootstrap os = space.Os;
            if (os == null || !os.Ready || os.OrderPending) { Say(T("Der Stock Store ist gerade nicht bereit.", "The Stock Store is not ready right now.")); return; }
            if (Plugin.needPlanner.Value && !Stock.Shop.IsUnlocked(301)) { Say(T("Dafür brauchst du das Upgrade Lagerplaner.", "This needs the stock planner upgrade.")); return; }
            Stock.Collect(os.Deliveries, os.Cart);
            ShopProgress shop = Stock.Shop;
            long money = shop.FreeBuildActive ? long.MaxValue : Math.Max(0L, Math.Min(shop.CashCents, shop.AvailableCashCents) - os.Cart.SubtotalCents(os.Deliveries.SupplierPrice) - os.Deliveries.FeeForCartons(os.Cart.TotalCartons));
            int added = Stock.ToCart(os.Cart, out int open, out bool full, money, os.CartCap, os.Deliveries);
            string rest = open > 0 ? " " + T("Offen: ", "Left: ") + open + " " + (full ? T("Kartons, dafür fehlen Lagerfächer, Geld oder Platz im Warenkorb.", "cartons, not enough storage bays, money or room in the cart.") : T("Kartons, der Warenkorb ist voll oder das Geld reicht nicht. Nach dem Kauf noch einmal drücken.", "cartons, the cart is full or the money is not enough. Press again after buying.")) : "";
            if (added == 0) { Say((open > 0 ? T("Nichts hinzugefügt.", "Nothing added.") : T("Es fehlt nichts.", "Nothing is missing.")) + rest); Refresh(); return; }
            Say(T("Im Warenkorb: ", "In the cart: ") + added + " " + T("Kartons.", "cartons.") + rest);
            StoreSiteController site = space.AppComponent<StoreSiteController>("Stock Store");
            if (site == null) return;
            space.OpenApp("Stock Store");
            site.OpenCart();
        }

        private IEnumerator SetPrices()
        {
            busy = true;
            var old = new Dictionary<int, int>();
            var list = new List<PartDefinition>();
            foreach (Entry e in entries) if (e.P != null) list.Add(e.P);
            int n = 0;
            foreach (PartDefinition p in list)
            {
                if (!Stock.Ready) break;
                int now = Stock.Shop.SellPriceCents(p), want = Want(p);
                if (now == want || !Stock.Shop.ValidateSetPrice(p.partId, want, out _)) continue;
                if (now > 0) old[p.partId] = now;
                Stock.Shop.RequestSetPrice(p.partId, want);
                if (++n % 8 == 0) yield return null;
            }
            undo = old.Count > 0 ? old : null;
            busy = false;
            GameSound();
            Say(n + " " + T("Preise gesetzt.", "prices set."));
        }

        private void Undo()
        {
            if (undo == null || busy || !Stock.Ready) return;
            Click();
            StartCoroutine(Back());
        }

        private IEnumerator Back()
        {
            busy = true;
            int n = 0;
            foreach (KeyValuePair<int, int> o in new Dictionary<int, int>(undo))
            {
                if (!Stock.Ready) break;
                Stock.Shop.RequestSetPrice(o.Key, o.Value);
                if (++n % 8 == 0) yield return null;
            }
            undo = null; busy = false;
            Say(n + " " + T("Preise wiederhergestellt.", "prices restored."));
        }

        private void OnDisable() { busy = false; }
    }
}
