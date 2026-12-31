using System.Collections;
using System.Collections.Generic;
using BepInEx.Configuration;
using PcStore.Parts;
using PcStore.Shop;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // Broken and used parts that lie in the workshop storage are sold, wherever they came from.
    // What belongs to a customer is not in there, and a used part that an open job needs stays.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> junkBroken, junkUsed;
        private readonly Tikiz.Common.Seller junkCount = new Tikiz.Common.Seller();
        private float junkNext, traceNext;
        private bool junkRuns;
        private int brokenBefore = -1;

        private void InitJunk()
        {
            const string g = "6|Werkstatt|Workshop";
            junkBroken = Config.Entry("Workshop", "JunkBroken", true, "Defektes im Lager verkaufen", "Sell broken parts in the storage", group: g, help: "Verkauft defekte Teile, die im Werkstattlager liegen.|Sells broken parts that lie in the workshop storage.");
            junkUsed = Config.Entry("Workshop", "JunkUsed", true, "Gebrauchtes im Lager verkaufen", "Sell used parts in the storage", group: g, help: "Verkauft gebrauchte Teile, die im Werkstattlager liegen. Was ein offener Auftrag oder ein angekaufter PC in Arbeit braucht, bleibt. Werden angekaufte PCs mit gebrauchten Teilen aufbereitet, bleibt Gebrauchtes liegen, solange noch ein angekaufter PC darauf wartet.|Sells used parts that lie in the workshop storage. What an open job or a bought PC in work needs stays. If bought PCs are refurbished with used parts, used parts stay as long as a bought PC still waits for them.");
        }

        // How many parts would go, and optionally which
        private int Junk(Dictionary<long, int> into)
        {
            if (!junkBroken.Value && !junkUsed.Value) return 0;
            ShopProgress s = Shop;
            int n = 0;
            bool used = junkUsed.Value && !UsedKept();
            if (junkBroken.Value) n += junkCount.Total(s, PartCondition.Broken, out long _);
            if (used) n += junkCount.Total(s, PartCondition.Used, out long _);
            if (n == 0 || into == null) return n;
            foreach (PartDefinition p in s.Parts.Parts)
            {
                if (p == null) continue;
                foreach (PartCondition c in new[] { PartCondition.Broken, PartCondition.Used })
                {
                    if (c == PartCondition.Broken ? !junkBroken.Value : !used) continue;
                    int k = s.AvailablePartCount(p.partId, c);
                    if (k > 0) into[Tikiz.Common.Seller.Code(p.partId, c)] = k;
                }
            }
            return n;
        }

        // Used parts stay while a bought PC still waits to be refurbished with them. With no such PC around they are sold like before.
        private bool UsedKept()
        {
            if (engine == null || !(ownPcs.Value || Crew.Refurbishes) || !engine.WantsUsed) return false;
            foreach (PcStore.Bench.PcMobility pc in PcStore.SceneSet<PcStore.Bench.PcMobility>.Active)
                if (pc != null && pc.Assembly != null && pc.Assembly.IsDocumentReady && pc.Assembly.TradeInId != 0 && pc.Assembly.RepairJobId == 0 && !pc.Assembly.ReadyForSale) return true;
            return false;
        }

        private int junkShown;
        private float junkShownAt = -100f;

        private int JunkShown()
        {
            if (Time.unscaledTime - junkShownAt < 4f) return junkShown;
            junkShownAt = Time.unscaledTime;
            return junkShown = Junk(null);
        }

        private bool JunkDue { get { return (junkBroken.Value || junkUsed.Value) && !junkRuns && Time.time >= junkNext; } }

        private bool DoJunk()
        {
            if (!JunkDue) return false;
            junkNext = Time.time + 15f;
            var limit = new Dictionary<long, int>();
            if (Junk(limit) == 0) return false;
            junkRuns = true;
            StartCoroutine(SellJunk(Shop, limit));
            return true;
        }

        private IEnumerator SellJunk(ShopProgress s, Dictionary<long, int> limit)
        {
            var seller = new Tikiz.Common.Seller();
            yield return seller.Sell(s, limit, junkBroken.Value, junkUsed.Value, () => false);
            junkRuns = false;
            if (seller.Count > 0) Did(T("Lager aufgeräumt, verkauft: ", "Storage tidied, sold: ") + seller.Count + (seller.Count == 1 ? T(" Teil für ", " part for ") : T(" Teile für ", " parts for ")) + Money(seller.Cents));
        }

        // Where broken parts in the storage come from is not known yet. The log says what was going on when one turned up.
        private void Trace()
        {
            if (Time.unscaledTime < traceNext || !Ready) return;
            traceNext = Time.unscaledTime + 3f;
            ShopProgress s = Shop;
            int n = 0;
            string names = "";
            foreach (PartDefinition p in s.Parts.Parts)
            {
                if (p == null) continue;
                int k = s.PartStock(p.partId).Count(PartCondition.Broken);
                if (k <= 0) continue;
                n += k; names += (names.Length > 0 ? ", " : "") + k + "x " + p.displayName;
            }
            if (brokenBefore >= 0 && n > brokenBefore)
                L.LogInfo("Broken parts in the storage: " + brokenBefore + " -> " + n + " (" + names + "), doing: " + (doing.Length > 0 ? doing : "-") + ", bench: " + (attending != null && engine != null ? engine.Doing(attending) : "-") + ", last: " + last);
            brokenBefore = n;
        }
    }
}
