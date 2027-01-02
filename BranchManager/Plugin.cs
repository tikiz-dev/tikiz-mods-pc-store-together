using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Shop;
using UnityEngine;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // A branch manager: accepts repair jobs, buys trade-ins from the listings, orders stock and parts, and always leaves a cash buffer.
    // Everything goes through the game's own requests. Nothing is added to the save, hired or not is kept in a small file next to it.
    [BepInPlugin("tikiz.branchmanager", "Tikiz Branch Manager", "1.6.1.2")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        internal static Plugin I;
        internal static ManualLogSource L;
        private static readonly MethodInfo HudAnnounce = AccessTools.Method(typeof(StoreCareerHud), "Announce", new[] { typeof(string), typeof(string), typeof(Color) });
        private static readonly MethodInfo InfoRow = AccessTools.Method(typeof(StoreManagementApp), "Info");
        private static readonly FieldInfo SkillsOf = AccessTools.Field(typeof(StoreManagementApp), "skillsOf");
        private ConfigEntry<int> fee, wage;
        private ConfigEntry<string> buffer;
        private ConfigEntry<bool> bills, onlyOpen, notices;
        private float since;

        // ---- State of this career
        private string path;
        private bool hired, shift;
        private int paidDay, today, jobs, bought, orders, version;
        private long spent;
        private string last = "";

        private static string[] List(params string[] a) { return a; }

        private static readonly string[] Amounts = { "$0", "$250", "$500", "$1000", "$2500", "$5000", "$10000", "$25000", "$50000", "$100000", "$250000" };

        private static long Cents(string t) { return long.TryParse(t.Trim('$'), NumberStyles.Integer, CultureInfo.InvariantCulture, out long n) ? n * 100L : 0L; }

        private static int Number(string t) { int n = 0; foreach (char c in t) { if (c < '0' || c > '9') break; n = n * 10 + (c - '0'); } return n; }

        private ConfigEntry<string> Choice(string section, string key, string value, string de, string en, string[] all, string group = null, string help = null, string needs = null, string names = null)
        {
            Func<string[]> f = () => all;
            return Config.Entry(section, key, value, de, en, null, f, group, help, needs, names);
        }

        private void Awake()
        {
            I = this; L = Logger;
            buffer = Choice("Money", "Buffer", "$2500", "Bleibt immer in der Kasse", "Always stays in the till", Amounts, group: "2|Geld|Money", help: "So viel Geld bleibt immer in der Kasse. Alles darüber darf ausgegeben werden.|This much cash always stays. Everything above it may be spent.");
            bills = Config.Entry("Money", "BillsToo", true, "Rechnungen zurücklegen", "Set bills aside", group: "2|Geld|Money", help: "Hält zusätzlich das Geld für Miete, Löhne und Kredit der nächsten 7 Tage zurück.|Also keeps the rent, wages and loan of the next 7 days.");
            onlyOpen = Config.Entry("Work", "OnlyWhileOpen", false, "Arbeitszeit", "Working hours", group: "1|Allgemein|General", help: "Was angefangen ist, wird in jedem Fall noch fertig gemacht.|Work already started is finished either way.", names: "True=Nur bei offenem Laden/While the shop is open;False=Auch nach Ladenschluss/After closing time too");
            notices = Config.Entry("Work", "Notices", true, "Meldungen einblenden", "Show notices", group: "1|Allgemein|General", help: "Zeigt oben kurz an, was gerade erledigt wurde.|Shows briefly what has just been done.");
            InitMoney();
            InitPanel();
            InitJobs();
            InitTrade();
            InitOrders();
            InitFromStock();
            InitBusiness();
            InitSale();
            InitJunk();
            InitOwn();
            InitComplaints();
            fee = Config.Bind("Pay", "HireCost", 5000, new ConfigDescription("Hiring fee in dollars.", null, "hidden"));
            wage = Config.Bind("Pay", "DailyWage", 100, new ConfigDescription("Wage per productive day in dollars.", null, "hidden"));
            var h = new Harmony("tikiz.branchmanager");
            try { Edge.Attach(h); } catch (Exception e) { L.LogWarning("Line of the game above the plan: " + e.Message); }
            try
            {
                h.Patch(AccessTools.Method(typeof(StoreCareer), "Capture"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterCapture)));
                h.Patch(AccessTools.Method(typeof(StoreManagementApp), "Employees"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterEmployees)));
                h.Patch(AccessTools.Method(typeof(StoreManagementApp), "StaffSignature"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterSignature)));
            }
            catch (Exception e) { L.LogWarning("Employees page not possible: " + e.Message); }
            try { SetupHelpers(h); } catch (Exception e) { L.LogWarning("Stock assistant: " + e.Message); }
            try { h.Patch(AccessTools.PropertyGetter(typeof(ShopProgress), "WorkshopCapacity"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterCapacity))); }
            catch (Exception e) { L.LogWarning("Number of jobs stays as in the game: " + e.Message); }
            InitFigure(h);
            PatchBusiness(h);
            InitTrolley(h);
            InitSkills(h);
            InitWatch(h);
            InitWork(h);
            InitTradeLimit(h);
            InitRedraw(h);
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Branch Manager ready");
        }

        private static StoreCareer Career { get { return StoreCareer.Instance; } }

        private static ShopProgress Shop { get { return Stock.Shop; } }

        // Host, career loaded, no free build, the cashier lesson is behind us
        private static bool Ready { get { StoreCareer c = Career; return c != null && c.Initialized && c.Clock != null && c.Clock.IsReady && Stock.Ready && Server(c.Shop) && c.ActiveSlot > 0; } }

        private static bool Unlocked { get { return Career.Cashier != null && Career.Cashier.IsReady && Career.Cashier.Hired && Shop.RetailTutorialComplete; } }

        // ---------------------------------------------------------------- File
        private static string FileOf { get { return Path.Combine(Paths.ConfigPath, "tikiz.branchmanager.slot" + Career.ActiveSlot + ".txt"); } }

        private float loadNext;
        private string loadTold;

        private void Load()
        {
            string p = FileOf;
            if (p == path || Time.unscaledTime < loadNext) return;
            path = null; hired = shift = false; paidDay = today = jobs = bought = orders = 0; spent = stockSpent = 0L; last = ""; since = 0f; version++;
            ResetSkills();
            asked.Clear(); told.Clear(); since8.Clear(); refused.Clear(); held.Clear(); tryNext.Clear(); homes.Clear(); mine.Clear(); empties.Clear();
            // Locked by another program: again in two seconds. Until then she is not there and cannot be hired a second time.
            string[] lines;
            try { lines = SlotFile.Read(p, L); }
            catch (Exception e) { loadNext = Time.unscaledTime + 2f; if (loadTold != p) { loadTold = p; L.LogWarning("File, trying again: " + e.Message); } return; }
            path = p; loadTold = null;
            try
            {
                bool skilled = false;
                foreach (string line in lines)
                {
                    if (line.StartsWith("name ", StringComparison.Ordinal)) { given = Clean(line.Substring(5)); continue; }
                    string[] f = line.Split(' ');
                    if (f.Length != 2) continue;
                    if (f[0] == "hired") hired = f[1] == "1";
                    else if (f[0] == "shift") shift = f[1] == "1";
                    else if (f[0] == "paid") paidDay = int.Parse(f[1]);
                    else if (f[0] == "day") today = int.Parse(f[1]);
                    else if (f[0] == "stock") stockSpent = long.Parse(f[1]);
                    else if (f[0] == "skills") skilled = ReadSkills(f[1]);
                }
                if (hired && !skilled) MakeVeteran();
            }
            catch (Exception e) { L.LogWarning("File: " + e.Message); }
        }

        // Together with the save, so nothing is kept that the save does not know
        private static void AfterCapture(StoreCareer __instance, StoreSaveData __result)
        {
            if (__result == null || I == null || I.path == null || __instance != Career) return;
            try
            {
                I.SaveOwn();
                I.WriteFile();
            }
            catch (Exception e) { L.LogWarning("File: " + e.Message); }
        }

        private void WriteFile()
        {
            if (path != FileOf || (!hired && !File.Exists(path))) return;
            string t = "hired " + (hired ? 1 : 0) + "\nshift " + (shift ? 1 : 0) + "\npaid " + paidDay + "\nday " + today + "\nstock " + stockSpent + "\n" + SkillLines();
            WriteChanged(path, t);
        }

        // The game saves every few seconds, the file is only written if something in it has changed
        private static void WriteChanged(string file, string text)
        {
            if (!File.Exists(file) || string.Join("\n", SlotFile.Peek(file)) != text.TrimEnd('\n')) SlotFile.Write(file, text);
        }

        private void OnSwitch(bool on)
        {
            since = 0f; version++; Unwatch(); Stop();
            if (on) return;
            Dismiss();
            if (sheet != null) { Destroy(sheet.gameObject); sheet = null; }
            // From here on the saves no longer write our file: note it now, together with a save, and read it again when switched on
            try { if (Ready && path == FileOf) { SaveOwn(); WriteFile(); Career.Save(); } } catch (Exception e) { L.LogWarning("Switch: " + e.Message); }
            // The workshop crew goes on with the same notes about PCs, so only her own are dropped
            path = null; ownOf = null; pricesOf = null; Crew.Withdraw(); if (engine != null) engine.ForgetOwn();
            Crew.LastOne();
        }

        // Leaving a save: machine numbers start again in every save, so nothing may be carried over
        private void Closed() { ownOf = null; pricesOf = null; ownBuilt.Clear(); Crew.Built.Clear(); Crew.Withdraw(); if (engine != null) engine.Forget(); }

        // ---------------------------------------------------------------- Money
        // What may be spent right now
        private long Free
        {
            get
            {
                long n = Shop.AvailableCashCents - Cents(buffer.Value);
                if (!bills.Value) return n;
                n -= BankShare.WeekDue;   // the flexible credit of Tikiz Bank
                int day = Career.Clock.Day;
                // The game does not know the wages of the people from these mods: the branch manager and the workshop crew
                if (hired && shift) n -= wage.Value * 100L * (paidDay == day ? 6 : 7);
                n -= Crew.WageWeek;
                for (int d = day; d < day + 7; d++)
                {
                    if (!Career.CalendarAmounts(d, out long rent, out long wages, out long loan, out long overdue)) continue;
                    n -= Math.Max(0L, rent) + Math.Max(0L, wages) + Math.Max(0L, loan) + Math.Max(0L, overdue);
                }
                return n;
            }
        }

        private void Worked()
        {
            int day = Career.Clock.Day;
            // Never below zero: without the money it is paid with the next piece of work
            if (paidDay == day || Shop.AvailableCashCents < wage.Value * 100L) return;
            paidDay = day;
            Shop.MasterAccrueCashierWages(wage.Value * 100L);
            Shop.MasterPayCashierWages(wage.Value * 100L);
        }

        private float notifyLate;
        private bool wasReady;

        // Finished repairs whose customer does not know yet get the "ready" mail, wherever the PC stands
        private void Unnotified()
        {
            if (Time.unscaledTime < notifyLate || engine == null || !Ready || !hired || !shift) return;
            notifyLate = Time.unscaledTime + 3f;
            foreach (PcStore.Bench.PcMobility pc in PcStore.SceneSet<PcStore.Bench.PcMobility>.Active)
                if (pc != null && Tikiz.Common.Game.Host(pc.Assembly) && pc.Assembly.RepairJobId > 0 && engine.NotifyIfDone(pc.Assembly, out string who))   // Host: a PC that is just arriving is not readable yet
                    Did(T("Kunde benachrichtigt, der PC ist fertig: ", "Customer told, the PC is ready: ") + who);
        }

        // xp: what this piece of work is worth in experience
        private void Did(string text, int xp = 2)
        {
            Worked();
            Learned(xp);
            last = text; version++;
            L.LogInfo("Day " + Career.Clock.Day + ": " + text);
            if (!notices.Value) return;
            try { if (StoreCareerHud.Instance != null && HudAnnounce != null) HudAnnounce.Invoke(StoreCareerHud.Instance, new object[] { T("Filialleitung", "Branch manager"), text, new Color(0.55f, 0.85f, 0.6f) }); }
            catch (Exception e) { L.LogWarning("Notice: " + e.Message); }
        }

        // ---------------------------------------------------------------- Work
        private void Update()
        {
            try { Watch(); } catch (Exception e) { L.LogWarning("View: " + e.Message); Unwatch(); }
            try { Trace(); } catch (Exception) { traceNext = Time.unscaledTime + 30f; }
            try { if (Ready) Handled(); } catch (Exception) { handledLook = Time.unscaledTime + 30f; }
            try { Unnotified(); } catch (Exception e) { notifyLate = Time.unscaledTime + 30f; L.LogWarning("Notify: " + e.Message); }
            try { Monitor(); } catch (Exception e) { screenBroken = true; L.LogWarning("Monitor in the office: " + e.Message); }
            try { Sheet(); } catch (Exception e) { sheetNext = Time.unscaledTime + 10f; L.LogWarning("Plan: " + e); }
            try { Note(); } catch (Exception e) { noteNext = Time.unscaledTime + 10f; L.LogWarning("Price note: " + e.Message); }
            try
            {
                if (!Ready) { since = 0f; wasReady = false; if (body != null) { Stop(); Dismiss(); } if ((Career == null || !Career.Initialized) && path != null) { path = null; Closed(); } return; }
                if (!wasReady) { wasReady = true; if (Crew.Here) pickNext = Mathf.Max(pickNext, Time.time + 2f); }
                if (engine != null) { if (!engine.Same(Shop)) { path = null; ownOf = null; } engine.JobsSelf = !orderParts.Value; }
                Load();
                if (path == null) { if (body != null) { Stop(); Dismiss(); } return; }
                LoadOwn();
                int day = Career.Clock.Day;
                if (day != today) { today = day; jobs = bought = orders = 0; spent = stockSpent = 0L; version++; }
                bool work = hired && shift && Unlocked && Career.Clock.Phase != ShopPhase.DailyReport && !(onlyOpen.Value && Career.Clock.Phase != ShopPhase.Open);
                try { ForCrew(work); } catch (Exception e) { crewNext = Time.unscaledTime + 30f; L.LogWarning("Workshop crew: " + e); }
                if (!hired || !shift || !Unlocked) { if (body != null) { Stop(); Dismiss(); } return; }
                ShopPhase ph = Career.Clock.Phase;
                if (ph == ShopPhase.DailyReport) { since = 0f; if (task.Count > 0) Stop(); return; }
                bool figure = Figure();
                if (task.Count > 0) { Step(); return; }
                // What was started is finished, even after closing time
                if (onlyOpen.Value && ph != ShopPhase.Open)
                {
                    since = 0f;
                    if (figure && Time.time >= pickNext) { pickNext = Time.time + 1f; if (AnyWork()) Resume(); }
                    return;
                }
                if (Time.time >= pickNext)
                {
                    pickNext = Time.time + 1f;
                    // At the computer everything that is due gets done, only customers interrupt
                    if (visit && atDesk) { if (Served()) return; }
                    else
                    {
                        if (Pick()) return;
                        // Not at once: what has just been finished may have made the next thing possible
                        if (figure && !atDesk && !resting && Time.time > taskOver + 2.5f) { Begin(ToOffice(), ""); return; }
                        if (Time.time <= taskOver + 2.5f) pickNext = Time.time + 0.4f;
                    }
                }
                if (figure && !atDesk) return;
                since += Time.deltaTime;
                if (since < OfficeSeconds) return;
                since = 0f;
                if (DoJob() || DoBusinessMail() || DoMoney() || DoJunk() || ReadMail() || DoComplaints()) { visit = true; return; }
                officeNext = Time.time + 30f * OfficeSeconds; urgentNext = Time.time + 20f;
                // First a look at what else there is to do, only then the way to the service desk
                if (visit) { visit = false; pickNext = 0f; if (figure && atDesk) return; }
                // Nothing left at the computer: wait at the service desk instead
                if (figure && atDesk) { Begin(ToRest(), T("geht zum Tresen und wartet", "walks to the desk and waits")); return; }
            }
            catch (Exception e) { since = -20f; L.LogWarning("Work: " + e); }
        }

        // ---------------------------------------------------------------- Employees page
        private static void AfterSignature(ref string __result)
        {
            if (I != null && I.enabled) __result += "/branch" + I.version + I.hired + I.shift;
        }

        private static void AfterEmployees(StoreManagementApp __instance)
        {
            if (I == null || !I.enabled || !Ready) return;
            // Game 1.6.0: the same page also shows the skills of one employee, our row does not belong there
            if (SkillsOf != null && SkillsOf.GetValue(__instance) is int of && of >= 0) return;
            try { I.Page(__instance); } catch (Exception e) { L.LogWarning("Employees page: " + e.Message); }
        }

        private void Page(StoreManagementApp app)
        {
            Load();
            if (path == null) return;
            string what = Money(wage.Value * 100L) + T(" pro Tag mit erledigter Arbeit. Nimmt Aufträge an, kauft PCs an und bestellt Ware und Teile. Was genau, stellst du unter Einstellungen, Tikiz-Mods ein.", " per productive day. Accepts jobs, buys trade-in PCs and orders stock and parts. Choose what exactly under Settings, Tikiz-Mods.");
            string action, state = "";
            Action click;
            bool can = Career.Cashier.LocalCanManage;
            if (!hired)
            {
                can = can && Unlocked && Shop.AvailableCashCents >= fee.Value * 100L;
                action = !Unlocked ? T("Erst einen Kassierer einstellen", "Hire a cashier first") : T("Filialleitung einstellen: ", "Hire branch manager: ") + Money(fee.Value * 100L);
                click = Hire;
            }
            else
            {
                action = shift ? T("Schicht beenden", "End shift") : T("Schicht beginnen", "Start shift");
                click = delegate { shift = !shift; version++; };
                long free = Free;
                state = T("Heute: ", "Today: ") + jobs + T(jobs == 1 ? " Auftrag" : " Aufträge", jobs == 1 ? " job" : " jobs") + ", " + bought + T(bought == 1 ? " Ankauf" : " Ankäufe", bought == 1 ? " purchase" : " purchases") + ", " + orders + T(orders == 1 ? " Bestellung" : " Bestellungen", orders == 1 ? " order" : " orders") + T(", ausgegeben ", ", spent ") + Money(spent) + T(". Darf noch ausgeben: ", ". May still spend: ") + Money(Math.Max(0L, free)) + "." + TradeFull() + (doing.Length > 0 ? T(" Gerade: ", " Now: ") + doing + "." : "") + (last.Length > 0 ? "\n" + T("Zuletzt: ", "Last: ") + last : "");
            }
            SkillsButton(app, Row(app, TitleNow, what, action, click, can, state));
        }

        // The game's own row. Later game versions add optional values at the end (1.6.0: a picture), those keep the game's default.
        private static Button Row(StoreManagementApp app, params object[] own)
        {
            ParameterInfo[] all = InfoRow.GetParameters();
            var a = new object[all.Length];
            for (int i = 0; i < a.Length; i++) a[i] = i < own.Length ? own[i] : all[i].HasDefaultValue ? all[i].DefaultValue : null;
            return InfoRow.Invoke(app, a) as Button;
        }

        private void Hire()
        {
            if (!Ready || path == null || hired || !Unlocked || !Shop.MasterDebit(fee.Value * 100L, "staff_hire")) return;
            Shop.MasterRecordPurchase(StoreExpense.Other, fee.Value * 100L);
            hired = shift = true; version++;
            string name = given; ResetSkills(); given = name;
            L.LogInfo("Hired");
        }
    }
}