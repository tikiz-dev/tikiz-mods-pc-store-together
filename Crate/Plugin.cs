using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Fusion;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Economy;
using PcStore.Frontend;
using PcStore.Localization;
using PcStore.Parts;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.Crate
{
    // A crate for mixed single items, a tenth place next to the nine of the game. What is inside stays a real carried item of the game, only on extra carry slots (10 to 19).
    // While the crate is selected, one of its items is in the hand, so shelving, dropping and all hints are the game's own.
    // These slots are never written to the save: there the items are ordinary packages next to the player.
    // Without this mod they simply lie on the floor after loading, nothing is lost.
    [BepInPlugin("tikiz.crate", "Tikiz Crate", "1.6.1.0")]
    public sealed partial class Plugin : BaseUnityPlugin
    {
        private const int First = 10, Size = 10;
        internal static Plugin I;
        internal static ManualLogSource L;
        private ConfigEntry<Key> key;
        private ConfigEntry<bool> pay;
        private ConfigEntry<int> price;
        private bool safe;

        private static readonly MethodInfo SetSlot = AccessTools.PropertySetter(typeof(CarriedObject), "CarrySlot");
        private static readonly MethodInfo SetSelected = AccessTools.PropertySetter(typeof(CarriedObject), "CarrySelected");
        private static readonly MethodInfo SetOwner = AccessTools.PropertySetter(typeof(CarriedObject), "CarriedBy");
        private static readonly MethodInfo SetFalling = AccessTools.PropertySetter(typeof(CarriedObject), "Falling");
        private static readonly MethodInfo Left = AccessTools.Method(typeof(CarriedObject), "OnLeftRestingPlace");
        private static readonly MethodInfo Colliders = AccessTools.Method(typeof(CarriedObject), "SetCollidersEnabled");
        private static readonly MethodInfo Visuals = AccessTools.Method(typeof(CarriedObject), "SetInventoryVisuals");
        private static readonly FieldInfo Sample = AccessTools.Field(typeof(CarriedObject), "carrySampleValid");
        private static readonly FieldInfo Body = AccessTools.Field(typeof(CarriedObject), "body");
        private static readonly MethodInfo Note = AccessTools.Method(typeof(FirstPersonInteractor), "Notify");
        private static readonly FieldInfo EmptySlot = AccessTools.Field(typeof(FirstPersonInteractor), "emptySelectedCarrySlot");
        private static readonly FieldInfo Aim = AccessTools.Field(typeof(FirstPersonInteractor), "packageAim");
        private static readonly MethodInfo StopHold = AccessTools.Method(typeof(FirstPersonInteractor), "CancelShelfHold");
        private static readonly MethodInfo StopTransfer = AccessTools.Method(typeof(FirstPersonInteractor), "CancelTransfer");

        private FirstPersonInteractor hands;
        private bool active, own;
        private int lastPart;

        private void Awake()
        {
            I = this; L = Logger;
            key = Config.Entry("Crate", "Key", Key.T, "Taste", "Key", help: "Einmal wählt die Kiste aus, noch einmal öffnet sie.|Once selects the crate, again opens it.");
            pay = Config.Entry("Crate", "MustBuy", true, "Kiste bekommen", "Getting the crate", help: "Kaufen in den Ladenverbesserungen, oder sofort da.|Buy it in the store improvements, or have it at once.", names: "True=Einmalig kaufen/Buy it once;False=Geschenkt/For free");
            price = Config.Bind("Crate", "Price", 500, new ConfigDescription("Price of the crate in dollars.", null, "hidden"));
            var h = new Harmony("tikiz.crate");
            try
            {
                // Without these patches the crate stays off: an unknown slot must never reach the save.
                h.Patch(AccessTools.Method(typeof(CarriedObject), "CaptureCarrySlots"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterCapture)) { priority = Priority.Last });
                h.Patch(AccessTools.Method(typeof(CarriedObject), "MasterRestoreCarrySlots"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterRestore)));
                h.Patch(AccessTools.Method(typeof(CarriedObject), "FirstFreeCarrySlot"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterFree)));
                h.Patch(AccessTools.Method(typeof(CarriedObject), "RequestSelectCarrySlot"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterSelect)));
                h.Patch(AccessTools.Method(typeof(FirstPersonInteractor), "HandleCarrySelection"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeSelection)));
                h.Patch(AccessTools.Method(typeof(FirstPersonInteractor), "HandlePackageClick"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeClick)));
                safe = SetSlot != null && SetSelected != null && SetOwner != null && SetFalling != null && Left != null && Colliders != null && Visuals != null && Sample != null && Body != null && EmptySlot != null && Aim != null && StopHold != null && StopTransfer != null;
            }
            catch (Exception e) { L.LogError("Crate stays off: " + e); }
            try { h.Patch(AccessTools.Method(typeof(CarryHotbarHud), "Show"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterHotbar))); }
            catch (Exception e) { L.LogWarning("Crate display not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(StoreManagementApp), "OfferGrid"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeOffers)), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterOffers))); }
            catch (Exception e) { L.LogWarning("Crate in the store improvements not possible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo(safe ? "Tikiz Crate ready" : "Tikiz Crate is off, this game version is not supported");
        }

        // ---------------------------------------------------------------- Save
        private static int SlotOf(CarriedObject c) { return c.SlotIndex; }

        private static bool InCrate(CarriedObject c, PlayerRef p) { return c != null && c.IsOwnedBy(p) && SlotOf(c) >= First && SlotOf(c) < First + Size; }

        private static List<CarriedObject> Inside(PlayerRef p)
        {
            var l = new List<CarriedObject>();
            foreach (CarriedObject c in CarriedObject.All()) if (InCrate(c, p)) l.Add(c);
            l.Sort((a, b) => SlotOf(a).CompareTo(SlotOf(b)));
            return l;
        }

        private static string FilePath { get { return Path.Combine(Paths.ConfigPath, "tikiz.crate.slot" + (StoreCareer.Instance != null ? StoreCareer.Instance.ActiveSlot : 0) + ".txt"); } }

        private static void AfterCapture(PlayerRef player, List<SavedCarrySlot> __result)
        {
            var ids = new List<int>();
            if (__result != null)
            {
                foreach (SavedCarrySlot s in __result) if (s != null && s.slot >= 9 && !s.machine) ids.Add(s.objectId);
                __result.RemoveAll(s => s != null && s.slot >= 9);
            }
            try { if (I != null) I.Store(ids); } catch (Exception e) { L.LogWarning("Crate list: " + e.Message); }
        }

        // Written together with the save, so a purchase that is not saved is not kept either
        private void Store(List<int> ids)
        {
            string t = (Owned ? "owned\n" : "") + "boxes " + string.Join(",", ids), id = SlotFile.Id;
            if (t == lastText && FilePath == lastPath && id == lastId) return;
            SlotFile.Write(FilePath, t); lastText = t; lastPath = FilePath; lastId = id;
        }

        private string lastText, lastPath, lastId, ownedPath, ownedId;
        private bool owned;
        private bool Owned
        {
            get
            {
                string path = FilePath, id = SlotFile.Id;
                // Without an id (on the way back to the menu) the shop is still the same: a crate that was just bought must not get lost.
                // Remembered only after reading worked, a file that cannot be read does not count as "not bought".
                if (ownedPath != path || (id.Length > 0 && ownedId != id))
                {
                    owned = Array.Exists(SlotFile.Read(path, L), l => l.Trim() == "owned");
                    ownedPath = path; ownedId = id;
                }
                return owned;
            }
        }

        private static void AfterRestore(StoreSaveData save, NetworkRunner runner, bool __result)
        {
            if (!__result || I == null || !I.safe) return;
            try { I.Restore(save, runner); } catch (Exception e) { L.LogWarning("Crate after loading: " + e); }
        }

        private void Restore(StoreSaveData save, NetworkRunner runner)
        {
            lastText = null; ownedPath = null; active = false;
            var ids = new HashSet<int>();
            foreach (string line in SlotFile.Read(FilePath, L, save))
                if (line.StartsWith("boxes ")) foreach (string q in line.Substring(6).Split(',')) if (int.TryParse(q, out int id)) ids.Add(id);
            if (ids.Count == 0) return;
            PlayerController me = StoreCareer.Instance != null ? StoreCareer.Instance.LocalPlayer : null;
            int n = 0;
            foreach (CarriedObject c in CarriedObject.All())
            {
                if (c == null || c.Runner != runner || !c.TryGetComponent<StockBox>(out StockBox b) || !ids.Contains(b.BoxId)) continue;
                // Only what really lies where the save put it. An older save may know these boxes in another place.
                if (!Loose(c, b) || (me != null && (c.transform.position - me.transform.position).sqrMagnitude > 64f)) continue;
                if (PutIn(c, runner.LocalPlayer)) n++;
            }
            L.LogInfo("Crate: " + n + " of " + ids.Count + " items back in");
        }

        // ---------------------------------------------------------------- Items
        private static bool Loose(CarriedObject c, StockBox b)
        {
            if (c.Object == null || !c.Object.IsValid || !c.HasStateAuthority || c.IsCarried || c.UsesLargeCarrySlot) return false;
            if (!b.IsDocumentReady || !b.IsPackage || b.Count <= 0) return false;
            var m = c as StockBoxMobility;
            return m == null || (!m.IsStaffCarried && !m.IsPackedInRack && !m.IsRiding);
        }

        private static int Free(PlayerRef p)
        {
            for (int s = First; s < First + Size; s++) if (CarriedObject.InCarrySlot(p, s) == null) return s;
            return -1;
        }

        // Same steps as the game's own MasterRestoreCarrySlot, only with a slot behind the visible ones
        private bool PutIn(CarriedObject c, PlayerRef p)
        {
            int slot = Free(p);
            if (slot < 0 || !safe) return false;
            if (!c.IsCarried)
            {
                var body = Body.GetValue(c) as Rigidbody;
                if (body != null)
                {
                    if (!body.isKinematic) { body.linearVelocity = Vector3.zero; body.angularVelocity = Vector3.zero; }
                    body.isKinematic = true;
                }
                SetFalling.Invoke(c, new object[] { (NetworkBool)false });
                SetOwner.Invoke(c, new object[] { p });
                SetSlot.Invoke(c, new object[] { slot });
                SetSelected.Invoke(c, new object[] { (NetworkBool)false });
                Left.Invoke(c, null);
                Colliders.Invoke(c, new object[] { false });
                Visuals.Invoke(c, new object[] { true });
                Sample.SetValue(c, false);
                return true;
            }
            if (!c.IsOwnedBy(p) || c.UsesLargeCarrySlot || SlotOf(c) >= 8) return false;
            SetSlot.Invoke(c, new object[] { slot });
            SetSelected.Invoke(c, new object[] { (NetworkBool)false });
            Visuals.Invoke(c, new object[] { true });
            return true;
        }

        private static int PartOf(CarriedObject c) { return c != null && c.TryGetComponent<StockBox>(out StockBox b) ? b.ContentsPartId : 0; }

        private static bool Component(StockBox b) { return b != null && b.IsDocumentReady && b.IsPackage && b.Count > 0 && b.Contents != null && b.Contents.IsInstallable && b.Contents.IsWorkshopProduct; }

        private void Tell(string t)
        {
            try { if (hands != null && Note != null) Note.Invoke(hands, new object[] { t }); } catch (Exception e) { L.LogWarning(e.Message); }
        }

        // Off only with an empty crate, and the two save patches always stay: an unknown slot must never reach the save.
        private const bool KeepPatches = true;

        private string SwitchBlock()
        {
            ShopProgress s = Shop;
            return s != null && s.Runner != null && Inside(s.Runner.LocalPlayer).Count > 0 ? T("Erst die Kiste leeren.", "Empty the crate first.") : null;
        }

        private void OnSwitch(bool on) { if (!on) { active = false; CloseMenu(); } }

        // ---------------------------------------------------------------- Selecting
        private static PlayerController Me { get { StoreCareer c = StoreCareer.Instance; return c != null && c.Initialized ? c.LocalPlayer : null; } }

        private static ShopProgress Shop { get { StoreCareer c = StoreCareer.Instance; return c != null ? c.Shop : null; } }

        private bool Ready { get { ShopProgress s = Shop; return enabled && safe && Me != null && s != null && s.Runner != null && s.Object != null && s.Object.IsValid && s.IsReady && s.HasStateAuthority; } }

        private bool Usable { get { return !pay.Value || Owned || Shop.FreeBuildActive; } }

        private void Deselect(PlayerRef p)
        {
            own = true;
            try { CarriedObject.RequestSelectCarrySlot(p, -1); } finally { own = false; }
        }

        private void Hold(CarriedObject c, PlayerRef p)
        {
            Deselect(p);
            if (c == null) return;
            lastPart = PartOf(c);
            SetSelected.Invoke(c, new object[] { (NetworkBool)true });
            Visuals.Invoke(c, new object[] { false });
            Sample.SetValue(c, false);
        }

        private bool Enter(PlayerRef p)
        {
            if (BoxTrolley.HeldBy(p) != null) { Tell(T("Lass zuerst den Wagen los.", "Let go of the trolley first.")); return false; }
            CarriedObject held = CarriedObject.CarriedByPlayer(p);
            if (held is MovableFurniture) return false;
            if (hands != null) { StopHold.Invoke(hands, null); StopTransfer.Invoke(hands, null); EmptySlot.SetValue(hands, -1); }
            active = true;
            Hold(Pick(p, lastPart), p);
            return true;
        }

        private static CarriedObject Pick(PlayerRef p, int part)
        {
            List<CarriedObject> inside = Inside(p);
            foreach (CarriedObject c in inside) if (PartOf(c) == part) return c;
            return inside.Count > 0 ? inside[0] : null;
        }

        // Any other choice of a place ends the crate
        private static void AfterSelect(PlayerRef player, int slot)
        {
            if (I != null && !I.own && I.Ready && player == Shop.Runner.LocalPlayer) I.active = false;
        }

        // While the crate is selected, everything that is picked up goes into it
        private static void AfterFree(PlayerRef player, bool large, ref int __result)
        {
            if (large || I == null || !I.active || !I.Ready || player != Shop.Runner.LocalPlayer || BoxTrolley.HeldBy(player) != null) return;
            __result = Free(player);
        }

        private static bool BeforeSelection(FirstPersonInteractor __instance, ref bool __result)
        {
            if (I == null) return true;
            I.hands = __instance;
            try { return I.Scroll(ref __result); } catch (Exception e) { L.LogWarning("Crate: " + e.Message); return true; }
        }

        // The wheel goes 1 to 9, then the crate, then 1 again
        private bool Scroll(ref bool done)
        {
            if (!Ready || !Usable) return true;
            PlayerController me = Me;
            if (me.InBenchMode || me.InTerminalMode || me.InCardEntry || me.UiCaptured) return true;
            float y = Mouse.current != null ? Mouse.current.scroll.ReadValue().y : 0f;
            if (y == 0f) return true;
            PlayerRef p = Shop.Runner.LocalPlayer;
            if (BoxTrolley.HeldBy(p) != null) return true;
            int d = y > 0f ? -1 : 1;
            if (active)
            {
                Deselect(p);
                active = false;
                EmptySlot.SetValue(hands, d > 0 ? 8 : 0);
                return true;
            }
            CarriedObject held = CarriedObject.CarriedByPlayer(p);
            if (held is MovableFurniture) return true;
            int now = held != null ? held.SlotIndex : (int)EmptySlot.GetValue(hands);
            if (!((now == 8 && d > 0) || (now == 0 && d < 0))) return true;
            done = Enter(p);
            return !done;
        }

        private void Update()
        {
            if (!Ready) { active = false; CloseMenu(); return; }
            PlayerRef p = Shop.Runner.LocalPlayer;
            PlayerController me = Me;
            if (MenuOpen) { Menu(p); return; }
            if (me.InBenchMode || me.InTerminalMode || me.InCardEntry || me.UiCaptured) return;
            if (active) Follow(p);
            if (Keyboard.current == null || !Keyboard.current[key.Value].wasPressedThisFrame || SettingsPanel.BlocksInput || PricePanel.ModalOpen || !Usable) return;
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null && EventSystem.current.currentSelectedGameObject.GetComponent<TMP_InputField>() != null) return;
            if (!active) Enter(p); else OpenMenu(p);
        }

        // Keeps one item of the crate in the hand. Shelved, dropped or stored: the next one of the same kind follows.
        private void Follow(PlayerRef p)
        {
            CarriedObject held = CarriedObject.CarriedByPlayer(p);
            if (held != null)
            {
                if (InCrate(held, p)) { lastPart = PartOf(held); if (hands != null) EmptySlot.SetValue(hands, -1); }
                else active = false;
                return;
            }
            if (hands != null) EmptySlot.SetValue(hands, -1);
            CarriedObject next = Pick(p, lastPart);
            if (next != null) Hold(next, p);
        }

        // ---------------------------------------------------------------- Workshop rack
        private static bool BeforeClick(FirstPersonInteractor __instance, bool interact, bool use, bool secondary, bool drop, ref bool __result)
        {
            if (I == null || !I.active || !I.Ready || drop || interact || (!use && !secondary)) return true;
            try
            {
                if (Aim.GetValue(__instance).ToString() != "Rack" || CarriedObject.CarriedByPlayer(Shop.Runner.LocalPlayer) == null) return true;
                I.hands = __instance;
                I.Deposit(Shop, Shop.Runner.LocalPlayer);
                __result = true;
                return false;
            }
            catch (Exception e) { L.LogWarning("Crate at the rack: " + e.Message); return true; }
        }

        // Only components go into the workshop, everything else stays in the crate
        private void Deposit(ShopProgress shop, PlayerRef p)
        {
            int n = 0, rest = 0, refused = 0;
            foreach (CarriedObject c in Inside(p))
            {
                if (!c.TryGetComponent<StockBox>(out StockBox b) || !b.HasStateAuthority) continue;
                if (!Component(b)) { rest++; continue; }
                int part = b.ContentsPartId, count = b.Count;
                bool ok;
                if (b.StockCondition == PartCondition.New) ok = shop.CanDepositNewParts(part, count, out string _) && shop.MasterDepositNewParts(part, count);
                else ok = count == 1 && shop.CanReturnPart(part) && shop.MasterReturnPart(part, b.StockCondition);
                if (!ok) { refused++; continue; }
                shop.Runner.Despawn(b.Object);
                n += count;
            }
            Tell((n > 0 ? T("Eingelagert: ", "Stored: ") + n + "." : T("Keine Bauteile in der Kiste.", "No components in the crate.")) + (n > 0 && rest > 0 ? T(" Bleibt in der Kiste: ", " Stays in the crate: ") + rest + "." : "") + (refused > 0 ? T(" Lager nahm nicht an: ", " Refused by storage: ") + refused + "." : ""));
        }

        // ---------------------------------------------------------------- Buying, as a card in the store improvements
        private static void BeforeOffers(object __0)
        {
            if (I == null || !I.safe || !I.pay.Value) return;
            try { I.Offer(__0 as IList); } catch (Exception e) { L.LogWarning("Crate offer: " + e.Message); }
        }

        private static void AfterOffers(StoreManagementApp __instance)
        {
            if (I == null || !I.enabled || !I.safe || !I.pay.Value) return;
            try { Icon.Card(__instance); } catch (Exception e) { L.LogWarning("Crate picture: " + e.Message); }
        }

        private void Offer(IList list)
        {
            if (list == null || list.Count == 0 || !Ready || Shop.FreeBuildActive) return;
            Type t = list[0].GetType();
            FieldInfo name = AccessTools.Field(t, "Name");
            int at = -1;
            for (int i = 0; i < list.Count; i++)
            {
                string n = name.GetValue(list[i]) as string ?? "";
                if (n == "Tikiz crate") return;
                if (n.StartsWith("Business upgrade")) at = i + 1;
            }
            if (at < 0) return;
            long cents = price.Value * 100L;
            bool can = !Owned && Shop.AvailableCashCents >= cents;
            object o = Activator.CreateInstance(t);
            name.SetValue(o, "Tikiz crate");
            AccessTools.Field(t, "Title").SetValue(o, T("Tragekiste", "Carry crate"));
            AccessTools.Field(t, "Description").SetValue(o, T("Trägt bis zu 10 verschiedene Artikel. Auswählen mit ", "Carries up to 10 different items. Select it with ") + KeyText(key.Value) + T(", nochmal drücken öffnet den Inhalt.", ", press again to open its contents."));
            AccessTools.Field(t, "Art").SetValue(o, ManagementIllustration.Subject.BoxTrolley);
            AccessTools.Field(t, "Price").SetValue(o, Owned ? -1 : (int)cents);
            AccessTools.Field(t, "Action").SetValue(o, Loc.TranslateSource(Owned ? "Owned" : can ? "Purchase" : "Not enough cash"));
            AccessTools.Field(t, "Enabled").SetValue(o, can);
            AccessTools.Field(t, "Click").SetValue(o, (Action)Buy);
            list.Insert(at, o);
        }

        private void Buy()
        {
            if (!Ready || Owned || !Shop.MasterDebit(price.Value * 100L, "other_purchase")) return;
            owned = true; lastText = null;
            L.LogInfo("Crate bought");
        }
    }
}
