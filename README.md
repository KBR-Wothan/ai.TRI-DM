# ai.TRI DATAmanager

**ai.TRI DM** – ein Dateimanager mit zwei Panels im Stil der Commander-Programme, mit KI-gestützten Komfortfunktionen. Er vereint die beliebtesten Funktionen bekannter Commander-Programme mit Befehlspalette, Schnellsprung und Filter durch Lostippen, ist vollständig mit der Tastatur bedienbar und läuft ohne Installation aus einem Ordner.

Der Name geht auf Eitri zurück, den Zwergenschmied der nordischen Sage – ein Werkzeug, das Dateien bearbeitet und sicher verwahrt.

## Stand

**Zwischenstand 3.1 ist in Arbeit** (noch nicht freigegeben, die Versionsnummer bleibt vorerst 0.2.1): Bedienkomfort aus dem Test von Hand – Maus-Zurück/Vor, Filterzeile, Markierung mit Häkchen, klarere Knöpfe, erklärende leere Zustände, schmales Fenster und Schutz ungespeicherter Änderungen (Einzelheiten unten).

**Stand 2.1 (Version 0.2.1) liegt vor:** Feinschliff nach dem Test von Hand – Programmsymbol, sichtbare Befehlspalette,
F-Tasten-Leiste mit allen Belegungen, eigenes Rechtsklickmenü, Adresszeile wie im Explorer, „Pfad kopieren“ und Dialoge, die
nennen, was betroffen ist (Einzelheiten unten). Davor kam **Stand 2 (Version 0.2.0)**: Rückgängig, Mehrfach-Umbenennen, Betrachter,
Schnellansicht, externe Betrachter und Editoren sowie die KI-Grundlage mit vier KI-Funktionen. Jeder weitere
Stand ist für sich nutzbar und wird hier veröffentlicht. Geplant sind:

3. **Belegeingang:** Scans aus einem Eingangsordner prüfen, durchsuchbar machen, von der KI benennen und dem Archiv zuordnen lassen; dazu Jobs mit Zeitplan und Infobereich-Betrieb.
4. Suche, flache Ansicht, Ordnervergleich und Angleichen. **KI:** Zusammenfassen, Ordner aufräumen, Fehler erklären.
5. zip-Archive, Ordnergrößen, Prüfsummen, Terminal, Explorer-Kontextmenü („Weitere Optionen“), Eigenschaften, Feinschliff. **KI:** MCP-Server. *Ende Version 1.*
6. Bereich **„Prüfen“**: alle Funktionen des heutigen ArchiveManagers.
7. Bereich **„Sichern“**: Sicherung mit Aufträgen, Cloud-Zielen, Spiegeln und Vergleichsansicht.

Im Repository liegen in `docs/superpowers/`:

- [Konzept ai.TRI DATAmanager](docs/superpowers/specs/2026-12-09-dateimanager-design.md) – Gesamtkonzept mit den geplanten Zwischenständen
- [Konzept Belegeingang](docs/superpowers/specs/2026-12-10-belegeingang-design.md) – vom Scanner ins Archiv: Prüfung, Texterkennung, Benennung und Ablage mit KI
- [Bauplan Stand 1](docs/superpowers/plans/2026-12-09-aitri-stand-1.md)
- [Bauplan Stand 2](docs/superpowers/plans/2026-12-10-aitri-stand-2.md)

Geplant sind drei Bereiche: **Dateien** (der Commander), **Prüfen** und **Sichern**. Prüfen und Sichern übernehmen die Funktionen des bisherigen [CSS ArchiveManager](https://github.com/KBR-Wothan/CSS-ArchiveManager), der danach in ai.TRI aufgeht.

## Technik

Windows 10/11 zuerst, so gebaut, dass eine spätere macOS-Fassung einfach möglich ist: .NET 10, Avalonia, portabler Ordner ohne Installation, Deutsch und Englisch.

## Was enthalten ist

**Stand 1 (Version 0.1.0) – der Commander:** zwei Panels mit Tabs, Filter durch Lostippen, Schnellsprung zu besuchten Ordnern,
Favoriten, Befehlspalette, Befehlszeile, Kopieren/Verschieben/Löschen als Aufträge mit Warteschlange, Ziehen und Ablegen,
Einstellungen und frei belegbare Tasten. Oberfläche hell oder dunkel, Deutsch oder Englisch.

**Stand 2 (Version 0.2.0):**

- **Rückgängig** (Strg+Z) für Kopieren, Verschieben, Löschen in den Papierkorb, Umbenennen, Mehrfach-Umbenennen und neue Ordner und
  Dateien – auch nach einem Neustart, mit **Verlauf** und Fortsetzen einer nur teilweise gelungenen Rücknahme.
- **Mehrfach-Umbenennen** (Strg+M) mit Bausteinen, Zähler, Suchen/Ersetzen (auch reguläre Ausdrücke), Schreibweise, gespeicherten
  Vorlagen und einer Vorschau, die jeden Konflikt zeigt; Tauschen und Ringe von Namen gehen sicher.
- **Ansehen** (F3) im eingebauten **Betrachter** (Text, Hex, Bild – auch sehr große Dateien) oder in einem eigenen Programm je Dateityp,
  **Bearbeiten** (F4) mit einem Editor je Dateityp oder dem Programm des Systems, **Schnellansicht** (Strg+Q) im anderen Panel.
- **KI** – nur, wenn man sie einrichtet: Anbieter Anthropic (Claude), OpenAI-kompatible Dienste oder ein lokales Modell (z. B. Ollama);
  Rückfrage vor dem ersten Senden, Verbrauch und Monatslimit. Vier Funktionen: **Befehlspalette in Alltagssprache**, **Muster aus
  Sprache**, **Umbenennen nach Beispiel** und **Namen aus dem Inhalt** von Dokumenten.

**Stand 2.1 (Version 0.2.1) – Feinschliff:**

- **Titelleiste:** Programmsymbol (auch in Taskleiste, Alt+Tab und Explorer), daneben ein Feld „Befehl suchen … Strg+P“ (Klick öffnet
  die Befehlspalette) sowie rechts Knöpfe für **Einstellungen** (Zahnrad) und **Info** (ⓘ). Das Infofenster nennt Zweck, Funktionen,
  die wichtigsten Tasten, Urheber, Nutzungsbedingungen und Haftungsausschluss; Eingabe oder Esc schließt es.
- **F-Tasten-Leiste** unten zeigt alle Belegungen auf einmal (Umbenennen, Ansehen, Bearbeiten, Kopieren, Verschieben, Neuer Ordner,
  Papierkorb, Neue Datei, Endgültig löschen, Laufwerke, Sortieren, Alle Befehle) – mit den Tasten, die gerade gelten, auch nach einer
  eigenen Tastenbelegung. Nicht verfügbare Plätze sind blass; ein Klick darauf nennt den Grund. Bei gehaltener Umschalttaste werden die
  passenden Plätze hervorgehoben.
- **F-Tasten und Tastenkombinationen aus der Befehlszeile:** Auch mit der Schreibmarke in der Befehlszeile wirken F5, F7 usw.; was
  das Textfeld selbst braucht (Strg+C/V/X/A/Z, Strg+←/→, Umschalt+Pfeile, Pos1/Ende …), bleibt im Feld. Ist ein Befehl gerade nicht
  möglich (z. B. Kopieren auf „..“), nennt das Programm den Grund, statt nichts zu tun.
- **Rechtsklickmenü** aus den vorhandenen Befehlen, mit der geltenden Taste neben jedem Eintrag: auf einer Zeile, auf der freien Fläche,
  auf dem Spaltenkopf und auf einem Tab. Der Kopf des Menüs nennt den Namen bzw. „3 markierte Elemente“. Rechtsklick auf eine
  markierte Zeile wirkt auf alle Markierten, Rechtsklick auf eine nicht markierte Zeile nur auf diese eine – die Markierung bleibt.
  Öffnen, Ansehen und Bearbeiten wirken immer nur auf die Cursorzeile (die Zeile, auf die geklickt wurde), auch wenn mehrere
  markiert sind.
  **Änderung gegenüber 0.2.0:** Rechtsklick markiert nicht mehr (auch nicht beim Ziehen), sondern öffnet das Menü. Auf dem Mac öffnet
  Strg+Klick das Menü, markiert wird dort mit Cmd+Klick (wie im Finder). Per Tastatur: **Umschalt+F10** oder die **Kontextmenütaste**
  (Vorlage „Mac-tauglich“: Strg+Cmd+M). Ist der Eintrag beim Wählen nicht mehr da (die Liste hat sich inzwischen geändert), führt das Menü
  nichts aus und sagt das.
- **Pfad kopieren** (Strg+Umschalt+C; Vorlage „Mac-tauglich“: Cmd+Alt+C): legt die vollständigen Pfade der markierten Einträge, sonst
  der Cursorzeile, sonst des Ordners in die Zwischenablage, einen je Zeile. Auch in der Befehlspalette und im Rechtsklickmenü.
- **Adresszeile wie im Explorer:** Klick auf die freie Fläche rechts neben den Pfadteilen öffnet das Eingabefeld mit markiertem Pfad;
  Rechtsklick bietet „Ordnerpfad kopieren“ (der Ordner, nicht die Auswahl) und „Pfad bearbeiten“; **▾** ganz rechts (und der
  Befehl „Zuletzt besuchte Ordner“ in der Befehlspalette) listet die zuletzt besuchten Ordner.
- **Befehlspalette mit Suchwörtern:** „löschen“ findet zuerst „In den Papierkorb“, danach „Endgültig löschen“; ebenso „Optionen“
  (Einstellungen), „Tastatur“ (Tastenbelegung) u. a. Gefährliche Befehle stehen bei gleichem Treffer hinter den harmlosen.
- **Dialoge nennen, was betroffen ist:** Löschen und Kopieren zeigen die ersten Namen („… und 12 weitere“), die Zahl der Ordner und
  Dateien (nie „0 Ordner“) und beim Kopieren die Quelle.

**Zwischenstand 3.1 (in Arbeit, noch ohne Versionsnummer) – Bedienkomfort:**

- **Maus:** Zurück-/Vor-Taste der Maus (Daumentasten) gehen im Verlauf des Panels **unter dem Zeiger** zurück bzw. vor; bei offenem
  Dialog, bei der Bearbeitung der Adresszeile und mit der Schreibmarke in der Befehlszeile oder einem anderen Textfeld tun sie nichts.
  Links in der Pfadleiste stehen die Knöpfe ◀ ▶ ↑ (Zurück, Vor, übergeordneter Ordner), jeder Tab hat ein × zum Schließen (nicht beim
  letzten Tab). Alles bleibt wie bisher auch mit der Tastatur bedienbar.
- **Filterzeile:** Ein gesetzter Filter erscheint in einer Zeile über der Spaltenüberschrift – mit der Zahl der sichtbaren und aller
  Einträge („2 von 11 sichtbar“) und einem × zum Aufheben (Esc geht weiter). Die Statuszeile zeigt ihn nicht mehr.
- **Markierung:** markierte Zeilen sind in der Akzentfarbe des Systems getönt und tragen ein gezeichnetes Häkchen; die Cursorzeile bleibt
  davon unterscheidbar. In den Einstellungen lässt sich stattdessen die frühere **rote** Markierung wählen.
- **Knöpfe:** der Hauptknopf eines Dialogs hat die Akzentfarbe, Knöpfe mit Gefahr (endgültig löschen) sind rot; im Kopierdialog heißen
  die Knöpfe „Kopieren“ bzw. „Verschieben“ und „Sofort starten“, ein Satz erklärt den Unterschied. Zugriffstasten sind in jedem Dialog
  eindeutig.
- **Einstellungen:** oben die Gruppe **„Anpassen“** mit Knöpfen zu Tastenbelegung, Spalten und Favoriten (auch über die Suche in den
  Einstellungen zu finden). Die Favoriten sind ein eigener Dialog wie die übrigen.
- **Leere Zustände erklären sich:** ein leerer Ordner sagt, wie man etwas anlegt (und ob nur versteckte Dateien da sind), ein Filter
  ohne Treffer nennt den Filter, der Schnellsprung ohne Einträge verweist auf die Favoriten; die Statuszeile zeigt „leer“. Bei einem
  Lesefehler steht in der Statuszeile keine Auswahlsumme.
- **Schmales Fenster:** bis zur Mindestbreite von 640 Pixeln werden zuerst Datum und Größe kürzer, dann fallen Spalten weg (Attribute,
  Erstellt, Endung, Größe, Geändert); der Name wird zuletzt gekürzt und behält seine Endung. Die eingestellten Spaltenbreiten bleiben
  unverändert und kommen beim Verbreitern zurück.
- **Ungespeicherte Änderungen gehen nicht verloren:** In Favoriten, Mehrfach-Umbenennen (von Hand geänderte Namen oder abgewählte Zeilen)
  und Absenderliste schließt ein Klick neben den Dialog nicht, wenn es etwas zu verlieren gibt – ein Hinweis „Ungespeicherte
  Änderungen – Esc verwirft sie.“ erscheint; ohne Änderungen schließt der Klick wie bisher. Die Absenderliste (eigenes Fenster) lässt
  sich dann auch über das Schließen-Kreuz der Titelleiste nicht schließen, solange Änderungen offen sind; Esc oder „Abbrechen“ verwirft sie.


Noch **nicht** enthalten – das bringen die oben genannten Stände: unter anderem Belegeingang und Jobs (Stand 3), Suche, flache
Ansicht und Ordnervergleich (Stand 4), zip, Terminal-hier-Befehl, Verknüpfungen und Eigenschaften (Stand 5). Eingabe auf einem
Archiv öffnet es mit dem Standardprogramm.

## Voraussetzung

- Windows 10 oder 11, 64 Bit
- **.NET 10 Runtime (x64)** – die „.NET Runtime“ genügt, die „.NET Desktop Runtime“ enthält sie ebenfalls:
  <https://dotnet.microsoft.com/download/dotnet/10.0>
- Zum Bauen: .NET 10 SDK
- Für die KI (freiwillig): ein Schlüssel eines Anbieters (z. B. Anthropic) oder ein lokal laufendes Modell (z. B. Ollama)

## Start

1. `ai.TRI-<Version>-win-x64.zip` herunterladen. Wer mag, vergleicht die Prüfsumme mit der auf der Release-Seite
   (PowerShell: `Get-FileHash ai.TRI-0.2.1-win-x64.zip -Algorithm SHA256`).
2. Entpacken – an einen beliebigen Ort, auch auf einen USB-Stick. Es gibt keinen Installer und keine Einträge in der Registry.
3. `ai.TRI.exe` im Ordner `ai.TRI` starten.

**Hinweis „unbekannter Herausgeber“:** Das Programm ist nicht signiert. Windows SmartScreen meldet deshalb beim ersten Start
„Der Computer wurde durch Windows geschützt“. Mit **Weitere Informationen → Trotzdem ausführen** startet es. Wer der Datei nicht
traut, baut das Programm aus dem Quelltext selbst (siehe *Bauen*).

Entfernen: den Ordner löschen (und, falls benutzt, `%APPDATA%\ai.TRI`).

## Einstellungen (portabel)

Die Einstellungen liegen dort, wo das Programm schreiben darf:

| Fall | Ort |
|---|---|
| Programmordner beschreibbar (z. B. USB-Stick, eigener Ordner) | `<Programmordner>\Einstellungen` |
| Programmordner schreibgeschützt (z. B. unter `C:\Program Files`) | `%APPDATA%\ai.TRI` |
| Datei `portable.txt` neben `ai.TRI.exe` | immer `<Programmordner>\Einstellungen`; ist er nicht beschreibbar, werden die Einstellungen nicht gespeichert (Hinweis beim Start) |

Den Ort zeigt auch das Einstellungsfenster (Strg+,). Dateien:

| Datei | Inhalt |
|---|---|
| `settings.json` | Einstellungen (auch die Betrachter- und Editorregeln) |
| `session.json` | Fenster, Tabs und das Betrachterfenster |
| `keys.json` | eigene Tastenbelegung |
| `favorites.json`, `visits.json` | Favoriten und besuchte Ordner für den Schnellsprung |
| `undo.jsonl` | Rückgängig-Journal (die letzten Aktionen; wird ab 1.000 Einträgen auf die neuesten 200 gekürzt) |
| `rename-templates.json` | gespeicherte Vorlagen des Mehrfach-Umbenennens |
| `naming.json` | Benennung für „Namen aus dem Inhalt“: Vorlage, Hinweise, Absenderliste, höchstens gelesene Seiten (5) und Länge des Namens (120) |
| `ki.json` | KI-Anbieter (ohne Schlüssel), Zuordnung der Funktionen, Monatslimit und die Preise je Modell |
| `ki-consent.json` | gemerkte Zustimmungen („für diese Funktion nicht mehr fragen“) |
| `ki-usage-<jjjj-MM>.json` | Verbrauch je Monat: Anfragen, Tokens und geschätzte Kosten je Anbieter und Modell |
| `secrets.dat` | die Schlüssel der KI-Anbieter, mit Windows (DPAPI) für den angemeldeten Benutzer verschlüsselt |

Daneben können `*.lock`-Dateien liegen (`undo.jsonl.lock`, `ki-usage-<jjjj-MM>.json.lock`, `secrets.dat.lock`): Sperrdateien, mit
denen sich mehrere laufende Programme beim Schreiben abwechseln. Sie bleiben liegen und sind harmlos (ebenso eine nach einem Absturz
liegengebliebene `*.lock.wait`, mit der ein wartendes Programm um Vortritt bittet). Eine unlesbar gewordene
Datei wird nicht still ersetzt, sondern als Sicherung aufbewahrt (`<Name>.defekt.json`, bei `secrets.dat` und den
Verbrauchsdateien `<Name>.defekt-<Zeitstempel>`). Ausnahme `undo.jsonl`: dort werden einzelne unlesbare Zeilen übergangen (sie
bleiben stehen), alle übrigen Aktionen gelten weiter.

`secrets.dat` lässt sich nur unter demselben Windows-Benutzer auf demselben Rechner entschlüsseln: Wer den Ordner auf einen anderen
Rechner mitnimmt (USB-Stick), gibt die Schlüssel dort neu ein. Die Schlüssel stehen nie im Klartext auf der Platte, in keiner anderen
Datei und in keinem Export.

## Bedienung

- **Zwei Panels**; das aktive hat einen farbigen Rahmen, **Tab** wechselt. Jedes Panel hat eigene Tabs (Strg+T, Strg+W, Strg+Tab).
- **Eingabe** öffnet einen Ordner (eine Datei mit dem Standardprogramm), **Rücktaste** geht eine Ebene nach oben.
- **Lostippen filtert** die Liste: einfach Buchstaben tippen; Rücktaste löscht ein Zeichen, **Esc** leert den Filter.
  Alt+Buchstabe springt zum nächsten Eintrag mit diesem Anfangsbuchstaben, ohne zu filtern.
- **Markieren** mit Einfg oder Leertaste (der Cursor rückt weiter), nach Muster mit Num + / Num -, umkehren mit Num *.
  Befehle wirken auf die markierten Einträge, sonst auf den unter dem Cursor.
- **Befehlspalette Strg+P** (auch über das Feld „Befehl suchen …“ in der Titelleiste): jeden Befehl per Name oder Suchwort finden und
  ausführen; daneben steht seine Taste. Mit eingerichteter KI versteht sie auch ganze Sätze (siehe *KI*).
- **Maus-Zurück/Vor** (Daumentasten) wirken auf das Panel unter dem Zeiger; die Knöpfe ◀ ▶ ↑ in der Pfadleiste und das × am Tab sind der
  Mausweg zu Alt+←, Alt+→, Rücktaste und Strg+W. Steht die Schreibmarke in einem Textfeld (Befehlszeile, Adresszeile), bleiben die
  Maustasten ohne Wirkung.
- **Filterzeile** über den Spalten zeigt Filter und „x von y sichtbar“; × oder **Esc** hebt ihn auf.
- **Markierung:** getönte Zeile mit Häkchen (Einstellung „Markierung“: Akzentfarbe oder Rot).
- **Ungespeicherte Änderungen:** Favoriten, Mehrfach-Umbenennen und Absenderliste bleiben bei einem Klick daneben offen, wenn sich etwas
  geändert hat (Hinweis in der Meldezeile); **Esc** verwirft, ohne Änderung schließt der Klick.
- **Rechtsklick** öffnet das Menü der Zeile (auf dem Mac Strg+Klick; Cmd+Klick markiert dort); **Umschalt+F10** oder die Kontextmenütaste öffnen es für die
  Cursorzeile. Rechtsklick markiert nicht – markiert wird mit Einfg oder Leertaste. **Pfad kopieren** mit Strg+Umschalt+C.
- **F-Tasten-Leiste** unten: alle Belegungen auf einen Blick; ein Klick führt den Befehl aus oder nennt, warum er gerade nicht geht.
  *Hinweis:* Auf manchen Tastaturen (vor allem Laptops) schicken F1–F12 Sonderfunktionen wie Helligkeit oder Lautstärke. Dann hilft die
  **Fn-Sperre** (oft Fn+Esc oder eine Taste „F Lock“); die Leiste selbst funktioniert per Klick auch ohne.
- **Schnellsprung Strg+G** zu häufig und zuletzt besuchten Ordnern; **Favoriten** bearbeiten mit Strg+D, aufrufen mit
  Alt+1 … Alt+9.
- **Kopieren F5 / Verschieben F6** in das andere Panel: Ziel und Optionen im Dialog, dann mit Eingabe in die Warteschlange oder mit
  Alt+S sofort starten (parallel zu anderen). Fortschritt, Anhalten und Abbrechen in der Auftragsanzeige (Strg+J). Bei Konflikten fragt der Auftrag nach:
  Überspringen, Überschreiben, Nur wenn neuer oder Umbenennen, auf Wunsch für alle weiteren. Geschrieben wird in eine versteckte
  Teildatei, die erst am Ende ihren Namen bekommt; beim Verschieben wird die Quelle erst gelöscht, wenn die Kopie vollständig auf
  dem Ziel steht.
- **F8 / Entf** legt in den Papierkorb (mit Rückfrage, abschaltbar). **Umschalt+F8 / Umschalt+Entf** löscht endgültig – nur nach
  ausdrücklicher Bestätigung. Wo es keinen Papierkorb gibt (z. B. auf einem Netzlaufwerk), wird nachgefragt; „Nein“ bricht das ganze
  Löschen ab.
- **Ziehen und Ablegen** zwischen den Panels, auf Ordner und von/zu anderen Programmen wie dem Explorer.
- **Befehlszeile Strg+K**: Eingabe führt den Befehl im Ordner des aktiven Panels in einem neuen Terminalfenster aus;
  Strg+Eingabe übernimmt den Namen, Strg+Umschalt+Eingabe den Pfad unter dem Cursor.
- Antwortet ein Ordner nicht (z. B. ein getrenntes Netzlaufwerk), zeigt das Panel nach 3 Sekunden „Antwortet nicht“ mit
  **Weiter warten** und **Abbrechen**; der Rest des Programms bleibt bedienbar. Bricht das Lesen ab, nachdem schon Einträge zu sehen
  sind, bleiben sie stehen und die Statuszeile sagt „Unvollständig – Strg+R lädt neu“; Kopieren, Verschieben und Löschen fragen
  dann vorher nach.
- **Einstellungen Strg+,**: Gruppe „Anpassen“ (Tastenbelegung, Spalten, Favoriten), Thema (hell, dunkel, wie das System), Sprache, Schrift und Größe, kompakte Zeilen, versteckte Dateien,
  Rückfrage beim Papierkorb, Vorgaben für Kopieren und Verschieben, Programme zum Ansehen und Bearbeiten, KI. Spalten wählt der Befehl
  „Spalten wählen“.
- **Tastenbelegung** (Befehlspalette → „Tastenbelegung“): jede Taste änderbar, Vorlagen „Commander“ und „Mac-tauglich“, Export und
  Import als JSON.

### Rückgängig

- **Strg+Z** nimmt die neueste noch offene Aktion zurück, der **Rückgängig-Verlauf** (Befehlspalette → „Rückgängig-Verlauf …“) zeigt
  die letzten 100 mit Zeit, Titel, Zahl der Schritte und Herkunft; schon zurückgenommene sind grau. Vor dem Zurücknehmen kommt eine
  Rückfrage; die Rücknahme läuft dann als Auftrag in der Warteschlange.
- Aufgezeichnet werden Kopieren und Verschieben (auch per Ziehen und Ablegen), Löschen in den Papierkorb, Umbenennen (F2),
  Mehrfach-Umbenennen (ein Lauf ist eine Aktion) sowie neue Ordner und Dateien. **Nicht** zurücknehmen lassen sich endgültiges Löschen
  und überschriebene Dateien (der Titel der Aktion sagt dann „Überschreiben lässt sich nicht rückgängig machen“).
- Zurückgenommen wird so: Kopien und neue Einträge wandern in den Papierkorb, Verschobenes und Umbenanntes zurück an den alten Ort,
  Gelöschtes kommt aus dem Papierkorb zurück.
- Das Journal bleibt über einen **Neustart** erhalten. Hat sich seit der Aktion etwas geändert – eine Datei bearbeitet, umbenannt oder
  gelöscht, der alte Ort inzwischen belegt, das Element nicht mehr im Papierkorb, kein Papierkorb vorhanden –, nimmt ai.TRI **nichts**
  zurück und nennt jeden Grund.
- Bei einem kopierten, neu angelegten oder verschobenen **Ordner** merkt sich ai.TRI auch seinen Inhalt (Zahl der Dateien und
  Unterordner, Gesamtgröße, jüngste Änderungszeit). Wurde darin seither etwas geändert – auch tief in einem Unterordner –, gilt der
  Ordner als „seither verändert“, und nichts wird zurückgenommen; neue Arbeit wandert so nie unbemerkt mit in den Papierkorb oder an den
  alten Ort. (Eine Änderung, die all diese Werte gleich lässt, bleibt unbemerkt.)
- Scheitert eine Rücknahme mittendrin (z. B. eine Datei ist gesperrt), bleibt der Rest offen: der Verlauf zeigt „teilweise
  zurückgenommen – n von m Schritten offen“, ein weiteres Strg+Z nimmt den Rest zurück.

### Mehrfach-Umbenennen (Strg+M)

Wirkt auf die markierten Einträge (sonst auf den unter dem Cursor). Oben die Regel, darunter die Vorschau **Bisheriger Name → Neuer
Name → Zustand**:

- Vorlagen für **Name** und **Endung** mit Bausteinen (Alt+Buchstabe fügt sie ein): `[N]` Name, `[N1-3]` Teil des Namens (Zeichen 1
  bis 3), `[E]` Endung, `[C]` Zähler (Start, Schritt, Stellen), `[D]` Datum und `[T]` Zeit der letzten Änderung. Ordner haben keine
  Endung.
- **Suchen/Ersetzen** über den ganzen Namen (auch die Endung, z. B. `.jpeg` → `.jpg`), wahlweise als regulärer Ausdruck und mit
  Groß-/Kleinschreibung; **Schreibweise** (unverändert, klein, GROSS, erster Buchstabe groß).
- **F2** ändert den neuen Namen einer Zeile von Hand. **Vorlagen** lassen sich unter einem Namen speichern, laden und löschen.
- Die Vorschau zeigt jeden Konflikt rot: doppelte Zielnamen, ein Name, den es im Ordner schon gibt, ungültige Zeichen, zu lange oder
  leere Namen. Solange es Konflikte gibt, wird nichts umbenannt.
- **Tauschen** (a → b, b → a), **Ringe** (a → b → c → a) und reine Änderungen der Groß-/Kleinschreibung gehen über kurzzeitige
  Zwischennamen; scheitert dabei etwas oder wird abgebrochen, werden alle Namen zurückgesetzt – kein Name geht verloren. Der ganze Lauf
  ist **eine** Rückgängig-Aktion. Stürzt ai.TRI (oder der Rechner) mitten in einem solchen Lauf ab, können Zwischennamen der Form
  `.<Name>.<8 Zeichen>.aitri-ren` liegen bleiben: verloren ist nichts – die Datei einfach von Hand zurückbenennen (der alte Name steht
  zwischen dem ersten Punkt und dem Kennzeichen).

### Ansehen, Bearbeiten, Schnellansicht

- **F3 Ansehen**: gibt es in den Einstellungen (Gruppe „Programme“) einen Betrachter für den Dateityp, startet er, sonst der eingebaute
  Betrachter. **Umschalt+F3** öffnet immer den eingebauten.
- Der **eingebaute Betrachter** ist ein eigenes Fenster: **1 / 2 / 3** Text / Hex / Bild, **W** Zeilenumbruch, **F7** Suchen (darin
  Eingabe: weiter), **Umschalt+F7** weitersuchen, **N / P** nächste / vorige Datei des Panels, **+ / − / 0** Zoom bzw. einpassen (auch
  Strg+Mausrad), **Esc** schließt. Texte werden in UTF-8, UTF-16 und Windows-1252 erkannt. Er liest nur die sichtbaren Teile – auch
  Dateien mit mehreren Gigabyte oder ohne Zeilenumbrüche öffnen sofort, der Speicher bleibt begrenzt; gesperrte oder fehlende Dateien
  und kaputte Bilder melden sich mit einem Hinweis. Sehr große Bilder (über 150 Millionen Bildpunkte oder 256 MB) zeigt er nicht.
- **F4 Bearbeiten**: Editor je Dateityp aus den Einstellungen, sonst das Bearbeiten-Programm des Systems (hat ein Dateityp keins,
  öffnet ihn sein Standardprogramm). Programme, Installationspakete, Skripte, Verknüpfungen und ähnliche ausführbare Dateien (z. B.
  `.exe`, `.msi`, `.bat`, `.ps1`, `.vbs`, `.lnk`, `.reg`) startet F4 nie: hat ihr Typ kein Bearbeiten-Programm, sagt ai.TRI das nur.
  Eine eigene Editorregel (z. B. ein Hex-Editor für `exe`) gilt auch für sie.
- Regeln für Betrachter und Editoren: Endungen durch `;` getrennt (z. B. `pdf` → SumatraPDF), Programm eintippen oder mit „…“
  wählen, Argumente mit `%1` für die Datei (fehlt es, wird die Datei angehängt).
- **Strg+Q Schnellansicht**: das inaktive Panel zeigt laufend die Datei unter dem Cursor (Text oder Bild) bzw. eine Übersicht des
  Ordners; nochmals Strg+Q beendet sie.

## KI

Alle KI-Funktionen sind freiwillig. **Ohne eingerichteten Anbieter ist das Programm voll nutzbar**; die KI-Teile der Dialoge sind dann
ausgeblendet. Ohne Netz oder ohne gültigen Schlüssel kommt eine klare Meldung, der Rest läuft weiter.

### Einrichten

Einstellungen (Strg+,) → Gruppe **KI** → **Anbieter hinzufügen …**:

- **Anthropic (Claude)**: Name, Schlüssel (von der Anthropic-Konsole), Adresse leer lassen. Standardmodell aller Funktionen ist
  `claude-opus-5-5`.
- **OpenAI-kompatibel**: jeder Dienst mit OpenAI-kompatibler Schnittstelle – Adresse (z. B. `https://…/v1`), Modell und, falls nötig,
  Schlüssel.
- **Lokal**, z. B. **Ollama** oder LM Studio: OpenAI-kompatibel mit lokaler Adresse (z. B. `http://localhost:11434/v1`), Modell (z. B.
  `llama3`), Häkchen **„Lokal – die Daten bleiben im eigenen Rechner bzw. Netz“**, kein Schlüssel. Das Häkchen lässt sich nur bei einer
  Adresse in diesem Rechner oder im eigenen Netz setzen (localhost, 127.x, 10.x, 172.16–31.x, 192.168.x, fc00::/7, Namen auf `.local`).
  Für Rückfrage und Monatslimit bleibt ein Dienst mit anderer Adresse entfernt, auch wenn `ki.json` von Hand anders sagt.
- Eine `http://`-Adresse **außerhalb** des eigenen Netzes ist unverschlüsselt: der Dialog warnt dann, weil Schlüssel und Inhalte
  unterwegs lesbar wären (übernehmen lässt sie sich trotzdem).

**Verbindung testen** im selben Dialog schickt eine kleine Probeanfrage. Der Schlüssel wird nach dem Speichern nie wieder angezeigt.
Darunter wählt man **je Funktion** den Anbieter (oder „aus“), auf Wunsch ein anderes Modell, **„Jedes Mal fragen“** und
**„Zustimmung zurücknehmen“**.

### Datenschutz

- **Nichts wird still gesendet.** Vor dem ersten Senden einer Funktion fragt ai.TRI, welche Datenarten an welchen Anbieter gehen
  (z. B. „An Claude gehen: Dateinamen, eingegebener Satz“); Standard ist **Abbrechen**. „Für diese Funktion nicht mehr fragen“ merkt
  sich die Zustimmung (in `ki-consent.json`); kommt eine Datenart dazu oder wechselt der Anbieter, wird wieder gefragt. Mit „Jedes Mal
  fragen“ kommt die Rückfrage vor jedem Senden.
- **Nur das Nötigste**: gesendet werden Dateinamen, **keine vollständigen Pfade**. Was jede Funktion schickt:

  | Funktion | Gesendet wird |
  |---|---|
  | Befehlspalette in Alltagssprache | der eingegebene Satz (dazu feste Programmtexte: die Namen der Befehle, die Sortierschlüssel mit ihren Spaltennamen und das heutige Datum) |
  | Muster aus Sprache | die Beschreibung und bis zu 20 Namen aus dem Ordner bzw. der Vorschau als Beispiele |
  | Umbenennen nach Beispiel | die von Hand geänderten Zeilen (Name vorher und nachher) und eine Auswahl der übrigen Namen |
  | Namen aus dem Inhalt | je Datei ihr Name, der gelesene Text (höchstens 20.000 Zeichen der ersten 5 Seiten), die Hinweise und die Absenderliste; bei Scans ohne Text und bei Bilddateien Seitenbilder (höchstens 2 je Datei, längste Seite 1.600 Bildpunkte) |

- Ein **lokaler** Anbieter ist in der Rückfrage als „bleibt im eigenen Rechner bzw. Netz“ gekennzeichnet.
- **Schlüssel** liegen nur in `secrets.dat`, mit Windows (DPAPI) für den angemeldeten Benutzer verschlüsselt – nie im Klartext, nie
  in `ki.json`, nie in einem Export. Die Umgebungsvariable `ANTHROPIC_BASE_URL` wird nicht beachtet: Anfragen an Anthropic gehen immer an
  die eingestellte Adresse (leer: `https://api.anthropic.com`).
- KI-Anfragen gehen über den **Proxy des Systems** (Windows-Einstellungen), wie bei anderen Programmen auch. **Umleitungen** auf eine
  andere Adresse befolgt ai.TRI nie (Schlüssel und Inhalte gingen sonst mit dorthin); stattdessen kommt eine Meldung.

### Kosten, Verbrauch, Monatslimit

- Jede Antwort wird im Verbrauch des Monats gezählt: Anfragen, Tokens und **geschätzte Kosten** je Anbieter und Modell
  (Einstellungen → KI → „Verbrauch in diesem Monat“). Mehrere laufende Programme zählen gemeinsam.
- Preise (USD je 1 Mio. Tokens Eingabe/Ausgabe, Stand 2026-11): `claude-opus-5-5` 4/20, `claude-sonnet-5-5` 2/10,
  `claude-haiku-5-5` 0,10/0,50, `claude-fable-5-2` 8/40. Sie stehen in `ki.json` und lassen sich dort ändern; für Modelle ohne Preis
  zeigt ai.TRI nur die Tokens – sie zählen deshalb nicht zum Monatslimit.
- **Monatslimit (USD)**: ist es erreicht, fragt ai.TRI vor jedem weiteren Senden nach (leer = kein Limit). Lokale Anbieter zählen nicht
  zum Limit.

### Die vier Funktionen

- **Befehlspalette in Alltagssprache** (Strg+P): einen Satz tippen, z. B. „zeige nur PDFs von letzter Woche, die größten zuerst“.
  Findet sich kein passender Befehl, erscheint die Zeile „Mit KI: …“ (ein `?` am Anfang fragt immer die KI). Eingabe sendet; die
  Antwort kommt als **Vorschau** dessen, was geschehen soll, und erst eine weitere Eingabe führt es aus. Befehle, die Dateien ändern
  oder Programme starten, fragen vorher noch einmal nach. Esc bricht das Warten ab.
- **Muster aus Sprache**: in „Nach Muster markieren“ (Num +) und im Suchfeld des Mehrfach-Umbenennens das Kästchen **„Beschreiben
  (KI)“** (Alt+B) – z. B. „alle Rechnungen von 2024“. Die KI liefert ein Muster (Platzhalter oder regulärer Ausdruck) mit Erklärung und
  Trefferzahl; es steht bearbeitbar im Feld.
- **Umbenennen nach Beispiel**: im Mehrfach-Umbenennen mindestens zwei Zeilen von Hand ändern (F2), dann **„Regel ableiten (KI)“**
  (Alt+L). Übernommen wird die Regel nur, wenn sie alle Beispiele genau nachbildet.
- **Namen aus dem Inhalt**: im Mehrfach-Umbenennen die Quelle **„Aus dem Inhalt (KI)“** (Alt+K), dann **„Vorschläge holen“** (Alt+H).
  ai.TRI liest jede Datei, die KI schlägt je Datei Absender, Betreff und Datum vor, die **Vorlage** macht daraus den Namen (Vorgabe
  `{Absender} - {Betreff} - {Datum:yyMMdd}`, weitere Bausteine `{Person}`, `{Objekt}`, `{Nummer}`; fehlende fallen samt Trennzeichen
  weg, die Endung bleibt). **Hinweise** (z. B. Kürzel) und die **Absenderliste** (Langform → Kurzform, mit Import und Export) helfen
  der KI. Unsichere Vorschläge sind gelb, unbrauchbare rot; die Begründung der KI steht unter der Liste. Jede Zeile lässt sich ändern
  (F2) oder abwählen (Leertaste); Esc hält das Holen an, erhaltene Vorschläge bleiben. Scheitert eine Anfrage am Netz oder an der
  Anmeldung, hält das Holen von selbst an („Angehalten nach n von m: …“), statt denselben Fehler für jede Datei zu melden. Umbenannt
  wird erst mit „Umbenennen“ – als eine Rückgängig-Aktion; neue Absender kommen dann in die Liste.

Bei allen Funktionen gilt: erst die Vorschau, dann das Ausführen über die Warteschlange, alles rückgängig machbar. Unbrauchbare
Antworten (Pfadtrenner, `..`, doppelte oder reservierte Namen, zu lange Namen, leere Antwort, Ablehnung durch das Modell) werden
markiert und nie ausgeführt.

### Lesen der Dokumente

„Namen aus dem Inhalt“ liest PDF (Text; bei gescannten Seiten ohne Text die Seitenbilder), Word, Excel und PowerPoint (docx, xlsx,
pptx), Textdateien (txt, md, csv) und Bilder (png, jpg). Gelesen wird nur, nie geändert – und zwar in einem **eigenen Leseprozess**
(`aitri-docreader.exe` im Programmordner) mit höchstens 768 MB Speicher und 60 Sekunden je Datei; Office-Dateien, PDF und Bilder über
256 MB werden nicht gelesen (von Textdateien liest ai.TRI ohnehin nur den Anfang). Eine kaputte, kennwortgeschützte oder präparierte Datei kann so das Programm nicht anhalten oder zum Absturz bringen: ai.TRI
meldet sie in ihrer Zeile und macht mit den übrigen weiter.

## Tastenübersicht (Vorlage „Commander“)

Befehle ohne Taste erreicht man über die Befehlspalette (Strg+P). Strg+1, Strg+2 und Strg+3 sind für die späteren Bereiche
reserviert.

Tasten der neueren Befehle in der Vorlage „Mac-tauglich“:

- Stand 2.1: Pfad kopieren Cmd+Alt+C, Rechtsklickmenü Strg+Cmd+M.
- Stand 2: Ansehen Cmd+Y, eingebauter Betrachter Cmd+Umschalt+Y, Bearbeiten Cmd+E.
- Stand 2: Schnellansicht Cmd+Alt+Y, Mehrfach-Umbenennen Cmd+Umschalt+R, Rückgängig Cmd+Z.

| Befehl | Taste |
|---|---|
| Öffnen | Eingabe |
| Übergeordneter Ordner | Rücktaste, Strg+Bild↑ |
| Zur Wurzel | Strg+\ |
| Zurück / Vor | Alt+← / Alt+→ |
| Neu laden | Strg+R |
| Laufwerk links / rechts | Alt+F1 / Alt+F2 |
| Schnellsprung | Strg+G |
| Favoriten bearbeiten | Strg+D |
| Favorit 1 … 9 | Alt+1 … Alt+9 |
| Im linken / rechten Panel öffnen | Strg+← / Strg+→ |
| Pfad eingeben | Strg+L |
| Pfad kopieren | Strg+Umschalt+C |
| Zuletzt besuchte Ordner | – |
| Rechtsklickmenü | Umschalt+F10, Kontextmenütaste |
| Besuchsverlauf löschen | – |
| Panel wechseln | Tab |
| Seiten tauschen | Strg+U |
| Neuer Tab / Tab schließen | Strg+T / Strg+W |
| Nächster / voriger Tab | Strg+Tab / Strg+Umschalt+Tab |
| Versteckte Dateien ein/aus | Strg+H |
| Nach Name / Endung / Datum / Größe sortieren (nochmals: umgekehrt) | Strg+F3 / Strg+F4 / Strg+F5 / Strg+F6 |
| Spalten wählen | – |
| Markieren | Einfg, Leertaste |
| Nach Muster markieren / Markierung aufheben | Num + / Num - |
| Markierung umkehren | Num * |
| Alles / nichts markieren | Strg+A / Strg+Umschalt+A |
| Befehlszeile | Strg+K |
| Namen / Pfad in Befehlszeile | Strg+Eingabe / Strg+Umschalt+Eingabe |
| Ansehen | F3 |
| Eingebauter Betrachter | Umschalt+F3 |
| Bearbeiten | F4 |
| Schnellansicht ein/aus | Strg+Q |
| Kopieren | F5 |
| Verschieben | F6 |
| Neuer Ordner | F7 |
| Neue Datei | Umschalt+F4 |
| Umbenennen | F2, Umschalt+F6 |
| Mehrfach-Umbenennen | Strg+M |
| In den Papierkorb | F8, Entf |
| Endgültig löschen | Umschalt+F8, Umschalt+Entf |
| Rückgängig | Strg+Z |
| Rückgängig-Verlauf | – |
| Mit Standardprogramm öffnen | – (Eingabe auf einer Datei tut dasselbe) |
| Aufträge anzeigen | Strg+J |
| Alle Aufträge anhalten / fortsetzen / abbrechen | – |
| Befehlspalette | Strg+P |
| Einstellungen | Strg+, |
| Tastenbelegung | – |
| Über ai.TRI (Info) | – |
| Beenden | Alt+F4 |

Im **Betrachter**: 1 / 2 / 3 Text / Hex / Bild, W Umbruch, F7 Suchen, Umschalt+F7 weitersuchen, N / P nächste / vorige Datei,
+ / − / 0 Zoom, Esc schließen. Im **Mehrfach-Umbenennen**: Alt+Buchstabe fügt einen Baustein ein, F2 ändert eine Zeile, Leertaste wählt
eine Zeile ab (bei „Aus dem Inhalt“), Alt+B Beschreiben (KI), Alt+L Regel ableiten (KI), Alt+K Aus dem Inhalt (KI), Alt+H Vorschläge
holen, Alt+S Absenderliste.

## Bauen

Voraussetzung: .NET 10 SDK.

```
build.cmd
```

erzeugt den portablen Ordner `publish\ai.TRI` (framework-abhängig, ReadyToRun, ohne Installer).

```
build.cmd release
```

baut das Release-Paket – nur aus dem eingecheckten Stand (sonst Abbruch): ohne Debug-Dateien, deterministisch, mit neutralen
Quellpfaden und mit Lizenzen und dieser Anleitung im Ordner (Links auf Dateien, die nur im Repository liegen, zeigen dort auf
GitHub). Jede ausgelieferte Datei muss eine eigene sein (auch der Leseprozess `aitri-docreader.exe`) oder in
`THIRD-PARTY-NOTICES.md` stehen, und jede Datei wird auf den Windows-Benutzernamen, den Rechnernamen, Build-Pfade und UNC-Pfade
durchsucht; sonst bricht der Bau ab. Ergebnis: `publish\ai.TRI-<Version>-win-x64.zip` mit SHA-256-Prüfsumme (auch als
`.sha256`-Datei).

Weitere Werkzeuge (jeweils `powershell -NoProfile -ExecutionPolicy Bypass -File …`):

- `tools\test.ps1` – alle Tests; spiegelt den Quelltext dazu in einen lokalen Ordner (nie direkt vom Netzlaufwerk). Die Tests
  schicken nie eine echte Anfrage an einen KI-Anbieter.
- `tools\shots.ps1` – Bildschirmfotos über das kopflose Rendern (hell/dunkel, Deutsch/Englisch) nach `%TEMP%\aitri-shots`:
  das Hauptfenster mit Titelleiste und F-Tasten-Leiste, die Rechtsklickmenüs (Zeile, freie Fläche, Tab), das Infofenster,
  die Rückfrage beim endgültigen Löschen mit Namen, der Betrachter (Text, Hex, Bild), das Mehrfach-Umbenennen (Konflikte,
  Muster aus Sprache, Namen aus dem Inhalt), die Absenderliste, die KI-Einstellungen mit Verbrauch, die Rückfrage vor dem
  Senden und der Rückgängig-Verlauf.
- `tools\lang.ps1` – sammelt die Texte. Sie stehen im Quelltext deutsch, Englisch liegt in `src\Aitri.Core\lang\en.txt`;
  nach Textänderungen ausführen.

### Selbsttest

`ai.TRI.exe` misst sich selbst; jede Messung ist eine Zeile `name=<ms>ms <Grenze>ms ok|ZU LANGSAM`:

- `ai.TRI.exe --selftest start out=<Datei> [limit=1000]` – Zeit vom Start bis zum ersten gezeichneten Bild, danach beendet sich
  das Programm. Exit 0, sonst 1 (Grenze überschritten). Die Einstellungen werden dabei gelesen, aber nie geschrieben.
- `ai.TRI.exe --selftest perf dir=<leerer Ordner> out=<Datei>` – legt dort 100.000 leere Dateien an, misst die ersten Einträge
  (< 100 ms), das vollständige Lesen (< 2 s), Sortieren nach jedem Schlüssel und Filtern (je < 200 ms) und räumt wieder auf.
  Exit = Zahl der überschrittenen Grenzen. Einen lokalen Ordner nehmen. (Bekannt: der Selbsttest legt neben `ai.TRI.exe` einen leeren
  Ordner `Einstellungen` an, falls es dort noch keinen gibt – harmlos, er darf gelöscht werden.)

Fehler (ungültige Angaben, Ordner nicht leer, Ausgabe nicht schreibbar): Exit 100. Die Prüflisten für den Test von Hand:
[docs/Pruefliste-Stand-1.md](docs/Pruefliste-Stand-1.md), [docs/Pruefliste-Stand-2.md](docs/Pruefliste-Stand-2.md) und
[docs/Pruefliste-Stand-2-1.md](docs/Pruefliste-Stand-2-1.md).

## Lizenz

MIT – siehe [LICENSE](LICENSE).

Fremdbibliotheken und ihre Lizenzen: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
