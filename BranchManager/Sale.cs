using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Bench;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // Finished bought PCs go on sale: onto a display with a price. A price the player has set is never changed.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> sellPcs;
        private ConfigEntry<string> markup;
        private static readonly MethodInfo SetPrice = AccessTools.PropertySetter(typeof(PcMobility), "DisplayPriceCents");

        private void InitSale()
        {
            const string g = "8|PCs verkaufen|Selling PCs";
            sellPcs = Config.Entry("Sale", "SellPcs", true, "Fertige PCs verkaufen", "Sell finished PCs", group: g, help: "Stellt fertig umgebaute PCs in ein Verkaufsregal für PCs und gibt ihnen einen Preis.|Puts finished rebuilt PCs on a sales display and gives them a price.");
            markup = Choice("Sale", "Markup", "0", "Preis", "Price", List("-10", "-5", "0", "5", "10", "20"), group: g, help: "Auf den Preis, den das Spiel empfiehlt. Von dir gesetzte Preise bleiben.|On top of the price the game recommends. Prices you have set stay.", needs: "SellPcs", names: "0=Empfohlener Preis/Recommended price;-10=Empfehlung -10 %/Recommended -10 %;-5=Empfehlung -5 %/Recommended -5 %;*=Empfehlung +# %/Recommended +# %");
        }

        private int SalePrice(PcMobility pc)
        {
            int p = markup.Value.StartsWith("-") ? -Number(markup.Value.Substring(1)) : Number(markup.Value);
            return (int)System.Math.Max(100L, System.Math.Min(100000000L, (long)pc.Assembly.RecommendedPriceCents * (100 + p) / 100L));
        }

        // Rebuilt as wanted and tested. Without rebuilding every bought PC that the game accepts for sale.
        private bool ForSale(PcMobility pc)
        {
            if (pc == null || pc.Assembly == null || !pc.Assembly.IsDocumentReady || !Free1(pc) || pc.IsAtShopDesk || pc.Assembly.IsTheShopPc || pc.Assembly.RepairJobId != 0 || Current() == pc.Assembly) return false;
            if (!pc.Assembly.ReadyForSale || (engine != null && engine.Works(pc.Assembly))) return false;
            ShelfUnit on = pc.IsOnDisplay ? ShelfUnit.Find(pc.DisplayShelfId) : null;
            int use = on != null && RackUse.All.TryGetValue(on.InstanceId, out int k) ? k : RackUse.Any;
            if (use == RackUse.Mine) return false;
            // A PC the player has built himself only from a shelf that is meant for it
            if (pc.Assembly.TradeInId == 0) return use == RackUse.Rebuilt;
            return !ownPcs.Value || Bench(pc.Assembly, false) == "done" || Bench(pc.Assembly, false) == "no";
        }

        private static bool OnSale(PcMobility pc)
        {
            ShelfUnit on = pc.IsOnDisplay ? ShelfUnit.Find(pc.DisplayShelfId) : null;
            return on != null && on.Definition != null && on.Definition.customPcDisplay && !on.Definition.pcStorage;
        }

        private static bool SaleSlot(out ShelfUnit shelf, out int slot)
        {
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.customPcDisplay || u.Definition.pcStorage) continue;
                for (int i = 0; i < 32; i++)
                    if (u.Definition.TryGetSlot(i, out _) && PcMobility.OnDisplay(u.InstanceId, i) == null) { shelf = u; slot = i; return true; }
            }
            shelf = null; slot = 0;
            return false;
        }

        private bool SaleOpen { get { return sellPcs.Value && canCarry && Shop.CustomBuildingUnlocked && Shop.ShowroomUnlocked; } }

        // benched: only what stands in the way on a bench
        private bool Offer(bool benched)
        {
            if (!SaleOpen) return false;
            foreach (PcMobility pc in SceneSet<PcMobility>.Active)
            {
                if (pc == null || pc.IsBenched != benched || Later(Key(pc)) || !ForSale(pc)) continue;
                if (OnSale(pc))
                {
                    if (pc.DisplayPriceCents > 0) continue;
                    Begin(Label(pc), T("preist einen PC aus", "puts a price on a PC"));
                    return true;
                }
                if (!SaleSlot(out ShelfUnit shelf, out int slot)) continue;
                Begin(Display(pc, shelf, slot), T("stellt einen PC zum Verkauf", "puts a PC up for sale"));
                return true;
            }
            return false;
        }

        private IEnumerator Display(PcMobility pc, ShelfUnit shelf, int slot)
        {
            NotNow(Key(pc), 60f);
            Steps(T("geht zum PC", "walks to the PC"), T("trägt ihn in den Verkauf", "carries it to the display"), T("preist ihn aus", "puts a price on it"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !ForSale(pc)) yield break;
            pc.Assembly.MasterStopRepairWork();
            if (!PickUp(pc)) yield break;
            stepAt = 1;
            yield return WalkTo(shelf.transform.position, shelf.transform);
            if (!arrived || load != pc || PcMobility.OnDisplay(shelf.InstanceId, slot) != null) yield break;
            stepAt = 2;
            string t = Title(pc);
            int price = SalePrice(pc);
            pc.MasterRestoreDisplay(shelf.InstanceId, slot, price);
            PutDown();
            NotNow(Key(pc), 5f);
            Did(T("Zum Verkauf: ", "For sale: ") + t + T(" für ", " for ") + Money(pc.DisplayPriceCents));
        }

        private IEnumerator Label(PcMobility pc)
        {
            NotNow(Key(pc), 60f);
            Steps(T("geht zum PC", "walks to the PC"), T("preist ihn aus", "puts a price on it"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !ForSale(pc) || !OnSale(pc) || pc.DisplayPriceCents > 0) yield break;
            stepAt = 1;
            yield return 0.8f;
            int price = SalePrice(pc);
            SetPrice.Invoke(pc, new object[] { price });
            NotNow(Key(pc), 5f);
            Did(T("Ausgepreist: ", "Priced: ") + Title(pc) + T(" für ", " for ") + Money(price));
        }
    }
}