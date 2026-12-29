using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Economy;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.AI;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // Business orders (game update 1.6.0, from store level 8): a business asks by mail for full boxes, ready on the collections pallet
    // within two days. She accepts the order, orders what the shop does not have and carries the boxes out. The van and the payment are
    // the game's own.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> business;
        private ConfigEntry<string> businessLeast;
        private readonly List<BusinessOrderRow> bizRows = new List<BusinessOrderRow>();
        private readonly HashSet<int> bizTold = new HashSet<int>();
        private readonly RetailStockPlanner.Census bizCensus = new RetailStockPlanner.Census();
        private float bizNext;
        private static readonly MethodInfo OnPallet1 = AccessTools.Method(typeof(StockBoxMobility), "MasterSetOnPallet");
        private static readonly MethodInfo LeftPlace = AccessTools.Method(typeof(StockBoxMobility), "OnLeftRestingPlace");

        private void InitBusiness()
        {
            business = Config.Entry("Business", "Orders", true, "Firmenbestellungen erledigen", "Handle business orders", group: "4|Teile und Ware bestellen|Ordering parts and stock", help: "Nimmt Firmenbestellungen aus den E-Mails an, bestellt fehlende Kartons und stellt sie auf die Abholpalette vor dem Laden. Firmen schreiben ab Ladenstufe 8.|Accepts business orders from the mail, orders missing boxes and puts them on the collections pallet outside. Businesses write from store level 8.");
            businessLeast = Choice("Business", "LeastProfit", "0", "Firmenbestellungen: Gewinn mindestens", "Business orders: least profit", List("0", "10", "15", "20", "25", "30"), group: "4|Teile und Ware bestellen|Ordering parts and stock", help: "Bestellungen mit weniger Gewinn bleiben in den E-Mails liegen, du entscheidest selbst.|Orders with less profit stay in the mail for you to decide.", needs: "Orders", names: "0=Jede annehmen/Accept every one;*=# %/# %");
        }

        private static void PatchBusiness(Harmony h)
        {
            MethodInfo may = AccessTools.Method(typeof(StoreCashier), "AssistantMayHandle");
            if (may != null) h.Patch(may, postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterMayHandle)));
        }

        // The box she carries out is not for the stock helpers
        private static void AfterMayHandle(StockBoxMobility carton, ref bool __result)
        {
            if (!__result || I == null || carton == null) return;
            if (I.load == carton || (carton.Box != null && I.BizKeeps(carton.Box.ContentsPartId))) __result = false;
        }

        // The last boxes that fit an accepted order are not unpacked onto the shelves. If there are more of them than she needs, the helpers may take them.
        private readonly HashSet<int> bizKeep = new HashSet<int>();
        private float bizKeepAt = -10f;

        private bool BizKeeps(int part)
        {
            if (Time.unscaledTime - bizKeepAt > 1f)
            {
                bizKeepAt = Time.unscaledTime;
                bizKeep.Clear();
                if (hired && shift && canCarry && Accepted(out BusinessOrderRow r))
                    for (int i = 0; i < r.LineCount; i++)
                    {
                        int id = r.PartAt(i), need = r.UnitsAt(i) - Biz.UnitsOnPallet(id), free = 0;
                        if (need <= 0) continue;
                        foreach (StockBoxMobility m in SceneBoxes()) if (BizCarton(m, id)) free += m.Box.Count;
                        if (free - Shop.UnitsPerBox(Shop.Parts.GetOrNull(id)) < need) bizKeep.Add(id);
                    }
            }
            return bizKeep.Contains(part);
        }

        private static BusinessOrders Biz { get { BusinessOrders b = Career != null ? Career.Business : null; return b != null && b.IsReady ? b : null; } }

        private bool Accepted(out BusinessOrderRow row)
        {
            row = default(BusinessOrderRow);
            BusinessOrders b = business.Value ? Biz : null;
            return b != null && b.TryAccepted(out row);
        }

        // What the boxes cost, for the units asked for
        private static long BizCost(BusinessOrderRow r)
        {
            long n = 0L;
            for (int i = 0; i < r.LineCount; i++) n += (long)Shop.WholesaleCents(Shop.Parts.GetOrNull(r.PartAt(i))) * r.UnitsAt(i);
            return n;
        }

        private bool BizWanted(BusinessOrderRow r)
        {
            long cost = BizCost(r);
            return r.PayCents - cost > 0L && (r.PayCents - cost) * 100L >= cost * Number(businessLeast.Value);
        }

        // At the computer: accept, and clear away what is over
        private bool DoBusinessMail()
        {
            BusinessOrders b = business.Value ? Biz : null;
            if (b == null) return false;
            Fusion.PlayerRef me = Shop.Runner.LocalPlayer;
            bool busy = b.TryAccepted(out _);
            b.CopyOrders(bizRows);
            foreach (BusinessOrderRow r in bizRows)
            {
                if (r.State == BusinessOrders.Offered)
                {
                    if (busy || !BizWanted(r) || !b.ValidateAction(r.Id, BusinessOrders.Accept, me, out _)) continue;
                    b.RequestAction(r.Id, BusinessOrders.Accept);
                    if (!b.TryOrder(r.Id, out BusinessOrderRow now) || now.State != BusinessOrders.Accepted) continue;
                    if (b.ValidateAction(r.Id, BusinessOrders.MarkRead, me, out _)) b.RequestAction(r.Id, BusinessOrders.MarkRead);
                    Did(T("Firmenbestellung angenommen: ", "Business order accepted: ") + r.Name + T(", Gewinn ", ", profit ") + Money(r.PayCents - BizCost(r)));
                    return true;
                }
                if (r.Open) continue;
                if (r.State == BusinessOrders.Collected && bizTold.Add(r.Id)) Did(T("Firmenbestellung bezahlt: ", "Business order paid: ") + r.Name + ", " + Money(r.PayCents), 12);
                if (deleteDone.Value && b.ValidateAction(r.Id, BusinessOrders.Delete, me, out _)) { b.RequestAction(r.Id, BusinessOrders.Delete); return true; }
                if (b.ValidateAction(r.Id, BusinessOrders.MarkRead, me, out _)) { b.RequestAction(r.Id, BusinessOrders.MarkRead); return true; }
            }
            return false;
        }

        // A box she found no way to does not count for five minutes, so another one is ordered in time
        private readonly Dictionary<int, float> bizNoWay = new Dictionary<int, float>();

        private bool BizCarton(StockBoxMobility m, int part) { return StockCarton(m, part) && !m.IsPackedInRack && !(bizNoWay.TryGetValue(Key(m), out float t) && Time.time < t); }

        // Cartons to order for the accepted order: what neither stands on the pallet nor lies in a carton nor is on its way
        private int BizMissing(BusinessOrderRow r, StoreCart cart)
        {
            BusinessOrders b = Biz;
            if (b == null) return 0;
            RetailStockPlanner.Count(Shop, Delivery, bizCensus);
            int n = 0;
            for (int i = 0; i < r.LineCount; i++)
            {
                int part = r.PartAt(i), per = Shop.UnitsPerBox(Shop.Parts.GetOrNull(part)), have = bizCensus.BoxedOf(part) + bizCensus.OrderedOf(part);
                // the game counts every box, on the pallet and in the hands of a helper too, but not all of them can be fetched
                foreach (StockBoxMobility m in SceneBoxes()) if (StockCarton(m, part) && !BizCarton(m, part)) have -= m.Box.Count;
                int units = r.UnitsAt(i) - have;
                if (units <= 0 || per <= 0) continue;
                int boxes = (units + per - 1) / per;
                n += boxes;
                if (cart != null) cart.Adjust(part, boxes, Shop.DeliveryCartonCap);
            }
            return n;
        }

        private bool DoBusinessStock()
        {
            if (!Accepted(out BusinessOrderRow r)) { held.Remove("business"); return false; }
            if (Throttled("business")) return false;
            tryNext["business"] = Time.time + 15f;
            held.Remove("business");
            DeliveryService d = Delivery;
            if (d == null || !d.IsReady || d.OrdersInFlight >= d.MaxOrdersInFlight) return false;
            var cart = new StoreCart();
            if (BizMissing(r, cart) == 0) return false;
            int[] lines = cart.ToPackedLines();
            if (lines.Length == 0) return false;
            // The business pays for these boxes, so only the buffer holds them back
            long free = Shop.AvailableCashCents - Cents(buffer.Value) - Ahead("business");
            if (!Place(d, lines, free, out long total)) { if (total > free) held["business"] = total; return false; }
            int boxes = 0;
            foreach (int l in lines) boxes += OrderRules.LineCartons(l);
            Did(T("Ware für eine Firmenbestellung bestellt: ", "Stock for a business order ordered: ") + boxes + (boxes == 1 ? T(" Karton", " carton") : T(" Kartons", " cartons")) + T(" für ", " for ") + Money(total));
            return true;
        }

        private static DeliveryPoint BizBay()
        {
            if (points == null || points.Length == 0 || points[0] == null) points = FindObjectsByType<DeliveryPoint>(FindObjectsInactive.Exclude);
            foreach (DeliveryPoint d in points) if (d != null && d.HasCollectionPallet) return d;
            return null;
        }

        // The next box for the pallet: full ones first, so no more goes out than was asked for, loose ones before those on the storage racks, then the nearest
        private bool BizNext(out StockBoxMobility best, out int part)
        {
            best = null; part = 0;
            if (!Accepted(out BusinessOrderRow r)) return false;
            BusinessOrders b = Biz;
            float near = float.MaxValue;
            for (int i = 0; i < r.LineCount; i++)
            {
                int id = r.PartAt(i);
                if (b.UnitsOnPallet(id) >= r.UnitsAt(i)) continue;
                int per = Shop.UnitsPerBox(Shop.Parts.GetOrNull(id));
                foreach (StockBoxMobility m in SceneBoxes())
                {
                    if (!BizCarton(m, id) || Later(Key(m))) continue;
                    float d = (body != null ? (m.transform.position - body.transform.position).magnitude : 0f) + (m.IsOnStorageRack ? 1000f : 0f) + (m.Box.Count < per ? 5000f : 0f);
                    if (d < near) { near = d; best = m; part = id; }
                }
            }
            return best != null;
        }

        private bool ToCollections()
        {
            if (!canCarry || Time.time < bizNext) return false;
            bizNext = Time.time + 2f;
            if (BizBay() == null || !BizNext(out StockBoxMobility m, out int part)) return false;
            Begin(CarryOut(m, part), T("bringt Ware zur Abholpalette", "takes stock to the collections pallet"));
            return true;
        }

        // Beside the pallet. The boxes already standing on it do not count as in the way.
        private bool BesidePallet(BoxCollider pallet, out Vector3 spot)
        {
            spot = Vector3.zero;
            Bounds b = pallet.bounds;
            float best = float.MaxValue;
            for (int i = 0; i < 16; i++)
            {
                float w = i * Mathf.PI / 8f, x = Mathf.Sin(w), z = Mathf.Cos(w), k = 1f / Mathf.Max(Mathf.Abs(x), Mathf.Abs(z));
                var p = new Vector3(b.center.x + x * k * (b.extents.x + 0.45f), body.transform.position.y, b.center.z + z * k * (b.extents.z + 0.45f));
                if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 0.4f, -1) || !Route(hit.position, out float n) || n >= best) continue;
                best = n; spot = hit.position;
            }
            return best < float.MaxValue;
        }

        private IEnumerator CarryOut(StockBoxMobility m, int part)
        {
            NotNow(Key(m), 45f);
            Steps(T("geht zum Karton", "walks to the carton"), T("trägt ihn nach draußen", "carries it outside"), T("stellt ihn auf die Abholpalette", "puts it on the collections pallet"));
            yield return WalkTo(m.transform.position, m.transform);
            if (!arrived) { if (m != null) bizNoWay[Key(m)] = Time.time + 300f; yield break; }
            if (!BizCarton(m, part) || !PickUp(m)) yield break;
            stepAt = 1;
            DeliveryPoint bay = BizBay();
            if (bay == null) yield break;
            if (!BesidePallet(bay.CollectionSurface, out Vector3 spot)) { NotNow(Key(m), 120f); L.LogInfo("Collections pallet: no way"); yield break; }
            yield return Walk(spot, bay.CollectionSurface.bounds.center);
            if (!arrived || m == null || load != m) yield break;
            stepAt = 2;
            StockBox box = m.Box;
            // The order can be over by now, or somebody else has put the last box there
            if (box == null || !Accepted(out BusinessOrderRow r) || Biz.UnitsOnPallet(part) >= r.UnitsOf(part)) yield break;
            if (!bay.TryGetCollectionPlacement(DeliveryPoint.CartonBounds(box.Definition), out Vector3 at, out Quaternion turn)) { NotNow(Key(m), 90f); L.LogInfo("Collections pallet: no room"); yield break; }
            int units = box.Count;
            try
            {
                LeftPlace.Invoke(m, null);
                box.MasterCloseForStorage();
                OnPallet1.Invoke(m, new object[] { at, turn });
            }
            catch (Exception e) { L.LogWarning("Collections pallet: " + (e.InnerException ?? e).Message); }
            PutDown();
            bizNext = 0f;
            PartDefinition p = Shop.Parts.GetOrNull(part);
            Did(T("Auf die Abholpalette gestellt: ", "Put on the collections pallet: ") + units + "x " + (p != null ? p.displayName : ""), 4);
        }

        private float bizShortAt = -10f;
        private int bizShort;

        // For the plan at the edge. It has a deadline, so it stands above what else has to wait.
        private void ShowBusiness(bool full)
        {
            BusinessOrders b = business.Value ? Biz : null;
            if (b == null) return;
            string name = T("Firmenbestellung: ", "Business order: ");
            if (b.TryAccepted(out BusinessOrderRow r))
            {
                if ((bool)b.TruckCalled) { hold.Insert(0, name + T("der Lieferwagen holt sie ab", "the van picks it up")); return; }
                if (Time.unscaledTime - bizShortAt > 3f) { bizShortAt = Time.unscaledTime; bizShort = BizMissing(r, null); }
                string state = b.UnitsReady(r) + T(" von ", " of ") + r.TotalUnits + T(" auf der Palette", " on the pallet");
                if (canCarry && BizNext(out _, out _)) todo.Insert(0, name + T("bringt Kartons nach draußen, ", "takes boxes outside, ") + state);
                else if (Kept("business") > 0L) hold.Insert(0, name + Saving);
                else hold.Insert(0, name + state + (bizShort > 0 && full ? ", " + Busy : Delivery != null && Delivery.WaitingForRoom ? T(", die Lieferpalette ist voll", ", the delivery pallet is full") : ""));
                return;
            }
            b.CopyOrders(bizRows);
            foreach (BusinessOrderRow o in bizRows)
            {
                if (o.State != BusinessOrders.Offered) continue;
                if (!BizWanted(o)) { hold.Add(name + o.Name + T(", zu wenig Gewinn", ", not enough profit")); continue; }
                Due(T("nimmt eine Firmenbestellung an: ", "accepts a business order: ") + o.Name, "Mail", 0);
                office.Add(name + T("nimmt an: ", "accepts: ") + o.Name);
            }
        }
    }
}