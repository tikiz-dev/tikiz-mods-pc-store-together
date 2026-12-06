using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.MailInRepairs
{
    // Repair jobs by post. Two switches, each on its own:
    //   By post in:  the customer's PC arrives with the delivery van and lies on the delivery pallet, no customer brings it.
    //   By post out: a finished PC is put on a second pallet beside the delivery pallet. The van collects it and the job is paid.
    // Everything goes through the game's own job data, so mail, money, reputation and goals behave as with a customer.
    // Lesson jobs, walk-ins and custom builds (where no customer brings a PC anyway) stay as they are. Works for the host.
    [BepInPlugin("tikiz.mailinrepairs", "Tikiz Mail-in Repairs", "1.4.0.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<bool> postIn, postOut;

        // What the game keeps private. The calls are the ones its own code makes when a customer hands a PC over or pays.
        private static readonly MethodInfo SpawnMachine = AccessTools.Method(typeof(ShopProgress), "SpawnRepairMachine");
        private static readonly MethodInfo PutRepair = AccessTools.Method(typeof(ShopProgress), "PutRepair");
        private static readonly MethodInfo PaymentReady = AccessTools.Method(typeof(ShopProgress), "RepairPaymentReady");
        private static readonly MethodInfo ChargeUsb = AccessTools.Method(typeof(ShopProgress), "MasterChargeForgottenUsb");
        private static readonly MethodInfo UsbNotice = AccessTools.Method(typeof(ShopProgress), "RPC_RepairUsbReplacement");
        private static readonly MethodInfo InventoryCost = AccessTools.Method(typeof(ShopProgress), "ServiceInventoryCost");
        private static readonly MethodInfo RecordSettlement = AccessTools.Method(typeof(ShopProgress), "MasterRecordServiceSettlement");
        private static readonly MethodInfo RecordSuccess = AccessTools.Method(typeof(ShopProgress), "RecordSuccessfulService");
        private static readonly PropertyInfo DayRevenue = AccessTools.Property(typeof(ShopProgress), "DayRevenueCents");
        private static readonly PropertyInfo LifeRevenue = AccessTools.Property(typeof(ShopProgress), "LifetimeRevenueCents");

        private void Awake()
        {
            I = this; L = Logger;
            postIn = Config.Entry("Post", "In", true, "PCs kommen per Post", "PCs arrive by post",
                help: "Der PC eines angenommenen Auftrags kommt mit dem Lieferwagen und liegt auf der Lieferpalette. Es bringt ihn kein Kunde mehr an die Theke. Lern-Aufträge und Laufkundschaft kommen weiter persönlich.|The PC of an accepted job arrives with the delivery van and lies on the delivery pallet. No customer brings it to the desk any more. Lesson jobs and walk-in customers still come in person.");
            postOut = Config.Entry("Post", "Out", true, "Fertige PCs gehen per Post", "Finished PCs leave by post",
                help: "Neben der Lieferpalette liegt eine zweite Palette. Stell einen fertigen PC darauf: Der Lieferwagen holt ihn ab und der Auftrag wird bezahlt. Abholkunden kommen dann nicht mehr. Ist der PC noch nicht richtig repariert, bleibt er liegen.|A second pallet lies beside the delivery pallet. Put a finished PC on it: the delivery van collects it and the job is paid. Customers no longer come to collect. A PC that is not repaired properly stays where it is.");
            var h = new Harmony("tikiz.mailinrepairs");
            try { h.Patch(AccessTools.Method(typeof(CustomerSpawner), "MasterSpawnRepairVisitor"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeVisitor))); }
            catch (Exception e) { L.LogWarning("Repairs by post not possible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Mail-in Repairs ready");
        }

        private static bool On { get { return I != null && I.enabled; } }

        private static ShopProgress Shop { get { StoreCareer c = StoreCareer.Instance; return c != null ? c.Shop : null; } }

        // Jobs that travel by post: a normal repair with a customer's PC
        private static bool ByPost(RepairJob j) { return !j.WalkIn && j.Beginner == 0 && j.Kind != RepairKind.ExactPartsCommission; }

        // ---------------------------------------------------------------- The van
        // The game's delivery van, asked to stop by. True once it stands at the kerb, or when there is no van to wait for.
        private static DeliveryService delivery;
        private static readonly Dictionary<int, float> waitingSince = new Dictionary<int, float>();

        private static bool VanHere(int key, float patience)
        {
            float since;
            if (!waitingSince.TryGetValue(key, out since)) waitingSince[key] = since = Time.unscaledTime;
            bool parked = false, asked = false;
            try
            {
                if (delivery == null) delivery = PcStore.SceneLookup.First<DeliveryService>();
                if (delivery != null) asked = delivery.MasterRequestTruckVisit(out parked);
            }
            catch (Exception) { asked = false; }
            if (!asked || parked || Time.unscaledTime - since > patience) { waitingSince.Remove(key); return true; }
            return false;
        }

        // ---------------------------------------------------------------- By post in
        // The game calls this when a customer is due: to bring a PC, to collect one, to take one back, or to pay.
        private static bool BeforeVisitor(RepairJob job, ref bool __result)
        {
            try
            {
                if (!On || !ByPost(job)) return true;
                ShopProgress shop = Shop;
                if (shop == null || !shop.HasStateAuthority) return true;
                if (job.Status == RepairStatus.DropOffScheduled && postIn.Value)
                {
                    __result = false;
                    if (!VanHere(job.Id, 40f)) return false;            // on its way, no customer meanwhile
                    return !Deliver(shop, job);                          // could not be delivered: the customer brings it after all
                }
                if (job.Status == RepairStatus.CollectionScheduled && postOut.Value) { __result = false; return false; }   // leaves by post
            }
            catch (Exception e) { L.LogWarning("By post: " + e); }
            return true;
        }

        // What the game's own "bring in" does at the desk, only on the delivery pallet
        private static bool Deliver(ShopProgress shop, RepairJob job)
        {
            if (shop.RepairDesk == null) return false;
            PcAssembly pc = shop.RepairMachine(job.Id);
            if (pc == null) pc = SpawnMachine.Invoke(shop, new object[] { job, null }) as PcAssembly;
            PcMobility mob = pc != null ? pc.GetComponent<PcMobility>() : null;
            if (mob == null || mob.IsCarried) return false;
            Vector3 pos; Quaternion rot;
            if (Spot(pc, out pos, out rot)) mob.MasterRepairRest(pos, rot, 0);
            job.ReceivedAt = shop.RepairNow;
            job.Status = RepairStatus.InWorkshop;
            job.DropWhenOpen = false;
            PutRepair.Invoke(shop, new object[] { job, false });
            shop.MasterTutorial(2048);
            L.LogInfo("Job " + job.Id + ": the PC arrived by post (" + job.Kind + ")");
            return true;
        }

        // A free place on the delivery pallet, found the way the game finds one for a carton
        private static bool Spot(PcAssembly pc, out Vector3 pos, out Quaternion rot)
        {
            pos = default(Vector3); rot = Quaternion.identity;
            try
            {
                DeliveryPoint dp = PcStore.SceneLookup.First<DeliveryPoint>();
                if (dp == null) return false;
                Bounds b = new Bounds(new Vector3(0f, 0.25f, 0f), new Vector3(0.3f, 0.5f, 0.5f));
                PcAssemblyView view = pc.GetComponent<PcAssemblyView>();
                Bounds own;
                if (view != null && view.TryGetMachineLocalBounds(out own)) b = own;
                if (!dp.TryGetPlacement(b, out pos, out rot)) return false;
                return true;
            }
            catch (Exception e) { L.LogInfo("Pallet spot: " + e.Message); return false; }
        }

        // ---------------------------------------------------------------- By post out
        private GameObject pallet; private Bounds zone; private DeliveryPoint palletFor;
        private static readonly FieldInfo PalletSurface = AccessTools.Field(typeof(DeliveryPoint), "palletSurface");
        private float nextLook;
        private static readonly List<RepairJob> jobs = new List<RepairJob>();
        private static readonly List<RepairJob> ready = new List<RepairJob>();

        private void Update()
        {
            if (Time.unscaledTime < nextLook) return;
            nextLook = Time.unscaledTime + 0.5f;
            try
            {
                ShopProgress shop = Shop;
                bool active = On && postOut.Value && shop != null && shop.Object != null && shop.Object.IsValid && !shop.FreeBuildActive;
                if (!active) { if (pallet != null) { Destroy(pallet); pallet = null; palletFor = null; } return; }
                if (!Pallet()) return;
                if (!shop.HasStateAuthority) return;
                Collect(shop);
            }
            catch (Exception e) { nextLook = Time.unscaledTime + 10f; L.LogWarning("By post out: " + e); }
        }

        // The second pallet: a wooden slab with a sign, at the first free place around the delivery pallet
        private bool Pallet()
        {
            DeliveryPoint dp = PcStore.SceneLookup.First<DeliveryPoint>();
            if (dp == null) return false;
            if (pallet != null && palletFor == dp) return true;
            if (pallet != null) Destroy(pallet);
            Bounds area;
            Vector3 size = new Vector3(1.2f, 0.14f, 1.0f); Vector3 centre = dp.transform.position;
            if (dp.TryGetPalletArea(out area)) { size = new Vector3(Mathf.Clamp(area.size.x, 0.9f, 1.6f), 0.14f, Mathf.Clamp(area.size.z, 0.8f, 1.4f)); centre = area.center; }
            Transform t = dp.transform; float floor = centre.y;
            RaycastHit ground;
            if (Physics.Raycast(centre + t.right * 3f + Vector3.up * 1.5f, Vector3.down, out ground, 4f, ~0, QueryTriggerInteraction.Ignore)) floor = ground.point.y;
            Vector3[] ways = { t.right, -t.right, -t.forward, t.forward };
            Vector3 at = Vector3.zero; bool found = false;
            foreach (Vector3 way in ways)
                for (float far = 0.45f; far <= 1.2f && !found; far += 0.25f)
                {
                    float reach = Mathf.Abs(Vector3.Dot(way, t.right)) > 0.5f ? (dp.TryGetPalletArea(out area) ? area.extents.x : 0.6f) + size.x / 2f : (dp.TryGetPalletArea(out area) ? area.extents.z : 0.5f) + size.z / 2f;
                    Vector3 c = centre + way * (reach + far); c.y = floor;
                    RaycastHit hit;
                    if (!Physics.Raycast(c + Vector3.up * 1.2f, Vector3.down, out hit, 2.4f, ~0, QueryTriggerInteraction.Ignore) || Mathf.Abs(hit.point.y - floor) > 0.2f) continue;   // no level ground there
                    if (Physics.CheckBox(c + Vector3.up * 0.75f, new Vector3(size.x / 2f - 0.05f, 0.6f, size.z / 2f - 0.05f), t.rotation, ~0, QueryTriggerInteraction.Ignore)) continue;   // something stands there
                    at = c; found = true;
                }
            if (!found) { at = centre + t.right * 2.2f; at.y = floor; L.LogInfo("Collection pallet: no free place found beside the delivery pallet, placed 2.2 m to its side"); }
            pallet = new GameObject("Tikiz collection pallet");
            pallet.transform.SetPositionAndRotation(at, t.rotation);
            // looks like the delivery pallet: a copy of its model, without the game's scripts. If that is not possible, a wooden slab.
            GameObject copy = null;
            try
            {
                var surface = PalletSurface.GetValue(dp) as BoxCollider;
                Transform model = surface != null ? surface.transform : null;
                while (model != null && model.GetComponentInChildren<MeshRenderer>() == null) model = model.parent;
                if (model != null)
                {
                    var parts = model.GetComponentsInChildren<MeshRenderer>();
                    Bounds all = parts[0].bounds; foreach (var r in parts) all.Encapsulate(r.bounds);
                    if (parts.Length <= 12 && all.size.x < 3f && all.size.z < 3f && all.size.y < 1f)
                    {
                        var holder = new GameObject("holder"); holder.SetActive(false);   // inactive while copying, so no script of the copy wakes up
                        copy = Instantiate(model.gameObject, holder.transform);
                        foreach (var b in copy.GetComponentsInChildren<MonoBehaviour>(true)) DestroyImmediate(b);
                        copy.transform.SetParent(pallet.transform, true);
                        copy.transform.localScale = model.lossyScale;   // the size it has in the world, whatever its parents scaled
                        Vector3 shift = at - centre; shift.y = 0f;   // same height as the original, moved sideways
                        copy.transform.SetPositionAndRotation(model.position + shift, model.rotation);
                        Destroy(holder);
                        if (copy.GetComponentInChildren<Collider>() == null) copy.AddComponent<BoxCollider>();
                    }
                }
            }
            catch (Exception e) { L.LogInfo("Pallet model: " + e.Message); if (copy != null) Destroy(copy); copy = null; }
            if (copy == null)
            {
                GameObject slab = GameObject.CreatePrimitive(PrimitiveType.Cube);
                slab.transform.SetParent(pallet.transform, false);
                slab.transform.localPosition = new Vector3(0f, size.y / 2f, 0f);
                slab.transform.localScale = size;
                Paint(slab, new Color(0.62f, 0.44f, 0.24f));
            }
            // the sign: a post with a board that says what the pallet is for
            // at the corner that points away from the delivery pallet, so nobody takes it for that one's sign
            Vector3 toDelivery = pallet.transform.InverseTransformPoint(new Vector3(centre.x, at.y, centre.z));
            Vector3 corner = new Vector3((toDelivery.x > 0f ? -1f : 1f) * (size.x / 2f + 0.12f), 0f, (toDelivery.z > 0f ? -1f : 1f) * (size.z / 2f + 0.12f));
            GameObject post = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(post.GetComponent<Collider>());
            post.transform.SetParent(pallet.transform, false);
            post.transform.localScale = new Vector3(0.05f, 1.5f, 0.05f);
            post.transform.localPosition = corner + new Vector3(0f, 0.75f, 0f);
            Paint(post, new Color(0.25f, 0.25f, 0.27f));
            GameObject board = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Destroy(board.GetComponent<Collider>());
            board.transform.SetParent(pallet.transform, false);
            board.transform.localScale = new Vector3(0.74f, 0.3f, 0.03f);
            board.transform.localPosition = corner + new Vector3(corner.x > 0f ? -0.36f : 0.36f, 1.4f, 0f);   // the board hangs over the pallet
            Paint(board, new Color(1f, 0.55f, 0.1f));
            foreach (float side in new[] { 1f, -1f })
            {
                var text = new GameObject("text").AddComponent<TMPro.TextMeshPro>();
                text.transform.SetParent(pallet.transform, false);
                text.transform.localPosition = board.transform.localPosition + new Vector3(0f, 0f, 0.02f * side);
                text.transform.localRotation = Quaternion.Euler(0f, side > 0 ? 180f : 0f, 0f);
                text.rectTransform.sizeDelta = new Vector2(0.72f, 0.28f);
                text.text = Lang.T("ABHOLUNG\n<size=60%>Fertige PCs</size>", "COLLECTION\n<size=60%>Finished PCs</size>");
                text.fontSize = 0.9f; text.alignment = TMPro.TextAlignmentOptions.Center; text.color = Color.black; text.fontStyle = TMPro.FontStyles.Bold;
            }
            zone = new Bounds(at + Vector3.up * 0.7f, new Vector3(Mathf.Max(size.x, size.z) + 0.3f, 1.6f, Mathf.Max(size.x, size.z) + 0.3f));
            palletFor = dp;
            L.LogInfo("Collection pallet at " + at.ToString("F1") + (found ? "" : " (fallback place)"));
            return true;
        }

        private static void Paint(GameObject o, Color c)
        {
            var r = o.GetComponent<Renderer>();
            Shader s = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            if (s != null) r.material = new Material(s);
            r.material.color = c;
            if (r.material.HasProperty("_BaseColor")) r.material.SetColor("_BaseColor", c);
        }

        private bool OnPallet(PcMobility m)
        {
            if (m == null || m.IsCarried || m.IsFalling || m.IsBenched || m.IsOnDisplay || m.IsCustomerCarried) return false;
            return zone.Contains(m.transform.position);
        }

        // Finished PCs on the pallet: reported ready if that is still open, then collected by the van and paid
        private void Collect(ShopProgress shop)
        {
            shop.CopyRepairs(jobs);
            ready.Clear();
            foreach (RepairJob j in jobs)
            {
                if (!ByPost(j) || (j.Status != RepairStatus.InWorkshop && j.Status != RepairStatus.CollectionScheduled && j.Status != RepairStatus.CollectionWaiting)) continue;
                PcAssembly pc = shop.RepairMachine(j.Id);
                if (pc == null || !OnPallet(pc.GetComponent<PcMobility>())) continue;
                if (j.Status == RepairStatus.InWorkshop)
                {
                    // the same "ready" the mail app sends; the game refuses it while the repair is not right
                    if (shop.ValidateRepairAction(j.Id, 2, shop.Runner.LocalPlayer, out _)) shop.RequestRepairAction(j.Id, 2);
                    continue;
                }
                Customer visitor = Customer.RepairVisitor(j.Id);
                if (visitor != null) { visitor.MasterLeave(); continue; }   // somebody was already on the way: not needed any more
                if (!(bool)PaymentReady.Invoke(shop, new object[] { pc })) continue;
                ready.Add(j);
            }
            if (ready.Count == 0) { waitingSince.Remove(-1); return; }
            if (!VanHere(-1, 45f)) return;
            foreach (RepairJob j in ready) Settle(shop, j);
        }

        // The game's settlement at the till (ShopProgress.MasterSettleRepair plus the till's credit), without a customer
        private static void Settle(ShopProgress shop, RepairJob seen)
        {
            PcAssembly pc = shop.RepairMachine(seen.Id);
            if (pc == null) return;
            if ((bool)ChargeUsb.Invoke(shop, new object[] { seen.Id, pc }))
                try { UsbNotice.Invoke(shop, new object[] { shop.Runner.LocalPlayer, seen.Id }); } catch (Exception) { }
            RepairJob job;
            if (!shop.TryRepair(seen.Id, out job) || job.Status != RepairStatus.CollectionScheduled || !pc.RepairResultIsValid) return;
            job.FailedInspection = 0;
            long cost = (long)InventoryCost.Invoke(shop, new object[] { job, pc });
            if (!pc.MasterReleaseCustomerParts()) return;
            int advance = job.OutstandingAdvance;
            RecordSettlement.Invoke(shop, new object[] { job, cost, advance });
            job.PaidCents = job.QuotedCents + advance;
            job.PaidAt = shop.RepairNow;
            job.ReviewAt = job.PaidAt;
            job.FinishedAt = job.PaidAt;
            job.Status = RepairStatus.Closed;
            if (advance != 0)
            {
                DayRevenue.SetValue(shop, Convert.ChangeType(Convert.ToInt64(DayRevenue.GetValue(shop, null)) + advance, DayRevenue.PropertyType), null);
                LifeRevenue.SetValue(shop, Convert.ChangeType(Convert.ToInt64(LifeRevenue.GetValue(shop, null)) + advance, LifeRevenue.PropertyType), null);
            }
            if (job.QuotedCents > 0) shop.MasterCredit(job.QuotedCents, "workshop_payment");   // what the till books when the customer pays
            RecordSuccess.Invoke(shop, new object[] { job });
            PutRepair.Invoke(shop, new object[] { job, true });
            shop.MasterTutorial(16384);
            shop.Runner.Despawn(pc.Object);   // only now, paid: it left with the van
            L.LogInfo("Job " + job.Id + ": collected by post and paid, " + (job.PaidCents / 100f).ToString("F2"));
        }
    }
}
