using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Frontend;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering.Universal;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.Tablet
{
    // The shop computer from anywhere, like a tablet in your pocket: one key opens the same screen you get at the desk, without walking there.
    // A second key goes straight to one app (the employees by default), a third one to the settings of the Tikiz mods.
    // Nothing new is drawn: it is the computer of the game, only without the way to it.
    [BepInPlugin("tikiz.tablet", "Tikiz Tablet", "1.6.1.0")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<Key> open, direct, mods;
        private static ConfigEntry<bool> padCombo;
        private static ConfigEntry<string> app;
        private static readonly string[] Apps = { "Employees", "Management", "Mail", "PC Parts Store", "Stock Store", "Stock Manager", "Tradeyard", "Bank", "Calendar", "Shop improvements" };

        private static readonly AccessTools.FieldRef<ShopTerminalScreen, float> Flight = AccessTools.FieldRefAccess<ShopTerminalScreen, float>("transitionSeconds");
        private static readonly MethodInfo HudAnnounce = AccessTools.Method(typeof(StoreCareerHud), "Announce", new[] { typeof(string), typeof(string), typeof(Color) });
        private static readonly MethodInfo SettingsAt = AccessTools.Method(typeof(SettingsPanel), "OpenAt");
        // Screens whose camera flight is switched off for this one use, with the value to put back
        private static readonly Dictionary<ShopTerminalScreen, float> flights = new Dictionary<ShopTerminalScreen, float>();
        private static float jumpUntil;
        private string wanted = "";
        private float wantedUntil, wantedAt;

        private void Awake()
        {
            L = Logger; I = this;
            open = Config.Entry("Tablet", "Key", Key.Tab, "Taste: Laden-PC öffnen", "Key: open the shop computer", help: "Öffnet den Laden-PC von überall, ohne hinzulaufen. Dieselbe Taste oder Esc schließt ihn wieder, du stehst danach, wo du warst.|Opens the shop computer from anywhere, without walking to it. The same key or Esc closes it again, and you stand where you were.");
            padCombo = Config.Entry("Tablet", "PadCombo", true, "Controller: L3 + R3 öffnet das Tablet", "Controller: L3 + R3 opens the tablet", help: "Beide Sticks gleichzeitig drücken öffnet und schließt das Tablet, wie die Taste.|Pressing both sticks at the same time opens and closes the tablet, like the key.");
            direct = Config.Entry("Tablet", "DirectKey", Key.M, "Taste: direkt zu einer App", "Key: straight to one app", help: "Öffnet den Laden-PC gleich mit der App darunter.|Opens the shop computer with the app below right away.");
            Func<string[]> all = () => Apps;
            app = Config.Entry("Tablet", "DirectApp", "Employees", "Diese App", "This app", null, all, help: "Mitarbeiter: einstellen, Kasse zuteilen, Schicht der Lagerhelfer und der Filialleitung.|Employees: hiring, assigning a till, the shift of the stock helpers and of the branch manager.", names: "Employees=Mitarbeiter/Employees;Management=Verwaltung/Management;Mail=E-Mail/Mail;PC Parts Store=Teile bestellen/PC parts store;Stock Store=Ware bestellen/Stock store;Stock Manager=Stock Manager/Stock Manager;Tradeyard=Tradeyard/Tradeyard;Bank=Bank/Bank;Calendar=Kalender/Calendar;Shop improvements=Ladenverbesserungen/Shop improvements");
            mods = Config.Entry("Tablet", "ModsKey", Key.F8, "Taste: Einstellungen der Tikiz-Mods", "Key: settings of the Tikiz mods", help: "Öffnet das Einstellungsmenü gleich auf dem Reiter Tikiz-Mods.|Opens the settings menu on the Tikiz-Mods tab right away.");
            var h = new Harmony("tikiz.tablet");
            try
            {
                h.Patch(AccessTools.Method(typeof(ShopTerminalScreen), "BeginEnter"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeEnter)));
                h.Patch(AccessTools.Method(typeof(ShopTerminalScreen), "EndUse"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterEndUse)));
            }
            catch (Exception e) { L.LogWarning("The way to the desk stays visible: " + e.Message); }
            frame = Config.Entry("Tablet", "Case", true, "Als Tablet zeigen", "Show as a tablet", help: "Mit der Taste geöffnet erscheint der Laden-PC etwas kleiner in einem Tablet-Gehäuse mit Rahmen und Kamera, damit man sieht, dass man ein Tablet in der Hand hat. Am Schreibtisch bleibt er wie im Spiel.|Opened with the key, the shop computer appears a little smaller in a tablet case with bezel and camera, so you can see you hold a tablet. At the desk it stays as in the game.");
            size = Config.Entry("Tablet", "CaseSize", 82, "Größe des Tablets (%)", "Size of the tablet (%)", new AcceptableValueRange<int>(60, 95), help: "Wie viel vom Bildschirm das Tablet einnimmt.|How much of the screen the tablet takes up.", needs: "Case");
            try
            {
                h.Patch(AccessTools.Method(typeof(ShopTerminalScreen), "TakeOverScreen"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterTakeOver)));
                h.Patch(AccessTools.Method(typeof(ShopTerminalScreen), "FitMonitor"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterFitMonitor)));
                h.Patch(AccessTools.Method(typeof(ShopTerminalScreen), "HideWorld"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeHideWorld)));
                h.Patch(AccessTools.PropertyGetter(typeof(CommerceWorkspace), "Overlay"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterWorkspaceOverlay)));
                h.Patch(AccessTools.Method(typeof(StoreCareerHud), "Update"), transpiler: new HarmonyMethod(typeof(Plugin), nameof(FirstAtComputer)));
                h.Patch(AccessTools.Method(typeof(FirstPersonInteractor), "UpdateCarryHotbar"), transpiler: new HarmonyMethod(typeof(Plugin), nameof(FirstAtComputer)));            }
            catch (Exception e) { L.LogWarning("No tablet case: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Tablet ready");
        }

        // Opened with the key: the camera does not fly across the shop to the desk, the screen is simply there
        private static void BeforeEnter(ShopTerminalScreen __instance)
        {
            if (Time.unscaledTime > jumpUntil || flights.ContainsKey(__instance)) return;
            try { flights[__instance] = Flight(__instance); Flight(__instance) = 0f; NoteEyes(); }
            catch (Exception) { }
        }

        // ---------------------------------------------------------------- The tablet case
        // The computer stays exactly as the game shows it (full-screen canvas, so it boots and lays out as usual), only drawn smaller:
        // all of its canvas goes into one holder, scaled around the middle of the screen and clipped at its edge. The mouse still hits the right buttons, because
        // Unity checks clicks against the scaled pieces. A case is drawn around it, and the camera stays where your eyes are,
        // so the shop stays visible around the tablet. At the desk nothing changes.
        private static ConfigEntry<bool> frame;
        private static ConfigEntry<int> size;
        private static readonly AccessTools.FieldRef<ShopTerminalScreen, Canvas> OsCanvas = AccessTools.FieldRefAccess<ShopTerminalScreen, Canvas>("osCanvas");
        private static readonly AccessTools.FieldRef<ShopTerminalScreen, Vector3> FromPos = AccessTools.FieldRefAccess<ShopTerminalScreen, Vector3>("fromPosition");
        private static readonly AccessTools.FieldRef<ShopTerminalScreen, Quaternion> FromRot = AccessTools.FieldRefAccess<ShopTerminalScreen, Quaternion>("fromRotation");
        private static readonly AccessTools.FieldRef<ShopTerminalScreen, Vector3> DestPos = AccessTools.FieldRefAccess<ShopTerminalScreen, Vector3>("destination");
        private static readonly AccessTools.FieldRef<ShopTerminalScreen, Quaternion> DestRot = AccessTools.FieldRefAccess<ShopTerminalScreen, Quaternion>("destinationRotation");
        private static readonly PropertyInfo OsOf = AccessTools.Property(typeof(ShopTerminalScreen), "Os");
        private static GameObject caseUi, backUi;
        private static Sprite ring, dot;

        private static bool eyesKnown; private static Vector3 eyes; private static Quaternion look;

        private static bool Cased(ShopTerminalScreen s) { return s != null && flights.ContainsKey(s) && frame.Value; }

        // Before the screen takes over: remember where your eyes are
        private static void NoteEyes()
        {
            Camera cam = Camera.main;
            if (cam == null || !cam.isActiveAndEnabled)
            {
                StoreCareer c = StoreCareer.Instance;
                PlayerController p = c != null ? c.LocalPlayer : null;
                cam = p != null ? p.GetComponentInChildren<Camera>() : null;
            }
            eyesKnown = cam != null && cam.isActiveAndEnabled;
            if (eyesKnown) L.LogInfo("Tablet seen from " + cam.name);
            if (eyesKnown) { eyes = cam.transform.position; look = cam.transform.rotation; }
        }

        // The camera does not go to the monitor: it stays where you look from
        private static void AfterFitMonitor(ShopTerminalScreen __instance)
        {
            if (!Cased(__instance)) return;
            // the game has already put your eyes into the start of the flight (player camera), the flight now ends there too
            try
            {
                if (eyesKnown) { FromPos(__instance) = eyes; FromRot(__instance) = look; }
                DestPos(__instance) = FromPos(__instance); DestRot(__instance) = FromRot(__instance);
            }
            catch (Exception) { }
        }

        // The game hides the shop behind the full-screen computer. With the tablet it stays visible.
        private static bool BeforeHideWorld(ShopTerminalScreen __instance, bool hide)
        {
            return !(hide && Cased(__instance));
        }

        // The game lets the computer boot only while its canvas is full-screen. Ours is, but keep it so if anything asks during the case.
        private static void AfterTakeOver(ShopTerminalScreen __instance)
        {
            if (!Cased(__instance)) return;
            try
            {
                var os = OsOf.GetValue(__instance, null) as ShopTerminalScreen;
                Canvas cv = os != null ? OsCanvas(os) : null;
                if (cv == null) return;
                float k = Mathf.Clamp(size.Value, 60, 95) / 100f;
                // one frame of the canvas size holds everything, scaled around the middle and clipped at its edge:
                // the game can move its pieces as it likes (the taskbar does), they stay inside the tablet.
                // It is made once and stays (at normal size when the tablet is down): moving the whole screen in and out
                // each time made the game lay everything out again, a short jolt.
                if (keptHolder == null || keptHolder.transform.parent != cv.transform)
                {
                    var g = new GameObject("Tikiz tablet screen", typeof(RectTransform));
                    var r = (RectTransform)g.transform;
                    r.SetParent(cv.transform, false);
                    r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.pivot = new Vector2(0.5f, 0.5f);
                    r.offsetMin = Vector2.zero; r.offsetMax = Vector2.zero;
                    g.layer = cv.gameObject.layer;
                    g.AddComponent<UnityEngine.UI.RectMask2D>().enabled = false;
                    keptHolder = g;
                }
                var hr = (RectTransform)keptHolder.transform;
                var kids = new List<Transform>();
                foreach (Transform child in cv.transform) if (child != hr) kids.Add(child);   // only new pieces after the first time
                foreach (Transform child in kids) child.SetParent(hr, false);
                hr.SetAsFirstSibling();
                hr.localScale = new Vector3(k, k, 1f);
                keptHolder.GetComponent<UnityEngine.UI.RectMask2D>().enabled = true;
                screenHolder = keptHolder; screenCanvas = cv;
                // drawn by a perspective camera stacked on the game's view: the tablet can really tilt away from you
                Camera tcam = TerminalCam(__instance);
                if (tcam != null)
                {
                    if (uiCam == null)
                    {
                        var g = new GameObject("Tikiz tablet camera");
                        DontDestroyOnLoad(g);
                        // under the shop, only the tablet is in its view. Not further down: at 2000 m a place can only be told to a quarter of a pixel in height,
                        // and a list at its end was pushed up and down by that in every frame
                        g.transform.position = new Vector3(0f, -30f, 0f);
                        uiCam = g.AddComponent<Camera>();
                        uiCam.nearClipPlane = 0.01f; uiCam.farClipPlane = 4f;
                        var ud = uiCam.GetUniversalAdditionalCameraData();
                        ud.renderType = CameraRenderType.Base; ud.renderPostProcessing = false;
                        uiCam.clearFlags = CameraClearFlags.SolidColor; uiCam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                        uiCam.allowHDR = false; uiCam.allowMSAA = false;
                    }
                    // it draws into a picture of the screen's size with a see-through background, laid over the game:
                    // the same pixels as the screen, so the mouse still hits the right buttons
                    if (tabletPicture == null || tabletPicture.width != Screen.width || tabletPicture.height != Screen.height)
                    {
                        if (tabletPicture != null) tabletPicture.Release();
                        tabletPicture = new RenderTexture(Screen.width, Screen.height, 24, RenderTextureFormat.ARGB32) { name = "Tikiz tablet picture" };
                    }
                    uiCam.targetTexture = tabletPicture;
                    uiCam.fieldOfView = 40f;
                    uiCam.cullingMask = 1 << cv.gameObject.layer;
                    uiCam.enabled = true;
                    stackedOn = tcam;
                    ShowPicture();
                    planeWas = cv.planeDistance;
                    cv.renderMode = RenderMode.ScreenSpaceCamera; cv.worldCamera = uiCam; cv.planeDistance = 1f;
                }
                DrawCase(new Rect((1f - k) / 2f, (1f - k) / 2f, k, k));
                animTime = 0f; animIn = true; Lift(0f);
            }
            catch (Exception e) { L.LogWarning("Tablet case: " + e.Message); HideCase(); }
        }

        private static GameObject screenHolder; private static Canvas screenCanvas;
        private static readonly AccessTools.FieldRef<ShopTerminalScreen, Camera> TerminalCam = AccessTools.FieldRefAccess<ShopTerminalScreen, Camera>("terminalCamera");
        private static Camera uiCam, stackedOn; private static float planeWas = 1f;

        // The computer boots only while its canvas is full-screen; while it sits in the tablet it counts as such
        private static void AfterWorkspaceOverlay(ref bool __result) { if (screenHolder != null) __result = true; }

        private static RenderTexture tabletPicture;
        private static GameObject pictureUi;

        private static void ShowPicture()
        {
            if (pictureUi == null)
            {
                pictureUi = new GameObject("Tikiz tablet picture");
                DontDestroyOnLoad(pictureUi);
                var c = pictureUi.AddComponent<Canvas>();
                c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = 32700;   // above the HUD, which stays
                var g = new GameObject("picture", typeof(RectTransform));
                var r = (RectTransform)g.transform;
                r.SetParent(c.transform, false);
                r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = Vector2.zero; r.offsetMax = Vector2.zero;
                var raw = g.AddComponent<UnityEngine.UI.RawImage>();
                raw.raycastTarget = false;
            }
            pictureUi.GetComponentInChildren<UnityEngine.UI.RawImage>().texture = tabletPicture;
            pictureUi.SetActive(true);
        }

        private static void Unstack()
        {
            stackedOn = null;
            if (uiCam != null) { uiCam.enabled = false; uiCam.targetTexture = null; }
            if (pictureUi != null) pictureUi.SetActive(false);
        }

        private static void SetLayer(Transform t, int layer)
        {
            t.gameObject.layer = layer;
            foreach (Transform c in t) SetLayer(c, layer);
        }
        private static GameObject keptHolder;
        private static Vector4 caseKey;

        // Tablet down: the holder back to normal size, no clipping, so the monitor at the desk looks as always
        private static void Unscale()
        {
            if (screenHolder != null)
            {
                var t = screenHolder.transform;
                t.localScale = Vector3.one; t.localPosition = Vector3.zero; t.localRotation = Quaternion.identity;
                var mask = screenHolder.GetComponent<UnityEngine.UI.RectMask2D>();
                if (mask != null) mask.enabled = false;
            }
            screenHolder = null; screenCanvas = null;
        }

        // ---------------------------------------------------------------- Taking the tablet up and putting it away
        // It comes in from below, tilted back, and straightens up as it rises. Put away with the key it goes down the same way.
        private static RectTransform caseRoot, backRoot;
        private static bool animIn, animOut;
        private static ShopTerminal leaving;
        private const float InTime = 0.6f, OutTime = 0.5f;

        private static RectTransform Root(Canvas c)
        {
            var g = new GameObject("lift", typeof(RectTransform));
            var r = (RectTransform)g.transform;
            r.SetParent(c.transform, false);
            r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.pivot = new Vector2(0.5f, 0.5f);
            r.offsetMin = Vector2.zero; r.offsetMax = Vector2.zero;
            return r;
        }

        // 0: down and tilted, 1: up in front of you
        private static void Lift(float up)
        {
            // at the bottom it is completely out of view (further away it needs more room downwards to leave the picture)
            float h = Screen.height, down = 1f - up, dy = -down * h * 1.9f;
            Quaternion tilt = Quaternion.Euler(down * 62f, 0f, 0f);
            // lowered it is also further away from your eyes (only with the perspective camera, flat it would not show):
            // one metre at the bottom, in the canvas' own units (the canvas fills the view at one metre)
            float dz = 0f;
            if (stackedOn != null && uiCam != null) dz = down * 1.0f * h / (2f * Mathf.Tan(uiCam.fieldOfView * 0.5f * Mathf.Deg2Rad));
            foreach (RectTransform r in new[] { caseRoot, backRoot })
                if (r != null) { r.localPosition = new Vector3(0f, dy, dz); r.localRotation = tilt; }
            if (screenHolder != null && screenCanvas != null)
            {
                float s = screenCanvas.scaleFactor; if (s <= 0f) s = 1f;
                screenHolder.transform.localPosition = new Vector3(0f, dy / s, dz / s);
                screenHolder.transform.localRotation = tilt;
            }
        }

        // The time of the move only counts smooth frames: the first frames after opening can take long (the game builds its screen),
        // without this the whole move would be over in one of them and the tablet would simply be there
        private static float animTime;

        private static void Animate()
        {
            if (!animIn && !animOut) return;
            animTime += Mathf.Min(Time.unscaledDeltaTime, 1f / 40f);
            if (animIn)
            {
                float p = Mathf.Clamp01(Mathf.Max(0f, animTime) / InTime);
                Lift(1f - Mathf.Pow(1f - p, 3f));   // fast at first, gently into place
                if (p >= 1f) animIn = false;
            }
            else if (animOut)
            {
                float p = Mathf.Clamp01(animTime / OutTime);
                Lift(1f - p * p * (3f - 2f * p));   // smooth start, smooth end
                if (p >= 1f)
                {
                    animOut = false;
                    ShopTerminal t = leaving; leaving = null;
                    if (t != null) t.RequestLeave();
                }
            }
        }

        // Put away with the key: down first, then the game closes the computer
        private static bool PutAway(ShopTerminal used)
        {
            if (screenHolder == null || caseRoot == null) return false;
            if (animOut) return true;
            animIn = false; animOut = true; animTime = 0f; leaving = used;
            return true;
        }

        private static void HideCase()
        {
            animIn = false; animOut = false; leaving = null;
            Canvas cv = screenCanvas;
            Unscale();
            if (cv != null && stackedOn != null) cv.planeDistance = planeWas;
            Unstack();
            if (caseUi != null) caseUi.SetActive(false);
            if (backUi != null) backUi.SetActive(false);
        }
        private static void DrawCase(Rect rect)
        {
            if (ring == null) { ring = Bezel(); dot = Dot(); }
            // built once per screen size and kept: showing it again costs nothing
            var key = new Vector4(rect.width, Screen.width, Screen.height, stackedOn != null ? 1f : 0f);
            if (caseUi != null && backUi != null && key == caseKey) { caseUi.SetActive(true); backUi.SetActive(true); return; }
            caseKey = key;
            if (caseUi != null) Destroy(caseUi);
            caseUi = new GameObject("Tikiz tablet case");
            DontDestroyOnLoad(caseUi);
            var c = caseUi.AddComponent<Canvas>();
            c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = 32000;
            float w = Screen.width, h = Screen.height;
            float x0 = rect.x * w, y0 = rect.y * h, x1 = rect.xMax * w, y1 = rect.yMax * h;
            float t = Mathf.Round(h * 0.034f);   // bezel width
            // the case: one sliced ring, its inner edge exactly on the screen's edge
            // it reaches a few pixels over the screen, so no light gets through between glass and case
            float over = Mathf.Max(3f, Mathf.Round(h * 0.003f));
            caseRoot = Root(c);
            var img = Part(caseRoot, "bezel", x0 - t, y0 - t, x1 + t, y1 + t);
            img.sprite = ring; img.type = UnityEngine.UI.Image.Type.Sliced; img.pixelsPerUnitMultiplier = RingWidth / (t + over);
            // and a dark back plate under the computer's canvas, in case its pictures leave a pixel open
            if (backUi != null) Destroy(backUi);
            backUi = new GameObject("Tikiz tablet back");
            DontDestroyOnLoad(backUi);
            var bc = backUi.AddComponent<Canvas>();
            bc.renderMode = RenderMode.ScreenSpaceOverlay; bc.sortingOrder = 99;   // the computer itself is drawn at 100
            backRoot = Root(bc);
            Part(backRoot, "back", x0 - 1, y0 - 1, x1 + 1, y1 + 1).color = new Color(0.02f, 0.02f, 0.025f);
            // camera dot in the top bezel
            float d = Mathf.Max(4f, t * 0.28f), cx = (x0 + x1) / 2f, cy = y1 + t / 2f;
            var cam = Part(caseRoot, "camera", cx - d / 2f, cy - d / 2f, cx + d / 2f, cy + d / 2f);
            cam.sprite = dot; cam.color = new Color(0.16f, 0.18f, 0.22f);
            // with the perspective camera the case and the back plate hang in the same space as the screen, just in front and behind it
            if (stackedOn != null && uiCam != null && screenCanvas != null)
            {
                int layer = screenCanvas.gameObject.layer;
                c.renderMode = RenderMode.ScreenSpaceCamera; c.worldCamera = uiCam; c.planeDistance = 0.99f;
                bc.renderMode = RenderMode.ScreenSpaceCamera; bc.worldCamera = uiCam; bc.planeDistance = 1.01f;
                SetLayer(caseUi.transform, layer); SetLayer(backUi.transform, layer);
            }
            caseUi.SetActive(true);
        }

        private static void Box(Canvas c, string name, float x0, float y0, float x1, float y1, Color col)
        {
            if (x1 <= x0 || y1 <= y0) return;
            Part(c.transform, name, x0, y0, x1, y1).color = col;
        }

        private static UnityEngine.UI.Image Part(Transform c, string name, float x0, float y0, float x1, float y1)
        {
            var g = new GameObject(name, typeof(RectTransform));
            g.transform.SetParent(c.transform, false);
            var r = (RectTransform)g.transform;
            r.anchorMin = r.anchorMax = Vector2.zero; r.pivot = Vector2.zero;
            r.anchoredPosition = new Vector2(x0, y0); r.sizeDelta = new Vector2(x1 - x0, y1 - y0);
            var img = g.AddComponent<UnityEngine.UI.Image>();
            img.raycastTarget = false;
            return img;
        }

        // Bezel texture: rounded outer corners, a thin lighter rim, graphite body, small rounding at the screen corners, open middle
        private const int RingTex = 128, RingWidth = 28, OuterR = 44, InnerR = 6;

        private static Sprite Bezel()
        {
            var tex = new Texture2D(RingTex, RingTex, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
            var body = new Color(0.085f, 0.088f, 0.098f); var rim = new Color(0.32f, 0.33f, 0.36f);
            for (int y = 0; y < RingTex; y++)
                for (int x = 0; x < RingTex; x++)
                {
                    float px = x + 0.5f, py = y + 0.5f;
                    float outer = RoundBox(px, py, 0f, OuterR);              // > 0 inside the outer shape
                    float inner = RoundBox(px, py, RingWidth, InnerR);       // > 0 inside the screen hole
                    float a = Mathf.Clamp01(outer + 0.5f) * (1f - Mathf.Clamp01(inner + 0.5f));
                    Color col = Color.Lerp(rim, body, Mathf.Clamp01((outer - 1f) / 2.5f));
                    if (inner > -2.5f) col = Color.Lerp(col, new Color(0.02f, 0.02f, 0.025f), Mathf.Clamp01((inner + 2.5f) / 2.5f));   // dark lip at the glass
                    col.a = a; tex.SetPixel(x, y, col);
                }
            tex.Apply();
            float b = RingWidth + InnerR + 12;
            return Sprite.Create(tex, new Rect(0, 0, RingTex, RingTex), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(b, b, b, b));
        }

        // Signed distance (in pixels) into a rounded box inset by 'inset' from the texture edges, positive inside
        private static float RoundBox(float x, float y, float inset, float r)
        {
            float half = RingTex / 2f - inset;
            float qx = Mathf.Abs(x - RingTex / 2f) - (half - r), qy = Mathf.Abs(y - RingTex / 2f) - (half - r);
            float outside = new Vector2(Mathf.Max(qx, 0f), Mathf.Max(qy, 0f)).magnitude + Mathf.Min(Mathf.Max(qx, qy), 0f) - r;
            return -outside;
        }

        private static Sprite Dot()
        {
            const int n = 32;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = new Vector2(x + 0.5f - n / 2f, y + 0.5f - n / 2f).magnitude;
                    tex.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(n / 2f - 1f - d)));
                }
            tex.Apply();
            return Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
        }

        // ---------------------------------------------------------------- The HUD stays while you hold the tablet
        // The game hides the cash block and the carry slots while you sit at the computer; hiding and showing them again was a small jolt.
        // With the tablet that one question ("at the computer?") is answered no for exactly those two, so they simply stay (under the tablet).
        private static bool TabletUp { get { return frame != null && frame.Value && (flights.Count > 0 || Time.unscaledTime <= jumpUntil); } }
        private static readonly MethodInfo AtComputer = AccessTools.PropertyGetter(typeof(PlayerController), "InTerminalMode");
        private static bool HudAtComputer(PlayerController p) { return p.InTerminalMode && !TabletUp; }

        // only the first question in the method: the cash block (StoreCareerHud.Update), the carry slots (UpdateCarryHotbar)
        private static IEnumerable<CodeInstruction> FirstAtComputer(IEnumerable<CodeInstruction> code)
        {
            bool done = false;
            MethodInfo mine = AccessTools.Method(typeof(Plugin), nameof(HudAtComputer));
            foreach (CodeInstruction c in code)
            {
                if (!done && AtComputer != null && c.Calls(AtComputer)) { c.opcode = System.Reflection.Emit.OpCodes.Call; c.operand = mine; done = true; }
                yield return c;
            }
        }

        private static void AfterEndUse(ShopTerminalScreen __instance)
        {
            HideCase();
            if (!flights.TryGetValue(__instance, out float was)) return;
            flights.Remove(__instance);
            try { Flight(__instance) = was; } catch (Exception) { }
        }

        private static bool Typing()
        {
            GameObject g = UnityEngine.EventSystems.EventSystem.current != null ? UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject : null;
            return g != null && (g.GetComponent<TMPro.TMP_InputField>() != null || g.GetComponent<UnityEngine.UI.InputField>() != null);
        }

        private static bool Writes(Key k) { return !(k == Key.None || k == Key.Tab || k == Key.Escape || (k >= Key.F1 && k <= Key.F12)); }

        private static bool Pressed(ConfigEntry<Key> k)
        {
            return Keyboard.current != null && k.Value != Key.None && Keyboard.current[k.Value].wasPressedThisFrame;
        }

        // Controller: beide Sticks gedrueckt (L3 + R3), ausgeloest im Moment, in dem der zweite dazukommt
        private static bool PadCombo()
        {
            Gamepad g = Gamepad.current;
            if (g == null || padCombo == null || !padCombo.Value) return false;
            return g.leftStickButton.isPressed && g.rightStickButton.isPressed && (g.leftStickButton.wasPressedThisFrame || g.rightStickButton.wasPressedThisFrame);
        }

        // The game's price window (it opens when you click a price complaint mail) lies on the HUD, under the tablet's picture:
        // with the tablet up it was there but unseen, with the cursor in its price field, and showed only for a moment while the tablet went down.
        // While the tablet is up it gets its own drawing order above the tablet.
        private static readonly AccessTools.FieldRef<PricePanel, GameObject> PriceModal = AccessTools.FieldRefAccess<PricePanel, GameObject>("modal");
        private static Canvas priceCanvas;

        private static void PriceOnTop()
        {
            bool want = screenHolder != null && PricePanel.ModalOpen;
            if (want == (priceCanvas != null && priceCanvas.overrideSorting)) return;
            if (want && priceCanvas == null)
            {
                PricePanel pp = UnityEngine.Object.FindObjectOfType<PricePanel>(true);
                GameObject m = pp != null ? PriceModal(pp) : null;
                if (m == null) return;
                priceCanvas = m.GetComponent<Canvas>() ?? m.AddComponent<Canvas>();
                if (m.GetComponent<UnityEngine.UI.GraphicRaycaster>() == null) m.AddComponent<UnityEngine.UI.GraphicRaycaster>();
            }
            if (priceCanvas == null) return;
            priceCanvas.overrideSorting = want;
            if (want) priceCanvas.sortingOrder = 32710;   // the tablet's picture is drawn at 32700
        }

        private void Update()
        {
            try { Animate(); } catch (Exception e) { animIn = animOut = false; L.LogWarning("Tablet lift: " + e.Message); }
            try { PriceOnTop(); } catch (Exception e) { L.LogWarning("Price window over the tablet: " + e.Message); }
            try
            {
                StoreCareer c = StoreCareer.Instance;
                PlayerController p = c != null && c.Initialized ? c.LocalPlayer : null;
                if (p == null) { wanted = ""; return; }
                Later(p);
                // While typing only keys that write nothing count (Tab, F keys): a click on a price complaint mail puts the cursor
                // into the price field, and Tab must still put the tablet away (the game then closes the price window itself)
                bool typing = Typing();
                if (Pressed(mods) && !(typing && Writes(mods.Value))) { Settings(p); return; }
                bool one = (Pressed(open) && !(typing && Writes(open.Value))) || PadCombo(), two = Pressed(direct) && !(typing && Writes(direct.Value));
                if (!one && !two) return;
                if (p.InTerminalMode)
                {
                    // The same key closes it again. While typing in the computer nothing happens, see above.
                    ShopTerminal used = ShopTerminal.UsedByPlayer(p.Runner.LocalPlayer);
                    if (used != null && used.GetComponent<CustomerPcMonitor>() == null)
                    {
                        // an open price window goes with it at once, it does not stay in the air while the tablet goes down
                        if (!two && PricePanel.ModalOpen) { PricePanel pp = UnityEngine.Object.FindObjectOfType<PricePanel>(true); if (pp != null) pp.Close(); }
                        if (two) Show(app.Value); else if (!PutAway(used)) used.RequestLeave();
                    }
                    return;
                }
                if (SettingsPanel.IsOpen || PricePanel.ModalOpen || p.UiCaptured || p.InBenchMode || p.InCardEntry) return;
                Open(p, two ? app.Value : "");
            }
            catch (Exception e) { L.LogWarning("Tablet: " + e.Message); }
        }

        private void Open(PlayerController p, string then)
        {
            ShopTerminal pick = null;
            bool good = false;
            string why = "";
            foreach (ShopTerminal t in ShopTerminal.All())
            {
                if (t == null || !t.IsReady || t.GetComponent<CustomerPcMonitor>() != null) continue;
                if (t.ValidateUse(p.Runner.LocalPlayer, out string reason))
                {
                    // A second desk without a working PC on it only shows "No signal": the desk whose computer runs comes first
                    bool works = Works(t);
                    if (pick == null || (works && !good)) { pick = t; good = works; }
                    if (good) break;
                    continue;
                }
                if (why.Length == 0 && !string.IsNullOrEmpty(reason)) why = reason;
            }
            if (pick == null)
            {
                Say(why.Length > 0 ? Translate(why) : T("Hier gibt es noch keinen Laden-PC.", "There is no shop computer here yet."));
                return;
            }
            jumpUntil = Time.unscaledTime + 2f;
            wanted = then; wantedUntil = Time.unscaledTime + 4f; wantedAt = 0f;
            pick.RequestUse();
        }

        private static bool Works(ShopTerminal t)
        {
            try
            {
                if (!ShopPcRules.Required(ShopPcRules.Ledger)) return true;
                var pc = ShopPcRules.ForDesk(t.TerminalId == 2 ? 2 : 1);
                return ShopPcRules.AtDesk(pc) && ShopPcRules.WouldStart(pc);
            }
            catch (Exception) { return true; }
        }

        // The app is opened a moment after the screen is up
        private void Later(PlayerController p)
        {
            if (wanted.Length == 0) return;
            if (Time.unscaledTime > wantedUntil) { wanted = ""; return; }
            if (!p.InTerminalMode) return;
            if (wantedAt == 0f) { wantedAt = Time.unscaledTime + 0.35f; return; }
            if (Time.unscaledTime < wantedAt) return;
            string name = wanted;
            wanted = "";
            Show(name);
        }

        private static void Show(string name)
        {
            foreach (CommerceWorkspace w in UnityEngine.Object.FindObjectsByType<CommerceWorkspace>(FindObjectsSortMode.None))
            {
                if (w == null || !w.isActiveAndEnabled) continue;
                try { w.OpenApp(name); return; }
                catch (Exception e) { L.LogInfo("App " + name + ": " + e.Message); }
            }
        }

        private static void Settings(PlayerController p)
        {
            if (SettingsPanel.IsOpen || p.InTerminalMode || p.InBenchMode || p.InCardEntry || PricePanel.ModalOpen || SettingsAt == null) return;
            SettingsAt.Invoke(null, new object[] { "tikizmods", null });
        }

        private static string Translate(string why)
        {
            try { return why.IndexOf(' ') < 0 ? StoreText.Resolve(why) : PcStore.Localization.Loc.TranslateSource(why); }
            catch (Exception) { return why; }
        }

        private static void Say(string text)
        {
            try { if (StoreCareerHud.Instance != null && HudAnnounce != null) HudAnnounce.Invoke(StoreCareerHud.Instance, new object[] { "Tablet", text, new Color(0.55f, 0.75f, 0.95f) }); }
            catch (Exception) { }
        }
    }
}
