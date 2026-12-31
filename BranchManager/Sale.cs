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
            markup = Choice("Sale", "Markup", "0", "Preis", "Price", List("-10", "-5", "0", "5", "10", "20"), group: g, help: "Auf den Preis, den das Spiel empfiehlt. Ändert sich der Wert, passt die Filialleitung ihre eigenen Preise an. Von dir gesetzte Preise bleiben.|On top of the price the game recommends. When it changes, the branch manager adjusts her own prices. Prices you have set stay.", needs: "SellPcs", names: "0=Empfohlener Preis/Recommended price;-10=Empfehlung -10 %/Recommended -10 %;-5=Empfehlung -5 %/Recommended -5 %;*=Empfehlung +# %/Recommended +# %");
        }

        // Prices she has set herself, per PC and save slot. Only those are changed when the markup changes, a price of the player stays.
        private readonly Dictionary<int, int> ownPrices = new Dictionary<int, int>();
        private string pricesOf;

        private string PriceFile { get { return System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "tikiz.branchmanager.prices.slot" + Career.ActiveSlot + ".txt"); } }

        private void LoadPrices()
        {
            string f = PriceFile;
            if (pricesOf == f) return;
            pricesOf = f;
            ownPrices.Clear();
            try
            {
                if (!System.IO.File.Exists(f)) return;
                foreach (string line in SlotFile.Read(f, L))
                {
                    string[] x = line.Split(' ');
                    if (x.Length == 2 && int.TryParse(x[0], out int id) && int.TryParse(x[1], out int cents)) ownPrices[id] = cents;
                }
            }
            catch (System.Exception e) { L.LogWarning("Prices: " + e.Message); }
        }

        private void Priced(PcMobility pc, int cents)
        {
            LoadPrices();
            ownPrices[pc.Assembly.MachineId] = cents;
            // PCs that are gone are forgotten
            var here = new HashSet<int>();
            foreach (PcMobility m in SceneSet<PcMobility>.Active) if (m != null && m.Assembly != null) here.Add(m.Assembly.MachineId);
            foreach (int id in new List<int>(ownPrices.Keys)) if (!here.Contains(id)) ownPrices.Remove(id);
            var b = new System.Text.StringBuilder();
            b.Append(SlotFile.Head);
            foreach (KeyValuePair<int, int> q in ownPrices) b.Append(q.Key).Append(' ').Append(q.Value).Append('\n');
            try { System.IO.File.WriteAllText(PriceFile, b.ToString()); } catch (System.Exception e) { L.LogWarning("Prices: " + e.Message); }
        }

        // Set by her: remembered, or exactly what one of the markups gives (prices from before she remembered them)
        private bool OwnPrice(PcMobility pc)
        {
            int now = pc.DisplayPriceCents;
            if (now <= 0) return false;
            LoadPrices();
            if (ownPrices.TryGetValue(pc.Assembly.MachineId, out int set)) return set == now;
            long rec = pc.Assembly.RecommendedPriceCents;
            foreach (string o in new[] { "-10", "-5", "0", "5", "10", "20" })
            {
                int m = o.StartsWith("-") ? -Number(o.Substring(1)) : Number(o);
                if (now == (int)System.Math.Max(100L, System.Math.Min(100000000L, rec * (100 + m) / 100L))) return true;
            }
            return false;
        }

        // A price that needs to be set or changed
        private bool NeedsPrice(PcMobility pc) { return pc.DisplayPriceCents <= 0 || (OwnPrice(pc) && pc.DisplayPriceCents != SalePrice(pc)); }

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
            int use = on != null ? RackUse.Of(on.InstanceId) : 0;
            if (RackUse.Has(use, RackUse.Mine)) return false;
            // A PC the player has built himself only from a shelf that is meant for it
            // What she has built herself goes on sale as soon as it is finished
            if (pc.Assembly.TradeInId == 0) return Hers(pc.Assembly) ? Bench(pc.Assembly, false) == "done" : RackUse.Has(use, RackUse.Built) || RackUse.Has(use, RackUse.Rebuilt);
            return !ownPcs.Value || Bench(pc.Assembly, false) == "done" || Bench(pc.Assembly, false) == "no";
        }

        private static bool OnSale(PcMobility pc)
        {
            ShelfUnit on = pc.IsOnDisplay ? ShelfUnit.Find(pc.DisplayShelfId) : null;
            return on != null && on.Definition != null && on.Definition.customPcDisplay && !on.Definition.pcStorage;
        }

        // A display can be meant for bought (refurbished) or for newly built PCs (sign of Rack Signs). First one meant for this PC, then one without a purpose.
        private static int SaleKind(PcMobility pc) { return pc.Assembly.TradeInId != 0 ? RackUse.Bought : RackUse.Built; }

        private static bool SaleSlot(PcMobility pc, out ShelfUnit shelf, out int slot)
        {
            foreach (int want in new[] { SaleKind(pc), RackUse.Any })
                foreach (ShelfUnit u in ShelfUnit.All())
                {
                    if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.customPcDisplay || u.Definition.pcStorage) continue;
                    if (!RackUse.Fits(RackUse.Of(u.InstanceId), want)) continue;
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
                    if (!NeedsPrice(pc)) continue;
                    Begin(Label(pc), pc.DisplayPriceCents > 0 ? T("ändert einen Preis", "changes a price") : T("preist einen PC aus", "puts a price on a PC"));
                    return true;
                }
                if (!SaleSlot(pc, out ShelfUnit shelf, out int slot)) continue;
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
            if (!arrived || !Holds(pc) || PcMobility.OnDisplay(shelf.InstanceId, slot) != null) yield break;
            stepAt = 2;
            string t = Title(pc);
            int price = SalePrice(pc);
            pc.MasterRestoreDisplay(shelf.InstanceId, slot, price);
            Priced(pc, pc.DisplayPriceCents);
            PutDown();
            NotNow(Key(pc), 5f);
            Did(T("Zum Verkauf: ", "For sale: ") + t + T(" für ", " for ") + Money(pc.DisplayPriceCents));
        }

        private IEnumerator Label(PcMobility pc)
        {
            NotNow(Key(pc), 60f);
            Steps(T("geht zum PC", "walks to the PC"), T("preist ihn aus", "puts a price on it"));
            yield return WalkTo(pc.transform.position, Holder(pc));
            if (!arrived || !ForSale(pc) || !OnSale(pc) || !NeedsPrice(pc)) yield break;
            stepAt = 1;
            yield return 0.8f;
            int before = pc.DisplayPriceCents;
            int price = SalePrice(pc);
            SetPrice.Invoke(pc, new object[] { price });
            Priced(pc, price);
            NotNow(Key(pc), 5f);
            Did((before > 0 ? T("Preis geändert: ", "Price changed: ") + Title(pc) + T(" von ", " from ") + Money(before) + T(" auf ", " to ") : T("Ausgepreist: ", "Priced: ") + Title(pc) + T(" für ", " for ")) + Money(price));
        }
    }
}