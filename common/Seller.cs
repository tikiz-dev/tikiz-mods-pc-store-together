using System;
using System.Collections;
using System.Collections.Generic;
using PcStore.Parts;
using PcStore.Shop;
using UnityEngine;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.Common
{
    // Sells workshop parts through the game itself. Reserved parts, customer parts and what is kept for a bought PC stay untouched.
    internal sealed class Seller
    {
        internal string Result = "";
        internal int Count;
        internal long Cents;
        private readonly List<RepairJob> jobs = new List<RepairJob>();

        private bool NeededByJob(int id)
        {
            foreach (RepairJob j in jobs) if (j.InHand && j.ReplacementPartId == id) return true;
            return false;
        }

        private int Sellable(ShopProgress s, PartDefinition p, PartCondition c)
        {
            if (p == null || !s.CanSellPart(p.partId, c, out long _)) return 0;
            if (c != PartCondition.Broken && NeededByJob(p.partId)) return 0;
            return Math.Max(0, s.AvailablePartCount(p.partId, c) - Shared.KeptCount(Code(p.partId, c), 0));
        }

        internal int Total(ShopProgress s, PartCondition c, out long cents)
        {
            int n = 0; cents = 0;
            jobs.Clear(); s.CopyRepairs(jobs);
            foreach (PartDefinition p in s.Parts.Parts)
            {
                int k = Sellable(s, p, c);
                n += k; cents += k * ShopProgress.PartSaleValue(p, c);
            }
            return n;
        }

        internal static long Code(int part, PartCondition c) { return part * 4L + (int)c; }

        // limit = only these parts (after a removal or rebuild), null = everything in storage
        internal IEnumerator Sell(ShopProgress s, Dictionary<long, int> limit, bool broken, bool used, Func<bool> cancelled)
        {
            int n = 0; long sum = 0; bool stop = false;
            jobs.Clear(); s.CopyRepairs(jobs);
            var list = new List<PartDefinition>(s.Parts.Parts);
            foreach (PartDefinition p in list)
            {
                foreach (PartCondition c in new[] { PartCondition.Broken, PartCondition.Used })
                {
                    if (c == PartCondition.Broken ? !broken : !used) continue;
                    int k = Server(s) ? Sellable(s, p, c) : 0;
                    if (limit != null) { limit.TryGetValue(p == null ? 0 : Code(p.partId, c), out int m); k = Math.Min(k, m); }
                    while (k-- > 0 && !stop)
                    {
                        if (cancelled() || !Server(s)) { stop = true; break; }
                        int before = s.PartStock(p.partId).Count(c);
                        // The game's own request needs the player near the workshop. After a removal or rebuild the player may be elsewhere.
                        if (limit == null) s.RequestSellPart(p.partId, c); else s.MasterSellPart(p.partId, c, out long _);
                        float until = Time.unscaledTime + 1f;
                        while (Server(s) && s.PartStock(p.partId).Count(c) >= before && Time.unscaledTime < until) yield return null;
                        if (!Server(s) || s.PartStock(p.partId).Count(c) >= before) { stop = true; break; }
                        n++; sum += ShopProgress.PartSaleValue(p, c);
                        yield return null;
                    }
                    if (stop) break;
                }
                if (stop) break;
            }
            Count = n; Cents = sum;
            Result = n + (n == 1 ? T(" Teil", " part") : T(" Teile", " parts")) + T(" verkauft: ", " sold: ") + Money(sum) + (stop && !cancelled() ? T(" (abgebrochen)", " (aborted)") : "");
        }
    }
}
