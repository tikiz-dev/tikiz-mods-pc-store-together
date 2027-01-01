using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.InputSystem;
using Tikiz.Common;

namespace Tikiz.TrolleyBay
{
    // A fixed parking bay for the two box trolleys. Left anywhere else they stay where they are.
    // Let go near the bay, a trolley slides into its own place, both side by side. When a save is loaded, both start in the bay.
    // Every move goes through the game's own MasterMoveTo, so boxes on the trolley ride along and nothing is spawned or removed.
    [BepInPlugin("tikiz.trolleybay", "Tikiz Trolley Bay", "1.6.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<bool> snap, atLoad, mark;
        private static ConfigEntry<Key> setKey;
        private const float Zone = 2.2f, Apart = 0.45f, Settle = 0.6f;

        private static bool known, own, tested; private static int knownSlot = -1;   // own: set with the key, never moved by the mod
        private static Vector3 center; private static float yaw;
        private static readonly Vector3[] lastSeen = new Vector3[3];
        private static readonly float[] stillSince = new float[3];
        private float next;

        private void Awake()
        {
            L = Logger; I = this;
            snap = Config.Entry("Bay", "Snap", true, "Am Parkplatz einrasten", "Snap into the bay", help: "Schiebst du einen Wagen so, dass er eine freie Parkbucht berührt, leuchtet ihr Rahmen grün. Lässt du dann los, gleitet er sofort sauber hinein. Überall sonst bleibt er, wo du ihn loslässt.|Push a trolley so it touches a free parking slot and the slot's outline lights up green. Let go and it glides straight into it. Anywhere else it stays where you leave it.");
            atLoad = Config.Entry("Bay", "AtLoad", true, "Beim Laden auf dem Parkplatz", "In the bay when a save loads", help: "Nach jedem Laden des Spielstands stehen beide Wagen auf dem Parkplatz, Kartons darauf fahren mit. Nicht bei jedem neuen Tag.|After loading the save both trolleys stand in the bay, boxes on them ride along. Not every new day.");
            mark = Config.Entry("Bay", "Frame", true, "Stellplatz markieren", "Mark the bay", help: "Zwei Parkbuchten aus der weißen Parkplatzlinie des Spiels zeigen, wo die Wagen stehen. Nur ein Bild, nichts zum Anstoßen.|Two parking slots drawn with the game's white parking line show where the trolleys stand. Only a picture, nothing to bump into.");
            setKey = Config.Entry("Bay", "SetKey", Key.F7, "Taste: Parkplatz hier setzen", "Key: set the bay here", help: "Stell dich hin, wo der Parkplatz sein soll, und schau in die Richtung, in der die Wagen stehen sollen. Gilt für diesen Spielstand. Ohne eigene Wahl nimmt die Mod den Platz, den das Spiel selbst neben der Lieferpalette für Wagen sucht.|Stand where the bay should be and look the way the trolleys should face. Counts for this save. Without your own choice the mod uses the spot the game itself picks for trolleys beside the delivery pallet.");
            var h = new Harmony("tikiz.trolleybay");
            try { h.Patch(AccessTools.Method(typeof(BoxTrolleySpawner), "MasterRestoreTrolleys"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeRestore))); }
            catch (Exception e) { L.LogWarning("Trolleys keep their saved place: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Trolley Bay ready");
        }

        // Switched off in the settings: the frame goes and nothing stays half done. Switched on: Update draws it again.
        private void OnSwitch(bool on)
        {
            if (frame != null) Destroy(frame);
            frame = null; litSlot = 0; slotLines[1].Clear(); slotLines[2].Clear();
            for (int i = 1; i <= 2; i++) { slideFrom[i] = 0; wasCarried[i] = false; stillSince[i] = Time.time; }
            next = 0f; knownSlot = -1;   // another shop may have been loaded meanwhile
        }

        private static StoreCareer Career { get { return StoreCareer.Instance; } }
        private static string FileOf(int slot) { return Path.Combine(Paths.ConfigPath, "tikiz.trolleybay.slot" + slot + ".txt"); }

        // save: while the game is still restoring it, the shop has no id of its own yet
        private static void Load(int slot, StoreSaveData save = null)
        {
            knownSlot = slot; known = false; own = false; tested = false; blockedSince = 0f;
            try
            {
                string[] l = SlotFile.Read(FileOf(slot), L, save);
                if (l.Length == 0) return;
                string[] p = l[0].Trim().Split(' ');
                center = new Vector3(float.Parse(p[0], CultureInfo.InvariantCulture), float.Parse(p[1], CultureInfo.InvariantCulture), float.Parse(p[2], CultureInfo.InvariantCulture));
                yaw = float.Parse(p[3], CultureInfo.InvariantCulture); known = true;
                own = p.Length > 4 && p[4] == "own";
            }
            catch (Exception e) { L.LogWarning("Bay file: " + e.Message); }
        }

        private static void Save(int slot)
        {
            try { SlotFile.Write(FileOf(slot), string.Format(CultureInfo.InvariantCulture, "{0:0.###} {1:0.###} {2:0.###} {3:0.#}{4}", center.x, center.y, center.z, yaw, own ? " own" : "")); }
            catch (Exception e) { L.LogWarning("Bay file: " + e.Message); }
        }

        // Trolley 1 left, trolley 2 right, seen in the direction the bay faces
        private static Vector3 Spot(int index)
        {
            Vector3 right = Quaternion.Euler(0f, yaw, 0f) * Vector3.right;
            return center + right * (index == 1 ? -Apart : Apart);
        }

        private static void BeforeRestore(BoxTrolleySpawner __instance, StoreSaveData save)
        {
            try
            {
                StoreCareer c = Career;
                if (!atLoad.Value || I == null || !I.enabled || save == null || save.boxTrolleys == null || c == null || c.ActiveSlot <= 0) return;
                Load(c.ActiveSlot, save);
                // A save from before the shops had ids: the shop gets its id only now, Update reads the file once more and marks it with that
                if (!Guid.TryParseExact(save.analyticsCareerId, "N", out _)) knownSlot = -1;
                if (!known) return;
                foreach (SavedBoxTrolley t in save.boxTrolleys)
                {
                    if (t == null || t.index < 1 || t.index > 2) continue;
                    t.position = Spot(t.index); t.rotation = Quaternion.Euler(0f, yaw, 0f);
                    t.staffOwes = false;   // it is put away already, no helper has to fetch it out of the bay again
                }
                L.LogInfo("Trolleys start in the bay");
            }
            catch (Exception e) { L.LogWarning("Trolleys at load: " + e.Message); }
        }

        private void Update()
        {
            StoreCareer c = Career;
            if (c == null || c.ActiveSlot <= 0) { knownSlot = -1; return; }
            if (c.ActiveSlot != knownSlot) Load(c.ActiveSlot);
            try
            {
                if (Keyboard.current != null && setKey.Value != Key.None && Keyboard.current[setKey.Value].wasPressedThisFrame) SetHere(c);
                if (Time.unscaledTime >= next)
                {
                    next = Time.unscaledTime + 0.25f;
                    if (!known) { Guess(c); return; }
                    if (!tested) Test(c);
                    if (mark.Value && (frame == null || markedAt != center || markedYaw != yaw)) Mark();
                    else if (!mark.Value && frame != null) { Destroy(frame); frame = null; }
                }
                if (!known) return;
                int lit = 0;
                for (int i = 1; i <= 2; i++)
                {
                    BoxTrolley t = BoxTrolley.Find(i);
                    if (t == null || !t.Ready || !t.HasStateAuthority) { wasCarried[i] = false; continue; }
                    if (TrolleyClaim.Busy(t, "bay") || TrolleyClaim.GameStaff(t)) { wasCarried[i] = false; slideFrom[i] = 0; stillSince[i] = Time.time; continue; }   // a helper is pushing it
                    if (!snap.Value) { slideFrom[i] = 0; continue; }
                    if (t.IsCarried)
                    {
                        // carried over a free slot: that slot lights up, letting go now snaps it in
                        wasCarried[i] = true; slideFrom[i] = 0; stillSince[i] = Time.time;
                        int k = Touched(i, t.transform.position, t.transform.eulerAngles.y);
                        if (k > 0) lit = k;
                        continue;
                    }
                    if (slideFrom[i] != 0) { Slide(i, t); continue; }
                    Vector3 p = t.UncarriedPosition; float ty = t.UncarriedRotation.eulerAngles.y;
                    bool released = wasCarried[i]; wasCarried[i] = false;
                    if (!released)
                    {
                        // pushed or dropped some other way: snap once it has stood still for a moment
                        if (t.IsFalling || (p - lastSeen[i]).sqrMagnitude > 0.0004f) { lastSeen[i] = p; stillSince[i] = Time.time; continue; }
                        if (Time.time - stillSince[i] < Settle) continue;
                    }
                    int slot = Touched(i, p, ty);
                    if (slot == 0) { lastSeen[i] = p; continue; }
                    Vector3 to = Spot(slot); Vector3 d = p - to; d.y = 0f;
                    if (d.magnitude < 0.03f && Mathf.Abs(Mathf.DeltaAngle(ty, yaw)) < 2f) { lastSeen[i] = p; continue; }
                    StartSlide(i, slot, p, ty);
                }
                Light(lit);
            }
            catch (Exception e) { L.LogWarning("Trolley bay: " + e.Message); next = Time.unscaledTime + 5f; }
        }

        // ---------------------------------------------------------------- Slots, sliding in
        private const float SlotHalfW = 0.465f, SlotHalfD = 0.61f, TrolleyHalfW = 0.28f, TrolleyHalfD = 0.41f, SlideTime = 0.3f;
        private static readonly bool[] wasCarried = new bool[3];
        private static readonly int[] slideFrom = new int[3];   // 0: not sliding, else the target slot
        private static readonly float[] slideStart = new float[3], slideYaw = new float[3];
        private static readonly Vector3[] slidePos = new Vector3[3];

        // The free slot a trolley overlaps with any part of its deck, the nearer one if it overlaps both. 0: none.
        private static int Touched(int index, Vector3 p, float ty)
        {
            int best = 0; float near = float.MaxValue;
            for (int k = 1; k <= 2; k++)
            {
                if (!Overlap(p, ty, Spot(k))) continue;
                if (Occupied(index, k)) continue;
                Vector3 d = p - Spot(k); d.y = 0f;
                if (d.sqrMagnitude < near) { near = d.sqrMagnitude; best = k; }
            }
            return best;
        }

        // The other trolley stands in this slot (or is sliding into it)
        private static bool Occupied(int index, int slot)
        {
            int other = index == 1 ? 2 : 1;
            if (slideFrom[other] == slot) return true;
            BoxTrolley o = BoxTrolley.Find(other);
            if (o == null || !o.Ready || o.IsCarried) return false;
            Vector3 d = o.UncarriedPosition - Spot(slot); d.y = 0f;
            return d.magnitude < 0.3f;
        }

        // Two rectangles on the floor (trolley deck and slot) touch: separating axis test on the four edge directions
        private static bool Overlap(Vector3 p, float ty, Vector3 slot)
        {
            Vector2 a = new Vector2(p.x, p.z), b = new Vector2(slot.x, slot.z);
            Vector2[] ax = { Dir(ty), Dir(ty + 90f), Dir(yaw), Dir(yaw + 90f) };
            Vector2 ta = Dir(ty + 90f), fa = Dir(ty), tb = Dir(yaw + 90f), fb = Dir(yaw);
            foreach (Vector2 n in ax)
            {
                float ra = TrolleyHalfW * Mathf.Abs(Vector2.Dot(ta, n)) + TrolleyHalfD * Mathf.Abs(Vector2.Dot(fa, n));
                float rb = SlotHalfW * Mathf.Abs(Vector2.Dot(tb, n)) + SlotHalfD * Mathf.Abs(Vector2.Dot(fb, n));
                if (Mathf.Abs(Vector2.Dot(a - b, n)) > ra + rb) return false;
            }
            return true;
        }

        private static Vector2 Dir(float deg) { float r = deg * Mathf.Deg2Rad; return new Vector2(Mathf.Sin(r), Mathf.Cos(r)); }

        private static void StartSlide(int i, int slot, Vector3 p, float ty)
        {
            slideFrom[i] = slot; slideStart[i] = Time.time; slidePos[i] = p; slideYaw[i] = ty;
            L.LogInfo(string.Format(CultureInfo.InvariantCulture, "Trolley {0} slides into slot {1}", i, slot));
        }

        // Every frame a small step through the game's own move, eased in and out, so boxes on it ride along
        private static void Slide(int i, BoxTrolley t)
        {
            int slot = slideFrom[i];
            float k = Mathf.Clamp01((Time.time - slideStart[i]) / SlideTime); k = k * k * (3f - 2f * k);
            Vector3 to = Spot(slot), p = Vector3.Lerp(slidePos[i], new Vector3(to.x, slidePos[i].y, to.z), k);
            t.MasterMoveTo(p, Mathf.LerpAngle(slideYaw[i], yaw, k));
            if (k >= 1f) { slideFrom[i] = 0; lastSeen[i] = t.UncarriedPosition; stillSince[i] = Time.time; }
        }

        // A frame of the game's own white parking line around the bay. Only a picture: no collider, nothing saved, rebuilt after every load.
        private static GameObject frame; private static Vector3 markedAt; private static float markedYaw = float.NaN;
        private static GameObject template; private static float templateLength, templateLift;

        private static bool FindTemplate()
        {
            if (template != null) return true;
            foreach (MeshFilter mf in UnityEngine.Object.FindObjectsByType<MeshFilter>(FindObjectsSortMode.None))
            {
                if (mf == null || mf.sharedMesh == null || !mf.name.StartsWith("AS_Line_Single_White_2m", StringComparison.Ordinal)) continue;
                template = mf.gameObject;
                Vector3 s = Vector3.Scale(mf.sharedMesh.bounds.size, mf.transform.lossyScale);
                templateLength = Mathf.Max(s.x, s.z);
                Ray down = new Ray(mf.transform.position + Vector3.up * 0.5f, Vector3.down);
                templateLift = Physics.Raycast(down, out RaycastHit hit, 2f, ~0, QueryTriggerInteraction.Ignore) ? mf.transform.position.y - hit.point.y : 0.01f;
                templateLift = Mathf.Clamp(templateLift, 0.003f, 0.05f);
                return templateLength > 0.1f;
            }
            return false;
        }

        private void Mark()
        {
            if (frame != null) Destroy(frame);
            frame = null; markedAt = center; markedYaw = yaw;
            if (!FindTemplate()) { L.LogInfo("No parking line in the scene, the bay stays without a frame"); return; }
            MeshFilter src = template.GetComponent<MeshFilter>();
            bool alongX = Vector3.Scale(src.sharedMesh.bounds.size, src.transform.lossyScale).x >= Vector3.Scale(src.sharedMesh.bounds.size, src.transform.lossyScale).z;
            frame = new GameObject("Tikiz trolley bay frame");
            Quaternion face = Quaternion.Euler(0f, yaw, 0f);
            float halfW = Apart + SlotHalfW, halfD = SlotHalfD, half = halfW / 2f;   // two slots side by side, divider in the middle
            float ground = center.y;   // the bay height is the floor the trolleys stand on (a ray could hit a trolley instead)
            // each slot has its own front, back and outer side; the divider belongs to both (slot 0 = both).
            // front and back run across the bay (along its x), the sides and the divider run along it (z)
            float w = 0.06f;   // lines overlap a little at the corners so the outline is closed
            var sides = new[] {
                (1, new Vector3(-half, 0f, halfD), halfW + w, 0f), (1, new Vector3(-half, 0f, -halfD), halfW + w, 0f), (1, new Vector3(-halfW, 0f, 0f), 2f * halfD + w, 90f),
                (2, new Vector3(half, 0f, halfD), halfW + w, 0f), (2, new Vector3(half, 0f, -halfD), halfW + w, 0f), (2, new Vector3(halfW, 0f, 0f), 2f * halfD + w, 90f),
                (0, Vector3.zero, 2f * halfD + w, 90f) };
            Vector3 mid = src.sharedMesh.bounds.center; mid.y = 0f;   // the mesh is not centred on its pivot
            slotLines[1].Clear(); slotLines[2].Clear(); litSlot = 0;
            foreach (var (owner, offset, length, turn) in sides)
            {
                GameObject line = Instantiate(template, frame.transform);
                line.name = "Tikiz bay line";   // with the name of the original it would count as a street leftover (Rack Fix)
                foreach (Collider col in line.GetComponentsInChildren<Collider>(true)) Destroy(col);
                Vector3 at = center + face * offset; at.y = ground + templateLift;
                // the line mesh runs along its own x or z axis: turn it so it runs along the side, and stretch it to the side's length
                float extra = alongX ? 0f : 90f;
                Quaternion rot = Quaternion.Euler(0f, yaw + turn + extra, 0f);
                Vector3 sc = template.transform.lossyScale; float f = length / templateLength;
                Vector3 scale = alongX ? new Vector3(sc.x * f, sc.y, sc.z) : new Vector3(sc.x, sc.y, sc.z * f);
                line.transform.localScale = scale;
                line.transform.SetPositionAndRotation(at - rot * Vector3.Scale(mid, scale), rot);
                line.SetActive(true);
                foreach (Renderer r in line.GetComponentsInChildren<Renderer>(true))
                {
                    Material m = r.material;   // own copy, so only this slot lights up
                    var glow = new Glow { m = m, color = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor") : m.HasProperty("_Color") ? m.GetColor("_Color") : Color.white,
                                          emission = m.HasProperty("_EmissionColor") ? m.GetColor("_EmissionColor") : Color.black, emissive = m.IsKeywordEnabled("_EMISSION") };
                    if (owner != 2) slotLines[1].Add(glow);
                    if (owner != 1) slotLines[2].Add(glow);
                }
            }
        }

        // ---------------------------------------------------------------- A slot lights up while a trolley is carried over it
        private sealed class Glow { public Material m; public Color color, emission; public bool emissive; }
        private static readonly System.Collections.Generic.List<Glow>[] slotLines = { null, new System.Collections.Generic.List<Glow>(), new System.Collections.Generic.List<Glow>() };
        private static int litSlot;
        private static readonly Color Lit = new Color(0.25f, 1f, 0.45f);

        private static void Light(int slot)
        {
            if (frame == null) { litSlot = 0; return; }
            if (slot != litSlot && litSlot != 0) foreach (Glow g in slotLines[litSlot]) Paint(g, g.color, g.emission, g.emissive);
            litSlot = slot;
            if (slot == 0) return;
            float pulse = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 9f);
            foreach (Glow g in slotLines[slot]) Paint(g, Color.Lerp(g.color, Lit, 0.85f), Lit * (1.5f * pulse), true);
        }

        private static void Paint(Glow g, Color c, Color e, bool emissive)
        {
            if (g.m == null) return;
            if (g.m.HasProperty("_BaseColor")) g.m.SetColor("_BaseColor", c);
            if (g.m.HasProperty("_Color")) g.m.SetColor("_Color", c);
            if (g.m.HasProperty("_EmissionColor")) g.m.SetColor("_EmissionColor", e);
            if (emissive) g.m.EnableKeyword("_EMISSION"); else g.m.DisableKeyword("_EMISSION");
        }

        // No bay chosen yet: the place the game itself looks for beside the delivery pallet
        private static void Guess(StoreCareer c)
        {
            BoxTrolley t = BoxTrolley.Find(1);
            if (t == null || !t.Ready || !t.HasStateAuthority) return;
            BoxTrolleySpawner s = BoxTrolleySpawner.For(t.Runner);
            if (s == null) return;
            // The game looks for room for one trolley. Here two stand side by side, so both places have to be free, or the game pushes a trolley out again.
            if (!s.SearchDeliverySpot(t, (at, turn) => Free(s, t, at, turn, true), out Vector3 p, out float y) && !s.SearchDeliverySpot(t, (at, turn) => Free(s, t, at, turn, false), out p, out y)
                && !s.FindDeliverySpot(t, out p, out y)) return;
            center = p; yaw = y; known = true; own = false; tested = true; Save(c.ActiveSlot);
            L.LogInfo(string.Format(CultureInfo.InvariantCulture, "Bay beside the delivery pallet at {0:0.##} {1:0.##}", p.x, p.z));
        }

        private static readonly MethodInfo CanPark = AccessTools.Method(typeof(BoxTrolley), "CanParkAt");

        // Room for a trolley at both places of a bay here? all: also nothing movable in the way and reachable on foot
        private static bool Free(BoxTrolleySpawner s, BoxTrolley t, Vector3 at, float turn, bool all)
        {
            Vector3 right = Quaternion.Euler(0f, turn, 0f) * Vector3.right * Apart;
            return Free(s, t, at - right, turn, at.y, all) && Free(s, t, at + right, turn, at.y, all);
        }

        private static bool Free(BoxTrolleySpawner s, BoxTrolley t, Vector3 at, float turn, float floor, bool all)
        {
            if (!BoxTrolley.TryGroundUnder(at, floor, out float y) || Mathf.Abs(y - floor) > 0.05f) return false;
            at.y = y;
            return !Stuck(t, at, turn) && (!all || s.SpotValid(t, at, turn, out _));
        }

        // Scenery stands here, or it is a place the game keeps clear: it moves every trolley away again
        private static bool Stuck(BoxTrolley t, Vector3 at, float turn)
        {
            return t.OverlapsStatic(at, turn) || CanPark != null && !(bool)CanPark.Invoke(t, new object[] { at, turn, null });
        }

        // Once after loading: a bay the mod chose before it looked at both places gets a new spot. One set with the key stays.
        private static float blockedSince;

        private static void Test(StoreCareer c)
        {
            if (own) { tested = true; return; }
            bool ready = false, blocked = false;
            for (int i = 1; i <= 2; i++)
            {
                BoxTrolley t = BoxTrolley.Find(i);
                if (t == null || !t.Ready || !t.HasStateAuthority) continue;
                ready = true;
                Vector3 at = Spot(i); at.y = t.UncarriedPosition.y;
                if (Mathf.Abs(at.y - center.y) > 0.5f) at.y = center.y;
                blocked |= Stuck(t, at, yaw);
            }
            if (!ready) return;
            if (!blocked) { tested = true; return; }
            if (blockedSince == 0f) { blockedSince = Time.time; return; }
            if (Time.time - blockedSince < 3f) return;   // the shop may still be building itself up
            L.LogInfo("The bay is blocked by scenery, looking for another place");
            known = false; Guess(c);
            if (!known) { known = tested = true; return; }
            if (!atLoad.Value) return;
            for (int i = 1; i <= 2; i++)
            {
                BoxTrolley t = BoxTrolley.Find(i);
                if (t == null || !t.Ready || !t.HasStateAuthority || t.IsPushed || t.IsFalling || TrolleyClaim.Busy(t, "bay")) continue;
                Vector3 at = Spot(i); at.y = t.UncarriedPosition.y;
                if (Mathf.Abs(at.y - center.y) > 0.5f) at.y = center.y;
                t.MasterMoveTo(at, yaw); lastSeen[i] = at; stillSince[i] = Time.time;
            }
        }

        private static void SetHere(StoreCareer c)
        {
            Camera cam = Camera.main;
            if (cam == null) return;
            Vector3 f = cam.transform.forward; f.y = 0f;
            if (f.sqrMagnitude < 0.01f) return;
            BoxTrolley t = BoxTrolley.Find(1) ?? BoxTrolley.Find(2);
            float floor = t != null && t.Ready ? t.UncarriedPosition.y : cam.transform.position.y - 1.6f;
            center = cam.transform.position + f.normalized * 1.2f; center.y = floor;
            yaw = Quaternion.LookRotation(f).eulerAngles.y; known = own = tested = true; Save(c.ActiveSlot);
            for (int i = 1; i <= 2; i++) stillSince[i] = -10f;
            L.LogInfo(string.Format(CultureInfo.InvariantCulture, "Bay set at {0:0.##} {1:0.##}, facing {2:0}", center.x, center.z, yaw));
        }
    }
}
