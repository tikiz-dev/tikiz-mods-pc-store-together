using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Frontend;
using PcStore.Player;
using PcStore.Shop;
using UnityEngine;
using UnityEngine.InputSystem;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.BranchManager
{
    // Looking through the eyes of the branch manager. Only the picture moves: the player stays where he is and does nothing meanwhile.
    public sealed partial class Plugin
    {
        private static readonly FieldInfo PlayerCamera = AccessTools.Field(typeof(PlayerController), "playerCamera");
        private static readonly FieldInfo Sensitivity = AccessTools.Field(typeof(PlayerController), "mouseSensitivity");
        private static readonly FieldInfo OwnHead = AccessTools.Field(typeof(PlayerController), "hideOwnHead");
        private ConfigEntry<UnityEngine.InputSystem.Key> watchKey;
        private bool watching;
        private PlayerController watcher;
        private Camera eye;
        private Transform head;
        private Vector3 headScale, eyeHome;
        private Quaternion eyeTurn;
        private float lookYaw, lookPitch, bodyYaw, yawSpeed, eyeHeight, heightSpeed, sensitivity;

        private void InitWatch(Harmony h)
        {
            watchKey = Config.Entry("Work", "WatchKey", UnityEngine.InputSystem.Key.V, "Taste: mit ihren Augen sehen", "Key: see through the manager's eyes", group: "1|Allgemein|General", help: "Du siehst, was die Filialleitung sieht, und schaust dich mit der Maus um. Rechte Maustaste blickt wieder geradeaus. Dieselbe Taste oder Esc bringt dich zurück. So lange bleibst du stehen.|You see what the branch manager sees and look around with the mouse. The right mouse button looks straight ahead again. The same key or Esc takes you back. You stand still meanwhile.");
            try { h.Patch(AccessTools.Method(typeof(PlayerController), "ApplyViewBob"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeViewBob))); }
            catch (Exception e) { L.LogWarning("View of the manager may shake: " + e.Message); }
            // While a window is open the game frees the mouse. Here it turns the head, so it stays caught.
            try { h.Patch(AccessTools.Method(typeof(PlayerController), "LockCursor"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeLockCursor))); }
            catch (Exception e) { L.LogWarning("Mouse pointer stays visible in the view of the manager: " + e.Message); }
            Application.onBeforeRender += Look;
        }

        // The game puts the camera back to the eyes of the player every frame
        private static bool BeforeViewBob(PlayerController __instance) { return I == null || !I.watching || __instance != I.watcher; }

        private static bool BeforeLockCursor(PlayerController __instance)
        {
            if (I == null || !I.watching || __instance != I.watcher) return true;
            Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false;
            return false;
        }

        private void Say(string text)
        {
            try { if (StoreCareerHud.Instance != null && HudAnnounce != null) HudAnnounce.Invoke(StoreCareerHud.Instance, new object[] { T("Filialleitung", "Branch manager"), text, new Color(0.62f, 0.77f, 0.91f) }); }
            catch (Exception) { }
        }

        private void Watch()
        {
            Keyboard k = Keyboard.current;
            if (watching)
            {
                bool gone = body == null || !body.activeSelf || watcher == null || eye == null || Career == null || !Career.Initialized || Career.Clock == null || Career.Clock.Phase == ShopPhase.DailyReport;
                if (gone || (k != null && ((watchKey.Value != UnityEngine.InputSystem.Key.None && k[watchKey.Value].wasPressedThisFrame) || k.escapeKey.wasPressedThisFrame))) { Unwatch(); return; }
                // The game frees the mouse while a window is open, here it turns the head
                Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false;
                Mouse m = Mouse.current;
                if (m == null) return;
                Vector2 d = m.delta.ReadValue() * sensitivity * GameSettings.MouseSensitivity;
                lookYaw = Mathf.Clamp(lookYaw + d.x, -160f, 160f);
                lookPitch = Mathf.Clamp(lookPitch + (GameSettings.InvertY ? d.y : -d.y), -75f, 75f);
                if (m.rightButton.wasPressedThisFrame) lookYaw = lookPitch = 0f;
                return;
            }
            if (k == null || watchKey.Value == UnityEngine.InputSystem.Key.None || !k[watchKey.Value].wasPressedThisFrame || SettingsPanel.BlocksInput || PricePanel.ModalOpen) return;
            if (Career == null || !Career.Initialized) return;
            PlayerController p = Career.LocalPlayer;
            if (p == null || p.UiCaptured || p.InBenchMode || p.InTerminalMode || p.InCardEntry) return;
            if (!hired || !shift || body == null || !body.activeSelf) { Say(T("Gerade ist niemand im Laden unterwegs.", "Nobody is walking around the shop right now.")); return; }
            Camera c = PlayerCamera.GetValue(p) as Camera;
            if (c == null) return;
            watcher = p; eye = c;
            eyeHome = c.transform.localPosition; eyeTurn = c.transform.localRotation;
            sensitivity = Sensitivity != null ? (float)Sensitivity.GetValue(p) : 0.12f;
            head = anim != null && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : null;
            if (head != null) headScale = head.localScale;
            lookYaw = lookPitch = yawSpeed = heightSpeed = 0f;
            bodyYaw = body.transform.eulerAngles.y;
            eyeHeight = head != null ? head.position.y - body.transform.position.y + 0.08f : 1.6f;
            // Her head would be in the picture, and the player would stand around without one
            if (OwnHead != null) OwnHead.SetValue(p, false);
            watching = true; Shared.Watching = true;
            p.SetUiCapture(this, true);
            Say(T("Du siehst mit ihren Augen. Zurück mit ", "You see through the manager's eyes. Back with ") + watchKey.Value + T(" oder Esc.", " or Esc."));
            L.LogInfo("Watching through the eyes of the manager");
        }

        private void Unwatch()
        {
            if (!watching) return;
            watching = false; Shared.Watching = false;
            try
            {
                if (head != null) head.localScale = headScale;
                if (eye != null) { eye.transform.localPosition = eyeHome; eye.transform.localRotation = eyeTurn; }
                if (watcher != null) { if (OwnHead != null) OwnHead.SetValue(watcher, true); watcher.SetUiCapture(this, false); }
            }
            catch (Exception e) { L.LogWarning("View back: " + e.Message); }
            head = null; watcher = null; eye = null;
            L.LogInfo("Back to the own view");
        }

        // Right before the picture is drawn, after every animation
        private void Look()
        {
            if (!watching || body == null || eye == null) return;
            try
            {
                if (Cursor.lockState != CursorLockMode.Locked || Cursor.visible) { Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false; }
                Vector3 feet = body.transform.position;
                if (head != null)
                {
                    eyeHeight = Mathf.SmoothDamp(eyeHeight, head.position.y - feet.y + 0.08f, ref heightSpeed, 0.35f, Mathf.Infinity, Time.unscaledDeltaTime);
                    head.localScale = Vector3.one * 0.0001f;
                }
                bodyYaw = Mathf.SmoothDampAngle(bodyYaw, body.transform.eulerAngles.y, ref yawSpeed, 0.18f, Mathf.Infinity, Time.unscaledDeltaTime);
                Vector3 at = feet + Vector3.up * eyeHeight + Quaternion.Euler(0f, bodyYaw, 0f) * Vector3.forward * 0.12f;
                eye.transform.SetPositionAndRotation(at, Quaternion.Euler(lookPitch, bodyYaw + lookYaw, 0f));
            }
            catch (Exception) { }
        }
    }
}
