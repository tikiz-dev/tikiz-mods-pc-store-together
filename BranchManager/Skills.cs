using System;
using System.Reflection;
using HarmonyLib;
using PcStore;
using PcStore.Player;
using PcStore.Shop;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // Game 1.6.0: cashiers and stock assistants earn experience, one skill point per level, one training course a day, and can have a name.
    // The branch manager learns the same way, on a page that looks like the game's own. Kept in the small file next to the save.
    public sealed partial class Plugin
    {
        private const int SkillBench = 0, Walking = 1, SkillOffice = 2, Carrying = 3, SkillCount = 4, TopLevel = 10;
        private static readonly int[] Ranks = { 3, 2, 2, 2 };
        // Rank 0 is a new hire. Rank 1 (carrying: 2) is how the branch manager has always worked.
        private static readonly float[] BenchTime = { 1.4f, 1f, 0.8f, 0.6f };
        private static readonly float[] WalkSpeeds = { 1.5f, 1.9f, 2.3f };
        private static readonly float[] OfficeTimes = { 5f, 3f, 1.5f };
        private static readonly int[] HandParts = { 3, 6, 9 };
        private static readonly int[] TrolleyLoads = { 0, 3, 5 };
        private static readonly int[] Steps10 = { 40, 70, 110, 160, 230, 330, 460, 620, 820 };
        private static readonly int[] Veteran = { 1, 1, 1, 2 };
        // The game counts 0 to 3 for its own people, this is one it does not know
        private const int PageOfManager = 8;

        private readonly int[] ranksHad = new int[SkillCount];
        private int xp, courseDay;
        private string given = "";

        private int BenchRank { get { return ranksHad[SkillBench]; } }
        private float WalkSpeed { get { return WalkSpeeds[ranksHad[Walking]]; } }
        private float OfficeSeconds { get { return OfficeTimes[ranksHad[SkillOffice]]; } }
        private int MostParts { get { return HandParts[ranksHad[Carrying]]; } }
        private int TrolleyMost { get { return TrolleyLoads[ranksHad[Carrying]]; } }

        private static int XpFor(int level) { int n = 0; for (int i = 0; i < level - 1 && i < Steps10.Length; i++) n += Steps10[i]; return n; }

        private int Level { get { int l = 1; while (l < TopLevel && xp >= XpFor(l + 1)) l++; return l; } }

        private int Spent { get { int n = 0; foreach (int r in ranksHad) n += r; return n; } }

        private int Points { get { return Math.Max(0, Level - 1 - Spent); } }

        private string TitleNow { get { return given.Length > 0 ? given + " · " + T("Filialleitung", "Branch manager") : T("Filialleitung", "Branch manager"); } }

        private void ResetSkills() { Array.Clear(ranksHad, 0, SkillCount); xp = courseDay = 0; given = ""; ApplySkills(); }

        // Somebody hired before there were skills keeps working at the old pace, like the game does it with its own people
        private void MakeVeteran() { Array.Copy(Veteran, ranksHad, SkillCount); xp = XpFor(Spent + 1); ApplySkills(); }

        private string SkillLines() { return "skills " + xp + "/" + courseDay + "/" + string.Join("/", ranksHad) + "\n" + (given.Length > 0 ? "name " + given + "\n" : ""); }

        private bool ReadSkills(string value)
        {
            string[] f = value.Split('/');
            if (f.Length != 2 + SkillCount) return false;
            var n = new int[f.Length];
            for (int i = 0; i < f.Length; i++) if (!int.TryParse(f[i], out n[i]) || n[i] < 0) return false;
            xp = Math.Min(n[0], XpFor(TopLevel)); courseDay = n[1];
            for (int i = 0; i < SkillCount; i++) ranksHad[i] = Math.Min(n[i + 2], Ranks[i]);
            if (Spent > Level - 1) Array.Clear(ranksHad, 0, SkillCount);
            ApplySkills();
            return true;
        }

        private void ApplySkills()
        {
            Tikiz.BenchAutopilot.Plugin.HandTime = BenchTime[ranksHad[SkillBench]];
            if (agent != null) agent.speed = WalkSpeed;
        }

        private void Learned(int n)
        {
            if (n <= 0 || xp >= XpFor(TopLevel)) return;
            int before = Level;
            xp = Math.Min(xp + n, XpFor(TopLevel));
            if (Level == before) return;
            version++;
            L.LogInfo("Level " + Level);
            try { if (StoreCareerHud.Instance != null && HudAnnounce != null) HudAnnounce.Invoke(StoreCareerHud.Instance, new object[] { StaffSkillText.F("staff.toast.head", given.Length > 0 ? given : T("Filialleitung", "Branch manager"), Level), StaffSkillText.T("staff.toast.line"), new Color(0.55f, 0.85f, 0.6f) }); }
            catch (Exception e) { L.LogWarning("Notice: " + e.Message); }
        }

        // Carrying more at once needs the first rank of walking, like the trolley of the stock assistants needs fast hands
        private string LearnIssue(int skill)
        {
            if (ranksHad[skill] >= Ranks[skill]) return StaffSkillText.T("staff.skill.learned");
            if (skill == Carrying && ranksHad[Walking] < 1) return StaffSkillText.F("staff.skill.needs", SkillName(Walking), 1);
            return Points < 1 ? StaffSkillText.T("staff.skill.noPoint") : null;
        }

        private void Learn(int skill)
        {
            if (!Ready || !hired || !Career.Cashier.LocalCanManage || LearnIssue(skill) != null) return;
            ranksHad[skill]++; version++;
            ApplySkills();
            L.LogInfo("Learned: skill " + skill + " rank " + ranksHad[skill]);
        }

        private long CourseCents { get { return StaffSkills.CourseCents[Math.Min(Level, StaffSkills.CourseCents.Length) - 1]; } }

        private string CourseIssue()
        {
            if (Level >= TopLevel) return "staff.course.top";
            if (courseDay == Career.Clock.Day) return "staff.course.tomorrow";
            return Shop.AvailableCashCents < CourseCents ? "staff.course.cash" : null;
        }

        private void Course()
        {
            if (!Ready || !hired || !Career.Cashier.LocalCanManage || CourseIssue() != null) return;
            long cents = CourseCents;
            if (!Shop.MasterDebit(cents, "staff_training")) return;
            Shop.MasterRecordPurchase(StoreExpense.Other, cents);
            courseDay = Career.Clock.Day;
            Learned(XpFor(Level + 1) - xp);
        }

        private static string SkillName(int skill)
        {
            return skill == SkillBench ? T("Schraubprofi", "Workbench pro") : skill == Walking ? StaffSkillText.T("staff.assistant.1") : skill == SkillOffice ? T("Schnell am PC", "Quick at the computer") : T("Packt mehr", "Carries more");
        }

        private static string SkillAbout(int skill)
        {
            return skill == SkillBench ? T("Schraubt und wechselt Teile an der Werkbank schneller.", "Turns screws and swaps parts at the workbench sooner.")
                : skill == Walking ? T("Ist schneller im ganzen Laden unterwegs.", "Gets around the whole shop sooner.")
                : skill == SkillOffice ? T("Erledigt Aufträge, Ankäufe und Bestellungen am Computer schneller.", "Gets jobs, purchases and orders at the computer done sooner.")
                : T("Trägt mehr Teile auf einmal und nimmt den Wagen für Kartons.", "Carries more parts at once and takes the trolley for boxes.");
        }

        private static string SkillWorth(int skill, int r)
        {
            if (skill == SkillBench) return StaffSkillText.F("staff.rank.faster", StaffSkillText.Quicker(BenchTime, r));
            if (skill == Walking) return StaffSkillText.F("staff.rank.faster", StaffSkillText.More(WalkSpeeds, r));
            if (skill == SkillOffice) return StaffSkillText.F("staff.rank.faster", StaffSkillText.Quicker(OfficeTimes, r));
            return T("Bis zu ", "Up to ") + (HandParts[r] + 1) + T(" Teile, Wagen mit ", " parts, trolley with ") + TrolleyLoads[r] + T(" Kartons", " boxes");
        }

        // ---------------------------------------------------------------- The page
        private static readonly Type App = typeof(StoreManagementApp);
        private static readonly MethodInfo RowOf = AccessTools.Method(App, "Row"), LabelOf = AccessTools.Method(App, "Label"), ButtonOf = AccessTools.Method(App, "AppButton"), DoneOf = AccessTools.Method(App, "MarkDone"),
            TextHeightOf = AccessTools.Method(App, "TMP_TextHeight"), ButtonHeightOf = AccessTools.Method(App, "ActionHeight"), RefreshOf = AccessTools.Method(App, "Refresh"), CloseOf = AccessTools.Method(App, "CloseSkills");
        private static readonly FieldInfo SurfaceOf = AccessTools.Field(App, "surface"), MutedOf = AccessTools.Field(App, "muted"), InkOf = AccessTools.Field(App, "ink"), NameOf = AccessTools.Field(App, "staffName"), ContentOf = AccessTools.Field(App, "content"), CareerOf = AccessTools.Field(App, "career");
        private RectTransform xpFill;
        private TMP_Text xpText;
        private float xpWidth;
        private int xpShown = -1;

        private static bool SkillsPossible { get { return SkillsOf != null && RowOf != null && LabelOf != null && ButtonOf != null && DoneOf != null && TextHeightOf != null && ButtonHeightOf != null && RefreshOf != null && CloseOf != null && SurfaceOf != null && MutedOf != null && InkOf != null && NameOf != null && ContentOf != null; } }

        private void InitSkills(Harmony h)
        {
            if (!SkillsPossible) { L.LogWarning("Skills page not possible with this game version"); return; }
            try
            {
                h.Patch(AccessTools.Method(App, "SkillPage"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeSkillPage)));
                h.Patch(AccessTools.Method(App, "TickExperience"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterTick)));
            }
            catch (Exception e) { L.LogWarning("Skills page not possible: " + e.Message); }
        }

        private static bool OfManager(StoreManagementApp app) { return SkillsOf != null && SkillsOf.GetValue(app) is int of && of == PageOfManager; }

        private static bool BeforeSkillPage(StoreManagementApp __instance, float width)
        {
            if (!OfManager(__instance)) return true;
            if (I == null || !I.enabled || !Ready || !I.hired) return true;   // the game finds nobody and goes back to its employees
            try { I.SkillPage(__instance, width); return false; }
            catch (Exception e) { L.LogWarning("Skills page: " + e); return true; }
        }

        private static void AfterTick(StoreManagementApp __instance)
        {
            if (I == null || I.xpFill == null || I.xpText == null || !OfManager(__instance) || I.xpShown == I.xp) return;
            I.xpShown = I.xp;
            int level = I.Level, done = I.xp - XpFor(level), need = level < TopLevel ? Steps10[level - 1] : 0;
            I.xpFill.sizeDelta = new Vector2(need <= 0 ? I.xpWidth : I.xpWidth * done / need, 0f);
            I.xpText.text = need <= 0 ? StaffSkillText.T("staff.xp.top") : StaffSkillText.F("staff.xp", done, need);
        }

        private static RectTransform PageRow(StoreManagementApp a, string name, float height) { return (RectTransform)RowOf.Invoke(a, new object[] { name, height }); }

        private static TMP_Text PageText(StoreManagementApp a, RectTransform row, string name, string value, int size, float x, float y, float w, float h, bool bold = false, bool soft = false)
        {
            var t = (TMP_Text)LabelOf.Invoke(a, new object[] { row, name, value, size, x, y, w, h, bold });
            if (soft) t.color = (Color)MutedOf.GetValue(a);
            return t;
        }

        private static Button PageButton(StoreManagementApp a, Transform row, string name, string text, float x, float y, float w, Action click)
        {
            UnityAction act = delegate { click(); RefreshOf.Invoke(a, null); };
            var b = (Button)ButtonOf.Invoke(a, new object[] { row, text, x, y, w, act });
            b.name = name;
            return b;
        }

        private static float PageHeight(StoreManagementApp a, string text, float w, int size) { return (float)TextHeightOf.Invoke(a, new object[] { text, w, size, false }); }

        private static float PageButtonHeight(StoreManagementApp a, string text, float w) { return (float)ButtonHeightOf.Invoke(a, new object[] { text, w }); }

        // The button under "Start shift", placed like the game does it for its own people
        private void SkillsButton(StoreManagementApp a, Button shiftButton)
        {
            if (shiftButton == null || !hired || !SkillsPossible) return;
            var row = (RectTransform)shiftButton.transform.parent;
            var at = (RectTransform)shiftButton.transform;
            LayoutElement size = row.GetComponent<LayoutElement>();
            float w = at.sizeDelta.x, y = -at.anchoredPosition.y + at.sizeDelta.y + 12f;
            string text = Points > 0 ? StaffSkillText.F("staff.points", Points) : StaffSkillText.F("staff.open", Level);
            Button b = PageButton(a, row, "Branch manager skills", text, at.anchoredPosition.x, y, w, delegate
            {
                SkillsOf.SetValue(a, PageOfManager);
                ((RectTransform)ContentOf.GetValue(a)).anchoredPosition = Vector2.zero;
            });
            if (Points > 0) ShopPage.Face(b, ShopPage.Apricot);
            if (size != null) size.minHeight = size.preferredHeight = Mathf.Max(size.preferredHeight, y + PageButtonHeight(a, text, w) + 24f);
        }

        private void SkillPage(StoreManagementApp a, float width)
        {
            bool narrow = width < 900f, manage = Career.Cashier.LocalCanManage;
            int level = Level, points = Points;
            // Back, and the name
            float nameW = Mathf.Min(360f, width), nameX = width - nameW;
            bool two = nameX < 336f;
            RectTransform nav = PageRow(a, "Skills navigation", two ? 104f : 48f);
            nav.GetComponent<Image>().color = Color.clear;
            Button back = CommerceWorkspace.ActionButton(nav, StaffSkillText.T("staff.back"), 0f, 0f, Mathf.Min(width, 320f), delegate { CloseOf.Invoke(a, null); });
            back.name = "Back to employees";
            ShopPage.Style(back, ShopOs.Tone.Quiet);
            ShopPage.Shrink(back.GetComponentInChildren<TMP_Text>());
            NameField(a, nav, two ? 0f : nameX, two ? 56f : 0f, nameW, manage);

            // Level, experience, course
            float x = 24f, courseW = narrow ? width - 48f : 328f, w = narrow ? width - 48f : width - x - courseW - 48f;
            string about = T("Neue fangen langsam an. Jede erledigte Arbeit bringt Erfahrung, jede Stufe einen Fähigkeitspunkt.", "New hires start slow. Every piece of work done brings experience, and every level a skill point.");
            float aboutH = PageHeight(a, about, w, 20);
            string issue = CourseIssue(), buy = issue == null ? StaffSkillText.F("staff.course.buy", Money(CourseCents)) : StaffSkillText.T(issue);
            string courseText = level >= TopLevel ? "" : StaffSkillText.F("staff.course.text", level + 1);
            float courseH = courseText.Length == 0 ? 0f : PageHeight(a, courseText, courseW, 18), left = 164f + aboutH + 20f, right = 34f + courseH + 8f + PageButtonHeight(a, buy, courseW), top = narrow ? left + 4f : 28f;
            RectTransform head = PageRow(a, "Skills of the branch manager", narrow ? top + right + 24f : Mathf.Max(left, top + right + 24f));
            ShopPage.Shrink(PageText(a, head, "Role", TitleNow, 32, x, 20f, w, 46f, true));
            PageText(a, head, "Level", StaffSkillText.F("staff.level", level), 22, x, 70f, w * 0.4f, 32f, true);
            string free = StaffSkillText.F("staff.points", points);
            Image chip = ShopPage.Chip(head, "Skill points", free, points > 0 ? ShopPage.Apricot : ShopPage.PaperWell, points > 0 ? ShopPage.OnApricot : ShopPage.Muted);
            float chipW = Mathf.Min(w * 0.6f, chip.GetComponentInChildren<TMP_Text>().GetPreferredValues(free).x + 28f);
            ShopPage.Place(chip.rectTransform, x + w - chipW, 68f, chipW, 34f);
            ShopPage.Shrink(chip.GetComponentInChildren<TMP_Text>());
            Image track = ShopPage.Panel(head, "Experience track", ShopPage.Raised, 6f);
            ShopPage.Place(track.rectTransform, x, 110f, w, 12f);
            xpFill = ShopPage.Panel(track.transform, "Experience", ShopPage.Good, 6f).rectTransform;
            xpFill.anchorMin = Vector2.zero; xpFill.anchorMax = new Vector2(0f, 1f); xpFill.pivot = new Vector2(0f, 0.5f); xpFill.anchoredPosition = Vector2.zero;
            xpWidth = w; xpShown = -1;
            xpText = PageText(a, head, "Experience figures", "", 18, x, 126f, w, 30f, false, true);
            AfterTick(a);
            PageText(a, head, "How they learn", about, 20, x, 160f, w, aboutH, false, true);
            float cx = narrow ? 24f : width - courseW - 24f;
            PageText(a, head, "Training course", StaffSkillText.T("staff.course"), 24, cx, top - 6f, courseW, 36f, true);
            if (courseText.Length > 0) PageText(a, head, "Course text", courseText, 18, cx, top + 32f, courseW, courseH, false, true);
            Button course = PageButton(a, head, "Buy training course", buy, cx, top + 34f + courseH + 8f, courseW, Course);
            if (level >= TopLevel) DoneOf.Invoke(a, new object[] { course });
            else { ShopPage.Face(course, ShopPage.Apricot); course.interactable = manage && issue == null; }

            // The four skills
            int perRow = width >= 1160f ? 4 : width >= 620f ? 2 : 1;
            float cardW = (width - (perRow - 1) * 16f) / perRow, textW = cardW - 48f, rankW = textW - 46f;
            for (int from = 0; from < SkillCount; from += perRow)
            {
                float height = 0f;
                for (int s = from; s < Math.Min(from + perRow, SkillCount); s++) height = Mathf.Max(height, CardHeight(a, s, textW, rankW));
                RectTransform row = PageRow(a, "Skill row " + from, height);
                row.GetComponent<Image>().color = Color.clear;
                for (int s = from; s < Math.Min(from + perRow, SkillCount); s++)
                {
                    RectTransform card = CommerceWorkspace.Rect("Skill " + s, row);
                    ShopPage.Place(card, (s - from) * (cardW + 16f), 0f, cardW, height);
                    ShopPage.Round(card.gameObject.AddComponent<Image>(), (Color)SurfaceOf.GetValue(a));
                    Card(a, card, s, textW, rankW, height, manage);
                }
            }
        }

        private float RankHeight(StoreManagementApp a, int skill, int r, float w) { return Mathf.Max(48f, PageHeight(a, SkillWorth(skill, r), w, 18) + 12f); }

        private float CardHeight(StoreManagementApp a, int skill, float textW, float rankW)
        {
            float h = 56f + PageHeight(a, SkillAbout(skill), textW, 18) + 12f;
            for (int r = 1; r <= Ranks[skill]; r++) h += RankHeight(a, skill, r, rankW);
            return h + 12f + PageButtonHeight(a, LearnIssue(skill) ?? StaffSkillText.T("staff.skill.learn"), textW) + 20f;
        }

        private void Card(StoreManagementApp a, RectTransform card, int skill, float textW, float rankW, float height, bool manage)
        {
            int have = ranksHad[skill], most = Ranks[skill];
            ShopPage.Shrink(PageText(a, card, "Skill name", SkillName(skill), 24, 24f, 18f, textW, 36f, true));
            float aboutH = PageHeight(a, SkillAbout(skill), textW, 18), y = 56f + aboutH + 12f;
            PageText(a, card, "Skill text", SkillAbout(skill), 18, 24f, 56f, textW, aboutH, false, true);
            for (int r = 1; r < most; r++)
            {
                float h = RankHeight(a, skill, r, rankW), next = RankHeight(a, skill, r + 1, rankW);
                ShopPage.Place(ShopPage.Panel(card, "Track " + r, r < have ? ShopPage.Good : ShopPage.Raised, 2f).rectTransform, 38f, y + h * 0.5f, 4f, (h + next) * 0.5f);
                y += h;
            }
            y = 56f + aboutH + 12f;
            for (int r = 1; r <= most; r++)
            {
                float h = RankHeight(a, skill, r, rankW);
                bool got = r <= have, next = r == have + 1;
                RectTransform dot = CommerceWorkspace.Rect("Rank " + r, card);
                ShopPage.Place(dot, 24f, y + (h - 32f) * 0.5f, 32f, 32f);
                Image face = dot.gameObject.AddComponent<Image>();
                ShopPage.Round(face, got ? ShopPage.Good : ShopPage.Raised);
                face.raycastTarget = false;
                if (got) ShopPage.Glyph(dot, "check", 20f, ShopPage.InkOn(ShopPage.Good));
                else
                {
                    if (next) ShopPage.Border(dot, ShopPage.Accent, 8f, thick: true);
                    ShopPage.Label(dot, "Number", r.ToString(), 18, ShopPage.InkOn(ShopPage.Raised), bold: true, TextAlignmentOptions.Center).textWrappingMode = TextWrappingModes.NoWrap;
                }
                float th = PageHeight(a, SkillWorth(skill, r), rankW, 18);
                TMP_Text t = PageText(a, card, "Rank " + r + " worth", SkillWorth(skill, r), 18, 70f, y + (h - th) * 0.5f, rankW, th);
                t.alignment = TextAlignmentOptions.MidlineLeft;
                t.color = (Color)(got || next ? InkOf : MutedOf).GetValue(a);
                y += h;
            }
            string issue = LearnIssue(skill), text = issue ?? StaffSkillText.T("staff.skill.learn");
            Button learn = PageButton(a, card, "Learn " + skill, text, 24f, height - 20f - PageButtonHeight(a, text, textW), textW, delegate { Learn(skill); });
            learn.interactable = manage && issue == null;
            if (have >= most) DoneOf.Invoke(a, new object[] { learn });
        }

        private static string Clean(string value)
        {
            var b = new System.Text.StringBuilder();
            foreach (char c in value ?? "") if (!char.IsControl(c) && c != '<' && c != '>' && b.Length < 20) b.Append(c);
            return b.ToString().Trim();
        }

        private void NameField(StoreManagementApp a, RectTransform parent, float x, float y, float w, bool manage)
        {
            RectTransform r = CommerceWorkspace.Rect("Staff name", parent);
            ShopPage.Place(r, x, y, w, 48f);
            Image back = r.gameObject.AddComponent<Image>();
            back.color = Color.white;
            var field = r.gameObject.AddComponent<TMP_InputField>();
            field.targetGraphic = back;
            RectTransform view = CommerceWorkspace.Rect("Staff name viewport", r);
            view.offsetMin = new Vector2(16f, 6f); view.offsetMax = new Vector2(-16f, -6f);
            view.gameObject.AddComponent<RectMask2D>();
            TMP_Text text = CommerceWorkspace.Text(view, "Text", "", 20), hint = CommerceWorkspace.Text(view, "Hint", StaffSkillText.T("staff.name"), 20);
            text.richText = false; text.alignment = TextAlignmentOptions.MidlineLeft; text.textWrappingMode = TextWrappingModes.NoWrap;
            hint.raycastTarget = false; hint.alignment = TextAlignmentOptions.MidlineLeft;
            ShopPage.Shrink(hint);
            field.textViewport = view; field.textComponent = (TextMeshProUGUI)text; field.placeholder = hint;
            field.lineType = TMP_InputField.LineType.SingleLine; field.richText = false; field.characterLimit = 20;
            field.SetTextWithoutNotify(given);
            TerminalUi.Desktop.Input(field);
            field.interactable = manage;
            field.onEndEdit.AddListener(delegate (string v) { v = Clean(v); if (v == given) return; given = v; version++; });
            NameOf.SetValue(a, field);   // the game does not redraw the page while this field is being typed in
        }
    }
}
