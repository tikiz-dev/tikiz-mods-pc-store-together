using System;
using System.Collections;
using System.Collections.Generic;
using PcStore.World;
using BepInEx.Configuration;
using PcStore;
using PcStore.Bench;
using PcStore.Shop;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // Trade-ins from the listings. The branch manager knows what the player sees there: the symptoms, not the hidden cause.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> buyPcs, buyParts, careful, walkIns;
        private ConfigEntry<string> minProfit, minPart, haggle, maxOpen;
        private readonly List<TradeOffer> offers = new List<TradeOffer>();
        private readonly HashSet<int> asked = new HashSet<int>();

        private void InitTrade()
        {
            buyPcs = Config.Entry("Trade", "BuyPcs", true, "PCs ankaufen (Tradeyard)", "Buy PCs (Tradeyard)");
            walkIns = Config.Entry("Trade", "WalkIns", true, "PCs von Verkäufern am Technikservice ankaufen", "Buy PCs from sellers at the service desk");
            minProfit = Choice("Trade", "MinProfit", "$100", "PC: Mindestgewinn", "PC: least profit", List("$0", "$50", "$100", "$150", "$200", "$300", "$500", "$750", "$1000"));
            careful = Config.Entry("Trade", "Careful", true, "PC: mit dem teuersten möglichen Fehler rechnen", "PC: assume the most expensive possible fault");
            maxOpen = Choice("Trade", "MostOpen", "12", "PC: höchstens offene Ankäufe", "PC: most open trade-ins", List("1", "2", "3", "4", "5", "6", "8", "10", "12"));
            buyParts = Config.Entry("Trade", "BuyParts", false, "Einzelne Teile ankaufen", "Buy single parts");
            minPart = Choice("Trade", "MinPartProfit", "$10", "Teil: Mindestgewinn", "Part: least profit", List("$0", "$5", "$10", "$25", "$50", "$100"));
            haggle = Choice("Trade", "Haggle", "10 %", "Vorher handeln um", "Haggle first by", List("0 %", "10 %", "20 %", "30 %"));
        }

        // Why no more PCs are bought, empty while there is room
        private string TradeFull()
        {
            MachineSpawner book = buyPcs.Value ? SceneLookup.First<MachineSpawner>() : null;
            int most = Number(maxOpen.Value);
            if (book == null || book.OpenTradeIns < most) return "";
            return T(" Kein Ankauf, es sind schon ", " No purchases, there are already ") + book.OpenTradeIns + T(" von höchstens ", " of at most ") + most + T(" angekauften PCs offen.", " bought PCs open.");
        }

        private bool DoTrade()
        {
            if (!buyPcs.Value && !buyParts.Value) return false;
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            if (book == null || book.TradeGateNow != TradeGate.Open) return false;
            book.CopyTradeOffers(offers);
            long free = Free;
            foreach (TradeOffer o in offers)
            {
                bool pc = o.Kind != TradeKind.Part;
                if (o.Source != TradeSource.Listing || o.Phase == TradeStage.Agreed || (pc ? !buyPcs.Value : !buyParts.Value)) continue;
                if (pc && book.OpenTradeIns >= Number(maxOpen.Value)) continue;
                if (Deal(book, o, free) == "done") return true;
            }
            return false;
        }

        // done: bought or haggled, poor: not worth it, no: not possible right now
        private string Deal(MachineSpawner book, TradeOffer o, long free)
        {
            bool pc = o.Kind != TradeKind.Part;
            TradeOffer offer = o;
            if (offer.Phase == TradeStage.Open)
            {
                if (!Try(book, offer.Id, 1) || !book.TryTradeOffer(offer.Id, out offer) || offer.Phase == TradeStage.Open) return "no";
            }
            TradeSheet sheet = book.TradeSheetOf(in offer);
            if (sheet == null || !sheet.Valid) return "no";
            long worth = pc ? (careful.Value ? sheet.NetWorst : ((long)sheet.NetBest + sheet.NetWorst) / 2) : sheet.StockCents;
            long least = Cents(pc ? minProfit.Value : minPart.Value);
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
            if (price > free || !Try(book, offer.Id, 2)) return "no";
            if (book.TryTradeOffer(offer.Id, out TradeOffer bought) && bought.Phase != TradeStage.Agreed) return "no";
            Bought(pc, title, price, worth - price);
            return "done";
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

        private IEnumerator Haggle(CheckoutStation desk, TradeOffer offer)
        {
            NotNow(-100 - offer.Id, 20f);
            yield return ToDesk(desk);
            if (!arrived) yield break;
            yield return 1.5f;
            MachineSpawner book = SceneLookup.First<MachineSpawner>();
            for (int i = 0; i < 4; i++)
            {
                if (book == null || Seller(offer) == null || !book.TryTradeOffer(offer.Id, out offer) || offer.Phase == TradeStage.Agreed) yield break;
                string r = "no";
                if (book.OpenTradeIns < Number(maxOpen.Value))
                {
                    trading = true;
                    try { r = Deal(book, offer, Free); } finally { trading = false; }
                }
                if (r == "no") { NotNow(-100 - offer.Id, 60f); yield break; }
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

        private static bool Try(MachineSpawner book, int id, int action)
        {
            if (!book.ValidateTradeAction(id, action, book.Runner.LocalPlayer, out _)) return false;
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