using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using PcStore.World;
using BepInEx.Configuration;
using PcStore;
using PcStore.Bench;
using PcStore.Shop;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // Trade-ins from the listings. The branch manager knows what the player sees there: the symptoms, not the hidden cause.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> buyPcs, buyParts, careful, walkIns;
        private static ConfigEntry<bool> moreOpen;

        // ---- The game's limit of open trade-ins: 12, or 24 with the switch. The save holds 24 records, so 24 is the most there can be.
        private static readonly MethodInfo GetOpenTradeIns = AccessTools.PropertyGetter(typeof(MachineSpawner), "OpenTradeIns");

        private static int TradeLimit() { return I != null && I.enabled && moreOpen != null && moreOpen.Value ? 24 : 12; }

        private static void InitTradeLimit(Harmony h)
        {
            foreach (string name in new[] { "ValidateTradeAction", "MasterTradeUpkeep", "MasterDevTradeSeller" })
            {
                try
                {
                    MethodInfo m = AccessTools.Method(typeof(MachineSpawner), name);
                    if (m == null || GetOpenTradeIns == null) { L.LogWarning("Trade limit: " + name + " not found"); continue; }
                    h.Patch(m, transpiler: new HarmonyMethod(typeof(Plugin), nameof(LimitRule)));
                }
                catch (Exception e) { L.LogWarning("Trade limit for " + name + " not possible: " + e.Message); }
            }
        }

        private static IEnumerable<CodeInstruction> LimitRule(IEnumerable<CodeInstruction> code, MethodBase __originalMethod)
        {
            var l = new List<CodeInstruction>(code);
            MethodInfo limit = AccessTools.Method(typeof(Plugin), nameof(TradeLimit));
            int done = 0;
            for (int i = 0; i + 1 < l.Count; i++)
            {
                if (!l[i].Calls(GetOpenTradeIns)) continue;
                CodeInstruction n = l[i + 1];
                if ((n.opcode == OpCodes.Ldc_I4_S || n.opcode == OpCodes.Ldc_I4) && Convert.ToInt32(n.operand) == 12) { n.opcode = OpCodes.Call; n.operand = limit; done++; }
            }
            if (done == 0) L.LogWarning("Trade limit: rule not found in " + __originalMethod.Name);
            return l;
        }
        private ConfigEntry<string> minProfit, minPart, haggle, maxOpen;
        private readonly List<TradeOffer> offers = new List<TradeOffer>();
        private readonly HashSet<int> asked = new HashSet<int>(), told = new HashSet<int>();

        private void InitTrade()
        {
            buyPcs = Config.Entry("Trade", "BuyPcs", true, "PCs aus dem Tradeyard", "PCs from the Tradeyard", group: "5|PCs und Teile ankaufen|Buying PCs and parts", help: "Kauft PCs aus den Tradeyard-Anzeigen, wenn genug Gewinn drin ist.|Buys PCs from the Tradeyard listings if there is enough profit.");
            walkIns = Config.Entry("Trade", "WalkIns", true, "PCs von Verkäufern im Laden", "PCs from sellers in the shop", group: "5|PCs und Teile ankaufen|Buying PCs and parts", help: "Kauft Leuten PCs ab, die damit zum Technikservice kommen.|Buys PCs from people who bring them to the service desk.");
            minProfit = Choice("Trade", "MinProfit", "$100", "Mindestgewinn je PC", "Least profit per PC", List("$0", "$50", "$100", "$150", "$200", "$300", "$500", "$750", "$1000", "any"), group: "5|PCs und Teile ankaufen|Buying PCs and parts", help: "Darunter wird nicht gekauft. Nach Abzug von Kaufpreis und Reparatur. Mit \"Egal, jeden kaufen\" zählt der Gewinn nicht: gut, wenn du jeden PC nach deiner Vorlage umbauen lässt, denn die Schätzung kennt den Umbau nicht.|Nothing is bought below this, after price and repair. With \"Any, buy every PC\" the profit does not count: good if every PC is rebuilt from your build plan, because the estimate does not know about that.", names: "any=Egal, jeden kaufen/Any, buy every PC");
            careful = Config.Entry("Trade", "Careful", true, "Unbekannte Fehler", "Unknown faults", group: "5|PCs und Teile ankaufen|Buying PCs and parts", help: "Ist der Fehler unbekannt, zählt der teuerste mögliche oder der durchschnittliche.|If the fault is unknown, the most expensive one counts, or the average.", names: "True=Vorsichtig rechnen/Calculate carefully;False=Mutig rechnen/Calculate boldly");
            maxOpen = Choice("Trade", "MostOpen", "12", "Angekaufte PCs auf Vorrat", "Bought PCs in reserve", List("1", "2", "3", "4", "5", "6", "7", "8", "9", "10", "11", "12", "13", "14", "15", "16", "17", "18", "19", "20", "21", "22", "23", "24", "∞"), group: "5|PCs und Teile ankaufen|Buying PCs and parts", help: "Kauft nicht weiter, solange so viele angekaufte PCs noch nicht im Verkauf stehen, umgebaut oder nicht. PCs im Verkaufsregal zählen nicht mit. Über 12 geht es nur mit \"Bis zu 24 angekaufte PCs\".|Stops buying while this many bought PCs are not on sale yet, rebuilt or not. PCs on a sales display do not count. More than 12 needs \"Up to 24 bought PCs\".", names: "∞=Ohne eigene Grenze/No limit of her own");
            moreOpen = Config.Entry("Trade", "UpTo24", false, "Bis zu 24 angekaufte PCs", "Up to 24 bought PCs", group: "5|PCs und Teile ankaufen|Buying PCs and parts", help: "Das Spiel nimmt höchstens 12 angekaufte PCs an, die noch nicht verkauft sind. Danach kauft niemand mehr an, auch du nicht, und keine Verkäufer kommen in den Laden. Mit diesem Schalter sind es 24, mehr fasst der Spielstand nicht. Gilt auch, wenn du selbst ankaufst und der Ankauf der Filialleitung aus ist.|The game takes at most 12 bought PCs that are not sold yet. After that nobody can buy, you neither, and no sellers come into the shop. With this switch it is 24, the save holds no more. It also counts when you buy yourself and the branch manager's buying is off.");
            buyParts = Config.Entry("Trade", "BuyParts", false, "Einzelne Teile ankaufen", "Buy single parts", group: "5|PCs und Teile ankaufen|Buying PCs and parts", help: "Kauft auch einzelne Bauteile aus den Anzeigen.|Also buys single parts from the listings.");
            minPart = Choice("Trade", "MinPartProfit", "$10", "Mindestgewinn je Teil", "Least profit per part", List("$0", "$5", "$10", "$25", "$50", "$100"), group: "5|PCs und Teile ankaufen|Buying PCs and parts", needs: "BuyParts");
            haggle = Choice("Trade", "Haggle", "10 %", "Handeln", "Haggling", List("0 %", "10 %", "20 %", "30 %"), group: "5|PCs und Teile ankaufen|Buying PCs and parts", help: "So viel weniger wird zuerst geboten.|The first offer is this much lower.", names: "0 %=Nicht handeln/No haggling;*=# weniger bieten/Offer # less");
        }

        // Bought PCs that still take work: those on a sales display only wait for customers and do not count
        private float backlogNext;
        private int backlog;

        private int Backlog(MachineSpawner book)
        {
            if (Time.unscaledTime < backlogNext) return backlog;
            backlogNext = Time.unscaledTime + 1f;
            int onSale = 0;
            foreach (PcStore.Bench.PcMobility pc in PcStore.SceneSet<PcStore.Bench.PcMobility>.Active)
                if (pc != null && pc.Assembly != null && pc.Assembly.IsDocumentReady && pc.Assembly.TradeInId != 0 && OnSale(pc)) onSale++;
            return backlog = Math.Max(0, book.OpenTradeIns - onSale);
        }

        private bool TooMany(MachineSpawner book) { return book != null && maxOpen.Value != "∞" && Backlog(book) >= Number(maxOpen.Value); }

        // Why no more PCs are bought, empty while there is room
        private string TradeFull()
        {
            MachineSpawner book = buyPcs.Value ? SceneLookup.First<MachineSpawner>() : null;
            int most = Number(maxOpen.Value);
            if (book == null || !TooMany(book)) return "";
            return T(" Kein Ankauf, es warten schon ", " No purchases, already ") + Backlog(book) + T(" von höchstens ", " of at most ") + most + T(" angekauften PCs auf die Werkbank.", " bought PCs wait for the bench.");
        }

        private bool DoTrade()
        {
            if (!buyPcs.Value && !buyParts.Value) return false;
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            if (book == null || book.TradeGateNow != TradeGate.Open) return false;
            book.CopyTradeOffers(offers);
            // Money that is kept back for what comes first is not spent on more PCs
            long free = Free - Ahead("buy");
            foreach (TradeOffer o in offers)
            {
                bool pc = o.Kind != TradeKind.Part;
                if (o.Source != TradeSource.Listing || o.Phase == TradeStage.Agreed || (pc ? !buyPcs.Value : !buyParts.Value)) continue;
                if (pc && TooMany(book)) continue;
                if (Deal(book, o, free) == "done") return true;
            }
            return false;
        }

        // Why the last deal was "no", with the numbers behind it
        private string noWhy = "";

        // The least profit that is wanted. "any": every PC is bought, whatever the estimate says.
        private long Least(bool pc) { return pc && minProfit.Value == "any" ? long.MinValue / 4 : Cents(pc ? minProfit.Value : minPart.Value); }

        // done: bought or haggled, poor: not worth it, no: not possible right now (noWhy says why)
        private string Deal(MachineSpawner book, TradeOffer o, long free)
        {
            bool pc = o.Kind != TradeKind.Part;
            TradeOffer offer = o;
            string why;
            noWhy = "";
            if (offer.Phase == TradeStage.Open)
            {
                if (!Try(book, offer.Id, 1, out why)) { noWhy = Refused(book, why); return "no"; }
                if (!book.TryTradeOffer(offer.Id, out offer) || offer.Phase == TradeStage.Open) { noWhy = T("Das Angebot ist nicht mehr da.", "The offer is gone."); return "no"; }
            }
            TradeSheet sheet = book.TradeSheetOf(in offer);
            if (sheet == null || !sheet.Valid) { noWhy = T("Der PC lässt sich nicht bewerten.", "The PC cannot be valued."); return "no"; }
            long worth = pc ? (careful.Value ? sheet.NetWorst : ((long)sheet.NetBest + sheet.NetWorst) / 2) : sheet.StockCents;
            long least = Least(pc);
            string title = TradeInText.Title(in offer, sheet);
            int step = Number(haggle.Value) / 10;
            int want = step > 0 ? TradeInRules.CounterCents(in offer, step) : 0;
            // Haggling only where the price could end up good enough
            if (step > 0 && offer.Phase == TradeStage.Inspected && !offer.Countered && asked.Add(offer.Id) && worth - want >= least && want <= free && Try(book, offer.Id, 2 + step))
            {
                if (!book.TryTradeOffer(offer.Id, out TradeOffer after) || after.Phase == TradeStage.Agreed) { Bought(pc, title, want, worth - want); return "done"; }
                last = T("Verhandelt: ", "Haggled: ") + title + T(", jetzt ", ", now ") + Money(after.PriceCents); version++;
                L.LogInfo(last);
                return "done";
            }
            int price = offer.PriceCents;
            if (worth - price < least) return "poor";
            if (price > free) { noWhy = NoMoney(price, free); return "no"; }
            if (!Try(book, offer.Id, 2, out why)) { noWhy = Refused(book, why); return "no"; }
            if (book.TryTradeOffer(offer.Id, out TradeOffer bought) && bought.Phase != TradeStage.Agreed) { noWhy = T("Das Spiel hat den Kauf nicht abgeschlossen.", "The game did not complete the purchase."); return "no"; }
            Bought(pc, title, price, worth - price);
            return "done";
        }

        // The game says no. Its limit of open trade-ins gets the numbers.
        private string Refused(MachineSpawner book, string why)
        {
            if (why == "trade.error.full" && book != null)
                return T("Das Spiel nimmt höchstens ", "The game takes at most ") + TradeLimit() + T(" angekaufte PCs an, die noch nicht verkauft sind. Offen sind ", " bought PCs that are not sold yet. Open now: ") + book.OpenTradeIns + (TradeLimit() < 24 ? T(" (\"Bis zu 24 angekaufte PCs\" hebt die Grenze an).", " (\"Up to 24 bought PCs\" raises the limit).") : ".");
            return Because(why);
        }

        // The price against what may be spent, and where the rest of the money is
        private string NoMoney(long price, long free)
        {
            long cash = Shop.AvailableCashCents, keep = Cents(buffer.Value), bills = Math.Max(0L, cash - keep - Free), ahead = Math.Max(0L, Free - free);
            string t = T("Preis ", "Price ") + Money(price) + T(", frei sind nur ", ", only ") + Money(Math.Max(0L, free)) + T(" (Kasse ", " is free (cash ") + Money(cash) + T(", Puffer ", ", buffer ") + Money(keep);
            if (bills > 0) t += T(", Rechnungen der nächsten 7 Tage ", ", bills of the next 7 days ") + Money(bills);
            if (ahead > 0) t += T(", zurückgehalten für Wichtigeres ", ", kept back for what comes first ") + Money(ahead);
            return t + ").";
        }

        // Our own limit from the settings
        private string OwnLimit(MachineSpawner book)
        {
            return Backlog(book) + T(" von höchstens ", " of at most ") + Number(maxOpen.Value) + T(" angekauften PCs warten noch auf die Werkbank (Einstellung \"Angekaufte PCs auf Vorrat\").", " bought PCs still wait for the bench (setting \"Bought PCs in reserve\").");
        }

        // ---- Sellers who come to the service desk
        private bool trading;

        private static void AfterNearSeller(ref bool __result) { if (I != null && I.trading) __result = true; }

        // Not into the hands of the player, the PC stays at the desk
        private static void BeforeSellerHandOver(ref Fusion.PlayerRef taker) { if (I != null && I.trading) taker = Fusion.PlayerRef.None; }

        private static Customer Seller(TradeOffer o)
        {
            foreach (Customer c in Customer.All()) if (c != null && c.IsReady && c.CustomerId == o.CustomerId && c.IsTradeSeller && (bool)c.RepairAtDesk) return c;
            return null;
        }

        private bool SellerWaits(out TradeOffer offer)
        {
            offer = default(TradeOffer);
            MachineSpawner book = walkIns.Value ? SceneLookup.First<MachineSpawner>() : null;
            if (book == null || book.TradeGateNow != TradeGate.Open) return false;
            book.CopyTradeOffers(offers);
            foreach (TradeOffer o in offers)
                if (o.Source == TradeSource.WalkIn && o.Phase != TradeStage.Agreed && !Later(-100 - o.Id) && Seller(o) != null) { offer = o; return true; }
            return false;
        }

        // Somebody brings a PC that is paid already, bought from a listing or agreed at the desk. Nobody takes it from him by itself.
        private bool PaidWaits(out TradeOffer offer)
        {
            offer = default(TradeOffer);
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            if (book == null) return false;
            book.CopyTradeOffers(offers);
            foreach (TradeOffer o in offers)
                if (o.Phase == TradeStage.Agreed && !Later(-100 - o.Id) && Seller(o) != null) { offer = o; return true; }
            return false;
        }

        private IEnumerator TakePaid(CheckoutStation desk, TradeOffer offer)
        {
            counter = true;
            NotNow(-100 - offer.Id, 15f);
            Steps(T("geht zum Tresen", "walks to the desk"), T("nimmt den gekauften PC entgegen", "takes the bought PC"));
            yield return ToDesk(desk);
            if (!arrived) yield break;
            stepAt = 1;
            yield return 0.8f;
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            Customer seller = Seller(offer);
            if (book == null || seller == null) yield break;
            PcMobility pc = seller.CarriedRepairPc;
            Vector3 at = seller.transform.position, right = seller.transform.right;
            Quaternion turn = seller.transform.rotation;
            bool ok;
            trading = true;
            try { ok = Try(book, offer.Id, 7); } finally { trading = false; }
            if (!ok) { L.LogInfo("Paid PC not handed over"); yield break; }
            Did(T("Gekauften PC entgegengenommen", "Took the bought PC"));
            counter = false;
            if (pc != null && !pc.IsCustomerCarried && pc.Assembly != null && Take(pc, at, right, turn)) yield return Bring(pc);
        }

        private IEnumerator Haggle(CheckoutStation desk, TradeOffer offer)
        {
            counter = true;
            NotNow(-100 - offer.Id, 20f);
            Steps(T("geht zum Tresen", "walks to the desk"), T("prüft den PC und verhandelt", "checks the PC and haggles"));
            yield return ToDesk(desk);
            if (!arrived) yield break;
            stepAt = 1;
            yield return 1.5f;
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            for (int i = 0; i < 4; i++)
            {
                if (book == null || Seller(offer) == null || !book.TryTradeOffer(offer.Id, out offer) || offer.Phase == TradeStage.Agreed) yield break;
                string r = "no";
                if (!TooMany(book))
                {
                    Customer seller = Seller(offer);
                    PcMobility pc = seller != null ? seller.CarriedRepairPc : null;
                    Vector3 at = seller != null ? seller.transform.position : Vector3.zero, right = seller != null ? seller.transform.right : Vector3.right;
                    Quaternion turn = seller != null ? seller.transform.rotation : Quaternion.identity;
                    trading = true;
                    try { r = Deal(book, offer, Free - Ahead("buy")); } finally { trading = false; }
                    if (pc != null && !pc.IsCustomerCarried && pc.Assembly != null && pc.Assembly.TradeInId != 0 && Take(pc, at, right, turn)) { counter = false; yield return Bring(pc); yield break; }
                }
                if (r == "no")
                {
                    NotNow(-100 - offer.Id, 60f);
                    string why = TooMany(book) ? OwnLimit(book) : noWhy.Length > 0 ? noWhy : T("das Spiel lehnt ab", "the game refuses");
                    if (told.Add(offer.Id)) Did(T("Verkäufer wartet, kein Ankauf: ", "A seller waits, no purchase: ") + why);
                    yield break;
                }
                if (r == "poor")
                {
                    string title = TradeInText.Title(in offer, book.TradeSheetOf(in offer));
                    trading = true;
                    bool gone;
                    try { gone = Try(book, offer.Id, 6); } finally { trading = false; }
                    if (gone) Did(T("Abgelehnt, lohnt sich nicht: ", "Declined, not worth it: ") + title);
                    yield break;
                }
                yield return 1.5f;
            }
        }

        private static bool Try(MachineSpawner book, int id, int action) { return Try(book, id, action, out _); }

        private static bool Try(MachineSpawner book, int id, int action, out string why)
        {
            if (!book.ValidateTradeAction(id, action, book.Runner.LocalPlayer, out why)) return false;
            book.RequestTradeAction(id, action);
            return true;
        }

        private void Bought(bool pc, string title, int cents, long profit)
        {
            bought++; spent += cents;
            Did(T("Angekauft: ", "Bought: ") + title + T(" für ", " for ") + Money(cents) + T(", Gewinn etwa ", ", profit about ") + Money(profit));
        }
    }
}