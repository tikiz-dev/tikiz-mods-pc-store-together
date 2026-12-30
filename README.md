# Tikiz Mods for PC Store Together

Seventeen small, separate BepInEx mods for [PC Store Together](https://store.steampowered.com/app/4990940/PC_Store_Together/). Install only the ones you want. English, German, Spanish and French, depending on the language of the game (any other language shows English).

*[Deutsche Anleitung weiter unten](#deutsch)*

| Mod | What it does | |
|---|---|---|
| **Tikiz Bench Autopilot** | Builds, rebuilds and repairs PCs on your workbench with one key press, down to the system install and the stress test | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/18) |
| **Tikiz Stock Manager** | A new app on the shop computer: best sellers, reorder list, price help and lost sales | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/19) |
| **Tikiz Branch Manager** | An employee to hire: accepts repair jobs, buys trade-in PCs with haggling, orders parts and stock, and always leaves your cash buffer | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/20) |
| **Tikiz Crate** | A carry crate for ten different items, next to your normal hotbar | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/21) |
| **Tikiz Auto Day** | Opens the shop in the morning, ends the day after the last customer, and changes the speed of the clock | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/22) |
| **Tikiz Screw Helper** | Finishes the remaining screws for you, tightens all screws, removes parts from a checklist | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/23) |
| **Tikiz Real Names** | Real brand and product names for 214 products, plus real socket names | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/24) |
| **Tikiz Quick Sell** | Two buttons in the workshop storage to sell all broken or all used parts. Since game 1.4.4 the game can do this itself, so the buttons are off unless you switch them on | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/25) |
| **Tikiz Rack Signs** | Your own signs above the PC storage shelves, with text and colour | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/26) |
| **Tikiz Skip Intro** | Skips the 9 seconds of logos before the main menu, or lets any key skip them | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/27) |
| **Tikiz Rack Fix** | Cartons land in the storage bay you aim at, and no manhole covers inside the grown shop | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/30) |
| **Tikiz Smart Helpers** | Rules for your stock helpers: they pack single items into cartons, take opened cartons and cartons you have moved, on foot or with the game's box trolley, and you decide how they use the storage racks | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/31) |
| **Tikiz Tablet** | The shop computer as a tablet in your hands: one key lifts it up wherever you stand, the shop stays visible around it | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/32) |
| **Tikiz Trolley Bay** | Two parking slots for the box trolleys: they light up when you push a trolley over them and it glides in when you let go | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/44) |
| **Tikiz Workshop Jobs** | More repair jobs at once, as many new jobs a day as you choose (they then arrive faster), jobs accepted automatically if you want, and customers who collect their finished PC even after closing time | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/45) |
| **Tikiz Mail-in Repairs** | Repair jobs and bought PCs by post: two pallets beside the shop door, one where PCs arrive with the delivery van and one where finished PCs leave and are paid automatically | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/46) |
| **Tikiz Price Tags** | Bigger, easier to read price tags on the sales shelves: size up to 200 % (never into the next slot), bold price, white, yellow or dark | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/54) |
| **Tikiz Storage Plan** | Product groups for every storage rack, the stock helpers follow the plan and sort cartons over | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/63) |
| **Tikiz PC X-Ray** | Look at a PC and see every part without opening it | [Nexus](https://www.nexusmods.com/pcstoretogether/mods/64) |

Version numbers start with the game version they were made for: `1.3.0.x` was made for game version 1.3.0 (Steam build 27037810). Every mod has its own number and only gets a new one when it has changed, so the mods can be at different numbers.

## Tikiz Bench Autopilot
- Adds a tile **[3]** to the bar at the bottom of the workbench. One press starts it, another press stops it, the next one continues.
- Own PCs: rebuilds them from the build plans you save in the game. **Shift + 3** switches to the next plan. The case always stays.
- Bought PCs can be refurbished instead: the autopilot cleans them, looks for the fault, replaces only what is broken, fits what is missing, renews old thermal paste, and runs system install and stress test. Parts come from your workshop storage first, used ones too if you want, and only the rest is ordered. You choose what replaces a broken part: the same model only, something of equal value, or the cheapest part that fits. **Shift + 3** switches between refurbishing and your build plans.
- Customer PCs: build from list, upgrade, fix a fault, thermal paste, cleaning and viruses. Thermal paste is only replaced if the stress test fails. Since game 1.4.4 also the software repairs: reset password, fix drivers, failed update, install updates and ransomware, normal and hard.
- When a bought PC is rebuilt from a plan it keeps its trade-in status: the new drive goes in first, then everything else is swapped. At least one part always stays fitted.
- Screws, standoffs, levers, thermal paste, dust, case panel, USB stick, operating system and stress test, all visible on the bench and its monitor.
- Takes as long as by hand by default, can be set faster.
- You can walk away, even outside the shop. Several benches can work at the same time. The PC only has to stay on its bench.
- Missing parts? The tile shows the number and the price including delivery. Press 3 to order them. For a PC you build yourself a new case of the same kind comes along if none is left in the storage (can be switched off).
- Unfinished work is recognised, even after a restart. The customer is notified when the job is done (can be switched off).
- In co-op other players than the host can use it too, at the bench they are using, as long as they stay there. Each player needs the mod. Not tested in co-op yet, feedback welcome.

## Tikiz Stock Manager
- Overview: what sells, what does not, profit per product. Reorder: what is missing on the shelves, straight into the cart. Prices: suggestions, new products can get theirs automatically. Lost sales: what customers wanted and did not find.
- Reserve: how many spare cartons of a product should stay in the storage once the shelf is full. An opened carton counts as one.
- By default the reorder page needs the game's stock planner upgrade.
- Sorting in the stock store: the game's hidden sort menu is back, with two more ways. Featured, price up or down, best margin, name, tier (cheap to high end) and brand. Works in every category.
- Sorting in the parts store: a button beside the search field sorts by licence, price up or down, name or brand.
- On the pages Reorder, Prices and Lost sales a click on a column header sorts by it: first click highest first, second click the other way round, third click back to normal.
- **B** (or the D-pad, up by default) brings the restock scanner into your hand and puts it away again, back to what you held before. If no scanner is in your hotbar, the host's key takes one out of the workshop storage and puts it back afterwards, so it only uses a slot while you hold it. L2 and R2 stay the game's hotbar scroll.
- Price complaint mails no longer open the price window every time you open one (you still change the price with the button in the mail). Optional: the scanner can be bought from store level 1 instead of 15.

## Tikiz Branch Manager
- A new employee on the Employees page: $5000 once, then $100 per day with work done. Needs no other mod.
- Parts from your own stock first (on by default): if the workshop lacks a part that lies in a carton in the storage or on a sales shelf, she takes it from there instead of ordering it.
- Business orders (from store level 8): accepts them from the mail, orders the boxes that are missing and carries them to the collections pallet outside. The van and the payment are the game's own. You can set a least profit or switch it off.
- Skills like the game's own staff: every piece of work brings experience, every level a skill point, and once a day you can buy a training course. Four skills: workbench, walking, computer, carrying. You can give the manager a name. A manager you hired before keeps the pace you know and learns on from there.
- Walks around in the shop: takes in customer PCs, carries them to the workbench, repairs them step by step, hands them over and takes the money. Customers at the desk and new jobs come first, and while a stress test runs the manager does something else. With nothing to do the manager waits beside the service desk.
- Jobs are done in the order they were accepted: the one you took on first is finished first, repair or custom build.
- Up to 24 bought PCs if you want: the game itself stops at 12 bought PCs that are not sold yet, for you as well. With this switch the limit is 24, also when you buy yourself.
- Finished customer PCs go from the bench to a storage shelf when the bench is needed, or at once if you prefer.
- Fetches delivered parcels, several parts at once in a crate or whole loads with the game's box trolley, and brings the empty cartons to the bin.
- Builds PCs from a list and custom PCs from the empty case on. A custom PC you have started with your own parts is left alone.
- Refurbishes bought PCs, or rebuilds them to your build plan if you prefer, and puts them on a sales display with a price: the price the game recommends, plus or minus a markup you choose. Parts are ordered for all waiting PCs in one order and set aside for each PC. If every display is taken, finished PCs wait on a storage shelf until a place is free.
- Builds PCs for sale from scratch if you want: orders the case and the parts of a build plan you choose, builds the PC on a free bench and puts it on sale. You set how many of them should be there at a time, and when one is sold the next is built. This comes after all other work. The log says for every build what the parts cost and what price the game recommends.
- Accepts repair jobs (every kind can be switched on or off, since game 1.4.4 also software repairs), buys PCs from the Tradeyard with a least profit you set and haggles first (up to a number of bought PCs in reserve that you choose), orders the parts your jobs still need, reorders stock, marks the mail that is dealt with as read and deletes the mail of finished jobs, and sells broken and used parts that lie in the workshop storage.
- A panel at the edge of the screen can show what is being done right now, what comes next and what has to wait. The shop computer shows the matching app while the manager works there.
- **V** lets you see through the manager's eyes. The mouse looks around, V or Esc takes you back.
- You decide what money is spent on first: a list in the settings that you sort by dragging (parts for customer jobs, parts for bought PCs, parts for PCs built for sale, buying PCs and parts, stock for the shelves). What cannot be paid yet keeps its money back from everything below it.
- Price complaints: when the game mails you that customers left a product because of its price, the manager reports it and the shop computer shows a note with two buttons, lower it to the market price or leave it. Or the manager lowers it herself, or leaves the mail alone. The mail is deleted afterwards.
- Always leaves a cash buffer, plus rent, wages and loan of the week if you want. Nothing is added to your save.

## Tikiz Crate
- **T** selects the crate, T again opens its contents. While it is selected, everything you pick up goes into it, and you can shelve straight out of it.
- Bought once in the store improvements (can be switched off). Without the mod the items simply lie on the floor after loading.

## Tikiz Auto Day
- Two ticks on the daily report: open the shop automatically, end the day automatically.
- A third switch in the settings skips the daily report: the screen goes dark for a moment, shows the revenue of the day, and the next morning begins. With all three on, the shop runs day after day without a stop.
- You can choose to stay where you are when a new day begins, instead of being put in front of the shop.
- The day ends as soon as you could end it yourself after closing time. A running autopilot or the branch manager simply goes on the next morning.
- If you want, the day waits for the workshop: it ends only once every job that can be finished today is reported ready for collection. After closing the clock stands still, so this costs no time.
- Plus and minus change the speed of the clock from 0.25x to 20x. Only the clock changes, customers, staff and walking keep their pace.

## Tikiz Screw Helper
- Take out or drive in the first screw of a part, the rest follows.
- **F7** opens a window at the workbench: tick what should come out, anything in the way is removed too.

## Tikiz Real Names
- Can be switched on and off while playing. Your own names: `BepInEx/config/tikiz.realnames.txt`. All brand names belong to their owners and are used only to name the products.

## Tikiz Rack Signs
- Look at a PC storage shelf and press **O**: type a text, choose one of twelve colours.
- The same window tells the branch manager what the shelf is for: bought, rebuilt, newly built, new jobs, finished jobs, waits for parts, only for me. Several purposes can be ticked for one shelf.
- Sales displays for PCs get a sign too: your text replaces the display's own header at the top, so it hides no PC. You choose which PCs the branch manager sells there: bought (refurbished) ones, newly built ones, or both. So new and refurbished PCs stay apart.

## Tikiz Rack Fix
- Two fixes for the storage racks that hold cartons, each with its own switch.
- Picking up a rack with every bay full is part of the game since version 1.6.0 (aim at a label and hold **E**), so this mod no longer does it.
- Aim at the board of a bay and the carton lands in that bay, not in the one below.

## Tikiz Smart Helpers
- Rules for the stock helpers of the game, each with its own switch. Host only.
- They collect single items from the floor: onto the sales shelf if it needs them, otherwise into a carton of the same product on a storage rack.
- Instead of carrying single items by hand they pack all items of the same product lying around into a new carton, which costs what an empty carton costs in the shop ($2), and put it away like a delivery.
- Spare parts are left alone: a single item the workshop is waiting for (for an open repair, or for a PC the branch manager works on) stays where it lies.
- Part-full cartons first: for refilling the helpers take the part-full carton from the storage rack before a full delivery carton, and part-full cartons of the same product are put together into the oldest one. So there is at most one part-full carton of each product.
- Box trolley: since game 1.6.0 the helpers push it themselves once they have learned the skill for it, so the trolley tours of this mod are gone. On the game's tours the helpers now also load cartons you have moved.
- They take opened cartons from the floor and put away cartons you have carried yourself.
- If you want: only into bays that already carry the label of the product, also products that have no place yet, and empty bays lose their label.

## Tikiz Tablet
- **Tab** opens the shop computer wherever you stand, without walking to the desk. Tab again or Esc closes it, and you stand where you were.
- **M** opens it straight on one app, the employees page by default. **F8** opens the settings of the Tikiz mods directly.
- It comes up as a tablet: tilted from below into your hands, in a case with bezel and camera, a little smaller than the screen so the shop stays visible around it. Put away it tilts down out of view. The size can be set, the case switched off.
- It is the computer of the game itself. As there you need free hands. All keys can be changed.
- With a controller, **L3 + R3** (both sticks pressed) opens and closes it.

## Tikiz Trolley Bay
- Two parking slots for the box trolleys, drawn with the white parking lines of the game.
- Push a trolley so it touches a free slot and the outline lights up green. Let go and it glides straight in.
- When a save is loaded both trolleys start in their slots. **F7** sets the bay where you stand and look (per save). Without your own choice it uses the spot beside the delivery pallet.
- A trolley that one of your stock helpers is using is left alone until the helper is done with it.

## Tikiz Workshop Jobs
- Jobs at a time: the game allows workbenches plus players, at most 8 (solo with one bench 2). Set 3 to 16. Finished PCs waiting for collection do not count. You still need a workbench.
- New jobs per day: while the shop is open the game sends an offer only every 1 to 2 minutes, about 6 a day. Set 1 to 20. With more, the offers come faster to match, spread evenly over the day. With fewer, they stop at that number.
- Accept jobs automatically (off by default): every offer in the mail is accepted at once as long as the workshop has room. Lesson jobs stay yours to accept.
- Collection after closing: customers still come for finished PCs after you close, until you end the day. While one is on the way, the day can only be ended after they have paid.

## Tikiz Mail-in Repairs
- Two pallets lie beside the shop door, each with a sign: ARRIVALS and COLLECTION. Ten PCs stand on each, side by side with the front forward.
- PCs arrive by post: when the PC of an accepted job is due, the delivery van stops by and the PC stands on the arrivals pallet. No customer brings it to the desk, the job is in your workshop right away. If the pallet is full, the next PC waits in the post.
- Finished PCs leave by post: carry a finished PC to the collection pallet, aim at it or its sign and press the interact key, as at a workbench. It is reported ready by itself, the van collects it and the job is paid. Money, reputation and goals count as with a customer who collects. A PC whose repair is not finished shows a red outline and is not accepted.
- Bought PCs arrive by post: a PC you bought from a listing comes to the arrivals pallet too, no seller carries it into the shop. Sellers who walk in with their own offer still come in person.
- All three parts are separate switches. Lesson jobs and walk-in customers stay as they are. For a custom build no PC arrives, but the finished one leaves from the collection pallet like a repair.
- The branch manager (1.4.0.6 or newer) fetches the PCs from the arrivals pallet when a bench is free, carries finished ones to the collection pallet herself and takes one back in on the way. Host only, other players without the mod do not see the pallets.

## Tikiz Price Tags
- Bigger price tags on the sales shelves: 100 % (like the game), 125, 150, 175 or 200 %, 150 % by default. A tag never grows into the next slot, at narrow slots it stays as big as it fits.
- A tag keeps its top edge and grows down into the gap under the board, so it does not cover the boxes on the shelf.
- Bold price (can be switched off) and three colours: white like the game, yellow, dark.
- Changes show right away. Works for every player who has it installed, host or not.

## Tikiz Storage Plan
- Look at a carton rack in the storage and press **L**: choose which product groups belong there.
- The stock helpers put cartons only where they belong and carry cartons from the wrong rack over, on every fourth trip and whenever there is nothing else to do.
- When the planned rack is full the carton goes into a rack without a plan, or waits (switch). A sign above the rack shows its groups. The plan of the host counts.

## Tikiz PC X-Ray
- Look at any PC in the shop and a small card shows the case, every part and the free slots, without taking it apart. Broken parts are not marked.
- Your own PCs get one more line: ready for sale, or what is still left to do.
- The card can appear all the time or only while a key is held, on the left or on the right, with or without the specifications.

## Settings
All keys and options are in the game's own settings menu under **Tikiz-Mods**: the mods on the left, the options of one of them on the right, with a short explanation each. Every mod has its own on/off switch there.

## Report a problem
**Settings > Tikiz-Mods > Report a problem**. Step 1: tick the mods it is about, then **Next**. Step 2: bug or suggestion, a title and what happened (your user name is optional, for example your Nexus name so we can answer you there), then **Send**. The report goes to tikiz.dev together with the log, and you get a short code. No account needed. What is sent and for how long: [tikiz.dev/berichte](https://tikiz.dev/berichte). The report contains versions, settings, log and the exact state of a PC whose rebuild stopped. Your Windows user name is removed. Nothing is sent without your click. You can also open a [new issue](https://github.com/tikiz-dev/tikiz-mods-pc-store-together/issues/new/choose) yourself.

## Install
1. Install [BepInEx 5 (x64, Mono)](https://github.com/BepInEx/BepInEx/releases) into the game folder and start the game once. Made and tested with 5.4.23.6.
2. If no log appears in `BepInEx/LogOutput.log`, set `HideManagerGameObject = true` in `BepInEx/config/BepInEx.cfg`.
3. Unzip the mod you want into the game folder. The DLL ends up in `BepInEx/plugins`.

To remove a mod, delete its DLL.

## Good to know
- Solo or as host only. As a guest in someone else's shop most of the mods do nothing.
- Everything goes through the game's own rules: parts come from your storage, orders cost the normal price. Some actions that normally require you to stand next to the PC also work from further away.
- A game update can break the mods. Make a backup of your save first: `%USERPROFILE%\AppData\LocalLow\Sykes Games, Nightmare Studios\PC Store Simulator Together\StoreCareers`.
- The code and the texts were written with the help of an AI.
- Unofficial, not affiliated with the developers of the game. No game files are included.

## Build
```powershell
.\build.ps1 -Game "C:\Program Files (x86)\Steam\steamapps\common\PC Store SIm"
```
Needs the .NET SDK and BepInEx in the game folder.

---

# Deutsch

Sechzehn kleine, getrennte BepInEx-Mods für PC Store Together. Installiere nur, was du willst. Deutsch, Englisch und Spanisch, je nach Sprache des Spiels (jede andere Sprache zeigt Englisch).

- **Tikiz Bench Autopilot:** Kachel **[3]** an der Werkbank. Baut eigene PCs nach deinen Vorlagen um (**Umschalt + 3** wechselt die Vorlage), bereitet angekaufte PCs auf (nur Defektes und Fehlendes ersetzen, Teile zuerst aus dem Lager) und erledigt Kundenaufträge: PC nach Liste, Aufrüsten, Fehler beheben, Wärmeleitpaste, Reinigen, Viren und seit Spielversion 1.4.4 auch die Software-Reparaturen (Passwort, Treiber, Updates, Ransomware). Alles sichtbar, bis zu System und Stresstest, auf Wunsch so lange wie von Hand. Fehlende Teile bestellt ein Druck auf 3. Du kannst weggehen, mehrere Werkbänke laufen gleichzeitig.
- **Tikiz Stock Manager:** neue App am Laden-PC mit Verkaufsschlagern, Nachbestellen, Preisen und verlorenen Verkäufen. Im Großhandel sortierst du nach Empfehlung, Preis, Marge, Name, Stufe oder Marke, im Teileshop nach Lizenz, Preis, Name oder Marke, und auf den eigenen Seiten per Klick auf die Spaltenköpfe. **B** (oder das Steuerkreuz) holt den Nachfüll-Scanner in die Hand und steckt ihn wieder weg, zurück zu dem, was du vorher gehalten hast. Liegt keiner in der Leiste, holt der Gastgeber ihn aus dem Werkstattlager und legt ihn danach zurück. Preisbeschwerde-Mails öffnen nicht mehr jedes Mal das Preisfenster. Auf Wunsch gibt es den Scanner schon ab Stufe 1.
- **Tikiz Branch Manager:** eine Filialleitung zum Einstellen. Nimmt Aufträge an, kauft PCs an und handelt dabei, bestellt Teile und Ware und lässt immer deinen Geldpuffer übrig. Fehlende Teile nimmt sie zuerst aus deinem eigenen Bestand (Lager oder Verkaufsregal). Läuft selbst durch den Laden, nimmt PCs an, repariert sie an der Werkbank und gibt sie heraus. Holt Pakete mit Kiste oder Rollwagen, bereitet angekaufte PCs auf oder baut sie nach deiner Vorlage um, stellt sie mit Preis in den Verkauf und räumt das Werkstattlager auf. Erledigt Firmenbestellungen: annehmen, fehlende Kartons bestellen, auf die Abholpalette stellen. Sie lernt dazu wie das Personal des Spiels: Erfahrung, Fähigkeitspunkte, eine Schulung am Tag und auf Wunsch ein Name. Am Rand kann stehen, was gerade passiert und was als Nächstes kommt. Mit **V** siehst du mit den Augen der Filialleitung. Bei Preisbeschwerden des Spiels fragt sie am Laden-PC, ob der Preis auf den Marktpreis sinken soll, oder passt ihn selbst an, und löscht danach die E-Mail.
- **Tikiz Crate:** Tragekiste für zehn verschiedene Artikel (**T**).
- **Tikiz Auto Day:** öffnet morgens den Laden, beendet abends den Tag, sobald du ihn selbst beenden könntest, Plus und Minus ändern das Tempo der Uhr.
- **Tikiz Screw Helper:** Die erste Schraube machst du, der Rest folgt. **F7** öffnet ein Fenster zum Ausbauen per Haken.
- **Tikiz Real Names:** echte Marken- und Produktnamen für 214 Produkte, im Spiel an- und abschaltbar.
- **Tikiz Quick Sell:** zwei Knöpfe im Werkstattlager, alle defekten oder alle gebrauchten Teile verkaufen. Seit Spielversion 1.4.4 kann das Spiel das selbst (Gebraucht oder Defekt wählen, dann Alle verkaufen), deshalb sind die Knöpfe nur noch auf Wunsch an.
- **Tikiz Rack Signs:** eigene Schilder über den PC-Regalen (**O**). Im selben Fenster legst du fest, wofür die Filialleitung das Regal nutzt, auch „Neu gebaut“. Verkaufsregale für PCs bekommen ebenfalls ein Schild: angekaufte, neu gebaute oder beide.
- **Tikiz Rack Fix:** ein Karton landet in dem Fach, auf dessen Boden du zielst, und in der vergrößerten Ladenfläche liegen keine Gullydeckel mehr. Volle Regale aufnehmen kann das Spiel seit Version 1.6.0 selbst (auf ein Etikett zielen, E halten).
- **Tikiz Smart Helpers:** Regeln für die Lagerhelfer. Sie packen herumliegende Einzelteile in einen neuen Karton (kostet wie ein leerer Karton im Laden), nehmen offene Kartons mit und räumen auch Kartons ein, die du angefasst hast, zu Fuß oder mit dem Rollwagen des Spiels. Einzeln gelieferte Ersatzteile, auf die die Werkstatt wartet, lassen sie liegen. Wählbar: nur in beschriftete Fächer, neue Produkte einlagern, leere Fächer freigeben.
- **Tikiz Tablet:** der Laden-PC als Tablet. **Tab** holt ihn hoch, wo du gerade stehst, im Gehäuse und etwas kleiner, der Laden bleibt drumherum sichtbar. **M** öffnet direkt eine App (Standard: Mitarbeiter), **F8** die Einstellungen der Tikiz-Mods. Am Controller öffnen **L3 + R3** das Tablet.
- **Tikiz Trolley Bay:** zwei Parkbuchten für die Rollwagen. Berührt ein Wagen eine freie Bucht, leuchtet sie grün, lässt du los, gleitet er hinein. **F7** setzt den Platz.
- **Tikiz Workshop Jobs:** mehr Reparaturaufträge gleichzeitig (das Spiel erlaubt Werkbänke plus Spieler, höchstens 8), so viele neue Aufträge am Tag, wie du einstellst (sie kommen dann entsprechend schneller), auf Wunsch werden Aufträge automatisch angenommen, und Kunden holen fertige PCs auch nach Ladenschluss ab.
- **Tikiz Mail-in Repairs:** Reparaturaufträge und gekaufte PCs per Post. Neben der Ladentür liegen zwei Paletten mit Schild: Auf ANLIEFERUNG kommen die PCs mit dem Lieferwagen an, von ABHOLUNG gehen fertige PCs wieder raus und werden automatisch bezahlt. Abstellen wie an der Werkbank (zielen, Taste drücken), unfertige PCs werden mit rotem Umriss abgelehnt. Alles einzeln schaltbar. Die Filialleitung holt die PCs von der Palette und bringt fertige selbst hin.
- **Tikiz Price Tags:** größere Preisschilder an den Verkaufsregalen (bis 200 %, Standard 150 %, nie ins Nachbarfach), Preis fett, Farbe weiß, gelb oder dunkel.
- **Tikiz Storage Plan:** Warengruppen je Lagerregal (**L**). Die Lagerhelfer räumen nur passend ein und tragen falsch stehende Kartons um, bei jedem vierten Weg und wenn sonst nichts zu tun ist.
- **Tikiz PC X-Ray:** PC ansehen, und eine kleine Karte zeigt Gehäuse, Teile und freie Plätze, ohne ihn zu zerlegen. Bei eigenen PCs steht dabei, ob sie bereit zum Verkauf sind. Defekte Teile verrät sie nicht.
- **Tikiz Skip Intro:** überspringt die 9 Sekunden Logos vor dem Hauptmenü, auf Wunsch nur per Tastendruck.

**Einstellungen:** alle Tasten und Optionen im Einstellungsmenü des Spiels unter **Tikiz-Mods**, jede Mod mit eigenem Schalter.

**Problem melden:** Einstellungen > Tikiz-Mods > Problem melden. Schritt 1: die betroffenen Mods anhaken, **Weiter**. Schritt 2: Fehler oder Vorschlag, Titel und Beschreibung (Nutzername freiwillig, etwa dein Nexus-Name, damit wir dort antworten können), **Senden**. Der Bericht geht samt Protokoll an tikiz.dev, du bekommst einen kurzen Code. Ein Konto brauchst du nicht. Was gesendet wird: [tikiz.dev/berichte](https://tikiz.dev/berichte). Dein Windows-Name wird entfernt, ohne deinen Klick wird nichts gesendet. Du kannst auch selbst eine [neue Meldung](https://github.com/tikiz-dev/tikiz-mods-pc-store-together/issues/new/choose) anlegen.

**Installation:** [BepInEx 5 (x64, Mono)](https://github.com/BepInEx/BepInEx/releases) in den Spielordner, Spiel einmal starten, dann die gewünschte Mod in den Spielordner entpacken. Erscheint kein Protokoll in `BepInEx/LogOutput.log`, in `BepInEx/config/BepInEx.cfg` den Wert `HideManagerGameObject` auf `true` setzen. Zum Entfernen die DLL löschen.

**Wichtig:** nur solo oder als Host. Spielupdates können die Mods stören, sichere vorher deinen Spielstand. Code und Texte sind mit Hilfe einer KI entstanden. Inoffiziell, ohne Verbindung zu den Entwicklern, ohne Spieldateien.
