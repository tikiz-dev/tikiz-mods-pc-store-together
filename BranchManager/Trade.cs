using System;
using System.Collections.Generic;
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
        private ConfigEntry<bool> buyPcs, buyParts, careful;
        private ConfigEntry<string> minProfit, minPart, haggle, maxOpen;
        private readonly List<TradeOffer> offers = new List<TradeOffer>();
        private readonly HashSet<int> asked = new HashSet<int>();

        private void InitTrade()
        {
            buyPcs = Config.Entry("Trade", "BuyPcs", true, "PCs ankaufen (Tradeyard)", "Buy PCs (Tradeyard)");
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
                TradeOffer offer = o;
                if (offer.Phase == TradeStage.Open)
                {
                    if (!Try(book, offer.Id, 1) || !book.TryTradeOffer(offer.Id, out offer) || offer.Phase == TradeStage.Open) continue;
                }
                TradeSheet sheet = book.TradeSheetOf(in offer);
                if (sheet == null || !sheet.Valid) continue;
                long worth = pc ? (careful.Value ? sheet.NetWorst : ((long)sheet.NetBest + sheet.NetWorst) / 2) : sheet.StockCents;
                long least = Cents(pc ? minProfit.Value : minPart.Value);
                string title = TradeInText.Title(in offer, sheet);
                int step = Number(haggle.Value) / 10;
                int want = step > 0 ? TradeInRules.CounterCents(in offer, step) : 0;
                // Haggling only where the price could end up good enough
                if (step > 0 && offer.Phase == TradeStage.Inspected && !offer.Countered && asked.Add(offer.Id) && worth - want >= least && want <= free && Try(book, offer.Id, 2 + step))
                {
                    if (!book.TryTradeOffer(offer.Id, out TradeOffer after) || after.Phase == TradeStage.Agreed) { Bought(pc, title, want, worth - want); return true; }
                    last = T("Verhandelt: ", "Haggled: ") + title + T(", jetzt ", ", now ") + Money(after.PriceCents); version++;
                    L.LogInfo(last);
                    return true;
                }
                int price = offer.PriceCents;
                if (worth - price < least || price > free || !Try(book, offer.Id, 2)) continue;
                if (book.TryTradeOffer(offer.Id, out TradeOffer bought) && bought.Phase != TradeStage.Agreed) continue;
                Bought(pc, title, price, worth - price);
                return true;
            }
            return false;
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