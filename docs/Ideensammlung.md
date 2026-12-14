# Ideensammlung ai.TRI

Rückmeldungen und Vorschläge, die noch keinem Stand zugeordnet sind. Gesammelt beim Test von Version 0.1.0 (Stand 1) am
2026-12-10.

- Abschnitt A: Wünsche aus dem Test von Hand.
- Abschnitt B: Vorschläge aus einer Durchsicht aller Fenster (noch nicht bestätigt).
- Abschnitt C: Ideen aus den Konzepten, die der Autor bewusst auf später gelegt hat.

## A. Aus dem Test von Hand

### A1. Einstellungen und Info über Symbole in der Titelleiste – wie im CSS ArchiveManager

- **Knöpfe:** zwei Knöpfe rechts in der Titelleiste, links neben Minimieren/Maximieren/Schließen. Von links nach rechts:
  Zahnrad (Einstellungen, `app.settings`) und ⓘ (Info).
- **Vorbild:** `CaptionBar`/`CaptionButton` in `src/Frame.cs` des ArchiveManagers.
- **Symbole:** aus der Windows-Symbolschrift Segoe Fluent Icons, unter Windows 10 Segoe MDL2 Assets. Zahnrad U+E713, Info
  U+E946, 14 px statt der 10 px der Fensterknöpfe. Fehlt die Schrift, gelten ⚙ und ⓘ.
- **Größe und Verhalten:**
  - Knopf 42 × 32 px, 8 px Abstand zu den Fensterknöpfen.
  - Beim Überfahren 10 % abgedunkelt, gedrückt 20 %.
  - Ein Tooltip sagt, was dahinter liegt.
  - Die Knöpfe nehmen keinen Fokus und gehören nicht zur Zieh-Fläche der Titelleiste.
- **Infofenster** nach dem Vorbild von `InfoForm` (`src/Dialogs.cs`):
  - Name, Version und Untertitel.
  - Abschnitte: Zweck und Aufgabe, Funktionen, Bedienung (Tasten, Befehlspalette), Autor, Nutzungsbedingungen,
    Haftungsausschluss.
  - Schließen mit Enter und Esc.
- **Mac (später):** eigene Symbole statt der Windows-Schrift.

### A2. Rechtsklickmenü

Bisher gibt es keins. Vorschlag: zweistufig, wie Windows 11 selbst.

- **Eigenes Menü** aus den vorhandenen Befehlen. Rechts neben jedem Eintrag steht die Taste, so lernt man die Tasten nebenbei.
  - Auf einem Eintrag: Öffnen · Kopieren F5 · Verschieben F6 · Umbenennen F2 · In den Papierkorb F8 · Endgültig löschen
    Umschalt+F8 · Pfad kopieren (A6) · Neuer Ordner F7.
  - Auf der freien Fläche: Neuer Ordner, Neue Datei, Aktualisieren, Ausgeblendete Dateien, Spalten …
  - Auf dem Spaltenkopf: Spalten wählen.
  - Auf einem Tab: Schließen, Duplizieren, andere schließen.
- **„Weitere Optionen (Windows)“** als letzter Eintrag:
  - Öffnet das echte Explorer-Kontextmenü (Öffnen mit, Senden an, Einträge von 7-Zip, Dropbox, Virenscanner …).
  - Umschalt+Rechtsklick öffnet es direkt.
  - Laut Konzept gehört es zu Stand 5 und kommt nur in den Windows-Teil (`Aitri.Platform.Windows`).
- **Warum nicht nur das Explorer-Menü:**
  - Es lädt die Erweiterungen aller Programme; das ist langsam, und auf Netzlaufwerken kann es hängen.
  - Es kennt die Befehle von ai.TRI nicht (anderes Panel als Ziel, Warteschlange).
  - Auf dem Mac gibt es es nicht.
- **Worauf das Menü wirkt:**
  - Rechtsklick auf eine markierte Zeile: auf alle markierten.
  - Rechtsklick auf eine nicht markierte Zeile: nur auf diese Zeile. Der Cursor springt dorthin, die Markierung bleibt.
  - Der Kopf des Menüs nennt es („3 markierte Elemente“ bzw. den Namen).

### A3. F-Tasten wirken nicht (Fehler)

Nachgestellt mit einem Test in einer lokalen Kopie:

| Lage | Leiste zeigt | F5 / F7 | Meldung |
|---|---|---|---|
| Cursor auf „..“ (nach dem Start und nach jedem Ordnerwechsel), nichts markiert | nur F7 | F5 tut nichts, F7 wirkt | keine |
| Cursor auf einer Datei | F2 F5 F6 F7 F8 | wirken | – |
| Schreibmarke in der Befehlszeile | F2 F5 F6 F7 F8 | **beide tun nichts** | keine |

- **Befehlszeile:**
  - Ursache: `KeyRouter.IsBypassed` gilt, sobald ein Textfeld den Fokus hat, und `CommandLine.OnInputKeyDown` reicht nur die
    Einfüge-Befehle weiter.
  - Vorschlag: Tasten ohne Text aus der Befehlszeile an die Panels weitergeben, wie in Total Commander. Gemeint sind
    F-Tasten und Strg-/Alt-Kombinationen. Ausgenommen bleibt, was das Textfeld selbst braucht: Strg+C/V/X/A/Z und Strg+←/→.
- **Cursor auf „..“:** Eine F-Taste, deren Befehl gerade nicht verfügbar ist, sagt warum. Beispiel: „Kopieren: nichts
  ausgewählt – Datei mit ↑/↓ wählen oder mit Einfg markieren“.
- **F3 und F4:** F3 (Ansehen) und F4 (Bearbeiten) kommen erst mit Stand 2.
- **Hinweis für README und Prüfliste:** Auf manchen Tastaturen schicken F1–F12 Sonderfunktionen (Helligkeit, Lautstärke).
  Dann hilft die Fn-Sperre, oft Fn+Esc oder eine Taste „F Lock“.

### A4. Programmsymbol fehlt

Taskleiste, Fenster und exe zeigen das Standardsymbol. Das Logo liegt in `assets/logo`:

- `aitri.ico` als `ApplicationIcon` im csproj und als `Icon` des Fensters.
- Links in der Titelleiste vor dem Titel das kleine Zeichen (`png/aitri-symbol-16/20/24.png`), wie im ArchiveManager.
- Mac: `aitri.icns`.

### A5. F-Tasten-Leiste: alles auf einmal

Heute zeigt die Leiste nur die Belegung der gerade gedrückten Umschalttaste: ohne 5 Einträge, mit Umschalt 3, mit Strg 4,
mit Alt 3.

Vorschlag: eine Leiste mit festen Plätzen für alle Belegungen:

F2 Umbenennen · F5 Kopieren · F6 Verschieben · F7 Neuer Ordner · F8 Papierkorb · ⇧F4 Neue Datei · ⇧F8 Endgültig löschen ·
Alt+F1/F2 Laufwerk links/rechts · Strg+F3…F6 Sortieren · Strg+P Alle Befehle

- **Weglassen und zusammenfassen:** Doppelte (Umschalt+F6 = F2) und Alt+F4 (Beenden, Windows-Standard) entfallen. Die vier
  Sortier-Tasten werden ein Eintrag.
- **Nicht verfügbar:** Solche Einträge werden blass statt ausgeblendet. So verrutschen die Plätze nicht, und ein Klick sagt,
  warum nicht (A3). Das sind keine Platzhalter für spätere Funktionen.
- **Platz:** Passt die Leiste nicht in eine Zeile, bricht sie in eine zweite um.
- **Umschalttaste gehalten:** Die zugehörigen Einträge werden hervorgehoben.
- **Eigene Belegung:** Änderungen im Tastenbelegungsfenster ändern die Leiste mit.

### A6. Adresszeile wie im Explorer

Gibt es schon, aber versteckt: Strg+L macht die Pfadleiste zum Eingabefeld, und der ganze Pfad ist markiert. Strg+C kopiert
ihn; ein getippter Pfad mit Enter wechselt dorthin, mit Vervollständigung.

Es fehlt:

- Ein Klick auf die freie Fläche rechts neben den Pfadteilen öffnet das Eingabefeld mit markiertem Pfad, wie im Explorer.
- Rechtsklick auf die Pfadleiste: „Pfad kopieren“, „Pfad bearbeiten“.
- ▾ ganz rechts: die zuletzt besuchten Ordner (der Verlauf des Schnellsprungs), wie die Liste im Explorer.
- Befehl „Pfad kopieren“ (Strg+Umschalt+C wie im Explorer von Windows 11):
  - Kopiert die vollständigen Pfade der markierten Elemente, sonst der Cursorzeile, sonst des Ordners.
  - Auch in der Palette und im Rechtsklickmenü.

## B. Aus der Durchsicht aller Fenster

🔴 wichtig · 🟡 mittel · 🟢 klein

B1–B3 sind in Stand 2.1 (0.2.1) umgesetzt. **B4–B10 (am 2026-12-11 bestätigt, alle Teilpunkte) sind in Zwischenstand 3.1
(0.3.1) gebaut – Zweig `stand-3-1`, noch nicht veröffentlicht; Übernahme nach Stand 3, Handtest nach
[Pruefliste-Stand-3-1.md](Pruefliste-Stand-3-1.md).** Entscheidungen dazu:

- B4: alle drei Teile (Maustasten Zurück/Vor, ◀ ▶ ↑ vor der Pfadleiste, × am Tab; mittlere Maustaste schließt den Tab).
- B5: Filterzeile nur, solange ein Filter aktiv ist.
- B6: Akzentfarbe plus Häkchen als Vorgabe; Rot bleibt in den Einstellungen wählbar.
- B7: alle drei Teile.
- B8: beide Teile.
- B9: kurzer Hinweis mit passender Taste (z. B. „Dieser Ordner ist leer – F7 legt einen Ordner an“).
- B10: zuerst schrumpfen Datum und Größe, dann verschwinden Spalten; der Name wird zuletzt gekürzt.

1. 🔴 **Befehlspalette sichtbar machen:** in der Titelleiste ein Feld „Befehl suchen … Strg+P“, neben A1.
2. 🔴 **Palette mit Suchwörtern:** „löschen“ findet heute nur „Endgültig löschen“, nicht den Papierkorb. Jeder Befehl bekommt
   Suchwörter, und die harmlose Variante steht zuerst.
3. 🔴 **Dialoge nennen, was betroffen ist:**
   - Die ersten Namen anzeigen („… und 12 weitere“), keine „0 Ordner“.
   - Im Kopierdialog die Quelle zeigen (Konzept 5.4).
   - Hintergrund: Hervorgehoben ist die Cursorzeile, gelöscht werden aber die markierten Elemente.
4. 🟡 **Maus:** Zurück- und Vor-Taste der Maus, ◀ ▶ ↑ vor der Pfadleiste, × am Tab.
5. 🟡 **Aktiven Filter deutlich zeigen:** eine Zeile über der Liste, etwa „pro · 2 von 11 sichtbar ×“.
6. 🟡 **Markierung nicht in Rot:** Rot heißt sonst Fehler oder Gefahr. Besser Akzentfarbe plus Häkchen; Rot bleibt als Option.
7. 🟢 **Knöpfe:**
   - Der Hauptknopf in der Akzentfarbe, gefährliche Knöpfe in Rot.
   - Im Kopierdialog „Kopieren“ und „Sofort starten“ statt „In Warteschlange“ und „Sofort parallel“.
   - Zugriffstasten einheitlich unterstrichen.
8. 🟢 **Einstellungen als Zentrale:**
   - Knöpfe zu Tastenbelegung, Spalten und Favoriten.
   - Favoriten als Überlagerung wie die übrigen Dialoge, mit Hinweis bei leerer Liste.
9. 🟢 **Leere Zustände erklären:** leerer Ordner, erster Schnellsprung, Statuszeile „leer“.
10. 🟢 **Schmales Fenster:** Der Name hat Vorrang, das Datum wird kürzer.

Bewährt und so lassen:

- Konfliktdialog.
- Umbenennen in der Liste.
- „Abbrechen“ als Standard beim endgültigen Löschen.
- Befehlspalette mit Tasten und zuletzt benutzten Befehlen.
- Helles und dunkles Thema.

## C. Für später

### C1. Belegdaten über MCP ändern (zurückgestellt am 2026-12-13)

Im Konzept für Stand 5 hat der Autor für den MCP-Server Ausbaustufe B gewählt: KI-Programme wie Claude Desktop lesen
Dateien und Belegdaten, ändern dürfen sie nur Dateien, und das nur über einen bestätigten Plan. Ausbaustufe C kommt später:

- **Belegdaten ändern, ebenfalls nur über Plan und Bestätigung:** Beleg als bezahlt markieren, Felder korrigieren, Aufgaben
  anlegen, erledigen oder mit einer Notiz versehen. Beispiel: „Leg mir eine Aufgabe an: Kfz-Versicherung vergleichen bis 30.11.“
- **Bestandsauswertung über das KI-Programm:** Claude Desktop liest alte Belege über ai.TRI und schlägt ihre Daten zur
  Übernahme vor, statt dass ai.TRI selbst eine bezahlte API anfragt. Die Ergebnisse landen in derselben Prüfliste wie bei
  „Bestand auswerten“ (Stufe D) und werden erst nach Übernahme gespeichert.
- Es gelten dieselben Regeln wie für Dateien: nur freigegebene Mandanten, alles im Verlauf, jede Änderung rückgängig machbar.

### C2. Aufteilung in Apps oder Module (offen, mit dem Autor gemeinsam zu entwickeln; aufgenommen am 2026-12-13)

Festgelegt ist: Der CSS ArchiveManager geht in ai.TRI DM auf (Konzept Abschnitt 6: Stand 6 „Prüfen“, Stand 7 „Sichern“,
danach Ablösung des WinForms-ArchiveManagers). Offen ist, wie das gemeinsame Programm später geschnitten wird:

- **Mehrere Apps unter einer Oberfläche:** eigene Programme je Funktionsbereich (z. B. Dateien, Belege, Resilienz), die eine
  gemeinsame Oberfläche startet und zusammenhält.
- **Module in einem Programm:** ein Programm, dessen Bereiche sich einzeln ein- und ausschalten oder nachinstallieren lassen.

Die Funktionsbereiche nach dem Autor (Stand 2026-12-13): Dateien, Belege, Wissen, Ziele & Aufgaben, Daten verteilen
(Spiegeln ein- oder zweiseitig, verschlüsselt oder nicht), Resilienz (Prüfen; Daten sichern mit Versionierung und
Zeitleiste auf mehrere Ziele, lokal oder in der Cloud, verschlüsselt oder nicht). Zu klären sind u. a. gemeinsame
Einstellungen, Job-Modell und Infobereich, Installation und Lizenz je Teil, und ob „Daten verteilen“ ein eigener Bereich
wird oder Teil von „Sichern“ bleibt (so im Konzept, Abschnitt 5.2a).

### C3. Datei aufspalten und zusammensetzen wie im Total Commander (aufgenommen am 2026-12-14)

- **Aufspalten:** Eine Datei wird ohne Kompression in gleich große Teile zerlegt: `name.ext.001`, `.002` … Die Teilgröße ist
  wählbar, mit Vorgaben wie Diskette, CD oder frei in KB/MB. Dazu kommt eine Prüfsummendatei `name.crc`.
- **Zusammensetzen:** Das Programm setzt die Teile in Reihenfolge zusammen und prüft dabei die Prüfsumme (CRC32) und die Größe.
  Fehlt ein Teil oder stimmt die Prüfsumme nicht, meldet es das, und es bleibt keine halbe Datei liegen.
- **Kompatibel zu Total Commander:** Teile und `.crc` sollen sich in beiden Programmen öffnen lassen. Das Format von Total
  Commander nach Vorlage prüfen. Bekannt ist eine Textdatei mit den Zeilen `filename=…`, `size=…` und `crc32=…`.
- **Einbindung:** als Befehle (Palette, Rechtsklickmenü der Datei bzw. der `.001`) und als Job in der Warteschlange mit
  Fortschritt und Abbrechen.

### C4. Explorer-Rechtsklickmenü: offene Punkte (aufgenommen am 2026-12-14)

Leitlinie des Autors: Wer vom Explorer kommt, soll möglichst wenig umlernen müssen. Diese Punkte aus dem Explorer-Menü
fehlen noch:

- **Eigene Stufe:** Symbolansichten, Liste, Kacheln und Inhalt unter „Ansicht“, mit Strg+Umschalt+1–8 und Vorschaubildern,
  wo es sinnvoll ist.
- **Zwischenablage für Dateien:** Ausschneiden, Kopieren und Einfügen (Strg+X/C/V), austauschbar mit dem Explorer.
- **ZIP:** „Alle extrahieren“ und „Komprimieren in“.
- **„Weitere Optionen anzeigen“:** das klassische Shell-Menü von Windows, mit den Einträgen anderer Programme.
- **Vorerst nicht:** Gruppieren nach, Neues Fenster, An „Start“ anheften.
