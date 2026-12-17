using System;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;

namespace Tikiz.BranchManager
{
    // What she does at the computer is on its monitor: the mail, the shops, the listings. The work itself still goes through the requests of the game.
    // A computer somebody sits at is left alone.
    public sealed partial class Plugin
    {
        private string officeApp = "", screenApp = "";
        private int officeId, screenId;
        private float screenNext;
        private bool screenBroken;

        // Called with what is due next, so the monitor shows it while she is at it
        private void Due(string text, string app, int id)
        {
            if (officeNow != null) return;
            officeNow = text; officeApp = app; officeId = id;
        }

        private void Monitor()
        {
            bool at = Ready && hired && shift && body != null && atDesk && task.Count == 0 && Career.Clock.Phase != ShopPhase.DailyReport && !(onlyOpen.Value && Career.Clock.Phase != ShopPhase.Open);
            if (!at) { if (screenApp.Length > 0) ShowOffice("", 0); return; }
            if (Time.unscaledTime < screenNext) return;
            screenNext = Time.unscaledTime + 1.5f;
            office.Clear(); officeNow = null; officeApp = ""; officeId = 0;
            Shop.CopyRepairs(seen);
            Office(Shop);
            office.Clear();
            ShowOffice(officeApp, officeId);
        }

        private void ShowOffice(string app, int id)
        {
            if (screenBroken || (app == screenApp && id == screenId)) return;
            try
            {
                ShopTerminal t = myDesk != null && myDesk.IsReady ? myDesk : Desk();
                ShopTerminal os = t != null ? t.OsTerminal : null;
                CommerceWorkspace w = os != null ? os.GetComponentInChildren<CommerceWorkspace>(true) : null;
                if (w == null) { screenApp = app; screenId = id; return; }
                foreach (ShopTerminal x in ShopTerminal.All()) if (x != null && x.IsInUse && x.OsTerminal == os) return;
                if (w.Sitting || w.Covered) return;
                screenApp = app; screenId = id;
                if (app.Length == 0) w.Desktop();
                else
                {
                    w.OpenApp(app);
                    if (app == "Mail" && id != 0)
                    {
                        RepairMailApp mail = w.AppComponent<RepairMailApp>(app);
                        if (mail != null) mail.Select(id);
                    }
                    if (app == TradeyardApp.AppName)
                    {
                        TradeyardApp yard = w.AppComponent<TradeyardApp>(app);
                        if (yard != null) { if (yard.Tab != 0) yard.ShowTab(0); if (id != 0) yard.Select(id); }
                    }
                }
                CommerceWorkspace.ContentChanged(w.transform);
            }
            catch (Exception e) { screenBroken = true; L.LogWarning("Monitor in the office: " + e.Message); }
        }
    }
}
