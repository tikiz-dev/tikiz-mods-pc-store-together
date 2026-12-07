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
    // Repair jobs by post. Three switches, each on its own:
    //   By post in:  the customer's PC arrives with the delivery van and lies on the delivery pallet, no customer brings it.
    //   By post out: a finished PC is put on a second pallet beside the delivery pallet. The van collects it and the job is paid.
    //   Bought PCs:  a PC bought from a listing arrives with the delivery van too, no seller carries it into the shop.
    // Everything goes through the game's own job data, so mail, money, reputation and goals behave as with a customer.
    // Lesson jobs, walk-ins and custom builds (where no customer brings a PC anyway) stay as they are. Works for the host.
    [BepInPlugin("tikiz.mailinrepairs", "Tikiz Mail-in Repairs", "1.4.0.1")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<bool> postIn, postOut, postBought;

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
                help: "Der PC eines angenommenen Auftrags kommt mit dem Lieferwagen und steht auf der Palette ANLIEFERUNG neben der Ladentür. Ist dort kein Platz frei, wartet er in der Post. Es bringt ihn kein Kunde mehr an die Theke. Lern-Aufträge und Laufkundschaft kommen weiter persönlich.|The PC of an accepted job arrives with the delivery van and stands on the ARRIVALS pallet beside the shop door. If no place is free there, it waits in the post. No customer brings it to the desk any more. Lesson jobs and walk-in customers still come in person.");
            postOut = Config.Entry("Post", "Out", true, "Fertige PCs gehen per Post", "Finished PCs leave by post",
                help: "Neben der Ladentür liegt die Palette ABHOLUNG. Trag einen fertigen PC hin, ziel auf die Palette oder ihr Schild und drück die Taste zum Abstellen (wie an der Werkbank): Er rückt an seinen Platz, der Lieferwagen holt ihn ab und der Auftrag wird bezahlt. Abholkunden kommen dann nicht mehr. Ein PC, dessen Reparatur noch nicht fertig ist, wird nicht angenommen.|The COLLECTION pallet lies beside the shop door. Carry a finished PC there, aim at the pallet or its sign and press the key for putting it down (as at a workbench): it goes to its place, the delivery van collects it and the job is paid. Customers no longer come to collect. A PC whose repair is not finished is not accepted.");
            postBought = Config.Entry("Post", "Bought", true, "Gekaufte PCs kommen per Post", "Bought PCs arrive by post",
                help: "Ein PC, den du über die Anzeigen gekauft hast, kommt mit dem Lieferwagen und steht auf der Palette ANLIEFERUNG neben der Ladentür. Der Verkäufer bringt ihn nicht mehr in den Laden. Verkäufer, die von sich aus im Laden anbieten, kommen weiter persönlich.|A PC you bought from a listing arrives with the delivery van and stands on the ARRIVALS pallet beside the shop door. The seller no longer carries it into the shop. Sellers who walk in with an offer of their own still come in person.");
            var h = new Harmony("tikiz.mailinrepairs");
            try { h.Patch(AccessTools.Method(typeof(CustomerSpawner), "MasterSpawnRepairVisitor"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeVisitor))); }
            catch (Exception e) { L.LogWarning("Repairs by post not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(MachineSpawner), "MasterSendSeller"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeSeller))); }
            catch (Exception e) { L.LogWarning("Bought PCs by post not possible: " + e.Message); }
            try
            {
                Type hand = typeof(PcStore.Player.FirstPersonInteractor);
                h.Patch(AccessTools.Method(hand, "FindHover"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterHover)));
                h.Patch(AccessTools.Method(hand, "TradeHints"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeTradeHints)));
                h.Patch(AccessTools.Method(hand, "HandleTradePress"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeTradePress)));
                h.Patch(AccessTools.Method(hand, "DrawHighlight"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterHighlight)));
            }
            catch (Exception e) { L.LogWarning("Putting a PC on the collection pallet with the interact key not possible, dropping it there still works: " + e.Message); }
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
                    if (!Room()) return false;                           // no place free on the arrivals pallet: it stays in the post until there is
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
            if (Spot(pc, out pos, out rot)) { mob.MasterRepairRest(pos, rot, 0); Later(mob); }
            job.ReceivedAt = shop.RepairNow;
            job.Status = RepairStatus.InWorkshop;
            job.DropWhenOpen = false;
            PutRepair.Invoke(shop, new object[] { job, false });
            shop.MasterTutorial(2048);
            L.LogInfo("Job " + job.Id + ": the PC arrived by post (" + job.Kind + ")");
            return true;
        }

        // A free place for a PC that arrives: on the mod's own pallets in front of the shop window, side by side.
        // If those are full or could not be built, on the delivery pallet, found the way the game finds a place for a carton.
        private static bool Spot(PcAssembly pc, out Vector3 pos, out Quaternion rot)
        {
            pos = default(Vector3); rot = Quaternion.identity; spotSlot = null; spotExact = true;
            try
            {
                if (I != null && I.root != null)
                    foreach (Transform a in I.arrivals)
                    {
                        if (a == null) continue;
                        foreach (Transform slot in a)
                        {
                            if (slot.name != "slot" || Taken(slot.position)) continue;
                            spotSlot = slot; spotExact = Stand(pc, slot, out pos, out rot);
                            return true;
                        }
                    }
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

        // ---------------------------------------------------------------- Bought PCs
        private static readonly MethodInfo SpawnTradePc = AccessTools.Method(typeof(MachineSpawner), "MasterSpawnTradePc");
        private static readonly PropertyInfo NextMachine = AccessTools.Property(typeof(MachineSpawner), "NextMachineId");
        private static readonly PropertyInfo Offers = AccessTools.Property(typeof(MachineSpawner), "TradeOffers");
        private static readonly PropertyInfo OffersVersion = AccessTools.Property(typeof(MachineSpawner), "TradeVersion");

        // The game calls this to send a seller with his PC: one who walks in with an offer, or one whose listing is paid already.
        // Only the paid ones travel by post, the others have to stand at the desk to be haggled with.
        private static readonly List<TradeOffer> offers = new List<TradeOffer>();
        private static readonly HashSet<int> inPerson = new HashSet<int>();   // could not be delivered: the seller brings these after all

        private static bool BeforeSeller(MachineSpawner __instance, ref TradeOffer offer, ref bool __result)
        {
            try
            {
                if (!On || !postBought.Value || offer.Source != TradeSource.Listing || offer.Phase != TradeStage.Agreed) return true;
                if (__instance == null || !__instance.HasStateAuthority || inPerson.Contains(offer.Id)) return true;
                __result = false;
                return false;                                            // it comes with the van, see Bought()
            }
            catch (Exception e) { L.LogWarning("Bought PC by post: " + e); }
            return true;
        }

        // Paid listings, one at a time. The game sends a seller only while no other seller is in the shop; the van does not wait for that.
        private static void Bought(ShopProgress shop)
        {
            MachineSpawner book = PcStore.SceneLookup.First<MachineSpawner>();
            StoreCareer c = StoreCareer.Instance;
            if (book == null || book.Object == null || !book.Object.IsValid || !book.HasStateAuthority) return;
            if (c == null || c.Clock == null || !c.Clock.IsReady || c.Clock.Phase != ShopPhase.Open) return;   // as the sellers: only while the shop is open
            book.CopyTradeOffers(offers);
            foreach (TradeOffer o in offers)
            {
                if (o.Source != TradeSource.Listing || o.Phase != TradeStage.Agreed || o.CustomerId != 0 || inPerson.Contains(o.Id)) continue;
                if (!Room()) return;                                      // it stays in the post until a place is free
                if (!VanHere(-1000 - o.Id, 40f)) return;
                bool ok = false;
                try { ok = DeliverBought(book, o); }
                catch (Exception e) { L.LogWarning("Offer " + o.Id + ": not by post, " + (e.InnerException ?? e)); }
                if (!ok) inPerson.Add(o.Id);
                return;
            }
        }

        // What the game does when the seller hands the PC over (MachineSpawner.MasterHandOver), only on the delivery pallet
        private static bool DeliverBought(MachineSpawner book, TradeOffer offer)
        {
            DeliveryPoint dp = PcStore.SceneLookup.First<DeliveryPoint>();
            if (dp == null || offer.RecordId <= 0) { L.LogInfo("Offer " + offer.Id + ": not by post, " + (dp == null ? "no delivery pallet" : "no purchase record")); return false; }
            PcMobility mob = SpawnTradePc.Invoke(book, new object[] { offer, dp.transform.position + Vector3.up * 0.3f, dp.transform.rotation }) as PcMobility;
            if (mob == null) { L.LogInfo("Offer " + offer.Id + ": not by post, the PC could not be made"); return false; }
            PcAssembly pc = mob.Assembly != null ? mob.Assembly : mob.GetComponent<PcAssembly>();
            Vector3 pos; Quaternion rot;
            if (pc == null || !Spot(pc, out pos, out rot)) { book.Runner.Despawn(mob.Object); L.LogInfo("Offer " + offer.Id + ": not by post, no room on the delivery pallet"); return false; }
            int id = Convert.ToInt32(NextMachine.GetValue(book, null)) + 1;
            NextMachine.SetValue(book, id, null);
            pc.MasterAssignMachineId(id);
            pc.MasterBeginTradeIn(offer.RecordId);
            pc.gameObject.name = "Machine " + id + " (trade-in " + offer.RecordId + ")";
            mob.MasterRepairRest(pos, rot, 0);
            Later(mob);
            ((Fusion.NetworkDictionary<int, TradeOffer>)Offers.GetValue(book, null)).Remove(offer.Id);
            OffersVersion.SetValue(book, book.TradeVersion + 1, null);
            L.LogInfo("Offer " + offer.Id + ": the bought PC arrived by post (machine " + id + ")");
            return true;
        }

        // ---------------------------------------------------------------- The pallets
        private GameObject root, pallet; private Bounds zone; private string builtFor; private DeliveryPoint builtAt; private float waitSince = -1f, settledSince = -1f; private bool builtBeside;
        private readonly List<Transform> arrivals = new List<Transform>();
        private static readonly FieldInfo PalletSurface = AccessTools.Field(typeof(DeliveryPoint), "palletSurface");
        private float nextLook;
        private static readonly List<RepairJob> jobs = new List<RepairJob>();
        private static readonly List<RepairJob> ready = new List<RepairJob>();
        // Two pallets beside each other fill the side wall of a full extension exactly (3.6 m less the window sill).
        // The proportions stay close to the game's own pallet, which is 2.27 m x 1.90 m.
        private const float Wide = 1.46f, Deep = 1.1f, High = 0.18f;

        // Room for one more PC that arrives. Without pallets of our own the delivery pallet takes them, as the game's cartons.
        private static bool Room()
        {
            if (I == null || I.root == null) return false;
            if (I.arrivals.Count == 0) return true;
            foreach (Transform a in I.arrivals)
                if (a != null) foreach (Transform slot in a) if (slot.name == "slot" && !Taken(slot.position)) return true;
            return false;
        }

        // A PC is moved by a bottom corner of its case, and the case is long along its own x. These are the usual numbers,
        // for the moment right after a PC is made: the game cannot tell its size yet.
        private static readonly Vector3 UsualMiddle = new Vector3(0.23f, 0f, 0.1f);

        // Where a PC stands: the middle of its case
        private static Vector3 Middle(PcMobility m)
        {
            Bounds b;
            PcAssemblyView view = m.GetComponent<PcAssemblyView>();
            if (view != null && view.TryGetMachineLocalBounds(out b)) return m.transform.TransformPoint(new Vector3(b.center.x, 0f, b.center.z));
            return m.transform.TransformPoint(UsualMiddle);
        }

        // PCs that were stood on a place before the game knew their size: put exactly as soon as it does
        private struct Waiting { public PcMobility Pc; public Transform Slot; public float Since; }
        private static readonly List<Waiting> waiting = new List<Waiting>();
        private static Transform spotSlot; private static bool spotExact;

        private static void Later(PcMobility mob)
        {
            if (mob != null && spotSlot != null && !spotExact) waiting.Add(new Waiting { Pc = mob, Slot = spotSlot, Since = Time.unscaledTime });
        }

        private static void Straighten()
        {
            for (int i = waiting.Count - 1; i >= 0; i--)
            {
                Waiting w = waiting[i];
                if (w.Pc == null || w.Slot == null || w.Pc.IsCarried || w.Pc.IsBenched || w.Pc.IsOnDisplay || Time.unscaledTime - w.Since > 30f) { waiting.RemoveAt(i); continue; }
                Vector3 pos; Quaternion rot;
                if (!Stand(w.Pc.GetComponent<PcAssembly>(), w.Slot, out pos, out rot)) continue;
                if ((w.Pc.transform.position - pos).sqrMagnitude < 0.3f) w.Pc.MasterRepairRest(pos, rot, 0);   // still where it was put
                waiting.RemoveAt(i);
            }
        }

        private static bool Taken(Vector3 at)
        {
            foreach (PcMobility m in PcStore.SceneSet<PcMobility>.Active)
            {
                if (m == null || m.IsCarried) continue;
                Vector3 d = Middle(m) - at;
                if (Mathf.Abs(d.y) < 1f && d.x * d.x + d.z * d.z < 0.04f) return true;
            }
            return false;
        }

        // The pose that puts the middle of a PC's case on a place, standing on it, its long side along the place's z.
        // True if the game could tell the size of the case, false if the usual numbers had to do.
        private static bool Stand(PcAssembly pc, Transform slot, out Vector3 pos, out Quaternion rot)
        {
            rot = slot.rotation * Quaternion.Euler(0f, -90f, 0f);   // the front of the case looks the way the place does, away from the sign
            pos = slot.position - rot * UsualMiddle;
            Bounds b;
            PcAssemblyView view = pc != null ? pc.GetComponent<PcAssemblyView>() : null;
            if (view == null || !view.TryGetMachineLocalBounds(out b)) return false;
            if (b.size.x < b.size.z) rot = slot.rotation;
            pos = slot.position - rot * new Vector3(b.center.x, b.min.y, b.center.z);
            return true;
        }

        private void Update()
        {
            if (Time.unscaledTime < nextLook) return;
            nextLook = Time.unscaledTime + 0.5f;
            try
            {
                ShopProgress shop = Shop;
                bool live = On && shop != null && shop.Object != null && shop.Object.IsValid && !shop.FreeBuildActive;
                bool wantIn = live && (postIn.Value || postBought.Value), wantOut = live && postOut.Value;
                if (!wantIn && !wantOut) { Clear(); return; }
                if (!Pallets(wantIn, wantOut)) return;
                if (!shop.HasStateAuthority) return;
                Straighten();
                if (postBought.Value)
                    try { Bought(shop); } catch (Exception e) { L.LogWarning("Bought PC by post: " + e); }
                if (wantOut && pallet != null) { Tidy(shop); Collect(shop); }
            }
            catch (Exception e) { nextLook = Time.unscaledTime + 10f; L.LogWarning("By post: " + e); }
        }

        private void Clear()
        {
            // gone at once, not at the end of the frame: what is built next must not find the old pallets still lying there
            if (root != null) { root.SetActive(false); DestroyImmediate(root); }
            root = null; pallet = null; builtFor = null; arrivals.Clear(); waitSince = settledSince = -1f;
        }

        private bool Pallets(bool wantIn, bool wantOut)
        {
            DeliveryPoint dp = PcStore.SceneLookup.First<DeliveryPoint>();
            if (dp == null) return false;
            // Right after loading the shop still has its first shape. The extensions decide where the pallets go, so they wait for those (a minute at most).
            PremisesExpansion premises = PremisesExpansion.Instance;
            ShopProgress shop = Shop;
            ShopGoals goals = PcStore.SceneLookup.First<ShopGoals>();
            StoreCareer career = StoreCareer.Instance;
            bool settled = premises == null || shop == null || (career != null && career.Initialized && career.LocalPlayer != null && goals != null && goals.IsReady
                && premises.AppliedRetailLevel == shop.RetailExpansionLevel
                && premises.AppliedDepthLevel == PremisesUpgradeCatalog.EffectiveDepth(shop.RetailExpansionLevel, goals.RetailDepthLevel));
            if (waitSince < 0f) waitSince = Time.unscaledTime;
            if (!settled) settledSince = -1f;
            else if (settledSince < 0f) settledSince = Time.unscaledTime;
            // settled for a few seconds: the saved extensions are read a moment after the shop itself is there
            if ((!settled || Time.unscaledTime - settledSince < 4f) && Time.unscaledTime - waitSince < 60f && root == null) return false;
            string key = (wantIn ? "in" : "") + (wantOut ? "out" : "") + (premises != null ? " " + premises.AppliedRetailLevel + "/" + premises.AppliedDepthLevel : "");
            if (root != null && builtFor == key && builtAt == dp) return true;
            Clear();
            root = new GameObject("Tikiz post pallets");
            builtFor = key; builtAt = dp;
            builtBeside = false;
            if (Front(dp, wantIn, wantOut)) return true;
            builtBeside = true;
            if (wantOut) Pallet(dp);   // no room beside the door: the collection pallet beside the delivery pallet, PCs arrive on that one
            return true;
        }

        // Something that belongs to the building or the street stands there. What players and deliveries put down does not count.
        private bool Blocked(Vector3 centre, Quaternion turn)
        {
            foreach (Collider c in Physics.OverlapBox(centre + Vector3.up * 0.95f, new Vector3(Wide / 2f - 0.05f, 0.55f, Deep / 2f - 0.05f), turn, ~0, QueryTriggerInteraction.Ignore))
            {
                if (c == null || c.transform.IsChildOf(root.transform)) continue;
                if (c.GetComponentInParent<Fusion.NetworkObject>() != null) continue;
                return true;
            }
            return false;
        }

        // The game's own delivery pallet: the model that is copied, and how big it is there
        private Transform Model(DeliveryPoint dp, out Bounds from)
        {
            from = default(Bounds);
            try
            {
                var surface = PalletSurface.GetValue(dp) as BoxCollider;
                Transform model = surface != null ? surface.transform : null;
                while (model != null && model.GetComponentInChildren<MeshRenderer>() == null) model = model.parent;
                if (surface == null || model == null) return null;
                from = surface.bounds;
                if (from.size.x < 0.5f || from.size.x > 4f || from.size.z < 0.5f || from.size.z > 4f || from.size.y < 0.05f || from.size.y > 0.8f) return null;
                return model;
            }
            catch (Exception) { return null; }
        }

        // One pallet for PCs that arrive and one for finished PCs, in the bay beside the door: the stretch of the shop front the game never moves.
        // With an extension that bay has a side wall: the pallets lie beside each other with their backs to it, the signs at the wall.
        // Without an extension they lie beside each other with their backs to the shop window.
        private bool Front(DeliveryPoint dp, bool wantIn, bool wantOut)
        {
            try
            {
                StoreDoorSign sign = PcStore.SceneLookup.First<StoreDoorSign>();
                PremisesExpansion premises = PremisesExpansion.Instance;
                if (sign == null || premises == null) return false;
                Bounds from;
                Transform model = Model(dp, out from);
                int n = (wantIn ? 1 : 0) + (wantOut ? 1 : 0);
                const float gap = 0.06f;
                float sill = PremisesExpansion.ShopFrontEdge + 0.62f;                 // in front of the window sill
                float wall = PremisesExpansion.DeepEast + 0.36f;                      // the side wall of an extension
                float door = sign.transform.position.x - 1.8f;                        // the way to the door stays free
                bool bay = premises.AppliedDepthLevel > 0;
                Quaternion turn = bay ? Quaternion.Euler(0f, 90f, 0f) : Quaternion.identity;   // the back of a pallet is its -z side
                var places = new List<Vector3>();
                for (int i = 0; i < n; i++)
                {
                    Vector3 c = bay ? new Vector3(wall + Deep / 2f, 0f, sill + Wide / 2f + i * (Wide + gap))
                        : new Vector3(door - Wide / 2f - i * (Wide + gap), 0f, sill + Deep / 2f);
                    // The ground itself: the lowest thing there. Not a PC or a carton somebody has left lying, not a manhole cover, not a pallet of ours.
                    float floor = float.MaxValue;
                    foreach (RaycastHit hit in Physics.RaycastAll(c + Vector3.up * 1.5f, Vector3.down, 1.7f, ~0, QueryTriggerInteraction.Ignore))
                        if (hit.collider != null && hit.collider.GetComponentInParent<Fusion.NetworkObject>() == null && !hit.collider.transform.root.name.StartsWith("Tikiz") && hit.point.y < floor) floor = hit.point.y;
                    if (floor == float.MaxValue || Mathf.Abs(floor) > 0.4f) { L.LogInfo("Pallets: no ground at " + c.ToString("F1")); return false; }
                    c.y = floor;
                    if (Blocked(c, turn)) { L.LogInfo("Pallets: no room beside the door at " + c.ToString("F1")); return false; }
                    places.Add(c);
                }
                // at the wall the arrivals lie at the window and the collection towards the street; at the window the collection is next to the door
                string inText = Lang.T("ANLIEFERUNG\n<size=60%>PCs per Post</size>", "ARRIVALS\n<size=60%>PCs by post</size>");
                Color inColour = new Color(0.35f, 0.75f, 0.95f);
                int k = 0;
                if (wantIn && (bay || !wantOut)) arrivals.Add(Build(places[k++], turn, "Tikiz arrival pallet", inText, inColour, model, from).transform);
                if (wantOut)
                {
                    pallet = Build(places[k++], turn, "Tikiz collection pallet", Lang.T("ABHOLUNG\n<size=60%>Fertige PCs</size>", "COLLECTION\n<size=60%>Finished PCs</size>"), new Color(1f, 0.55f, 0.1f), model, from);
                    Vector3 reach = turn * new Vector3(Wide, 0f, Deep);
                    zone = new Bounds(pallet.transform.position + Vector3.up * (High + 0.75f), new Vector3(Mathf.Abs(reach.x) + 0.04f, 1.7f, Mathf.Abs(reach.z) + 0.04f));
                }
                if (wantIn && arrivals.Count == 0) arrivals.Add(Build(places[k++], turn, "Tikiz arrival pallet", inText, inColour, model, from).transform);
                L.LogInfo("Pallets beside the door (" + (bay ? "backs to the side wall" : "backs to the window") + ", " + (model != null ? "the game's pallet" : "own pallet") + "): "
                    + (pallet != null ? "collection at " + pallet.transform.position.ToString("F1") + " " : "") + (arrivals.Count > 0 ? "arrivals at " + arrivals[0].position.ToString("F1") : ""));
                return true;
            }
            catch (Exception e) { L.LogInfo("Pallets beside the door: " + e.Message); arrivals.Clear(); pallet = null; return false; }
        }

        // A pallet with its sign at the back and the places PCs stand on. It is the game's own pallet brought to our size;
        // if that cannot be copied, one of boards.
        private GameObject Build(Vector3 at, Quaternion turn, string name, string label, Color colour, Transform model, Bounds from)
        {
            var p = new GameObject(name);
            p.transform.SetParent(root.transform, false);
            p.transform.SetPositionAndRotation(at, turn);
            GameObject copy = null;
            if (model != null)
                try
                {
                    var scaler = new GameObject("model");
                    scaler.transform.SetParent(p.transform, false);
                    var holder = new GameObject("holder"); holder.SetActive(false);   // inactive while copying, so no script of the copy wakes up
                    copy = Instantiate(model.gameObject, holder.transform);
                    foreach (var b in copy.GetComponentsInChildren<MonoBehaviour>(true)) DestroyImmediate(b);
                    copy.transform.SetParent(scaler.transform, true);
                    copy.transform.localScale = model.lossyScale;   // the size it has in the world, whatever its parents scaled
                    // where it lies around the middle of its underside, carried over to the new place
                    Vector3 offset = model.position - new Vector3(from.center.x, from.min.y, from.center.z);
                    copy.transform.SetPositionAndRotation(at + turn * offset, turn * model.rotation);
                    Destroy(holder);
                    scaler.transform.localScale = new Vector3(Wide / from.size.x, High / from.size.y, Deep / from.size.z);
                    if (copy.GetComponentInChildren<Collider>() == null) { var box = p.AddComponent<BoxCollider>(); box.center = new Vector3(0f, High / 2f, 0f); box.size = new Vector3(Wide, High, Deep); }
                }
                catch (Exception e) { L.LogInfo("Pallet model: " + e.Message); if (copy != null) Destroy(copy); copy = null; }
            if (copy == null)
            {
                Color wood = new Color(0.66f, 0.52f, 0.36f), dark = new Color(0.5f, 0.38f, 0.25f);
                for (int i = 0; i < 3; i++) Piece(p, new Vector3(0f, 0.05f, -Deep / 2f + 0.05f + i * (Deep - 0.1f) / 2f), new Vector3(Wide, 0.1f, 0.1f), dark);
                for (int i = 0; i < 7; i++) Piece(p, new Vector3(-Wide / 2f + 0.07f + i * (Wide - 0.14f) / 6f, High - 0.022f, 0f), new Vector3(0.14f, 0.044f, Deep), wood);
                var box = p.AddComponent<BoxCollider>();
                box.center = new Vector3(0f, High / 2f, 0f); box.size = new Vector3(Wide, High, Deep);
            }
            // the places: ten PCs, five beside each other in two rows, the back row first. They face the way the pallet does.
            for (int r = 0; r < 2; r++)
                for (int c = 0; c < 5; c++)
                {
                    var s = new GameObject("slot");
                    s.transform.SetParent(p.transform, false);
                    s.transform.localPosition = new Vector3(-0.58f + 0.29f * c, High + 0.02f, -0.27f + 0.54f * r);
                }
            // the sign behind the pallet. The post ends below the board, so it never crosses the writing.
            Vector3 foot = new Vector3(0f, 0f, -Deep / 2f - 0.02f);
            // post and board can be aimed at, like the pallet itself
            Piece(p, foot + new Vector3(0f, 0.625f, 0f), new Vector3(0.05f, 1.25f, 0.05f), new Color(0.25f, 0.25f, 0.27f), true);
            Piece(p, foot + new Vector3(0f, 1.4f, 0f), new Vector3(0.74f, 0.3f, 0.03f), colour, true);
            foreach (float side in new[] { 1f, -1f })
            {
                var text = new GameObject("text").AddComponent<TMPro.TextMeshPro>();
                text.transform.SetParent(p.transform, false);
                text.transform.localPosition = foot + new Vector3(0f, 1.4f, 0.02f * side);
                text.transform.localRotation = Quaternion.Euler(0f, side > 0 ? 180f : 0f, 0f);
                text.rectTransform.sizeDelta = new Vector2(0.72f, 0.28f);
                text.text = label;
                text.fontSize = 0.9f; text.alignment = TMPro.TextAlignmentOptions.Center; text.color = Color.black; text.fontStyle = TMPro.FontStyles.Bold;
            }
            return p;
        }

        private static GameObject Piece(GameObject parent, Vector3 at, Vector3 size, Color colour, bool solid = false)
        {
            GameObject o = GameObject.CreatePrimitive(PrimitiveType.Cube);
            if (!solid) Destroy(o.GetComponent<Collider>());
            o.transform.SetParent(parent.transform, false);
            o.transform.localPosition = at; o.transform.localScale = size;
            Paint(o, colour);
            return o;
        }

        // The old place, if there is no room in front of the window: a wooden slab with a sign, at the first free place around the delivery pallet
        private bool Pallet(DeliveryPoint dp)
        {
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
            pallet.transform.SetParent(root.transform, false);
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
            for (int i = 0; i < 6; i++)
            {
                var s = new GameObject("slot");
                s.transform.SetParent(pallet.transform, false);
                s.transform.localPosition = new Vector3(-0.35f + 0.35f * (i % 3), 0.3f, -0.2f + 0.4f * (i / 3));
            }
            L.LogInfo("Collection pallet beside the delivery pallet at " + at.ToString("F1") + (found ? "" : " (fallback place)"));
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
            if (root == null || pallet == null) return false;
            // An employee who carries it (the branch manager) only moves what is seen of it. It counts where the game has it at rest.
            if ((m.transform.position - m.UncarriedPosition).sqrMagnitude > 0.01f) return false;
            if (arrivals.Count == 0 && builtBeside) return zone.Contains(Middle(m));   // the old place beside the delivery pallet
            // On the pallet, or a little over its edge: whoever puts a PC down by hand does not hit a place exactly.
            // Less to the sides, where the arrivals pallet lies.
            Vector3 at = pallet.transform.InverseTransformPoint(Middle(m));
            return Mathf.Abs(at.x) < Wide / 2f + 0.1f && at.z > -Deep / 2f - 0.25f && at.z < Deep / 2f + 0.3f && at.y > -0.1f && at.y < 1.8f;
        }

        // ---------------------------------------------------------------- Putting a PC on the collection pallet by hand
        // As on a workbench: carry the PC, aim at the pallet, its sign or a PC that stands on it, and press the interact key.
        // The pallet gets the game's own outline, green if the PC may go there.
        private static bool aimed, aimedValid; private static string aimedWhy = "";
        private static readonly MethodInfo HintLine = AccessTools.Method(typeof(PcStore.Player.FirstPersonInteractor), "Hint");
        private static readonly MethodInfo Outline = AccessTools.Method(typeof(PcStore.Player.FirstPersonInteractor), "DrawSubtreeHighlight");
        private static readonly MethodInfo RefuseLine = AccessTools.Method(typeof(PcStore.Player.FirstPersonInteractor), "Refuse");
        private static readonly RaycastHit[] rayHits = new RaycastHit[24];

        private static Transform FreePlace()
        {
            if (I == null || I.pallet == null) return null;
            foreach (Transform s in I.pallet.transform) if (s.name == "slot" && !Taken(s.position)) return s;
            return null;
        }

        // After the game has found what the player looks at
        private static void AfterHover(PcMobility ___carriedMachine, Camera ___cam, float ___interactRange)
        {
            aimed = false;
            try
            {
                if (!On || !postOut.Value || I.pallet == null || ___carriedMachine == null || ___cam == null) return;
                Transform eye = ___cam.transform;
                // the nearest solid thing in the line of sight. The sign hangs a little further away than the pallet lies.
                int n = Physics.RaycastNonAlloc(new Ray(eye.position, eye.forward), rayHits, ___interactRange + 0.8f, ~0, QueryTriggerInteraction.Ignore);
                float nearest = float.MaxValue; Collider first = null;
                for (int i = 0; i < n; i++)
                {
                    Collider c = rayHits[i].collider;
                    if (c == null || c.transform.IsChildOf(eye.root) || c.transform.IsChildOf(___carriedMachine.transform) || rayHits[i].distance >= nearest) continue;
                    nearest = rayHits[i].distance; first = c;
                }
                if (first == null) return;
                if (!first.transform.IsChildOf(I.pallet.transform))
                {
                    PcMobility other = first.GetComponentInParent<PcMobility>();
                    if (other == null || !I.OnPallet(other)) return;
                }
                aimed = true; aimedValid = false;
                ShopProgress shop = Shop; RepairJob j; string why;
                PcAssembly pc = ___carriedMachine.Assembly;
                if (shop == null || pc == null || pc.RepairJobId == 0 || !shop.TryRepair(pc.RepairJobId, out j) || !ByPost(j)
                    || (j.Status != RepairStatus.InWorkshop && j.Status != RepairStatus.CollectionScheduled && j.Status != RepairStatus.CollectionWaiting))
                    aimedWhy = Lang.T("Nur PCs von Reparaturaufträgen gehen per Post", "Only PCs of repair jobs leave by post");
                else if (FreePlace() == null) aimedWhy = Lang.T("Die Abholpalette ist voll", "The collection pallet is full");
                else if (j.Status == RepairStatus.InWorkshop && !shop.ValidateRepairAction(j.Id, 2, shop.Runner.LocalPlayer, out why))
                {
                    // the game's own check for "ready for collection", and what it says is still missing
                    string detail = "";
                    try { detail = StoreText.Resolve(why); } catch (Exception) { }
                    if (string.IsNullOrEmpty(detail) || detail.StartsWith("repair.error") || detail.StartsWith("finder.error")) detail = "";
                    aimedWhy = Lang.T("Die Reparatur ist noch nicht fertig", "The repair is not finished yet") + (detail.Length > 0 ? ": " + detail : "");
                }
                else aimedValid = true;
            }
            catch (Exception e) { aimed = false; L.LogInfo("Aim: " + e.Message); }
        }

        // The line under the crosshair and the keys beside it. The game asks this first of all; true means that is the whole answer.
        private static bool BeforeTradeHints(object __instance, ref string context, ref bool __result)
        {
            if (!aimed) return true;
            try
            {
                context = aimedValid ? Lang.T("Abholpalette", "Collection pallet") : aimedWhy;
                if (aimedValid) HintLine.Invoke(__instance, new object[] { "Interact", Lang.T("Auf die Palette stellen", "Put on the pallet"), false });
                HintLine.Invoke(__instance, new object[] { "Drop", StoreText.Get("hint.drop"), false });
                __result = true;
                return false;
            }
            catch (Exception) { return true; }
        }

        // The interact key. The game asks this first of all when it is pressed; true means the press is used up.
        private static bool BeforeTradePress(object __instance, PcMobility ___carriedMachine, ref bool __result)
        {
            if (!aimed || ___carriedMachine == null) return true;
            try
            {
                __result = true;
                if (!aimedValid) { RefuseLine.Invoke(__instance, new object[] { aimedWhy }); return false; }
                Transform place = FreePlace();
                if (place == null) return false;
                aimed = false;
                // a guest cannot place it, he lets go of it: the host's game puts it on a place once it lies on the pallet
                if (!___carriedMachine.HasStateAuthority) { ___carriedMachine.RequestDrop(); return false; }
                Vector3 pos; Quaternion rot;
                Stand(___carriedMachine.Assembly, place, out pos, out rot);
                ___carriedMachine.MasterRepairRest(pos, rot, 0);
                return false;
            }
            catch (Exception e) { L.LogInfo("Put down: " + (e.InnerException ?? e).Message); return true; }
        }

        private static void AfterHighlight(object __instance)
        {
            if (!aimed || I == null || I.pallet == null) return;
            try { Outline.Invoke(__instance, new object[] { I.pallet.transform, (bool?)aimedValid }); } catch (Exception) { }
        }

        // A job's PC somebody has dropped on the collection pallet goes to a free place there: beside the others, its front forward,
        // just as the branch manager puts one down. One at a time, the next look sees that place as taken.
        private void Tidy(ShopProgress shop)
        {
            foreach (PcMobility m in PcStore.SceneSet<PcMobility>.Active)
            {
                if (m == null || m.Assembly == null || m.Assembly.RepairJobId == 0 || !OnPallet(m)) continue;
                RepairJob j;
                if (!shop.TryRepair(m.Assembly.RepairJobId, out j) || !ByPost(j)) continue;
                Transform free = null; bool stands = false, known = true;
                Vector3 pos; Quaternion rot;
                foreach (Transform s in pallet.transform)
                {
                    if (s.name != "slot") continue;
                    if (!Stand(m.Assembly, s, out pos, out rot)) { known = false; break; }   // its size is not known yet, at the next look
                    if ((m.transform.position - pos).sqrMagnitude < 0.0025f && Quaternion.Angle(m.transform.rotation, rot) < 3f) { stands = true; break; }
                    if (free == null && !Taken(s.position)) free = s;
                }
                if (!known || stands || free == null) continue;
                Stand(m.Assembly, free, out pos, out rot);
                m.MasterRepairRest(pos, rot, 0);
                L.LogInfo("Job " + j.Id + ": put on a place of the collection pallet");
                return;
            }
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
