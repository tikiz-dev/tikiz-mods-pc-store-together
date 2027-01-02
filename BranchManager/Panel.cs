using System;
using System.Collections.Generic;
using System.Text;
using BepInEx.Configuration;
using PcStore;
using PcStore.Bench;
using PcStore.Economy;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // What the branch manager is doing, what comes next and what waits for what. In the same order as the work itself, see Pick().
    public sealed partial class Plugin
    {
        private ConfigEntry<string> showPlan;
        private readonly List<string> office = new List<string>(), todo = new List<string>(), hold = new List<string>();
        private readonly List<RepairJob> seen = new List<RepairJob>();
        private Canvas sheet;
        private TMP_Text sheetText;
        private RectTransform sheetBack;
        private string sheetSide = "";
        private float sheetNext;

        private void InitPanel()
        {
            journal = Config.Hidden("Work", "Journal", false, "Write every change of the plan to BepInEx/TikizBranchManager-Ablauf.txt");
            showPlan = Choice("Work", "ShowPlan", "off", "Ablauf anzeigen", "Show the plan", List("off", "left", "right"), group: "1|Allgemein|General", help: "Zeigt am Rand, was gerade passiert, was als Nächstes kommt und was warten muss.|Shows at the edge what is going on, what comes next and what has to wait.", names: "off=Aus/Off;left=Links/Left;right=Rechts/Right");
        }

        private ConfigEntry<bool> journal;
        private float journalNext;
        private string journalLast = "";

        // Writes every change of the plan to a file, for looking at a whole day afterwards. Off by default.
        private void Journal()
        {
            if (!journal.Value || !Ready || !hired || Time.unscaledTime < journalNext) return;
            journalNext = Time.unscaledTime + 1f;
            string now = System.Text.RegularExpressions.Regex.Replace(Write(), "<[^>]+>", "");
            string core = System.Text.RegularExpressions.Regex.Replace(now, @"\d+ s\b", "");
            int cut = core.IndexOf(T("Geld", "Money") + "\n", StringComparison.Ordinal);
            if (cut > 0) core = core.Substring(0, cut);
            if (core == journalLast) return;
            journalLast = core;
            int m = (int)Career.Clock.ClockMinutes;
            string load1 = load != null ? T("trägt ", "carries ") + load.name : T("Hände leer", "hands empty");
            string where = body != null ? body.transform.position.ToString("F1") : "-";
            System.IO.File.AppendAllText(System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "TikizBranchManager-Ablauf.txt"),
                "==== " + DateTime.Now.ToString("dd.MM. HH:mm:ss") + " | Slot " + Career.ActiveSlot + " | " + T("Tag ", "day ") + Career.Clock.Day + " " + (m / 60).ToString("00") + ":" + (m % 60).ToString("00") + " " + Career.Clock.Phase + " | " + where + " | " + load1 + "\n" + now + "\n\n");
        }

        private void Sheet()
        {
            Journal();
            bool on = showPlan.Value != "off" && Ready && hired;
            if (!on) { if (sheet != null) { Destroy(sheet.gameObject); sheet = null; } return; }
            if (sheet != null && sheetHigh > 0f) Place();
            if (Time.unscaledTime < sheetNext) return;
            sheetNext = Time.unscaledTime + 0.7f;
            if (sheet != null && sheetSide != showPlan.Value) { Destroy(sheet.gameObject); sheet = null; }
            if (sheet == null) Make();
            sheetText.text = Write();
            Crew.Seen = true;
            sheetHigh = sheetText.GetPreferredValues(sheetText.text, 408f, 0f).y + 28f;
            Place();
        }

        private float sheetHigh;

        // Hangs below whatever the game shows at that edge, see Edge
        private void Place()
        {
            float top = Edge.Top(sheetSide == "right");
            bool room = 1064f - top >= 120f && !Edge.Bench;
            if (sheetBack.gameObject.activeSelf != room) sheetBack.gameObject.SetActive(room);
            sheetBack.anchoredPosition = new Vector2(sheetBack.anchoredPosition.x, -top);
            sheetBack.sizeDelta = new Vector2(440f, Mathf.Min(760f, 1064f - top, sheetHigh));
        }
        private void Make()
        {
            sheetSide = showPlan.Value;
            float side = sheetSide == "right" ? 1f : 0f;
            sheet = StoreUi.Canvas("Tikiz plan", 40);
            CanvasGroup g = sheet.gameObject.AddComponent<CanvasGroup>();
            g.interactable = false; g.blocksRaycasts = false;
            sheetBack = StoreUi.Rect("Back", sheet.transform, new Vector2(side, 1f), new Vector2(side, 1f), new Vector2(440f, 400f), new Vector2(side > 0f ? -16f : 16f, side > 0f ? -190f : -60f));
            sheetBack.pivot = new Vector2(side, 1f);
            StoreUi.Surface(sheetBack, new Color(0.05f, 0.07f, 0.1f, 0.94f), false);
            sheetText = StoreUi.Text("Text", sheetBack, "", 16);
            StoreUi.Fill(sheetText.rectTransform, 16f, 12f, 16f, 12f);
            sheetText.richText = true; sheetText.enableAutoSizing = false; sheetText.fontSize = 16f; sheetText.margin = Vector4.zero;
            sheetText.alignment = TextAlignmentOptions.TopLeft; sheetText.textWrappingMode = TextWrappingModes.Normal; sheetText.overflowMode = TextOverflowModes.Truncate;
            sheetText.color = new Color(0.94f, 0.95f, 0.96f); sheetText.raycastTarget = false;
        }

        private static string Plain(string t) { return t.Replace("<", "‹"); }

        private string Wait(int id) { return later.TryGetValue(id, out float t) && t > Time.time ? T(", wieder in ", ", again in ") + Mathf.CeilToInt(t - Time.time) + " s" : ""; }

        // Part of the shop in front, so the list can be read at a glance
        private string area = "";

        private void Next(string what, int id) { string w = Wait(id); if (w.Length > 0) hold.Add(area + what + w); else todo.Add(area + what); }

        private void Hold(string what) { hold.Add(area + what); }

        private void Area(string de, string en) { area = T(de, en) + ": "; }

        private static string Who(RepairJob j) { return KindText(j) + T(" für ", " for ") + RepairRules.CustomerName(j.AppearanceSeed); }

        // The plan is built for the panel and the journal, at most twice a second
        private string writeLast;
        private float writeAt = -100f;

        private string Write()
        {
            if (writeLast != null && Time.unscaledTime - writeAt < 0.5f) return writeLast;
            writeAt = Time.unscaledTime;
            return writeLast = WriteNow();
        }

        private string WriteNow()
        {
            todo.Clear(); hold.Clear(); office.Clear(); officeNow = null; officeApp = ""; officeId = 0;
            string now;
            if (!shift) now = T("Schicht beendet", "Shift ended");
            else if (!Unlocked) now = T("Noch nicht freigeschaltet", "Not unlocked yet");
            else if (Career.Clock.Phase == ShopPhase.DailyReport) now = T("Tagesabschluss", "Daily report");
            else
            {
                try { Gather(); } catch (Exception e) { hold.Add(e.Message); }
                bool desk = atDesk && task.Count == 0;
                now = doing.Length > 0 ? doing : resting && task.Count == 0 ? T("wartet am Tresen, nichts zu tun", "waits at the desk, nothing to do") : !desk ? T("geht zum Büro", "walks to the office") : onlyOpen.Value && Career.Clock.Phase != ShopPhase.Open ? T("wartet im Büro, der Laden ist zu", "waits in the office, the shop is closed") : T("Büro: ", "Office: ") + (officeNow != null ? officeNow + " (" + Mathf.Max(0, Mathf.CeilToInt(OfficeSeconds - since)) + " s)" : T("nichts zu tun, wartet auf Arbeit", "nothing to do, waits for work"));
            }
            var b = new StringBuilder();
            b.Append("<b><color=#8FD9A8>").Append(T("Jetzt", "Now")).Append("</color></b>\n<b>").Append(Plain(now)).Append("</b>");
            if (shift && task.Count > 0)
                for (int i = 0; i < steps.Length; i++)
                    b.Append(i < stepAt ? "\n   <color=#7C8590>" : i == stepAt ? "\n  <color=#8FD9A8>> " : "\n   <color=#B9C0C8>").Append(Plain(steps[i])).Append("</color>");
            if (attending != null && engine != null && engine.Doing(attending).Length > 0)
            {
                string p = engine.Progress(attending);
                b.Append("\n   ").Append(Plain(engine.Doing(attending)));
                if (p.Length > 0) b.Append(T(" (Teile ", " (parts ")).Append(p).Append(')');
            }
            // Also when none of them works, for example without money for the wages: the reason stands there
            if (Crew.Lines.Length > 0) Section(b, T("Werkstatt", "Workshop crew"), "#E8A66B", new List<string>(Crew.Lines), false, 5);
            Section(b, T("Als Nächstes", "Next"), "#F2B88F", todo, true, 9);
            Section(b, T("Im Büro, in dieser Reihenfolge", "In the office, in this order"), "#E6C76A", office, true, 6);
            Section(b, T("Muss warten", "Has to wait"), "#C6BDDE", hold, false, 10);
            b.Append("\n\n<b><color=#9FC5E8>").Append(T("Geld", "Money")).Append("</color></b>\n").Append(T("Darf ausgeben: ", "May spend: ")).Append(Money(Math.Max(0L, Free)));
            if (KeptAll > 0L) b.Append(T(", zurückgehalten: ", ", kept back: ")).Append(Money(KeptAll));
            return b.ToString();
        }

        private static void Section(StringBuilder b, string head, string color, List<string> lines, bool count, int most)
        {
            if (lines.Count == 0) return;
            b.Append("\n\n<b><color=").Append(color).Append('>').Append(head).Append("</color></b>");
            for (int i = 0; i < lines.Count && i < most; i++) b.Append('\n').Append(count ? i + 1 + ". " : "• ").Append(Plain(Cut(lines[i], 90)));
            if (lines.Count > most) b.Append('\n').Append(T("und ", "and ")).Append(lines.Count - most).Append(T(" weitere", " more"));
        }

        private void Gather()
        {
            ShopProgress s = Shop;
            if (cutOff) hold.Add(WayText);
            s.CopyRepairs(seen);
            CheckoutStation desk = s.RepairDesk;
            CheckoutRegister till = desk != null ? desk.GetComponent<CheckoutRegister>() : null;
            // 1. Service desk
            Area("Tresen", "Desk");
            if (till != null && till.Phase != CheckoutPhase.Idle && till.Cashier == Fusion.PlayerRef.None) Next(T("kassiert am Tresen", "takes the money at the desk"), -1);
            foreach (RepairJob j in seen)
            {
                if (j.Status != RepairStatus.DropOffWaiting && j.Status != RepairStatus.CollectionWaiting) continue;
                Customer c = Customer.RepairVisitor(j.Id);
                if (c == null || !(bool)c.RepairAtDesk) continue;
                if (j.Status == RepairStatus.DropOffWaiting) { if (takeIn.Value) Next(T("nimmt PC an: ", "takes in a PC: ") + Who(j), j.Id); }
                else if (!s.CollectionReady(j.Id)) hold.Add(T("Kunde am Tresen, PC nicht fertig: ", "Customer at the desk, PC not finished: ") + Who(j));
                else if (handOver.Value) Next(T("gibt PC heraus: ", "hands over a PC: ") + Who(j), j.Id);
            }
            if (PaidWaits(out TradeOffer paid)) todo.Add(area + T("nimmt einen gekauften PC an", "takes a bought PC"));
            if (SellerWaits(out TradeOffer sale)) todo.Add(area + T("spricht mit einem Verkäufer", "talks to a seller"));
            else
            {
                MachineSpawner book = walkIns.Value ? SceneLookup.First<MachineSpawner>() : null;
                if (book != null)
                {
                    book.CopyTradeOffers(offers);
                    foreach (TradeOffer o in offers) if (o.Source == TradeSource.WalkIn && o.Phase != TradeStage.Agreed && Seller(o) != null) hold.Add(T("Verkäufer am Tresen", "Seller at the desk") + Wait(-100 - o.Id));
                }
            }
            if (!atDesk && Urgent2(out string due)) todo.Add(T("Büro: ", "Office: ") + due);
            // What the workers build stands in their own part of the window
            bool crew = Crew.On;
            // 2. What is on the benches
            Area("Werkbank", "Bench");
            int open = 0, count = 0;
            foreach (BenchStation b in SceneSet<BenchStation>.Active) { if (!b.Available) continue; count++; if (PcMobility.OnBench(b.benchId) == null) open++; }
            bool room = open > Math.Min(Number(keepFree.Value), Math.Max(0, count - 1));
            var own = new List<PcMobility>();
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
            {
                if (pc == null || pc.Assembly == null || engine == null || !engine.Works(pc.Assembly) || attending == pc.Assembly) continue;
                if (pc.Assembly.LoadTestRunning) Hold(T("Stresstest läuft: ", "Stress test runs: ") + Title(pc));
                else Next(T("macht weiter: ", "continues: ") + Title(pc), Key(pc));
            }
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
            {
                if (!Mine(pc) || !pc.IsBenched || engine == null || engine.Works(pc.Assembly)) continue;
                string state = Bench(pc.Assembly, false);
                if (CrewLeaves(pc.Assembly) && (state == "start" || state == "parts")) { Hold(T("in der Werkstatt ausgeschaltet", "switched off for the workshop crew") + ": " + Title(pc)); continue; }
                if (state == "start") { if (crew) continue; if (pc.Assembly.RepairJobId == 0) own.Add(pc); else Next(T("repariert: ", "repairs: ") + Title(pc), Key(pc)); }
                else if (state == "parts") Hold(T("Teile fehlen: ", "parts missing: ") + Title(pc) + Lacks(pc) + Self(pc));
                else if (state == "done" && canCarry && PostJob(pc) && PostRoom(PostPallet())) Next(T("bringt zur Abholpalette: ", "takes to the collection pallet: ") + Title(pc), Key(pc));
                else if (state == "done") Hold(T("fertig: ", "finished: ") + Title(pc));
                    else if (state == "no" && pc.Assembly.RepairJobId == 0 && engine.Blocked(pc.Assembly).Length > 0) Hold(Title(pc) + ": " + engine.Blocked(pc.Assembly));
            }
            // 4. PCs for the bench, customers first
            var carry = new List<PcMobility>();
            for (int round = 0; round < 2; round++)
            {
                if (round == 0) Area("Werkstatt", "Workshop"); else Area("Angekauft", "Bought");
                foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                {
                    if (pc == null || load == pc || !Mine(pc) || pc.IsBenched || (pc.Assembly.RepairJobId == 0) != (round == 1)) continue;
                    string state = Bench(pc.Assembly, false);
                    if (crew && state == "start")
                    {
                        if (pc.IsInPcStorage) { if (CrewLeaves(pc.Assembly)) Hold(T("in der Werkstatt ausgeschaltet", "switched off for the workshop crew") + ": " + Title(pc)); continue; }
                        if ((tidy.Value && StoreNew(pc, state, out _, out _)) || (!CrewLeaves(pc.Assembly) && FreeBench() != null)) Next(T("stellt bereit: ", "puts in place: ") + Title(pc), Key(pc));
                        else Hold(T("kein Platz im PC-Regal", "no room on the PC storage shelf") + ": " + Title(pc));
                        continue;
                    }
                    if (state == "start" && round == 1 && room) { carry.Add(pc); continue; }
                    if (state == "start") { if (room) Next(T("bringt zur Werkbank: ", "carries to the bench: ") + Title(pc), Key(pc)); else Hold(T("keine Werkbank frei: ", "no bench free: ") + Title(pc)); }
                    else if (state == "parts") Hold(T("Teile fehlen: ", "parts missing: ") + Title(pc) + Lacks(pc) + Self(pc));
                    else if (state == "no" && round == 1 && engine != null && engine.Blocked(pc.Assembly).Length > 0) Hold(Title(pc) + ": " + engine.Blocked(pc.Assembly));
                }
            }
            // 5. New PCs
            Area("Neuer PC", "New PC");
            foreach (RepairJob j in seen)
            {
                if (j.Kind != RepairKind.ExactPartsCommission || j.Status != RepairStatus.InWorkshop || s.RepairMachine(j.Id) != null) continue;
                if (j.IsPerformanceContract && custom.Value != "build") { Hold(T("baust du selbst: ", "you build it: ") + Who(j)); continue; }
                int missing = 0;
                foreach (KeyValuePair<int, int> q in s.RequiredJobParts(j)) missing += Math.Max(0, q.Value - s.AvailablePartCount(q.Key, PartCondition.New, j.Id) + (engine != null ? engine.TakenForJobs(q.Key) : 0));
                if (missing > 0) Hold(missing + T(" Teile fehlen: ", " parts missing: ") + Who(j));
                else if (crew) continue;
                else if (!room) Hold(T("keine Werkbank frei: ", "no bench free: ") + Who(j));
                else Next(T("beginnt neuen PC: ", "starts a new PC: ") + Who(j), j.Id);
            }
            if (tidy.Value && canCarry && desk != null)
            {
                int left = 0;
                foreach (PcMobility pc in SceneSet<PcMobility>.Active) if (Left(pc, desk) && load != pc) left++;
                if (left > 0) todo.Add(T("Tresen: ", "Desk: ") + T("räumt auf: ", "clears the desk: ") + left + (left == 1 ? " PC" : " PCs"));
            }
            if (tidy.Value && canCarry)
            {
                int outside = 0;
                foreach (PcMobility pc in SceneSet<PcMobility>.Active) if (pc != null && load != pc && FromArrivals(pc, crew, room, out _, out _)) outside++;
                if (outside > 0) todo.Add(T("Anlieferung: ", "Arrivals: ") + (Time.time < shelfWait ? T("kein Weg zum PC-Regal", "no way to the PC storage shelf") : T("holt herein: ", "brings in: ") + outside + (outside == 1 ? " PC" : " PCs")));
            }
            Area("Verkauf", "Sale");
            if (SaleOpen)
            {
                foreach (PcMobility pc in SceneSet<PcMobility>.Active)
                {
                    if (pc == null || load == pc || !ForSale(pc)) continue;
                    if (OnSale(pc)) { if (NeedsPrice(pc)) Next((pc.DisplayPriceCents > 0 ? T("ändert Preis: ", "changes price: ") : T("preist aus: ", "puts a price on: ")) + Title(pc), Key(pc)); }
                    else if (SaleSlot(pc, out _, out _)) Next(T("stellt aus: ", "puts up: ") + Title(pc), Key(pc));
                    else Hold(T("kein Platz im Verkaufsregal: ", "no room on a display: ") + Title(pc));
                }
            }
            // 3. Parcels
            if (parcels.Value && canCarry && Rack() != null)
            {
                int boxes = 0;
                foreach (StockBoxMobility m in SceneBoxes())
                {
                    StockBox box = m.GetComponent<StockBox>();
                    if (box != null && !m.IsCarried && !m.IsFalling && !m.IsRiding && !m.IsOnStorageRack && !m.IsPackedInRack && !m.IsStaffCarried && load != m && ForWorkshop(box, s) && !Helped(m, box)) boxes++;
                }
                if (boxes > 0) todo.Add(T("Lager: ", "Storage: ") + T("holt Pakete: ", "fetches parcels: ") + boxes);
            }
            // 6. Bought PCs on the bench, then the desk, then the office
            Area("Angekauft", "Bought");
            foreach (PcMobility pc in own) Next(T("macht fertig: ", "works on: ") + Title(pc), Key(pc));
            foreach (PcMobility pc in carry) Next(T("bringt zur Werkbank: ", "carries to the bench: ") + Title(pc), Key(pc));
            OwnLines();
            if (onlyOpen.Value && Career.Clock.Phase != ShopPhase.Open) hold.Add(T("Büro: erst wenn der Laden offen ist", "Office: only while the shop is open"));
            else Office(s);
        }

        // Urgent() works on the list of Pick(), here it may be older
        private bool Urgent2(out string why) { why = ""; return Time.time >= urgentNext && jobsNow.Count > 0 && Urgent(out why); }

        // Nobody orders for this bought PC
        private string Self(PcMobility pc) { return pc.Assembly.RepairJobId == 0 && pc.Assembly.TradeInId != 0 && !(ownPcs.Value && orderPlan.Value) ? T(", bestellst du selbst", ", you order them") : ""; }

        // What is missing in the storage for this PC
        private string Lacks(PcMobility pc)
        {
            var l = new HashSet<int>();
            engine.Short(pc.Assembly, l);
            if (l.Count == 0) return "";
            string t = "";
            foreach (int id in l) { PartDefinition d = Shop.Parts.GetOrNull(id); if (d != null) t += (t.Length > 0 ? ", " : "") + Kind(d.Category); }
            return " (" + Cut(t, 34) + ")";
        }

        // The game's own reason, some of them are only keys
        private static string Because(string why)
        {
            if (string.IsNullOrEmpty(why)) return T("das Spiel lehnt ab", "the game refuses");
            try { if (why.IndexOf(' ') < 0) why = StoreText.Resolve(why); else why = PcStore.Localization.Loc.TranslateSource(why); } catch (Exception) { }
            return why;
        }

        // Only looks, orders and buys nothing. The same order as in Update().
        // What she is doing at the computer right now: the first thing in the order of the office that is due
        private string officeNow;

        // Only what is due or stuck is listed. Where there is nothing to do, there is no line, so the lists run empty.
        private void Office(ShopProgress s)
        {
            // Jobs
            if (takeJobs.Value)
            {
                int hand = 0, offered = 0;
                string first = null, no = null;
                int firstId = 0;
                foreach (RepairJob j in seen) if (j.InHand) hand++;
                int most = JobLimit;
                for (int i = seen.Count - 1; i >= 0; i--)
                {
                    RepairJob j = seen[i];
                    if (j.Status != RepairStatus.Offered || j.WalkIn) continue;
                    offered++;
                    if (!Wants(j)) { if (no == null) no = KindText(j) + T(" ist in den Einstellungen aus", " is off in the settings"); }
                    else if (s.ValidateRepairAction(j.Id, 0, s.Runner.LocalPlayer, out string why)) { if (first == null) { first = Who(j); firstId = j.Id; } }
                    else if (no == null) no = KindText(j) + T(" geht gerade nicht: ", " is not possible now: ") + Because(why);
                }
                string jobs = T("Aufträge: ", "Jobs: ");
                if (hand >= most) { if (offered > 0) hold.Add(jobs + hand + T(" von ", " of ") + most + T(" laufen, voll, ", " running, full, ") + offered + (offered == 1 ? T(" wartet", " waits") : T(" warten", " wait"))); }
                else if (first != null)
                {
                    Due(T("nimmt einen Auftrag an: ", "accepts a job: ") + first, "Mail", firstId);
                    office.Add(jobs + T("nimmt an: ", "accepts: ") + first);
                }
                else if (no != null) hold.Add(jobs + no);
            }
            // What costs money, in the order of the settings
            DeliveryService d = Delivery;
            bool full = d == null || !d.IsReady || d.OrdersInFlight >= d.MaxOrdersInFlight;
            foreach (string post in Rank())
            {
                if (post == "jobs") ShowJobParts(full);
                else if (post == "business") ShowBusiness(full);
                else if (post == "bought") ShowBoughtParts(full);
                else if (post == "buy") ShowBuy();
                else if (post == "stock") ShowStock();
            }
            if (JunkDue)
            {
                int junk = JunkShown();
                if (junk > 0)
                {
                    Due(T("räumt das Lager auf, verkauft Defektes und Gebrauchtes: ", "tidies the storage, sells broken and used parts: ") + junk, "", 0);
                    office.Add(T("Lager: verkauft Defektes und Gebrauchtes: ", "Storage: sells broken and used parts: ") + junk);
                }
            }
            int mail = 0, mailId = 0;
            foreach (RepairJob j in seen) if (j.MailUnread && j.Status != RepairStatus.Offered) { if (mail == 0) mailId = j.Id; mail++; }
            int done = ToDelete();
            if (mail > 0 || done > 0)
            {
                string what = (mail > 0 ? T("liest ", "reads ") + mail : "") + (mail > 0 && done > 0 ? ", " : "") + (done > 0 ? T("löscht ", "deletes ") + done + T(" erledigte", " finished") : "");
                Due(T("E-Mails: ", "mail: ") + what, "Mail", mailId);
                office.Add(T("E-Mails: ", "Mail: ") + what);
            }
        }
        private static string Busy { get { return T("alle Lieferplätze belegt", "all deliveries are taken"); } }

        private static string Saving { get { return T("Geld fehlt, es wird gespart", "not enough money, saving"); } }

        private void ShowJobParts(bool full)
        {
            if (!orderParts.Value) return;
            int n = 0;
            foreach (int q in MissingShown().Values) n += q;
            string parts = T("Teile für Aufträge: ", "Parts for jobs: ");
            if (n > 0 && full) hold.Add(parts + Busy);
            else if (n > 0 && Kept("jobs") > 0L) hold.Add(parts + Saving);
            else if (n > 0)
            {
                if (!Throttled("jobs")) Due(T("bestellt Teile für Aufträge: ", "orders parts for jobs: ") + n, "PC Parts Store", 0);
                office.Add(parts + T("bestellt ", "orders ") + n);
            }
        }

        private void ShowBoughtParts(bool full)
        {
            if (!ownPcs.Value || !orderPlan.Value || engine == null) return;
            List<Dictionary<int, int>> sets = Wanted();
            if (customersFirst > 0) hold.Add(T("Teile für Angekaufte: ", "Parts for bought PCs: ") + CustomersFirst);
            if (sets.Count == 0) return;
            int n = 0;
            foreach (int q in sets[sets.Count - 1].Values) n += q;
            string parts = T("Teile für Angekaufte: ", "Parts for bought PCs: "), many = n + T(" für ", " for ") + sets.Count + (sets.Count == 1 ? " PC" : " PCs");
            if (full) hold.Add(parts + Busy);
            else if (LastKept(true)) hold.Add(parts + Reserved);
            else if (Kept("bought") > 0L) hold.Add(parts + Saving);
            else
            {
                if (!Throttled("bought")) Due(T("bestellt Teile für angekaufte PCs: ", "orders parts for bought PCs: ") + many, "PC Parts Store", 0);
                office.Add(parts + T("bestellt ", "orders ") + many);
            }
        }

        private void ShowBuy()
        {
            MachineSpawner book = buyPcs.Value || buyParts.Value ? SceneLookup.First<MachineSpawner>() : null;
            if (book == null) return;
            book.CopyTradeOffers(offers);
            int look = 0;
            string deal = null;
            bool can = false;
            int dealId = 0, lookId = 0;
            long ahead = Ahead("buy");
            foreach (TradeOffer o in offers)
            {
                bool pc = o.Kind != TradeKind.Part;
                if (o.Source != TradeSource.Listing || o.Phase == TradeStage.Agreed || (pc ? !buyPcs.Value : !buyParts.Value)) continue;
                if (o.Phase == TradeStage.Open) { if (look == 0) lookId = o.Id; look++; continue; }
                TradeOffer offer = o;
                TradeSheet sheet = book.TradeSheetOf(in offer);
                if (sheet == null || !sheet.Valid) continue;
                long worth = pc ? (careful.Value ? sheet.NetWorst : ((long)sheet.NetBest + sheet.NetWorst) / 2) : sheet.StockCents;
                if (worth - offer.PriceCents < Least(pc) || deal != null) continue;
                // The same money as when buying: what is kept back for what comes first is not spent on PCs
                dealId = offer.Id; can = offer.PriceCents <= Free - ahead;
                deal = can ? T("kauft ", "buys ") + TradeInText.Title(in offer, sheet) + T(", Gewinn ", ", profit ") + Money(worth - offer.PriceCents) : T("Geld reicht nicht für ", "not enough money for ") + TradeInText.Title(in offer, sheet) + " (" + Money(offer.PriceCents) + (ahead > 0L ? T(", gespart wird für das, was vorher dran ist", ", saving for what comes first") : "") + ")";
            }
            string buys = T("Ankauf: ", "Purchases: ");
            bool open = book.TradeGateNow == TradeGate.Open;
            if (buyPcs.Value && TooMany(book)) { if (deal != null || look > 0) hold.Add(buys + Backlog(book) + T(" von ", " of ") + maxOpen.Value + T(" warten noch auf die Werkbank, kein Ankauf", " still wait for the bench, no purchase")); }
            else if (buyPcs.Value && book.OpenTradeIns >= TradeLimit() && (deal != null || look > 0)) hold.Add(buys + book.OpenTradeIns + T(" angekaufte PCs offen, das Spiel nimmt höchstens ", " bought PCs open, the game takes at most ") + TradeLimit() + T(", kein Ankauf", ", no purchase"));
            else if (deal != null && !can) hold.Add(buys + deal);
            else if (deal != null)
            {
                if (open) Due(T("Ankauf: ", "Purchase: ") + deal, TradeyardApp.AppName, dealId);
                office.Add(buys + deal);
            }
            else if (look > 0)
            {
                if (open) Due(T("sieht sich neue Anzeigen an: ", "looks at new listings: ") + look, TradeyardApp.AppName, lookId);
                office.Add(buys + T("prüft ", "checks ") + look + (look == 1 ? T(" neue Anzeige", " new listing") : T(" neue Anzeigen", " new listings")));
            }
        }

        // Stock: looking is done in passing, only what holds an order up is worth a line
        private void ShowStock()
        {
            if (!orderStock.Value) return;
            if (stockNext - Time.time <= 0f) Due(T("prüft, welche Ware fehlt", "checks which stock is missing"), "Stock Store", 0);
            if (stockWhy.Length > 0 && stockWhy != T("nichts fehlt", "nothing is missing")) hold.Add(T("Ware: ", "Stock: ") + stockWhy);
        }
    }
}