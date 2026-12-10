using System;
using System.Reflection;
using BepInEx.Configuration;
using Fusion;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.InputSystem;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.StockManager
{
    // The restock scanner (game 1.4.4) on its own key and D-pad button. The game's scanner only works while it is the selected
    // item in the hotbar (FirstPersonInteractor.UpdateScanner checks "carried is ScannerItem"), so the key works with that:
    // - scanner in a slot, not in hand: it is selected; in hand: back to what was selected before.
    // - no scanner carried: the host takes one out of the workshop storage (ShopProgress.MasterTakeScanner, the step behind the
    //   storage rack's Take button, only without walking there) and puts it back when you switch away (MasterStoreScanner).
    //   So it only uses a slot while you hold it.
    // Slots are changed the way the game changes them with the number keys (FirstPersonInteractor.HandleCarrySelection).
    internal static class ScannerKey
    {
        private static ConfigEntry<bool> on, putBack;
        private static ConfigEntry<Key> key;
        private static ConfigEntry<string> pad;

        private static FirstPersonInteractor hands;
        private static int pending = -2;      // slot to select at the next carry selection, -2 = nothing to do
        private static int before = -1;       // slot that was selected before the scanner came into the hand
        private static bool fromStorage;      // the key took this scanner out of the workshop storage

        private static readonly AccessTools.FieldRef<FirstPersonInteractor, PlayerController> PlayerOf = AccessTools.FieldRefAccess<FirstPersonInteractor, PlayerController>("player");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, CarriedObject> CarriedOf = AccessTools.FieldRefAccess<FirstPersonInteractor, CarriedObject>("carried");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, PcMobility> MachineOf = AccessTools.FieldRefAccess<FirstPersonInteractor, PcMobility>("carriedMachine");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, StockBox> BoxOf = AccessTools.FieldRefAccess<FirstPersonInteractor, StockBox>("carriedBox");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, int> EmptySlotOf = AccessTools.FieldRefAccess<FirstPersonInteractor, int>("emptySelectedCarrySlot");
        private static readonly MethodInfo Refuse = AccessTools.Method(typeof(FirstPersonInteractor), "Refuse");
        private static readonly MethodInfo Notify = AccessTools.Method(typeof(FirstPersonInteractor), "Notify");
        private static readonly MethodInfo CancelShelfHold = AccessTools.Method(typeof(FirstPersonInteractor), "CancelShelfHold");
        private static readonly MethodInfo CancelTransfer = AccessTools.Method(typeof(FirstPersonInteractor), "CancelTransfer");
        private static readonly MethodInfo FindCarried = AccessTools.Method(typeof(FirstPersonInteractor), "FindCarried");
        private static readonly MethodInfo Pusher = AccessTools.PropertyGetter(typeof(FirstPersonInteractor), "Pusher");

        private static string[] PadChoices() { return new[] { "up", "down", "left", "right", "none" }; }

        internal static void Init(ConfigFile config, Harmony h)
        {
            on = config.Entry("Scanner", "Enabled", true, "Scanner auf eigener Taste", "Scanner on its own key", group: "5|Scanner|Scanner", help: "Holt den Nachfüll-Scanner in die Hand und steckt ihn wieder weg, ohne die Leiste durchzublättern.|Brings the restock scanner into your hand and puts it away again, without scrolling through the hotbar.");
            key = config.Entry("Scanner", "Key", Key.B, "Taste: Scanner", "Key: scanner", group: "5|Scanner|Scanner", help: "Einmal drücken: Scanner in die Hand. Nochmal: zurück zu dem, was du vorher in der Hand hattest.|Press once: scanner in your hand. Again: back to what you held before.", needs: "Enabled");
            pad = config.Entry("Scanner", "PadButton", "up", "Controller: Steuerkreuz", "Controller: D-pad", null, (Func<string[]>)PadChoices, group: "5|Scanner|Scanner", help: "L2 und R2 blättern im Spiel schon durch die Leiste, deshalb das Steuerkreuz.|L2 and R2 already scroll the hotbar in the game, so the D-pad is used.", needs: "Enabled", names: "up=oben/up;down=unten/down;left=links/left;right=rechts/right;none=aus/off");
            putBack = config.Entry("Scanner", "PutBack", true, "Danach zurück ins Werkstattlager", "Back into the workshop storage afterwards", group: "5|Scanner|Scanner", help: "Liegt kein Scanner in deiner Leiste, holt die Taste einen aus dem Werkstattlager und legt ihn beim Wegstecken wieder hinein. So belegt er nur einen Platz, solange du ihn hältst. Geht nur beim Gastgeber.|If no scanner is in your hotbar, the key takes one out of the workshop storage and puts it back when you put it away, so it only uses a slot while you hold it. Works for the host only.", needs: "Enabled");
            try { h.Patch(AccessTools.Method(typeof(FirstPersonInteractor), "HandleCarrySelection"), prefix: new HarmonyMethod(typeof(ScannerKey), nameof(BeforeSelection))); }
            catch (Exception e) { Plugin.L.LogWarning("Scanner key not possible: " + e.Message); }
        }

        internal static void Tick()
        {
            if (on == null || !on.Value || hands == null || !Pressed()) return;
            try { Act(); } catch (Exception e) { Plugin.L.LogWarning("Scanner key: " + e.Message); }
        }

        private static bool Pressed()
        {
            PlayerController p = PlayerOf(hands);
            if (p == null || p.Runner == null || p.InBenchMode || p.InTerminalMode || p.InCardEntry || p.UiCaptured || PcStore.Audio.AudioSettingsPanel.BlocksInput) return false;
            Keyboard k = Keyboard.current;
            if (k != null && key.Value != Key.None && k[key.Value].wasPressedThisFrame) return true;
            Gamepad g = Gamepad.current;
            if (g == null || !StoreControls.GamepadActive) return false;
            switch (pad.Value)
            {
                case "up": return g.dpad.up.wasPressedThisFrame;
                case "down": return g.dpad.down.wasPressedThisFrame;
                case "left": return g.dpad.left.wasPressedThisFrame;
                case "right": return g.dpad.right.wasPressedThisFrame;
                default: return false;
            }
        }

        private static void Act()
        {
            ShopProgress shop = Stock.Shop;
            PlayerController p = PlayerOf(hands);
            if (shop == null || !shop.IsReady || p == null || p.Runner == null) return;
            PlayerRef me = p.Runner.LocalPlayer;
            CarriedObject held = CarriedOf(hands);
            if (held is BoxTrolley || Busy()) { Refuse.Invoke(hands, new object[] { "trolley.holding" }); return; }

            ScannerItem mine = null;
            foreach (CarriedObject c in CarriedObject.All())
                if (c is ScannerItem s && s.IsOwnedBy(me)) { mine = s; break; }

            if (mine != null)
            {
                if (!mine.IsCarriedBy(me))
                {
                    before = Current(me);
                    pending = mine.SlotIndex;
                    return;
                }
                int back = before != mine.SlotIndex ? before : -1;
                if (fromStorage && putBack.Value && Game.Server(shop)) shop.MasterStoreScanner(mine, me);
                fromStorage = false;
                pending = back;
                before = -1;
                return;
            }

            if (shop.ScannersBought <= 0) { Say(T("Du hast noch keinen Scanner. Es gibt ihn am Laden-PC ab Stufe 15.", "You have no scanner yet. It is sold on the shop computer from level 15.")); return; }
            if (!Game.Server(shop)) { Say(T("Aus dem Werkstattlager holt nur der Gastgeber den Scanner. Nimm ihn dort am Regal.", "Only the host can take the scanner out of the workshop storage. Take it at the rack there.")); return; }
            if (shop.ScannersStored <= 0) { Say(T("Im Werkstattlager liegt kein Scanner.", "There is no scanner in the workshop storage.")); return; }
            if (!CarriedObject.HasCarrySpace(me, false)) { Say(T("Deine Hände sind voll.", "Your hands are full.")); return; }
            int was = Current(me);
            // The scanner lands in the first free slot and in the hand (CarriedObject.CommitPickUp)
            if (shop.MasterTakeScanner(me, p.transform.position)) { before = was; fromStorage = true; }
        }

        private static int Current(PlayerRef me)
        {
            CarriedObject c = CarriedObject.CarriedByPlayer(me);
            return c != null ? c.SlotIndex : EmptySlotOf(hands);
        }

        private static bool Busy()
        {
            object pusher = Pusher != null ? Pusher.Invoke(hands, null) : null;
            return pusher is TrolleyPusher t && t.Busy;
        }

        private static void Say(string text)
        {
            try { if (Notify != null) Notify.Invoke(hands, new object[] { text }); } catch (Exception e) { Plugin.L.LogWarning(e.Message); }
        }

        // The game's slot change, as after a number key: open holds and transfers end, the slot is chosen, the hands are read again
        private static bool BeforeSelection(FirstPersonInteractor __instance, ref bool __result)
        {
            hands = __instance;
            if (pending == -2) return true;
            int slot = pending;
            pending = -2;
            try
            {
                PlayerController p = PlayerOf(__instance);
                if (p == null || p.Runner == null || p.InBenchMode || p.InTerminalMode || p.InCardEntry || p.UiCaptured) return true;
                CancelShelfHold.Invoke(__instance, null);
                CancelTransfer.Invoke(__instance, null);
                if (CarriedObject.RequestSelectCarrySlot(p.Runner.LocalPlayer, slot)) EmptySlotOf(__instance) = slot;
                CarriedObject c = (CarriedObject)FindCarried.Invoke(__instance, null);
                CarriedOf(__instance) = c;
                MachineOf(__instance) = c as PcMobility;
                BoxOf(__instance) = c != null ? c.GetComponent<StockBox>() : null;
                __result = true;
                return false;
            }
            catch (Exception e) { Plugin.L.LogWarning("Scanner key: " + e.Message); return true; }
        }
    }
}
