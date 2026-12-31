// Umbau nach Vorlage: PC ausschlachten, Teile der gespeicherten Vorlage einbauen, System, Stresstest, ausschalten.
// Laeuft je PC eigenstaendig weiter, auch wenn der Spieler weggeht.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using Fusion;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        private ConfigEntry<string> planName;
        private ConfigEntry<bool> planTest;
        private readonly List<Rebuild> rebuilds = new List<Rebuild>();
        private readonly List<string> planNames = new List<string>();
        private List<int> planParts = new List<int>();
        private PcAssembly planFor;
        private float planNext;
        private string planBlock = "", planReason = "", planUsed = "";
        private bool planWeak;
        // PCs that are built from a plan of their own, by machine. The others follow the plan in the settings.
        private Dictionary<int, string> planOf = new Dictionary<int, string>();
        private int planMissing, planOpen, planInside;

        private Rebuild Running(PcAssembly a) { foreach (Rebuild r in rebuilds) if (!r.Done && r.A == a) return r; return null; }

        // ---- Vorlagen und Bestand
        private static string[] PlanNames()
        {
            var l = new List<string>();
            StoreCareer c = StoreCareer.Instance;
            if (c != null && c.BuildLibrary != null && c.BuildLibrary.IsReady) foreach (KeyValuePair<int, BuildPlan> p in c.BuildLibrary.All) l.Add(p.Value.Name.ToString());
            return l.ToArray();
        }

        private static List<KeyValuePair<string, List<int>>> Plans(PcAssembly a)
        {
            var l = new List<KeyValuePair<string, List<int>>>();
            StoreCareer c = StoreCareer.Instance;
            if (c == null || c.BuildLibrary == null || !c.BuildLibrary.IsReady) return l;
            foreach (KeyValuePair<int, BuildPlan> p in c.BuildLibrary.All)
            {
                var ids = new List<int>();
                foreach (int id in p.Value.PartIds)
                {
                    PartDefinition d = id > 0 ? a.Catalog.GetOrNull(id) : null;
                    if (d != null && Order(d.Category) < 99) ids.Add(id);
                }
                if (ids.Count > 0) l.Add(new KeyValuePair<string, List<int>>(p.Value.Name.ToString(), ids));
            }
            return l;
        }

        private static int Order(PartCategory c)
        {
            switch (c)
            {
                case PartCategory.Motherboard: return 0;
                case PartCategory.Cpu: return 1;
                case PartCategory.CpuCooler: return 2;
                case PartCategory.Ram: return 3;
                case PartCategory.Psu: return 4;
                case PartCategory.Storage: return 5;
                case PartCategory.Gpu: return 6;
                default: return 99;
            }
        }

        private static bool Fresh(PcAssembly a, int slot)
        {
            PartOrigin o = a.InstalledOrigin(slot);
            return PcAssembly.ShopOrigin(o) && PcAssembly.OriginCondition(o) == PartCondition.New && a.IsPartWorking(slot);
        }

        private static int Inside(PcAssembly a, int part)
        {
            int n = 0;
            foreach (SlotInfo s in a.Slots) if (a.GetInstalledPartId(s.Id) == part && Fresh(a, s.Id)) n++;
            return n;
        }

        private static int Times(List<int> l, int id) { int n = 0; foreach (int x in l) if (x == id) n++; return n; }

        // Was andere laufende Umbauten noch brauchen
        private int Promised(int part, PcAssembly except, bool jobsOnly = false) { return OwnPromised(part, except, jobsOnly) + Crew.Promised(BookName, part, except, jobsOnly); }

        // The workshop workers build at several benches at once, in a DLL of their own. Only there this is true.
        internal bool Team { get; set; }
        private string BookName { get; set; } = "";
        // Workers only: parts for a new PC that does not exist yet, somebody is on the way to start it (part, only customer jobs)
        internal Func<int, bool, int> Coming { get; set; }

        internal void Book(string name)
        {
            BookName = name; Crew.Apart[name] = before;
            Crew.Open(name, (part, pc, jobs) => OwnPromised(part, pc as PcAssembly, jobs), (part, pc, jobs) => OwnClaimed(part, pc as PcAssembly, jobs, true));
        }

        // Set aside for this job by the player in the mail app: the game has taken these off already
        private static int Reserved(PcAssembly a, int part) { return a.RepairJobId > 0 && a.WorkshopLedger != null ? a.WorkshopLedger.JobReservation(a.RepairJobId, part).New : 0; }

        // What open customer jobs still wait for is not for PCs without a customer. A PC that is being worked on keeps what it was promised.
        // At the player's own bench the player decides.
        private int JobsFirst(int part, PcAssembly a)
        {
            if (BookName == "bench" || a.RepairJobId != 0 || firm.Contains(a)) return 0;
            // Only the parts it was promised: a PC that has just been looked into may need more, and there the customers come first
            Rebuild r = Running(a);
            if (r != null && Times(r.Want, part) > 0) return 0;
            int n = Crew.JobNeed(part);
            return n == 0 ? 0 : Math.Max(0, n - Promised(part, null, true) - Claimed(part, null, true));
        }

        private int OwnPromised(int part, PcAssembly except, bool jobsOnly)
        {
            int n = 0;
            foreach (Rebuild r in rebuilds) if (!r.Done && r.A != except && Workable(r.A) && (!jobsOnly || r.A.RepairJobId != 0)) n += Math.Max(0, Times(r.Want, part) - Inside(r.A, part) - Reserved(r.A, part));
            if (Coming != null) n += Coming(part, jobsOnly);
            return n;
        }

        private void Look(PcAssembly a)
        {
            if (a == planFor && Time.unscaledTime < planNext) return;
            planFor = a; planNext = Time.unscaledTime + 0.4f;
            planNames.Clear(); planWeak = false; planBlock = ""; planReason = ""; planMissing = planOpen = planInside = 0; orderIds.Clear(); orderCounts.Clear(); orderUnits = comingUnits = 0; comingOnTheRoad = JobsWait = false; planParts = new List<int>();
            string gaps = "";
            if (IsRepair(a)) { LookRepair(a); return; }
            if (IsRefurb(a)) { LookRefurb(a); return; }
            foreach (KeyValuePair<string, List<int>> p in Plans(a)) planNames.Add(p.Key);
            if (planNames.Count == 0) { planBlock = T("Noch keine Vorlage gespeichert.", "No build plan saved yet."); return; }
            if (planOf.TryGetValue(a.MachineId, out string own) && planNames.Contains(own)) planUsed = own;
            else { if (!planNames.Contains(planName.Value)) planName.Value = planNames[0]; planUsed = planName.Value; }
            foreach (KeyValuePair<string, List<int>> p in Plans(a)) if (p.Key == planUsed) { planParts = p.Value; break; }
            ShopProgress s = a.WorkshopLedger;
            if (s == null || !s.IsReady) { planBlock = T("Werkstattlager ist noch nicht bereit.", "Workshop storage is not ready yet."); return; }
            var ids = new List<int>(planParts);
            ids.Sort((x, y) => Order(a.Catalog.GetOrNull(x).Category).CompareTo(Order(a.Catalog.GetOrNull(y).Category)));
            int missing = 0; bool board = false, cpu = false; int shownId = 0;
            foreach (int id in ids)
            {
                PartDefinition d = a.Catalog.GetOrNull(id);
                if (d.Category == PartCategory.Motherboard) board = true;
                if (d.Category == PartCategory.Cpu) cpu = true;
                if (id == shownId) continue;
                shownId = id;
                int need = Times(ids, id), inside = Math.Min(need, Inside(a, id)), open = need - inside;
                int have = s.FreeBuildActive ? open : Math.Max(0, s.AvailablePartCount(id, PartCondition.New) - Promised(id, a) - Claimed(id, a) - JobsFirst(id, a));
                int gap = Math.Max(0, open - have);
                missing += gap; planOpen += open; planInside += inside;
                LookOrder(a, s, id, open, gap);
                if (gap > 0) gaps += (gaps.Length > 0 ? ", " : "") + (gap > 1 ? gap + "x " : "") + d.displayName;
            }
            // A PC built from scratch has used up its case. With the missing parts comes a case for the next one, if none is left.
            if (spareCase != null && spareCase.Value && orderUnits > 0 && a.TradeInId == 0 && a.RepairJobId == 0 && !a.IsTheShopPc && a.InstalledCase != null)
            {
                int c = a.InstalledCase.partId;
                var road = s.GetComponent<DeliveryService>();
                if (s.WorkshopPartUnlocked(a.InstalledCase) && s.AvailablePartCount(c, PartCondition.New) + (road != null ? road.IncomingUnits(c) : 0) + s.PhysicalUnitsForJob(c) <= 0) { orderIds.Add(c); orderCounts.Add(1); orderUnits++; }
            }
            PriceOrder(s);
            if (a.IsTheShopPc) planBlock = T("Das ist dein Laden-PC, der bleibt, wie er ist.", "This is your shop PC, it stays as it is.");
            else if (a.RepairJobId != 0) planBlock = T("Kunden-PCs werden nicht umgebaut. Reparieren ist in den Einstellungen aus.", "Customer PCs are not rebuilt. Repairing is off in the settings.");
            else if (PcAssembly.OriginCondition(a.CaseOrigin) == PartCondition.Broken) planBlock = T("Das Gehäuse ist defekt, so wäre der PC unverkäuflich.", "The case is broken, so the PC could not be sold.");
            else if (!board || !cpu) planBlock = T("Der Vorlage fehlt Mainboard oder CPU.", "The plan has no motherboard or CPU.");
            else { planBlock = Weak(a.Catalog, planParts); planWeak = planBlock.Length > 0; }
            planReason = planBlock; planMissing = missing;
            if (planBlock.Length == 0 && missing > 0) planBlock = T("Fehlt neu im Werkstattlager: ", "Missing new in workshop storage: ") + gaps;
        }

        // Waehrend eine Umbau-Anfrage laeuft, zaehlt ein Karton in der Hand nicht (der Spieler kann ja laengst woanders sein).
        private static bool BeforeCarried(ref CarriedObject __result)
        {
            if (I == null || !I.handsFree) return true;
            __result = null; return false;
        }

        private bool handsFree;

        private bool CanInstall(PcAssembly a, int slot, int part, out string why)
        {
            handsFree = true;
            try { return a.ValidateInstall(slot, part, a.Runner.LocalPlayer, out why); } finally { handsFree = false; }
        }

        private void DoInstall(PcAssembly a, int slot, int part, PartCondition condition = PartCondition.New)
        {
            handsFree = true;
            try { a.RequestInstall(slot, part, condition); } finally { handsFree = false; }
        }

        private sealed class Halt : Exception { public Halt(string m) : base(m) { } }

        private partial class Rebuild
        {
            internal readonly PcAssembly A;
            internal readonly List<int> Want;
            internal readonly string Name;
            internal readonly List<string> Log = new List<string>();
            internal string Text = T("Startet.", "Starting.");
            internal bool Stop, Done, Ok;
            internal float ShowUntil;
            protected readonly Plugin p;
            protected readonly bool test;
            protected readonly int trade;
            protected int soldCount;
            protected long soldCents;
            protected static readonly MethodInfo StartTimer = AccessTools.Method(typeof(PcAssembly), "StartSoftwareTimer");
            protected static readonly MethodInfo SetDocument = AccessTools.PropertySetter(typeof(PcAssembly), "DocumentVersion");
            protected static readonly MethodInfo SetThermal = AccessTools.PropertySetter(typeof(PcAssembly), "ThermalVersion");
            protected static readonly MethodInfo SetTest = AccessTools.PropertySetter(typeof(PcAssembly), "LoadTestTimer");
            protected static readonly FieldInfo Heat = AccessTools.Field(typeof(PcAssembly), "masterTemperature");
            protected static readonly FieldInfo Peak = AccessTools.Field(typeof(PcAssembly), "testPeak");

            internal Rebuild(Plugin plugin, PcAssembly a, string plan, List<int> want, bool withTest)
            {
                p = plugin; A = a; Want = want; test = withTest; trade = a.TradeInId;
                Name = a.DisplayBuildName + " > " + plan;
            }

            protected PlayerRef Me { get { return A.Runner.LocalPlayer; } }
            // What a repair does differently from a rebuild
            protected virtual bool Sells { get { return true; } }
            protected virtual bool Guard { get { return true; } }
            protected virtual bool Tested { get { return A.SaleLoadTested; } }
            // Game update of 16.12.2026: RAM and SSD upgrades, guided faults and simple dead PCs only need the start test
            // (RepairRules.NeedsLoadTest). Then no stress test is installed or run.
            protected virtual bool NeedsTest { get { return true; } }
            protected virtual string Head { get { return Ok ? T("Umbau fertig", "Rebuild finished") : T("Umbau angehalten", "Rebuild stopped"); } }

            protected void Say(string t)
            {
                Text = t; L.LogInfo("[" + Name + "] " + t);
                Log.Insert(0, t); if (Log.Count > 14) Log.RemoveAt(14);
            }

            internal IEnumerator Run()
            {
                Shared.Busy.Add(A);
                yield return null;
                var stack = new Stack<IEnumerator>(); stack.Push(Main());
                while (stack.Count > 0)
                {
                    // The branch manager is not at this PC right now
                    if (!Stop && Host(A) && p.Away != null && p.Away(A)) { yield return null; continue; }
                    object next = null; bool more = false;
                    try
                    {
                        if (Stop) throw new Halt(T("Gestoppt.", "Stopped."));
                        if (!Workable(A)) throw new Halt(Host(A) || A == null || A.Object == null || !A.Object.IsValid ? T("Der PC ist nicht mehr da.", "The PC is gone.") : T("Als Mitspieler arbeitet der Autopilot nur, solange du an der Werkbank bist.", "As a guest the autopilot only works while you are at the bench."));
                        if (trade != 0 && A.TradeInId == 0) throw new Halt(T("Der Ankauf-Status ist weg, angehalten.", "Trade-in status is gone, stopped."));
                        more = stack.Peek().MoveNext(); next = more ? stack.Peek().Current : null;
                    }
                    catch (Halt h) { Say(h.Message); Dump(); break; }
                    catch (Exception e) { L.LogError(e); Say(T("Fehler, angehalten. Siehe Protokoll.", "Error, stopped. See the log.")); Dump(); break; }
                    if (!more) { stack.Pop(); continue; }
                    if (next is IEnumerator child) { stack.Push(child); continue; }
                    yield return next;
                }
                Shared.Busy.Remove(A);
                Quiet();
                Done = true; ShowUntil = Time.unscaledTime + 30f; p.tileNext = 0f;
                if (!Stop) p.Announce(Head, Name + ": " + Text, Ok);
            }

            // Genauer Zustand ins Protokoll, damit sich ein Fehler auch aus der Ferne nachvollziehen laesst
            protected void Dump()
            {
                try
                {
                    if (!Workable(A)) return;
                    var s = new System.Text.StringBuilder("State: machine " + A.MachineId + ", case " + A.CasePartId + ", tradeIn " + (A.TradeInId != 0) + ", dusty " + A.TradeInDusty + "/" + A.HasDust + ", power " + (bool)A.PowerSwitchOn + "/" + (bool)A.IsPoweredOn
                        + ", boot " + A.LastBootSymptom + ", software " + A.SoftwareOperation + ", system " + A.HasSystem + ", test " + (bool)A.LoadTestInstalled + "/" + A.LoadTestRunning + "/" + A.SaleLoadTested + ", mounting " + A.MountingBoardPartId + ", near " + Near() + ", plan " + string.Join("+", Want));
                    foreach (SlotInfo q in Copy())
                        s.Append("\n  slot " + q.Id + " " + q.Category + " part " + A.GetInstalledPartId(q.Id) + " " + A.InstalledOrigin(q.Id) + (A.IsPartWorking(q.Id) ? "" : " broken") + (q.HasLatch ? " latch " + (A.IsLatchOpen(q.Id) ? "open" : "closed") : "")
                            + (q.PostFastenerCount > 0 ? " screws " + A.GetFastenerMask(q.Id) + "/" + q.FullPostFastenerMask : "") + (q.PreFastenerCount > 0 ? " standoffs " + A.GetPreFastenerMask(q.Id) + "/" + q.FullPreFastenerMask : "") + (q.Category == PartCategory.Cpu ? " paste " + A.GetPasteState(q.Id) : ""));
                    ShopProgress shop = A.WorkshopLedger;
                    if (shop != null) foreach (int id in new HashSet<int>(Want)) s.Append("\n  stock " + id + ": " + shop.AvailablePartCount(id, PartCondition.New) + " new");
                    L.LogInfo(s.ToString());
                }
                catch (Exception e) { L.LogWarning("State: " + e.Message); }
            }

            // Without the player at the bench the autopilot sets the PC's state itself. Only the host may do that.
            protected void StayNear()
            {
                if (!Near() && !A.HasStateAuthority) throw new Halt(T("Als Mitspieler arbeitet der Autopilot nur, solange du an der Werkbank bist.", "As a guest the autopilot only works while you are at the bench."));
            }

            protected IEnumerator Pause(float sec)
            {
                float end = Time.time + Mathf.Max(0.05f, sec);
                while (Time.time < end) yield return null;
            }

            protected IEnumerator Until(Func<bool> ready, float sec, string error)
            {
                float end = Time.time + sec;
                while (!ready())
                {
                    if (Time.time > end) { if (error == null) yield break; throw new Halt(error); }
                    yield return null;
                }
            }

            protected static string Clear(string why)
            {
                string t = Why(why);
                if (t.Length > 0 && t.IndexOf(' ') < 0) try { t = StoreText.Resolve(t); } catch (Exception) { }
                return t;
            }

            protected static bool On(PcAssembly a) { return (bool)a.IsPoweredOn || (bool)a.PowerSwitchOn; }

            protected IEnumerator Power(bool on)
            {
                if (on ? On(A) : !On(A)) yield break;
                p.ownPower = true;
                try { A.RequestSetPower(on); } finally { p.ownPower = false; }
                yield return Until(() => on ? (bool)A.PowerSwitchOn : !On(A), 3f, on ? T("Der PC ließ sich nicht einschalten.", "The PC did not switch on.") : T("Der PC ließ sich nicht ausschalten.", "The PC did not switch off."));
                yield return Pause(0.2f);
            }

            protected IEnumerator Screws(int id, FastenerPhase phase, bool fit)
            {
                if (!A.TryGetSlot(id, out SlotInfo s)) yield break;
                int n = phase == FastenerPhase.PreInstall ? s.PreFastenerCount : s.PostFastenerCount;
                for (int k = 0; k < n; k++)
                {
                    float g = A.GetFastenerProgress(id, k, phase);
                    if (fit ? g >= 1f : g <= 0f) continue;
                    if (!A.ValidateFastener(id, k, phase, fit, Me, out string why)) throw new Halt(Kind(s.Category) + T(", Schraube: ", ", screw: ") + Clear(why));
                    yield return HoldScrew(id, k, phase, fit, g);
                    A.RequestSetFastener(id, k, phase, fit);
                    int kk = k;
                    yield return Until(() => fit ? A.GetFastenerProgress(id, kk, phase) >= 1f : A.GetFastenerProgress(id, kk, phase) <= 0f, 3f, Kind(s.Category) + T(": Schraube bewegt sich nicht.", ": the screw does not move."));
                    EndHold();
                    yield return Pause(ScrewGap);
                }
            }

            protected IEnumerator Latch(int id, bool openIt)
            {
                if (!A.TryGetSlot(id, out SlotInfo s) || !s.HasLatch || A.IsLatchOpen(id) == openIt) yield break;
                if (!A.ValidateLatch(id, openIt, Me, out string why)) throw new Halt(Kind(s.Category) + T(", Hebel: ", ", lever: ") + Clear(why));
                yield return Pause(p.byHand.Value ? 0.25f : 0.05f);
                A.RequestSetLatch(id, openIt);
                yield return Until(() => A.IsLatchOpen(id) == openIt, 3f, Kind(s.Category) + T(": Hebel bewegt sich nicht.", ": the lever does not move."));
                yield return Pause(ScrewGap);
            }

            protected bool OtherPart(int id)
            {
                foreach (SlotInfo s in A.Slots) if (s.Id != id && A.GetInstalledPartId(s.Id) > 0) return true;
                return false;
            }

            // Gleich nach dem Ausbau verkaufen, damit auch bei einem abgebrochenen Umbau nichts liegen bleibt
            protected IEnumerator SellNow(int part, PartCondition c)
            {
                if (c == PartCondition.Broken ? !p.sellBroken.Value : c != PartCondition.Used || !p.sellUsed.Value) yield break;
                if (!Server(A.WorkshopLedger)) yield break;
                var one = new Dictionary<long, int> { { Seller.Code(part, c), 1 } };
                var seller = new Seller();
                yield return seller.Sell(A.WorkshopLedger, one, c == PartCondition.Broken, c == PartCondition.Used, () => Stop);
                soldCount += seller.Count; soldCents += seller.Cents;
            }

            // Nach einer Unterbrechung kann ein Hebel offen oder eine Schraube lose sein. Erst alles Eingebaute fertig machen.
            protected IEnumerator Settle()
            {
                foreach (SlotInfo s in Copy())
                {
                    if (s.Category == PartCategory.CasePanel || A.GetInstalledPartId(s.Id) == 0) continue;
                    if (s.HasLatch && A.IsLatchOpen(s.Id)) yield return Latch(s.Id, false);
                    if (s.PostFastenerCount > 0 && A.GetFastenerMask(s.Id) != s.FullPostFastenerMask) yield return Screws(s.Id, FastenerPhase.PostInstall, true);
                }
            }

            protected IEnumerator TakeOut(int id)
            {
                int tries = 0;
                while (A.GetInstalledPartId(id) != 0)
                {
                    if (++tries > 40 || !A.TryGetSlot(id, out SlotInfo s)) throw new Halt(T("Ausbau hängt fest.", "Removal is stuck."));
                    int first = Before(A, s);
                    if (first >= 0) { yield return TakeOut(first); continue; }
                    int part = A.GetInstalledPartId(id);
                    if (Guard && part > 0 && !OtherPart(id)) throw new Halt(T("Sicherheitsstopp: ", "Safety stop: ") + Label(A, s) + T(" ist das letzte Teil, der Ankauf-Status ginge verloren.", " is the last part, the trade-in status would be lost."));
                    Say(T("Baue aus: ", "Removing: ") + Label(A, s));
                    if (!A.ValidateRemovalAccess(id, Me, out string why)) throw new Halt(Label(A, s) + ": " + Clear(why));
                    yield return Screws(id, FastenerPhase.PostInstall, false);
                    yield return Latch(id, true);
                    if (!A.ValidateRemove(id, Me, out why)) throw new Halt(Label(A, s) + ": " + Clear(why));
                    PartCondition c = A.IsPartWorking(id) ? PcAssembly.OriginCondition(A.InstalledOrigin(id)) : PartCondition.Broken;
                    string label = Label(A, s);
                    yield return Hold();
                    A.RequestRemove(id);
                    yield return Until(() => A.GetInstalledPartId(id) == 0, 3f, label + T(" ging nicht raus. Ist das Werkstattlager voll?", " did not come out. Is the workshop storage full?"));
                    if (Sells && part > 0 && s.Category != PartCategory.Usb) yield return SellNow(part, c);
                    yield return Pause(PartGap);
                }
            }

            // Was schon richtig und neu eingebaut ist, bleibt drin.
            protected HashSet<int> Keeps(List<int> open)
            {
                open.Clear(); open.AddRange(Want);
                var keep = new HashSet<int>(); int boardSlot = -1; bool boardOk = false;
                foreach (SlotInfo s in A.Slots)
                {
                    if (s.Category != PartCategory.Motherboard) continue;
                    boardSlot = s.Id;
                    int id = A.GetInstalledPartId(s.Id);
                    if (id > 0 && Fresh(A, s.Id) && open.Remove(id)) { keep.Add(s.Id); boardOk = true; }
                }
                foreach (SlotInfo s in A.Slots)
                {
                    if (s.Category == PartCategory.Motherboard || Order(s.Category) >= 99) continue;
                    if (s.HostSlotId == boardSlot && Order(s.Category) >= 1 && Order(s.Category) <= 3 && !boardOk) continue;
                    if (s.Category == PartCategory.Gpu && !boardOk) continue;
                    int id = A.GetInstalledPartId(s.Id);
                    if (id <= 0 || !Fresh(A, s.Id)) continue;
                    if (s.Category == PartCategory.CpuCooler && !PasteGood(s)) continue;
                    if (open.Remove(id)) keep.Add(s.Id);
                }
                return keep;
            }

            protected bool PasteGood(SlotInfo cooler)
            {
                foreach (int q in cooler.PrereqIds)
                    if (A.TryGetSlot(q, out SlotInfo c) && c.Category == PartCategory.Cpu && !A.HasGoodPaste(q)) return false;
                return true;
            }

            protected IEnumerator Paste(SlotInfo cooler)
            {
                foreach (int q in cooler.PrereqIds)
                {
                    if (!A.TryGetSlot(q, out SlotInfo c) || c.Category != PartCategory.Cpu) continue;
                    if (A.HasGoodPaste(q)) continue;
                    string why;
                    if (A.GetPasteState(q) != PasteState.None)
                    {
                        Say(T("Alte Wärmeleitpaste weg.", "Cleaning off old thermal paste."));
                        if (!A.ValidateCleanPaste(q, Me, out why)) throw new Halt(T("Paste reinigen: ", "Clean paste: ") + Clear(why));
                        yield return Hold();
                        A.RequestCleanPaste(q);
                        yield return Until(() => A.GetPasteState(q) == PasteState.None, 3f, T("Alte Wärmeleitpaste ging nicht ab.", "Old thermal paste did not come off."));
                        yield return Pause(PartGap);
                    }
                    Say(T("Neue Wärmeleitpaste drauf.", "Applying new thermal paste."));
                    if (!A.ValidateApplyPaste(q, Me, out why)) throw new Halt(T("Wärmeleitpaste: ", "Thermal paste: ") + Clear(why));
                    yield return Hold();
                    A.RequestApplyPaste(q);
                    yield return Until(() => A.HasGoodPaste(q), 3f, T("Wärmeleitpaste wurde nicht aufgetragen.", "Thermal paste was not applied."));
                    yield return Pause(PartGap);
                }
            }

            protected IEnumerator Mounting(SlotInfo s, MotherboardDefinition board)
            {
                if (!board.HasSameMountingLayout(A.GetMountingBoard(s.Id)))
                {
                    if (AnyStandoff(A, s)) { Say(T("Alte Abstandshalter raus.", "Removing old standoffs.")); yield return Screws(s.Id, FastenerPhase.PreInstall, false); }
                    if (!A.ValidateMountingBoard(board.partId, Me, out string why)) throw new Halt(T("Mainboard-Halterung: ", "Motherboard mounting: ") + Clear(why));
                    A.RequestMountingBoard(board.partId);
                    yield return Until(() => A.MountingBoardPartId == board.partId, 3f, T("Mainboard-Halterung wurde nicht übernommen.", "Motherboard mounting was not accepted."));
                    yield return Pause(PartGap);
                }
                if (A.TryGetSlot(s.Id, out SlotInfo now) && A.GetPreFastenerMask(now.Id) != now.FullPreFastenerMask)
                {
                    Say(T("Abstandshalter rein.", "Fitting standoffs."));
                    yield return Screws(now.Id, FastenerPhase.PreInstall, true);
                }
            }

            // RAM-Paare gehoeren in den 2. und 4. Steckplatz
            protected List<SlotInfo> Places(PartCategory c, int count)
            {
                var l = new List<SlotInfo>();
                foreach (SlotInfo s in A.Slots) if (s.Category == c) l.Add(s);
                l.Sort((x, y) => x.Id.CompareTo(y.Id));
                if (c == PartCategory.Ram && l.Count == 4 && count <= 2) { SlotInfo a0 = l[0], a1 = l[1]; l[0] = a1; l[1] = l[3]; SlotInfo a2 = l[2]; l[2] = a0; l[3] = a2; }
                return l;
            }

            protected IEnumerator Install(int part)
            {
                PartDefinition d = A.Catalog.GetOrNull(part);
                int count = 0;
                foreach (int w in Want) if (A.Catalog.GetOrNull(w).Category == d.Category) count++;
                SlotInfo slot = default(SlotInfo); bool found = false;
                foreach (SlotInfo s in Places(d.Category, count)) if (A.GetInstalledPartId(s.Id) == 0) { slot = s; found = true; break; }
                if (!found) throw new Halt(T("Kein freier Platz für ", "No free slot for ") + Kind(d.Category) + " " + d.displayName + ".");
                yield return InstallAt(slot, part, PartCondition.New);
            }

            protected IEnumerator InstallAt(SlotInfo slot, int part, PartCondition condition)
            {
                PartDefinition d = A.Catalog.GetOrNull(part);
                Say(T("Baue ein: ", "Fitting: ") + Kind(d.Category) + " " + d.displayName);
                if (d is MotherboardDefinition board) { yield return Mounting(slot, board); A.TryGetSlot(slot.Id, out slot); }
                if (d.Category == PartCategory.CpuCooler) yield return Paste(slot);
                yield return Latch(slot.Id, true);
                int id = slot.Id;
                if (!p.CanInstall(A, id, part, out string why)) throw new Halt(d.displayName + ": " + Clear(why));
                if (!A.ValidateOwnedPart(part, condition, out why)) throw new Halt(d.displayName + T(" fehlt im Werkstattlager.", " is missing in workshop storage."));
                yield return Hold();
                p.DoInstall(A, id, part, condition);
                yield return Until(() => A.GetInstalledPartId(id) == part, 3f, T("Das Spiel hat den Einbau abgelehnt: ", "The game refused the part: ") + d.displayName);
                yield return Pause(PartGap);
                yield return Latch(id, false);
                if (slot.PostFastenerCount > 0) Say(T("Schrauben fest: ", "Tightening screws: ") + Kind(d.Category));
                yield return Screws(id, FastenerPhase.PostInstall, true);
            }

            protected IEnumerator InstallOpen(PartCategory only)
            {
                var open = new List<int>();
                for (int i = 0; i < 40; i++)
                {
                    Keeps(open);
                    if (only != PartCategory.None) open.RemoveAll(x => A.Catalog.GetOrNull(x).Category != only);
                    if (open.Count == 0) yield break;
                    open.Sort((x, y) => Order(A.Catalog.GetOrNull(x).Category).CompareTo(Order(A.Catalog.GetOrNull(y).Category)));
                    yield return Install(open[0]);
                }
                throw new Halt(T("Einbau hängt fest.", "Fitting is stuck."));
            }

            protected virtual IEnumerator Main()
            {
                yield return Body();
                string sold = soldCount > 0 ? " " + soldCount + (soldCount == 1 ? T(" Teil", " part") : T(" Teile", " parts")) + T(" verkauft: ", " sold: ") + Money(soldCents) + "." : "";
                Ok = true;
                Say((!test ? T("Fertig umgebaut.", "Rebuild done.") : A.ReadyForSale ? T("Fertig, kann in den Verkauf.", "Done, ready for sale.") : T("Umgebaut, aber noch nicht verkaufsbereit: ", "Rebuilt, but not ready for sale yet: ") + Clear(A.SaleReadinessIssue)) + sold);
                if (test && !A.ReadyForSale) Ok = false;
            }

            protected IEnumerator CloseUp()
            {
                // 4. Staub
                var dusty = new List<int>(); A.GetDustKeys(dusty);
                bool blown = dusty.Count > 0;
                foreach (int q in dusty)
                {
                    Say(T("Staub: ", "Dust: ") + (A.TryGetSlot(q, out SlotInfo part) ? Kind(part.Category) : "PC"));
                    yield return Blow(q);
                }
                if (blown) Quiet();
                if (A.HasDust) throw new Halt(T("Es liegt noch Staub im PC.", "There is still dust in the PC."));
                // 5. Deckel
                foreach (SlotInfo s in Copy())
                {
                    if (s.Category != PartCategory.CasePanel) continue;
                    if (A.GetInstalledPartId(s.Id) == 0)
                    {
                        Say(T("Gehäusedeckel drauf.", "Refitting the case panel."));
                        if (!p.CanInstall(A, s.Id, -1, out string why)) throw new Halt(T("Deckel: ", "Panel: ") + Clear(why));
                        int id = s.Id;
                        yield return Hold();
                        p.DoInstall(A, id, -1);
                        yield return Until(() => A.GetInstalledPartId(id) == -1, 3f, T("Der Deckel ging nicht drauf.", "The panel did not go on."));
                        yield return Pause(PartGap);
                    }
                    yield return Screws(s.Id, FastenerPhase.PostInstall, true);
                }
            }

            // 0. Ankauf-PC reinigen, wie mit dem Knopf links an der Werkbank
            protected IEnumerator Clean()
            {
                if (!p.clean.Value || !A.TradeInDusty) yield break;
                Say(T("Ankauf-PC wird gereinigt.", "Cleaning the trade-in PC."));
                if (!A.TradeInCleaning)
                {
                    if (!A.ValidateTradeInClean(out string why)) throw new Halt(T("Reinigung: ", "Cleaning: ") + Clear(why));
                    A.RequestTradeInClean();
                }
                yield return Until(() => !A.TradeInDusty, 15f, T("Die Reinigung wurde nicht fertig.", "Cleaning did not finish."));
            }

            protected IEnumerator Body()
            {
                yield return Power(false);
                yield return Clean();

                var open = new List<int>();
                HashSet<int> keep = Keeps(open);
                bool work = open.Count > 0;
                foreach (SlotInfo s in Copy()) if (Order(s.Category) < 99 && A.GetInstalledPartId(s.Id) > 0 && !keep.Contains(s.Id)) work = true;
                bool dust = A.HasDust, loose = false;
                foreach (SlotInfo s in Copy()) if (s.Category != PartCategory.CasePanel && A.GetInstalledPartId(s.Id) != 0 && ((s.PostFastenerCount > 0 && A.GetFastenerMask(s.Id) != s.FullPostFastenerMask) || (s.HasLatch && A.IsLatchOpen(s.Id)))) loose = true;

                if (work || dust || loose)
                    foreach (SlotInfo s in Copy()) if (s.Category == PartCategory.CasePanel) yield return TakeOut(s.Id);

                // 1. Laufwerk zuerst, damit der Ankauf-Status sicher bleibt
                bool drives = false;
                foreach (int w in Want) if (A.Catalog.GetOrNull(w).Category == PartCategory.Storage) drives = true;
                foreach (SlotInfo s in Copy())
                {
                    if (!drives || s.Category != PartCategory.Storage || A.GetInstalledPartId(s.Id) <= 0 || keep.Contains(s.Id)) continue;
                    if (!OtherPart(s.Id)) yield return InstallOpen(PartCategory.Psu);
                    yield return TakeOut(s.Id);
                }
                if (drives) yield return InstallOpen(PartCategory.Storage);

                // 2. Rest raus
                for (int i = 0; i < 40; i++)
                {
                    keep = Keeps(open);
                    int next = -1;
                    foreach (SlotInfo s in Copy()) if (Order(s.Category) < 99 && s.Category != PartCategory.Motherboard && A.GetInstalledPartId(s.Id) > 0 && !keep.Contains(s.Id)) { next = s.Id; break; }
                    if (next < 0) foreach (SlotInfo s in Copy()) if (s.Category == PartCategory.Motherboard && A.GetInstalledPartId(s.Id) > 0 && !keep.Contains(s.Id)) { next = s.Id; break; }
                    if (next < 0) break;
                    yield return TakeOut(next);
                }

                // 3. Neue Teile rein, dann alles fest
                yield return Settle();
                yield return InstallOpen(PartCategory.None);
                yield return Settle();

                yield return CloseUp();
                if (test) yield return Software();
            }

            // Fenster auf dem Monitor der Werkbank: 1 = Stick, 2 = Stresstest, 3 = Virus Remover wird installiert, 4 = Virenscanner. Je Abschnitt einmal, damit man sie auch zumachen kann.
            protected static readonly FieldInfo MonitorDesktop = AccessTools.Field(typeof(CustomerPcMonitor), "desktop");
            protected static readonly FieldInfo DeskMachine = AccessTools.Field(typeof(CustomerPcDesktop), "machine");
            protected static readonly FieldInfo UsbWindow = AccessTools.Field(typeof(CustomerPcDesktop), "usbWindow");
            protected static readonly FieldInfo InstallWindow = AccessTools.Field(typeof(CustomerPcDesktop), "installerWindow");
            protected static readonly FieldInfo ScanWindow = AccessTools.Field(typeof(CustomerPcDesktop), "scannerWindow");
            protected static readonly FieldInfo LoadWindow = AccessTools.Field(typeof(CustomerPcDesktop), "loadWindow");
            protected static readonly MethodInfo OpenTest = AccessTools.Method(typeof(CustomerPcDesktop), "OpenLoadTest");
            // Repair: first the stress test, new thermal paste only if the PC does not get through it
            protected bool pasteLater, pasteFailed;

            private bool BadPaste()
            {
                foreach (SlotInfo s in Copy()) if (s.Category == PartCategory.Cpu && A.GetInstalledPartId(s.Id) > 0 && !A.HasGoodPaste(s.Id)) return true;
                return false;
            }

            protected int view, viewed;
            protected float viewNext;

            internal void Show()
            {
                // The game closes all windows while there is no desktop
                if (viewed != 0 && Workable(A) && !A.DesktopReady) viewed = 0;
                if (view == viewed || Time.unscaledTime < viewNext) return;
                viewNext = Time.unscaledTime + 0.2f;
                try
                {
                    if (!Workable(A) || !A.DesktopReady) return;
                    PcMobility m = A.GetComponent<PcMobility>();
                    CustomerPcMonitor screen = m != null ? CustomerPcMonitor.ForBench(m.CurrentBenchId) : null;
                    var desk = screen != null ? MonitorDesktop.GetValue(screen) as CustomerPcDesktop : null;
                    if (desk == null || !desk.isActiveAndEnabled || (PcAssembly)DeskMachine.GetValue(desk) != A) return;
                    var usb = UsbWindow.GetValue(desk) as Michsky.DreamOS.WindowManager;
                    var load = LoadWindow.GetValue(desk) as Michsky.DreamOS.WindowManager;
                    if (usb == null || load == null || !usb.transform.parent.gameObject.activeInHierarchy) return;
                    viewed = view;
                    var windows = new[] { usb, InstallWindow.GetValue(desk) as Michsky.DreamOS.WindowManager, ScanWindow.GetValue(desk) as Michsky.DreamOS.WindowManager };
                    Michsky.DreamOS.WindowManager wanted = view == 1 ? windows[0] : view == 3 ? windows[1] : view == 4 ? windows[2] : null;
                    foreach (Michsky.DreamOS.WindowManager w in windows) if (w != null && w != wanted && w.isOn) w.CloseWindow();
                    if (wanted != null && !wanted.isOn) wanted.OpenWindow();
                    if (view == 2 && !load.isOn) OpenTest.Invoke(desk, null);
                    L.LogInfo("[" + Name + "] Monitor zeigt " + (view == 1 ? "Stick" : view == 2 ? "Stresstest" : view == 3 ? "Installation" : view == 4 ? "Virenscanner" : "Desktop"));
                }
                catch (Exception e) { viewed = view; L.LogWarning("Monitor: " + e.Message); }
            }

            protected List<SlotInfo> Copy() { return new List<SlotInfo>(A.Slots); }

            internal bool Near()
            {
                NetworkObject o;
                return A.Runner.TryGetPlayerObject(Me, out o) && o != null && Vector3.Distance(o.transform.position, A.transform.position) < 4.5f;
            }

            protected static void Bump(MethodInfo set, PcAssembly a, int now) { set.Invoke(a, new object[] { now + 1 }); }

            protected IEnumerator Software()
            {
                int usbSlot = -1;
                if (!(A.HasSystem && ((bool)A.LoadTestInstalled || !NeedsTest)))
                {
                    foreach (SlotInfo s in Copy()) if (s.Category == PartCategory.Usb) { usbSlot = s.Id; if (A.GetInstalledPartId(s.Id) > 0) break; }
                    if (usbSlot < 0) throw new Halt(T("Kein USB-Anschluss gefunden.", "No USB port found."));
                    if (A.GetInstalledPartId(usbSlot) == 0)
                    {
                        int stick = 0;
                        foreach (PartDefinition d in A.WorkshopLedger.Parts.Parts) if (d is UsbDefinition) { stick = d.partId; break; }
                        Say(T("Werkstattstick rein.", "Plugging in the workshop stick."));
                        if (!p.CanInstall(A, usbSlot, stick, out string why)) throw new Halt(T("Stick: ", "Stick: ") + Clear(why));
                        yield return Hold();
                        p.DoInstall(A, usbSlot, stick);
                        yield return Until(() => A.GetInstalledPartId(usbSlot) == stick, 3f, T("Der Stick ging nicht rein.", "The stick did not go in."));
                        yield return Pause(PartGap);
                    }
                }
                Say(T("PC startet.", "PC is starting."));
                yield return Power(true);
                yield return Until(() => A.DesktopReady || A.StartedFromUsb, 12f, null);
                if (!A.DesktopReady && !A.StartedFromUsb) throw new Halt(T("Der PC startet nicht: ", "The PC does not start: ") + Symptom(A.LastBootSymptom));
                if (A.StartedFromUsb)
                {
                    Say(T("Betriebssystem wird installiert.", "Installing the operating system."));
                    yield return Pause(0.5f);
                    if (!A.ValidateSystemInstall(out string why)) throw new Halt(T("System: ", "System: ") + Clear(why));
                    StayNear();
                    if (Near()) A.RequestSystemInstall();
                    else { StartTimer.Invoke(A, new object[] { PcSoftwareOperation.InstallingSystem, A.UsbInstallSeconds(8f) }); Bump(SetDocument, A, A.DocumentVersion); }
                    yield return Until(() => A.InstallingSystem, 3f, T("Die Systeminstallation startet nicht.", "The system install does not start."));
                    yield return Until(() => !A.InstallingSystem, 60f, T("Die Systeminstallation wurde nicht fertig.", "The system install did not finish."));
                    yield return Until(() => A.DesktopReady, 15f, T("Nach der Installation kommt kein Desktop.", "No desktop after the install."));
                }
                if (A.InfectionOnScreen) throw new Halt(T("Auf dem PC ist ein Virus.", "There is a virus on this PC."));
                if (NeedsTest && !(bool)A.LoadTestInstalled)
                {
                    Say(T("Stresstest wird installiert.", "Installing the stress test."));
                    view = 1;
                    yield return Pause(1.5f);
                    if (!A.ValidateLoadTestInstall(out string why)) throw new Halt(T("Stresstest installieren: ", "Install stress test: ") + Clear(why));
                    StayNear();
                    if (Near()) A.RequestInstallLoadTest();
                    else { StartTimer.Invoke(A, new object[] { PcSoftwareOperation.InstallingLoadTest, A.UsbInstallSeconds(10f) }); Bump(SetDocument, A, A.DocumentVersion); }
                    yield return Until(() => A.InstallingLoadTest || (bool)A.LoadTestInstalled, 3f, T("Die Stresstest-Installation startet nicht.", "The stress test install does not start."));
                    yield return Until(() => (bool)A.LoadTestInstalled, 60f, T("Der Stresstest wurde nicht installiert.", "The stress test was not installed."));
                    yield return Pause(1.5f);
                    view = 0;
                    yield return Pause(0.5f);
                }
                foreach (SlotInfo s in Copy())
                {
                    if (s.Category != PartCategory.Usb || A.GetInstalledPartId(s.Id) == 0) continue;
                    Say(T("Werkstattstick ab.", "Removing the workshop stick."));
                    int id = s.Id;
                    if (!A.ValidateRemove(id, Me, out string why)) throw new Halt(T("Stick abziehen: ", "Remove stick: ") + Clear(why));
                    yield return Hold();
                    A.RequestRemove(id);
                    yield return Until(() => A.GetInstalledPartId(id) == 0, 3f, T("Der Stick ging nicht ab.", "The stick did not come out."));
                    yield return Pause(PartGap);
                }
                // 25 Sekunden unter Last
                if (NeedsTest && !Tested)
                {
                    view = 2;
                    yield return Pause(1.5f);
                    if (!A.ValidateLoadTest(true, out string why)) throw new Halt(T("Stresstest: ", "Stress test: ") + Clear(why));
                    Say(T("Stresstest läuft.", "Stress test running."));
                    StayNear();
                    if (Near()) A.RequestLoadTest(true);
                    else
                    {
                        float now = (float)Heat.GetValue(A);
                        if (now < 0f) { now = A.CpuTemperature; Heat.SetValue(A, now); }
                        SetTest.Invoke(A, new object[] { TickTimer.CreateFromSeconds(A.Runner, 25f) });
                        Peak.SetValue(A, now);
                        Bump(SetThermal, A, A.ThermalVersion);
                    }
                    yield return Until(() => A.LoadTestRunning, 3f, T("Der Stresstest startet nicht.", "The stress test does not start."));
                    yield return Until(() => !A.LoadTestRunning, 90f, T("Der Stresstest wurde nicht fertig.", "The stress test did not finish."));
                    yield return Pause(0.3f);
                    // Ohne gueltiges Ergebnis wurde der Test unterbrochen, zum Beispiel durch Ausschalten von Hand
                    if (!Tested && !On(A) && !A.LastStop.Happened) throw new Halt(T("Stresstest unterbrochen: Der PC wurde ausgeschaltet. Mit ", "Stress test interrupted: the PC was switched off. Press ") + p.KeyName + T(" geht es weiter.", " to continue."));
                    if (!Tested && A.LastLoadTest.Passes) throw new Halt(T("Stresstest unterbrochen. Mit ", "Stress test interrupted. Press ") + p.KeyName + T(" geht es weiter.", " to continue."));
                    if (!A.LastLoadTest.Passes && pasteLater && BadPaste())
                    {
                        Say(T("Stresstest nicht bestanden (Spitze ", "Stress test failed (peak ") + A.LastLoadTest.PeakC + T(" Grad). Die Wärmeleitpaste wird erneuert.", " °C). The thermal paste is being renewed."));
                        pasteFailed = true;
                        yield return Pause(3f);
                        view = 0;
                        yield return Power(false);
                        yield break;
                    }
                    if (!A.LastLoadTest.Passes) throw new Halt(T("Stresstest nicht bestanden (Spitze ", "Stress test failed (peak ") + A.LastLoadTest.PeakC + T(" Grad).", " °C)."));
                    Say(T("Stresstest bestanden (Spitze ", "Stress test passed (peak ") + A.LastLoadTest.PeakC + T(" Grad).", " °C)."));
                    yield return Pause(4f);
                }
                yield return Until(() => A.CommissionTestPassed, 5f, null);
                // Left on, the result stays on the monitor. The game switches the PC off by itself when it is picked up.
                if (!p.leaveOn.Value) yield return Power(false);
                yield return Pause(0.5f);
            }

            protected static string Symptom(BootSymptom b)
            {
                switch (b)
                {
                    case BootSymptom.DeadSilent: return T("kein Strom, gar keine Reaktion.", "no power, no reaction.");
                    case BootSymptom.FansOnlyNoPost: return T("nur Lüfter, kein Start.", "fans only, no boot.");
                    case BootSymptom.PostNoDisplay: return T("kein Bild.", "no display.");
                    case BootSymptom.NoBootDevice: return T("kein Startlaufwerk.", "no boot drive.");
                    default: return b.ToString();
                }
            }
        }
    }
}
