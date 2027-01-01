using System;
using System.Collections.Generic;
using PcStore.Shop;
using PcStore.Parts;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.StoragePlan
{
    // A carton in the hands: the places it belongs to get a bright frame. Green: this product has its place here (label, storage plan, the
    // same goods in the rack, a shop shelf with the product and room for more). Yellow: no such place, only a free bay.
    // Only a picture on this computer, nothing in the game is changed, so it also works for guests of a room.
    public sealed partial class Plugin
    {
        private const float Bar = 0.018f;
        private static readonly Color Green = new Color32(61, 230, 126, 255), Yellow = new Color32(255, 196, 46, 255);

        private struct Spot { public ShelfUnit Unit; public int Slot; public bool Good; }

        private readonly Dictionary<long, GameObject> frames = new Dictionary<long, GameObject>();
        private readonly Dictionary<long, bool> frameGood = new Dictionary<long, bool>();
        private readonly Dictionary<Vector3, Mesh> frameMeshes = new Dictionary<Vector3, Mesh>();
        private readonly List<Spot> spots = new List<Spot>(), bays = new List<Spot>();
        private readonly List<int> ranks = new List<int>();
        private readonly HashSet<long> full = new HashSet<long>(), lit = new HashSet<long>();
        private readonly Dictionary<int, int> holds = new Dictionary<int, int>();
        private Material greenMaterial, yellowMaterial;
        private float lightNext;

        private static long Id(int unit, int slot) { return ((long)unit << 8) | (uint)(slot & 0xFF); }

        private void Light()
        {
            if (Time.unscaledTime < lightNext) return;
            lightNext = Time.unscaledTime + 0.25f;
            try
            {
                spots.Clear();
                if (light.Value)
                {
                    StockBox box = InHand();
                    PartDefinition p = box != null ? Part(box.ContentsPartId) : null;
                    if (p != null) { StorageSpots(box, p); if (shelves.Value) ShopSpots(box, p); }
                }
                Frames();
            }
            catch (Exception e) { lightNext = Time.unscaledTime + 5f; Dark(); Quiet("light", e); }
        }

        // The carton the player holds, or null: parcels, packed racks and customer goods have no place in a rack
        private static StockBox InHand()
        {
            var me = Me;
            if (me == null || me.Runner == null) return null;
            var m = CarriedObject.CarriedByPlayer(me.Runner.LocalPlayer) as StockBoxMobility;
            StockBox b = m != null ? m.Box : null;
            return b == null || !b.IsDocumentReady || b.IsEmpty || b.IsPackage || b.IsComponentParcel || b.ShelfKitId != 0 ? null : b;
        }

        // Free bays of the storage racks. Only the best kind of place is shown:
        // 4 the label names this product, 3 the rack is planned for its group, 2 the product stands in this rack, 1 goods of its group do, 0 free
        private void StorageSpots(StockBox box, PartDefinition p)
        {
            full.Clear(); holds.Clear(); bays.Clear(); ranks.Clear();
            foreach (CarriedObject o in CarriedObject.All())
            {
                if (!(o is StockBoxMobility m) || !m.IsOnStorageRack) continue;
                full.Add(Id(m.StorageRackId, m.StorageSlot));
                if (m.Box == null || !m.Box.IsDocumentReady) continue;
                Note(m.StorageRackId, m.Box.ContentsPartId, p);
            }
            bool planned = RackPlan.AnyFor(p.Category);
            int best = -1;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (!Rack(u)) continue;
                long plan = RackPlan.Of(u.InstanceId);
                bool has = plan != 0 && RackPlan.Has(plan, p.Category);
                if (plan != 0 && !has || planned && !has && strict.Value) continue;
                int n = Mathf.Min(u.Definition.SlotCount, 32);
                for (int i = 0; i < n; i++) Note(u.InstanceId, u.RememberedPartId(i), p);
                holds.TryGetValue(u.InstanceId, out int same);
                for (int i = 0; i < n; i++)
                {
                    if (full.Contains(Id(u.InstanceId, i)) || !StockBoxMobility.FitsStorageSlot(box.Definition, u.Definition, i)) continue;
                    int label = u.RememberedPartId(i), rank;
                    if (label == p.partId) rank = 4;
                    else if (label != 0) continue;                  // (kept free for another product)
                    else if (has) rank = 3;
                    else rank = planned ? 0 : same;
                    if (rank > best) best = rank;
                    bays.Add(new Spot { Unit = u, Slot = i, Good = rank > 0 }); ranks.Add(rank);
                }
            }
            for (int i = 0; i < bays.Count; i++) if (ranks[i] == best) spots.Add(bays[i]);
        }

        private void Note(int rack, int part, PartDefinition p)
        {
            if (part == 0) return;
            int k = part == p.partId ? 2 : 0;
            if (k == 0) { PartDefinition o = Part(part); if (o != null && o.Category == p.Category) k = 1; }
            holds.TryGetValue(rack, out int was);
            if (k > was) holds[rack] = k;
        }

        // Places in the shop that show this product and have room, or that are kept for it by their label
        private void ShopSpots(StockBox box, PartDefinition p)
        {
            if (box.StockCondition != PartCondition.New) return;
            foreach (ShelfUnit u in ShelfUnit.All())
            {
                if (u == null || !u.IsDocumentReady || u.Definition == null || u.Definition.cartonStorage || u.Definition.customPcDisplay || u.Definition.pcStorage || u.Definition.decoration) continue;
                int n = Mathf.Min(u.Definition.SlotCount, 32);
                for (int i = 0; i < n; i++)
                    if (u.RememberedPartId(i) == p.partId && u.Definition.TryGetSlot(i, out ShelfDefinition.Slot s) && u.SlotCount(i) < s.CapacityFor(p)) spots.Add(new Spot { Unit = u, Slot = i, Good = true });
            }
        }

        // ---------------------------------------------------------------- Frames
        private void Frames()
        {
            lit.Clear();
            foreach (Spot s in spots)
            {
                long id = Id(s.Unit.InstanceId, s.Slot);
                lit.Add(id);
                if (frames.TryGetValue(id, out GameObject g) && g != null && g.transform.parent == s.Unit.transform)
                {
                    if (frameGood[id] != s.Good) { g.GetComponent<MeshRenderer>().sharedMaterial = Paint(s.Good); frameGood[id] = s.Good; }
                    if (!g.activeSelf) g.SetActive(true);
                    continue;
                }
                if (g != null) Destroy(g);
                if (!s.Unit.Definition.TryGetSlot(s.Slot, out ShelfDefinition.Slot slot)) continue;
                frames[id] = Frame(s.Unit, slot, s.Good); frameGood[id] = s.Good;
            }
            foreach (KeyValuePair<long, GameObject> f in frames) if (f.Value != null && f.Value.activeSelf && !lit.Contains(f.Key)) f.Value.SetActive(false);
        }

        private void Dark()
        {
            foreach (GameObject g in frames.Values) if (g != null) Destroy(g);
            frames.Clear(); frameGood.Clear();
        }

        private Material Paint(bool good)
        {
            Material m = good ? greenMaterial : yellowMaterial;
            if (m != null) return m;
            m = new Material(Plate());
            Color c = good ? Green : Yellow;
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
            if (good) greenMaterial = m; else yellowMaterial = m;
            return m;
        }

        private GameObject Frame(ShelfUnit u, ShelfDefinition.Slot s, bool good)
        {
            Vector3 size = s.volumeSize;
            if (size.x < 0.05f || size.y < 0.05f || size.z < 0.05f) size = Vector3.Max(size, Vector3.one * 0.05f);
            var g = new GameObject("Tikiz storage plan light");
            g.layer = u.gameObject.layer;
            g.transform.SetParent(u.transform, false);
            g.transform.localPosition = s.localPosition;
            g.transform.localRotation = Quaternion.Euler(s.localEuler);
            g.AddComponent<MeshFilter>().sharedMesh = Edges(size);
            var r = g.AddComponent<MeshRenderer>();
            r.sharedMaterial = Paint(good);
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            return g;
        }

        // The twelve edges of a box that stands on the origin, a hair inside the bay
        private Mesh Edges(Vector3 size)
        {
            if (frameMeshes.TryGetValue(size, out Mesh mesh) && mesh != null) return mesh;
            var v = new List<Vector3>(); var t = new List<int>();
            float x = size.x * 0.5f - Bar, z = size.z * 0.5f - Bar, y = size.y - Bar, b = Bar * 0.5f;
            foreach (float a in new[] { -1f, 1f })
            {
                foreach (float c in new[] { -1f, 1f }) Beam(v, t, new Vector3(a * x, y * 0.5f + b, c * z), new Vector3(b, y * 0.5f, b));
                foreach (float h in new[] { b * 2f, y })
                {
                    Beam(v, t, new Vector3(0f, h, a * z), new Vector3(x, b, b));
                    Beam(v, t, new Vector3(a * x, h, 0f), new Vector3(b, b, z));
                }
            }
            mesh = new Mesh { name = "Tikiz storage plan light" };
            mesh.SetVertices(v); mesh.SetTriangles(t, 0);
            mesh.RecalculateNormals(); mesh.RecalculateBounds();
            return frameMeshes[size] = mesh;
        }

        private static readonly int[] Sides = { 0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5 };

        private static void Beam(List<Vector3> v, List<int> t, Vector3 c, Vector3 half)
        {
            int n = v.Count;
            for (int i = 0; i < 8; i++) v.Add(c + new Vector3((i & 1) != 0 ? half.x : -half.x, (i & 2) != 0 ? half.y : -half.y, (i & 4) != 0 ? half.z : -half.z));
            foreach (int i in Sides) t.Add(n + i);
        }
    }
}
