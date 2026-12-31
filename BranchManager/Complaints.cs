using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using PcStore.Parts;
using PcStore.Shop;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // Price complaints: the game writes a mail when customers leave a product because of its price.
    // Ask: she reports it and the shop computer shows a note with two buttons (lower to the market price, or leave it).
    // Auto: she lowers the price to the market price herself. Either way the mail is deleted afterwards.
    public sealed partial class Plugin
    {
        private ConfigEntry<string> complaints;
        // two lists: the mails of one product are cleared while she still goes through all of them
        private readonly List<ShopGoals.PriceComplaint> complaintList = new List<ShopGoals.PriceComplaint>(), clearing = new List<ShopGoals.PriceComplaint>();
        // Products waiting for your decision, in the order she found them
        private readonly List<int> askParts = new List<int>();
        // "Leave it": the price at that time. A new complaint at the same price is cleared without asking again.
        private readonly Dictionary<int, int> leftAt = new Dictionary<int, int>();

        private void InitComplaints()
        {
            complaints = Choice("Prices", "Complaints", "ask", "Preisbeschwerden", "Price complaints", List("ask", "auto", "off"), group: "9|Preise im Laden|Shop prices",
                help: "Das Spiel schickt eine E-Mail, wenn Kunden etwas wegen des Preises liegen lassen. Fragen: Die Filialleitung meldet es, am Laden-PC entscheidest du mit einem Klick, ob der Preis auf den Marktpreis sinkt. Selbst anpassen: Sie senkt ihn selbst. Danach löscht sie die E-Mail.|The game sends a mail when customers leave a product because of its price. Ask: the branch manager reports it, and at the shop computer you decide with one click whether the price goes down to the market price. Adjust by herself: she lowers it herself. Afterwards she deletes the mail.",
                names: "ask=Fragen/Ask;auto=Selbst anpassen/Adjust by herself;off=Aus/Off");
        }

        private static ShopGoals Goals { get { StoreCareer c = Career; return c != null ? c.Goals : null; } }

        private static int MarketCents(PartDefinition p) { return p != null ? p.basePrice : 0; }

        private static string Product(PartDefinition p) { return p != null ? CommerceText.Product(p) : "?"; }

        // At the computer: every complaint she has not dealt with yet
        private bool DoComplaints()
        {
            if (complaints.Value == "off") return false;
            ShopGoals g = Goals;
            if (g == null || !g.IsReady) return false;
            g.CopyComplaints(complaintList);
            bool did = false;
            var seen = new HashSet<int>();
            foreach (ShopGoals.PriceComplaint c in complaintList)
            {
                if (c.Count <= 0 || c.Deleted || !seen.Add(c.PartId)) continue;
                PartDefinition p = Shop.Parts.GetOrNull(c.PartId);
                if (p == null) continue;
                int now = Shop.SellPriceCents(p), market = MarketCents(p);
                // Already at or below the market price, or you said leave it at this very price: nothing to decide
                if (now <= 0 || market <= 0 || now <= market || (leftAt.TryGetValue(c.PartId, out int kept) && kept == now))
                {
                    if (!askParts.Contains(c.PartId)) { ClearComplaints(c.PartId); L.LogInfo("Price complaint cleared: " + Product(p) + " " + Money(now)); did = true; }
                    continue;
                }
                if (complaints.Value == "auto") { Lower(c.PartId); did = true; continue; }
                if (askParts.Contains(c.PartId)) continue;
                askParts.Add(c.PartId);
                Did(T("Preisbeschwerde: ", "Price complaint: ") + Product(p) + T(" war Kunden zu teuer (", " was too dear for customers (") + Money(now) + T(", Markt ", ", market ") + Money(market) + T("). Entscheide am Laden-PC.", "). Decide at the shop computer."));
                did = true;
            }
            return did;
        }

        private void ClearComplaints(int part)
        {
            ShopGoals g = Goals;
            if (g == null) return;
            g.CopyComplaints(clearing);
            foreach (ShopGoals.PriceComplaint c in clearing)
                if (c.PartId == part && !c.Deleted) { g.RequestComplaintRead(c.Day, c.PartId); g.RequestComplaintDelete(c.Day, c.PartId); }
        }

        private void Lower(int part)
        {
            askParts.Remove(part);
            PartDefinition p = Shop.Parts.GetOrNull(part);
            int before = p != null ? Shop.SellPriceCents(p) : 0, market = MarketCents(p);
            if (p != null && market > 0 && Shop.ValidateSetPrice(part, market, out _))
            {
                Shop.RequestSetPrice(part, market);
                Did(T("Preis gesenkt: ", "Price lowered: ") + Product(p) + T(" von ", " from ") + Money(before) + T(" auf ", " to ") + Money(market));
            }
            ClearComplaints(part);
        }

        private void Leave(int part)
        {
            askParts.Remove(part);
            PartDefinition p = Shop.Parts.GetOrNull(part);
            if (p != null) { leftAt[part] = Shop.SellPriceCents(p); Did(T("Preis bleibt: ", "Price stays: ") + Product(p) + " " + Money(Shop.SellPriceCents(p))); }
            ClearComplaints(part);
        }

        // ---------------------------------------------------------------- Note on the shop computer
        private CommerceWorkspace workspace;
        private RectTransform note;
        private TMP_Text noteText;
        private Button noteLower, noteLeave;
        private int noteFor;
        private float noteNext, workspaceFind, mailFind;
        private RepairMailApp mailApp;
        private bool noteDark;

        private void Note()
        {
            if (Time.unscaledTime < noteNext) return;
            noteNext = Time.unscaledTime + 0.3f;
            bool want = complaints.Value == "ask" && askParts.Count > 0 && Ready;
            if (want && (workspace == null) && Time.unscaledTime >= workspaceFind) { workspaceFind = Time.unscaledTime + 3f; workspace = UnityEngine.Object.FindObjectOfType<CommerceWorkspace>(); }
            // While the mail app is open the note would lie over the mail's own "Set price" button: the mail shows the complaint itself then
            if (want && mailApp == null && Time.unscaledTime >= mailFind)
            {
                mailFind = Time.unscaledTime + 5f;
                foreach (RepairMailApp m in Resources.FindObjectsOfTypeAll<RepairMailApp>()) if (m != null && m.gameObject.scene.IsValid()) { mailApp = m; break; }
            }
            bool mailOpen = mailApp != null && mailApp.gameObject.activeInHierarchy;
            if (!want || workspace == null || !workspace.Sitting || mailOpen) { if (note != null) note.gameObject.SetActive(false); return; }
            int part = askParts[0];
            PartDefinition p = Shop.Parts.GetOrNull(part);
            if (p == null) { askParts.RemoveAt(0); return; }
            Transform host = NoteHost();
            if (note == null || note.parent != host || noteDark != ShopPage.Dark) BuildNote(host);
            note.gameObject.SetActive(true);
            note.SetAsLastSibling();
            int now = Shop.SellPriceCents(p), market = MarketCents(p);
            noteFor = part;
            string more = askParts.Count > 1 ? T(" (noch ", " (") + (askParts.Count - 1) + T(" weitere)", " more)") : "";
            noteText.text = T("Filialleitung: ", "Branch manager: ") + Product(p) + T(" war Kunden zu teuer. Dein Preis ", " was too dear for customers. Your price ") + Money(now) + T(", Marktpreis ", ", market price ") + Money(market) + "." + more;
            TMP_Text a = noteLower.GetComponentInChildren<TMP_Text>(true);
            if (a != null) a.text = T("Auf ", "Lower to ") + Money(market) + T(" senken", "");
        }

        // The computer's canvas, or with Tikiz Tablet the frame inside it that holds the whole screen: the tablet draws only what is in that frame,
        // anything beside it lay under the tablet's case and only showed for a moment while the tablet was put away
        private Transform NoteHost()
        {
            Transform held = workspace.transform.Find("Tikiz tablet screen");
            return held != null ? held : workspace.transform;
        }

        private void BuildNote(Transform host)
        {
            if (note != null) Destroy(note.gameObject);
            noteDark = ShopPage.Dark;
            note = CommerceWorkspace.Rect("Tikiz price complaint", host);
            note.anchorMin = note.anchorMax = new Vector2(0.5f, 0f); note.pivot = new Vector2(0.5f, 0f);
            note.anchoredPosition = new Vector2(0f, 84f); note.sizeDelta = new Vector2(1180f, 76f);
            ShopPage.Card(note, true);
            noteText = ShopPage.OneLine(ShopPage.Label(note, "Text", "", 19, ShopPage.Text, true, TextAlignmentOptions.MidlineLeft));
            noteText.richText = false; noteText.enableAutoSizing = true; noteText.fontSizeMin = 14f; noteText.fontSizeMax = 19f;
            ShopPage.Place(noteText.rectTransform, 22f, 8f, 1180f - 22f - 470f, 60f);
            noteLower = ShopPage.Pill(note, "Lower", "", delegate { if (noteFor != 0) Lower(noteFor); noteNext = 0f; }, ShopOs.Tone.Primary, null, 18);
            ShopPage.Place((RectTransform)noteLower.transform, 1180f - 446f, 14f, 250f, 48f);
            noteLeave = ShopPage.Pill(note, "Leave", T("So lassen", "Leave it"), delegate { if (noteFor != 0) Leave(noteFor); noteNext = 0f; }, ShopOs.Tone.Quiet, null, 18);
            ShopPage.Place((RectTransform)noteLeave.transform, 1180f - 186f, 14f, 164f, 48f);
            foreach (Transform t in note.GetComponentsInChildren<Transform>(true)) t.gameObject.layer = workspace.gameObject.layer;
        }
    }
}
