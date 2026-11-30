# Tikiz Mods for PC Store Together

Four small, separate BepInEx mods for [PC Store Together](https://store.steampowered.com/app/4990940/PC_Store_Together/). Install only the ones you want. English and German, depending on the language of the game.

*[Deutsche Anleitung weiter unten](#deutsch)*

| Mod | What it does |
|---|---|
| **Tikiz Bench Autopilot** | Rebuilds the PC on your workbench from a saved build plan with one key press, installs the system, and runs the stress test |
| **Tikiz Screw Helper** | Finishes the remaining screws for you, tightens all screws, removes parts from a checklist |
| **Tikiz Quick Sell** | Two buttons in the workshop storage to sell all broken or all used parts |
| **Tikiz Skip Intro** | Skips the 9 seconds of logos before the main menu, or lets any key skip them |

Version numbers start with the game version they were made for: `1.3.0.1` is the first release for game version 1.3.0 (Steam build 27037810).

## Tikiz Bench Autopilot
- Adds a tile **[3] Rebuild** to the bar at the bottom of the workbench. One press starts it, another press stops it, the next one continues.
- Uses the build plans you save in the game. **Shift + 3** switches to the next plan. The case always stays.
- Trade-in PCs keep their trade-in status: the new drive goes in first, then everything else is swapped. At least one part always stays fitted.
- Dirty trade-in PCs are cleaned first (can be switched off).
- Thermal paste, standoffs, screws, levers, dust and the case panel are done for you. Then the USB stick, the operating system and the stress test, all visible on the bench monitor. The PC stays on so you can see the result (can be changed in the settings).
- You can walk away, even outside the shop. Several benches can work at the same time. The PC only has to stay on its bench.
- Missing parts? The tile shows the number and the price including delivery. Press 3 to order them.
- An unfinished rebuild is recognised, even after a restart: the tile then says **Continue rebuild**.
- Customer PCs and your shop PC are never touched.

## Tikiz Screw Helper
- Take out or drive in the first screw of a part, the rest follows.
- **F7** opens a window at the workbench: tick what should come out, anything in the way is removed too.

## Settings
All keys and options are in the game's own settings menu under **Tikiz-Mods**.

## Report a problem
**Settings > Tikiz-Mods > Create report** writes a text file to `BepInEx/Tikiz-Reports`: versions, settings, log and the exact state of a PC whose rebuild stopped. Your Windows user name is removed. Nothing is sent by itself. Attach the file to a [new issue](https://github.com/tikiz-dev/tikiz-mods-pc-store-together/issues/new/choose).

## Install
1. Install [BepInEx 5 (x64, Mono)](https://github.com/BepInEx/BepInEx/releases) into the game folder and start the game once. Made and tested with 5.4.23.6.
2. If no log appears in `BepInEx/LogOutput.log`, set `HideManagerGameObject = true` in `BepInEx/config/BepInEx.cfg`.
3. Unzip the mod you want into the game folder. The DLL ends up in `BepInEx/plugins`.

To remove a mod, delete its DLL.

## Good to know
- Solo or as host only. As a guest in someone else's shop the workshop mods do nothing.
- Everything goes through the game's own rules: parts come from your storage, orders cost the normal price. Three actions that normally require you to stand next to the PC also work from further away, so does selling the removed parts.
- A game update can break the mods. Make a backup of your save first: `%USERPROFILE%\AppData\LocalLow\Sykes Games, Nightmare Studios\PC Store Simulator Together\StoreCareers`.
- Unofficial, not affiliated with the developers of the game. No game files are included.

## Build
```powershell
.\build.ps1 -Game "C:\Program Files (x86)\Steam\steamapps\common\PC Store SIm"
```
Needs the .NET SDK and BepInEx in the game folder.

---

# Deutsch

Vier kleine, getrennte BepInEx-Mods für PC Store Together. Installiere nur, was du willst. Deutsch und Englisch, je nach Sprache des Spiels.

**Tikiz Bench Autopilot**
- Neue Kachel **[3] Umbauen** unten an der Werkbank. Ein Druck startet, ein weiterer hält an, der nächste macht weiter.
- Nimmt die Vorlagen, die du im Spiel speicherst. **Umschalt + 3** wechselt die Vorlage. Das Gehäuse bleibt immer.
- Ankauf-PCs behalten ihren Status: Das neue Laufwerk kommt zuerst rein, dann wird der Rest getauscht.
- Schmutzige Ankauf-PCs reinigt er zuerst (abschaltbar).
- Wärmeleitpaste, Abstandshalter, Schrauben, Hebel, Staub und Seitenteil macht die Mod. Danach Stick, Betriebssystem und Stresstest, sichtbar auf dem Monitor. Der PC bleibt an, damit du das Ergebnis siehst (abschaltbar).
- Du kannst weggehen, auch aus dem Laden. Mehrere Werkbänke laufen gleichzeitig. Der PC muss nur auf der Werkbank bleiben.
- Fehlen Teile, zeigt die Kachel Anzahl und Preis samt Lieferung. Ein Druck auf 3 bestellt sie.
- Einen angefangenen Umbau erkennt er, auch nach einem Neustart: Dann steht auf der Kachel **Umbau fortsetzen**.
- Kunden-PCs und der Laden-PC bleiben unberührt.

**Tikiz Screw Helper**
- Die erste Schraube machst du, der Rest folgt von selbst.
- **F7** öffnet an der Werkbank ein Fenster: anhaken, was raus soll. Was im Weg ist, kommt mit raus.

**Tikiz Quick Sell**
- Zwei Knöpfe im Werkstattlager: alle defekten oder alle gebrauchten Teile verkaufen.

**Tikiz Skip Intro**
- Überspringt die 9 Sekunden Logos vor dem Hauptmenü, auf Wunsch nur per Tastendruck.

**Einstellungen:** alle Tasten und Optionen im Einstellungsmenü des Spiels unter **Tikiz-Mods**.

**Problem melden:** Einstellungen > Tikiz-Mods > Bericht erstellen. Die Textdatei liegt in `BepInEx/Tikiz-Reports`, dein Windows-Name wird entfernt, gesendet wird nichts von selbst. Häng sie an eine [neue Meldung](https://github.com/tikiz-dev/tikiz-mods-pc-store-together/issues/new/choose).

**Installation:** [BepInEx 5 (x64, Mono)](https://github.com/BepInEx/BepInEx/releases) in den Spielordner, Spiel einmal starten, dann die gewünschte Mod in den Spielordner entpacken. Erscheint kein Protokoll in `BepInEx/LogOutput.log`, in `BepInEx/config/BepInEx.cfg` den Wert `HideManagerGameObject` auf `true` setzen. Zum Entfernen die DLL löschen.

**Wichtig:** nur solo oder als Host. Spielupdates können die Mods stören, sichere vorher deinen Spielstand. Inoffiziell, ohne Verbindung zu den Entwicklern, ohne Spieldateien.
