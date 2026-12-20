# ai.TRI DATAmanager

**ai.TRI DM** – ein Dateimanager mit zwei Panels im Stil der Commander-Programme, mit KI-gestützten Komfortfunktionen. Er vereint die beliebtesten Funktionen bekannter Commander-Programme mit Befehlspalette, Schnellsprung und Filter durch Lostippen, ist vollständig mit der Tastatur bedienbar und läuft ohne Installation aus einem Ordner.

Der Name geht auf Eitri zurück, den Zwergenschmied der nordischen Sage – ein Werkzeug, das Dateien bearbeitet und sicher verwahrt.

## Stand

**Aktuell ist Version 0.8.1: Feinschliff von Resilienz › Daten sichern** (siehe *Version 0.8.1*). Mit **Version 0.8.0: Resilienz › Daten
sichern** kamen Sicherungs-Jobs mit **Zeitreise** (`aktuell` und `versionen`) und
**verschlüsselten Zielen** (restic), Notfallblatt, Kennwort ändern, Wiederherstellen, Vergleichen mit „Kopie holen“ und Sichern beim
Anstecken; der CSS ArchiveManager geht damit in ai.TRI auf (siehe *Version 0.8.0*).
Davor kam **Stand 7 (Version 0.7.0, bis 0.7.5): Daten verteilen › Spiegeln** – Spiegeln als Job mit lokalen, Netz- und Cloud-Zielen (siehe *Version 0.7.0*),
seit 0.7.1 mit **Bestätigung vor dem ersten Lauf** je Ziel (siehe *Version 0.7.1*), seit 0.7.2 mit **Fortschritt und Abbruch** in der
Warteschlange (siehe *Version 0.7.2*); 0.7.3 erweitert **„In Terminal öffnen“** um Ordnermenü, Shell-Wahl und Administrator und
schließt eine Sicherheitslücke bei Ordnernamen mit Sonderzeichen (siehe *Version 0.7.3*); 0.7.4 kopiert und verschiebt auch auf
**virtuelle Laufwerke** wie Cloud-Einbindungen (siehe *Version 0.7.4*); 0.7.5 benennt wie im Explorer **per Klick auf den Namen** um
(siehe *Version 0.7.5*).
Davor kam **Stand 6 (Version 0.6.0, bis 0.6.1): KI-Aufräum-Hinweise im Prüffenster** (siehe *Version 0.6.0* und *Version 0.6.1*), davor **Stand 5 (Version 0.5.0, bis 0.5.3): zip, Werkzeuge, eigene Übersichten, MCP-Server – das Ende von Version 1.** zip-Archive öffnen
sich wie Ordner (nur lesend), Packen und Entpacken laufen über die Warteschlange; dazu Ordnergrößen auf der Leertaste, Prüfsummen im
Format von `sha256sum`, „In Terminal öffnen“, das Eigenschaftenfenster und das Explorer-Kontextmenü („Weitere Optionen (Windows)“). **Eigene
Übersichten** beschreibt man aus Bausteinen; ai.TRI rechnet sie bei jedem Öffnen aus den Belegdaten neu. Als **MCP-Server** lässt ai.TRI
ein KI-Programm wie Claude Desktop oder Claude Code in freigegebenen Ordnern lesen und Belegdaten freigegebener Mandanten abfragen; ändern
kann es nur über Pläne, die man in ai.TRI bestätigt (Einzelheiten unter *zip-Archive*, *Ordnergrößen*, *Prüfsummen*, *Terminal,
Eigenschaften, Windows-Kontextmenü*, *Eigene Übersichten* und *ai.TRI als MCP-Server*). Version 0.5.0 enthält auch alles aus den Zwischenversionen von Stand 4: 0.4.1 ergänzte die Bereichsleiste unter der Titelleiste (seit 0.5.3 eine klassische Menüleiste);
0.4.2 brachte Rechtsklickmenüs, Zwischenablage (Strg+X/C/V) und Suchfeld wie im Explorer, Strg+1–6 für die Bereiche, Favoritenreiter sowie die
ersten Resilienz-Funktionen (Prüfen, Bereinigen); 0.4.3 verbesserte den Dialog „Prüfen“ (Mehrfachauswahl, Rechtsklickmenü, Endgültig löschen).
Erstmals veröffentlicht werden mit 0.5.0 außerdem die übrigen Teile von „Prüfen“ (gespeicherte Befundliste und Neubewertung, Nachweis per
Prüfsummenliste, leere Ordner, inhaltlich gleiche Dateien, Verweise; siehe *Prüfen (Archivtauglichkeit)*).
Im zip gelten auch die Explorer-Befehle als nur lesend: Strg+X und Strg+V gehen dort nicht, aus dem zip kopiert man durch Entpacken, und das
Suchfeld sucht im zip wie Alt+F7 nur nach Namen. **Änderung für die Vorlage „Windows Explorer“:** die Leertaste, dort bisher frei,
markiert jetzt und berechnet auf einem Ordner seine Größe (auch auf Netzlaufwerken, im Hintergrund und abbrechbar); nur markieren weiter mit
Einfg oder Strg+Leertaste. Ob daraus Version 1.0.0 wird, entscheidet der Test von Hand.

Davor kam **Stand 4 (Version 0.4.0)**: Suche, flache Ansicht, Ordnervergleich. Inhaltssuche in PDF, Word (.docx) und Textdateien über einen
lokalen Suchindex (auf Wunsch ohne Index), Treffer laufend in einem eigenen Tab mit Fundstelle und Seitenzahl und einer ehrlichen Angabe,
was nicht durchsucht werden konnte; dazu die flache Ansicht eines Ordnerbaums (Strg+B) und der Ordnervergleich zweier Bäume mit Erkennung
verschobener und umbenannter Dateien und Ordner sowie Angleichen mit Vorschau als eine Rückgängig-Aktion (Einzelheiten unter *Suche*,
*Flache Ansicht* und *Ordner vergleichen und angleichen*). Version 0.4.0 enthielt außerdem die KI-Funktionen dieses Standes als
**Stand 4.1**: Zusammenfassen, Ordner aufräumen, Fehler erklären (Einzelheiten unter *KI → Die Funktionen*). Davor kamen **Stand 3 (Version 0.3.0)** mit dem Belegeingang – Scans prüfen, mit Tesseract
durchsuchbar machen, von der KI benennen und ablegen lassen, Jobs mit Zeitplan, Infobereich und `ai.TRI.exe --job` – samt dem
**Zwischenstand 3.1** (Bedienkomfort), **Stand 2.1 (Version 0.2.1)** mit Feinschliff nach dem Test von Hand (Programmsymbol, sichtbare
Befehlspalette, F-Tasten-Leiste, eigenes Rechtsklickmenü, Adresszeile wie im Explorer, „Pfad kopieren“) und **Stand 2 (Version 0.2.0)**:
Rückgängig, Mehrfach-Umbenennen, Betrachter, Schnellansicht, externe Betrachter und Editoren sowie die KI-Grundlage mit vier KI-Funktionen.
Jeder weitere Stand ist für sich nutzbar und wird hier veröffentlicht. Geplant ist noch:

- Bereich **„Prüfen“**: die übrigen Funktionen des ArchiveManagers (Verweise reparieren, übergroße Dateien verschieben; Prüfen auch auf
  anderen Systemen als Windows). Prüfen und Bereinigen sind schon enthalten (siehe *Prüfen (Archivtauglichkeit)*).

Der Bereich **„Sichern“** (Jobs mit Zeitreise- und verschlüsselten Zielen, Cloud-Zielen, Spiegeln und Zielvergleich) ist mit Stand 8
(Version 0.8.0) fertig.

Im Repository liegen in `docs/superpowers/`:

- [Konzept ai.TRI DATAmanager](docs/superpowers/specs/2026-12-09-dateimanager-design.md) – Gesamtkonzept mit den geplanten Zwischenständen
- [Konzept Belegeingang](docs/superpowers/specs/2026-12-10-belegeingang-design.md) – vom Scanner ins Archiv: Prüfung, Texterkennung, Benennung und Ablage mit KI
- [Konzept Suche, flache Ansicht, Ordnervergleich](docs/superpowers/specs/2026-12-11-suche-vergleich-design.md) – Stand 4: Suchindex, Suche, Vergleichen und Angleichen
- [Konzept Stand 5](docs/superpowers/specs/2026-12-13-stand-5-design.md) – zip, Werkzeuge, eigene Übersichten, MCP-Server
- [Konzept Stand 6](docs/superpowers/specs/2026-12-14-stand-6-design.md) – KI-Aufräum-Hinweise im Prüffenster
- [Konzept Stand 8](docs/superpowers/specs/2026-12-16-stand-8-sichern-design.md) – Sichern: Zeitreise, verschlüsselte Ziele mit restic, Notfallblatt, Wiederherstellen
- [Bauplan Stand 1](docs/superpowers/plans/2026-12-09-aitri-stand-1.md)
- [Bauplan Stand 2](docs/superpowers/plans/2026-12-10-aitri-stand-2.md)
- [Bauplan Stand 2.1](docs/superpowers/plans/2026-12-10-aitri-stand-2-1.md)
- [Bauplan Stand 3](docs/superpowers/plans/2026-12-10-aitri-stand-3.md)
- [Bauplan Zwischenstand 3.1](docs/superpowers/plans/2026-12-11-aitri-stand-3-1.md)
- [Bauplan Stand 4](docs/superpowers/plans/2026-12-11-aitri-stand-4.md)
- [Bauplan Stand 5](docs/superpowers/plans/2026-12-13-aitri-stand-5.md)
- [Bauplan Stand 6](docs/superpowers/plans/2026-12-14-aitri-stand-6.md)
- [Bauplan Zusammenführung mit dem ArchiveManager](docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md)
- [Bauplan Stand 8 (Sichern)](docs/superpowers/plans/2026-12-16-aitri-stand-8-sichern.md)

ai.TRI hat drei Bereiche: **Dateien** (der Commander), **Prüfen** und **Sichern**. Prüfen und Sichern haben die Funktionen des bisherigen CSS ArchiveManager übernommen, der mit 0.8.0 in ai.TRI aufgegangen ist. Sein Quelltext lag von 2026-12-13 bis zur Ablösung mit 0.8.0 unter `legacy/ArchiveManager/`; die Git-Geschichte bleibt über die Tags `archivemanager-*`. Ablauf siehe `docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md`.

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

**Stand 3 (Version 0.3.0) – Belegeingang** (siehe *Belegeingang*):

- **Jobs „Belegeingang“** mit Eingangs-, Transfer-, Fehler- und Archivordner, Texterkennung, Vorlage der Benennung, Hinweisen für die
  KI, Absenderliste, Grenzen und Zeitplan; alles beim Einrichten und jederzeit später im **Job-Fenster** einstellbar.
- **Eingangsprüfung** jeder PDF mit Begründung im Fehlerordner, **Texterkennung** mit dem mitgelieferten Tesseract (unsichtbare
  Textebene über dem unveränderten Scan), **Benennung und Ablagevorschlag** durch die KI aus Beispielen des eigenen Archivs und den
  eigenen Korrekturen, **Vorschlagsliste** zum Prüfen, Ändern und Freigeben – als eine Rückgängig-Aktion.
- **Automatisches Ablegen** sicher erkannter Belege und **Zeitplan** nur mit ausdrücklicher Erlaubnis je Job (Vorautorisierung).
- **ai.TRI im Infobereich** (`--tray`) führt die Läufe nach Zeitplan aus, holt verpasste einmal nach und meldet Ergebnisse; Autostart bei
  der Anmeldung auf Wunsch. **Kommandozeile** `--job` mit Rückgabewerten.
- Fremde Dokumente liest ai.TRI nur in **abgeschotteten Hilfsprozessen**.
- Rückgängig überspringt Aktionen, die sich gerade nicht zurücknehmen lassen, und zeigt bei langsamen Ordnern einen Wartehinweis mit
  „Abbrechen“; „Namen aus dem Inhalt“ ersetzt unerlaubte Zeichen in Vorschlägen, statt sie nur abzulehnen.

**Zwischenstand 3.1 – Bedienkomfort** (in Version 0.3.0 enthalten):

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

**Stand 4 (Version 0.4.0) – Suche, flache Ansicht, Ordnervergleich** (siehe *Suche*, *Flache Ansicht*, *Ordner vergleichen und
angleichen*, *Listen-Tabs*):

- **Suche** (Alt+F7) nach Inhalt, Name, Größe, Datum, Typ und Attributen – im aktuellen Ordner, in allen Suchorten oder in den markierten
  Ordnern; Suchsprache mit Wortfolge, Ausschluss und „oder“, Wortteile ab 3 Zeichen.
- **Suchindex** (SQLite mit Volltextsuche, nur lokal) für PDF, Word (.docx) und Textdateien (.txt, .md, .csv) in frei wählbaren
  Suchorten: Erstaufbau im Hintergrund, Überwachung und Abgleich beim Start und alle 15 Minuten; auf Wunsch wird ohne Index gesucht.
- **Suchergebnis als Listen-Tab** mit Fundstelle und Seitenzahl, Kopfzeile (Begriff, Ort, mit/ohne Index, Dauer, Treffer) und
  **Lückenzeile** „N Dateien nicht durchsucht“ mit der Liste je Grund; **„Text erkennen“** liest Scans ohne Textebene nur in den Index.
- **Everything** (falls installiert und gestartet) beantwortet Namenssuchen ohne Index sofort.
- **Flache Ansicht** (Strg+B): alle Dateien eines Ordnerbaums in einer Liste.
- **Listen-Tabs:** in Suchergebnis und flacher Ansicht wirken die gewohnten Befehle auf die Einträge; neue Spalte „Ordner“, „Gehe zu
  Ordner des Eintrags“ (Umschalt+Eingabe), Kopieren und Verschieben flach oder mit Ordnerstruktur.
- **Ordnervergleich** (Umschalt+F2) der beiden Panels, rekursiv, mit Erkennung verschobener und umbenannter Dateien und Ordner; Filter,
  Export als Text und CSV; **Angleichen** mit Vorschau über die Warteschlange als **eine** Rückgängig-Aktion.
- Sortieren nach **Erstellungsdatum** (Strg+F7) und in Listen nach **Ordner** (Strg+F8).
- Selbsttest `--selftest search` (Index-Suche, flache Ansicht, Vergleich mit festen Grenzen).

**Stand 4.1 (in Version 0.4.0) – KI-Funktionen** (siehe *KI → Die Funktionen*): **Zusammenfassen** der Datei oder des Ordners unter
dem Cursor (Strg+Umschalt+Q), **Ordner aufräumen** mit Vorschlag der KI, Vorschau und einer Rückgängig-Aktion (Strg+Umschalt+O) und
**Fehler erklären** (Strg+Umschalt+E) mit anonymisierten Pfaden.

**Versionen 0.4.1 bis 0.4.3 – Bereichsleiste, Bedienung wie im Explorer, erste Resilienz-Funktionen:**

- **Bereichsleiste** unter der Titelleiste (0.4.1): je Funktionsbereich (Dateien, Belege, Wissen, Ziele & Aufgaben, Daten verteilen,
  Resilienz) ein Knopf mit Menü; **Strg+1 bis Strg+6** (Mac Cmd+1 bis Cmd+6) öffnen die Menüs (0.4.2). Seit 0.5.3 ist daraus die
  **Menüleiste** geworden (siehe *Version 0.5.3*).
- **Rechtsklickmenüs wie im Explorer** (0.4.2): auf einer Zeile und auf der freien Fläche, mit den gewohnten Einträgen wie „Öffnen mit …“,
  „In neuem Tab öffnen“, „Eigenschaften des Ordners“ und Sortieren (auch „Aufsteigend“/„Absteigend“).
- **Zwischenablage** Strg+X / Strg+C / Strg+V (0.4.2): Dateien und Ordner, mit dem Explorer austauschbar; Einfügen läuft ohne Dialog als
  Auftrag der Warteschlange in den Ordner des aktiven Tabs; dazu die Tastenvorlage **„Windows Explorer“**.
- **Suchfeld oben rechts** (Strg+F, Strg+E; 0.4.2): sucht im Ordner des aktiven Tabs samt Unterordnern nach Namen bzw. mit „Inhalt“ im
  Dateitext; das Ergebnis erscheint als Liste, eine weitere Suche aus dem Ergebnis ersetzt es.
- **Favoritenreiter** (0.4.2): Doppelklick auf einen Ordner-Reiter (oder „Favoritenreiter an/aus“) heftet ihn an – er steht links, öffnet
  bei jedem Start wieder, auch wenn er geschlossen wurde, und bleibt bei „Andere schließen“ stehen.
- **Resilienz › Prüfen (Archivtauglichkeit)** (0.4.2, verbessert in 0.4.3): siehe *Prüfen (Archivtauglichkeit)*.

**Version 0.8.1 – Feinschliff Sichern:** kleinere Korrekturen aus der Schlussprüfung von 0.8.0.
- **Marke der Stände später ändern:** Teilen sich mehrere Jobs eine verschlüsselte Sicherung, lässt sich die beim Verbinden gewählte Marke
  im Job-Dialog mit „Marke der Stände …“ ändern (jede Einstellung bleibt änderbar); danach ist das Notfallblatt neu zu bestätigen.
- **Notfallblatt bleibt aktuell:** Kommt eine Quelle auf einer Netzfreigabe dazu (das Blatt druckt dann je Laufwerk und Freigabe einen
  eigenen Befehl), ist das Blatt wieder zu bestätigen – der Job-Dialog sagt es beim Speichern. Ein unter 0.8.0 bestätigtes Blatt mit Quellen
  nur auf Laufwerken bleibt bestätigt; hatte ein Job schon unter 0.8.0 eine Quelle auf einer Netzfreigabe, ist sein Notfallblatt nach dem
  Update einmal neu zu bestätigen (bis dahin läuft das verschlüsselte Ziel nicht).
  Ist die gemerkte Verbindung eines Ziels beschädigt, sagt das Blatt, dass die Marke abweichen kann.
- **Kennwort:** Ein Kennwortwechsel lehnt ab, wenn an einem Ziel ohne gemerkte Verbindung schon eine Sicherung liegt (sie öffnete sonst nur
  mit dem alten Kennwort). Ein Lauf mit veralteter Job-Kopie läuft nach einem Kennwortwechsel nicht mehr. Lässt sich nach „Trotzdem
  speichern“ der neue Stand nicht vermerken, sagt es die Statuszeile.
- **Verbinden:** Ist das Ziel beim Verbinden nicht erreichbar oder gesperrt, steht der Grund da und „Verbinden“ versucht es erneut – nur ein
  falsches Kennwort lehnt dauerhaft ab.
- **Wiederherstellen:** Ein Abbruch durch restic (z. B. Laufwerk abgezogen) gilt als gescheitert, nicht als „einige Einträge nicht“;
  gezählt werden nur die geholten Quellen; enthält der Stand keine der Quellen, gibt es eine klare Meldung statt „0 Dateien“.
- **Ziel voll:** Läuft bei einem verschlüsselten Ziel das Systemlaufwerk voll (Zwischenspeicher von restic), heißt die Meldung so – nicht
  mehr „Ziel voll“.
- **Vergleich:** Hinweise wie „Am Ziel gibt es diesen Namen mehrfach“ erscheinen als Meldung; liegt „In anderes Panel kopieren“ auch auf
  Strg+C, kopiert Strg+C in der Vergleichsansicht weiter.
- **Löschen** fragt mit dem gespeicherten Stand des Jobs; lässt sich das Kennwort danach nicht entfernen, sagt die Statuszeile, dass der Job
  gelöscht ist.
- **Infobereich:** Laufwerksmeldungen starten und enden im Hintergrund; die Wiederholung beim Anstecken läuft auch nach einem unerwarteten
  Abbruch im Inneren weiter.
- **Übernahme aus dem CSS ArchiveManager:** ein zweiter Aufruf während der ersten Übernahme wird abgewiesen; scheitert das Kopieren des
  Ideenspeichers, nennt die Meldung, was bis dahin übernommen war.

**Version 0.8.0 – Sichern (Stand 8):** Menü „Resilienz“ › „Daten sichern …“ öffnet das Fenster **„Daten sichern (Resilienz)“** mit
allen Sicherungs-Jobs, „Daten sichern: neuer Job …“ gleich den Job-Dialog; Quellen, Ausschlüsse, Zeitplan und Ziele (lokale Ordner,
Netzordner, Dropbox, OneDrive, Google Drive) wie beim Spiegeln, und jede Einstellung bleibt später änderbar. Je Ziel gibt es zwei
**Ablagearten**, auch gemischt in einem Job:
- **mit Zeitreise:** Am Ziel liegt in `aktuell` der Stand der Quelle als lesbare Kopie; geänderte und gelöschte Dateien wandern nach
  `versionen\<Zeitpunkt>\…`. **`versionen` wächst ohne Ausdünnen** – ältere Fassungen löscht ai.TRI nie von selbst, sie lassen sich dort
  von Hand löschen. Ist das Ziel voll, endet der Lauf mit „Ziel voll“ (`--cli job` 17) und dem Hinweis auf `versionen`; reicht der Platz
  schon vorher nicht, ändert der Lauf nichts, bricht er mitten im Kopieren ab, setzt der nächste Lauf fort. Ein Zeitreise-Ziel braucht
  keine Bestätigung wie ein Spiegel (es löscht nichts).
- **verschlüsselt** (mit **restic**, mitgeliefert unter `tools\restic.exe`, siehe [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)): Am Ziel
  ist weder Job-Name noch Quellpfad noch Dateiname lesbar. Das **Kennwort gilt je Job**; ai.TRI erzeugt es (Vorgabe) oder man gibt es
  zweimal ein (mindestens 12 Zeichen). Es liegt nur auf diesem Rechner für diesen Windows-Benutzer geschützt (DPAPI), nie in der
  Job-Datei, in Protokollen oder Befehlszeilen. Ein leerer Ordner wird beim ersten echten Lauf eingerichtet; eine **vorhandene Sicherung**
  lässt sich mit ihrem Kennwort verbinden, alles andere im Ordner wird abgelehnt.

Das **Notfallblatt** (HTML-Seite zum Drucken, A4) enthält Kennwort, Ziele und die Befehle, mit denen sich die Sicherung **ohne ai.TRI**
mit restic zurückholen lässt; ai.TRI behält keine Kopie. **Ohne Bestätigung des Notfallblatts läuft kein verschlüsseltes Ziel** – weder
aus dem Fenster noch nach Zeitplan, beim Anstecken, über `--job` oder `--cli job`; restic startet dann gar nicht. **„Kennwort ändern …“**
im Job-Dialog wechselt das Kennwort an allen verschlüsselten Zielen (alle müssen erreichbar sein, der Job darf nicht laufen); danach sind
die Ziele wieder unbestätigt und brauchen ein neues Notfallblatt. Das Kennwort liegt je Windows-Benutzer in einer eigenen, geschützten
Datei – bei einem gemeinsamen (portablen) Einstellungsort ersetzt kein Benutzer das des anderen. Fehlt es auf einem Rechner oder für
diesen Benutzer, zeigt die Zielzeile „Kennwort fehlt“; „Kennwort eingeben …“ im Fenster „Daten sichern“ nimmt es vom Notfallblatt – auch,
wenn das abgelegte Kennwort die Sicherung nicht mehr öffnet (etwa nach einem Kennwortwechsel auf einem anderen Rechner).
**„Wiederherstellen …“** holt einen Stand eines verschlüsselten Ziels – alles oder eine Quelle – als Auftrag der Warteschlange **nur in
einen leeren Ordner** zurück; ein nicht leerer Ordner wird abgelehnt, auch wenn er sich erst kurz vor dem Start füllt. Zeitreise- und
Spiegelziele lassen sich **vergleichen** (Vergleichsansicht über den Dateilisten, Titel „Vergleich … ↔ … (nur lesen)“); F5 auf einer
Zeile der Zielseite **holt eine Kopie** dieser Datei bzw. dieses Ordners in einen Ordner, ohne Vorhandenes zu überschreiben. **Beim Anstecken des Laufwerks sichern** (Job-Dialog) startet den Lauf,
sobald der USB-Datenträger eines lokalen Ziels angesteckt wird – dafür muss der **Infobereich** laufen; hält gerade ein anderer Lauf die
Sperre, versucht er es jede Minute erneut, nach 30 Minuten kommt eine Meldung.
Kommandozeile: `ai.TRI.exe --cli job <Name|Id> [ziel=…] [full=1] [dryrun=1]` läuft für Spiegel- und Sicherungs-Jobs; neu sind die
Rückgabewerte **20** (Kennwort fehlt, ist nicht lesbar oder falsch) und **21** (am Ziel liegt nicht die gebundene Sicherung), 4 auch,
wenn restic für ein verschlüsseltes Ziel fehlt, 19 auch bei nicht bestätigtem Notfallblatt (Vorrang 16 > 17 > 18 > 20 > 21 > 19 > 14 >
15 > 13 > 0). **Die `jobs.json` des CSS ArchiveManagers wird nicht mehr gelesen** (sie bleibt unverändert liegen); `data=` gibt nur noch
eine Warnzeile aus. Eigene Abkürzungen und den Ideenspeicher übernimmt der Befehl „Aus dem CSS ArchiveManager übernehmen …“ (nur in der
Befehlspalette). Der Quelltext des ArchiveManagers unter `legacy/` ist entfernt; seine Geschichte bleibt über die Tags `archivemanager-*`.
Prüfliste für den Test von Hand: [docs/Pruefliste-Sichern.md](docs/Pruefliste-Sichern.md).

**Version 0.7.5 – Umbenennen per Klick wie im Explorer:** Ein Klick mit der linken Maustaste auf den **Namen** des Eintrags, der schon
vorher allein gewählt war, öffnet nach der **Doppelklickzeit von Windows** (Mauseinstellung) das Feld zum Umbenennen direkt in der Zeile –
derselbe Weg wie F2, mit denselben Prüfungen und Rückgängig. Ein Doppelklick in dieser Zeit öffnet den Eintrag stattdessen. Kein Umbenennen
mit Strg oder Umschalt, wenn mehrere Einträge markiert sind, beim Ziehen, mit der rechten Maustaste, auf Symbol oder anderen Spalten und beim
ersten Klick, der das Fenster oder die Liste erst aktiviert. Wird bis dahin gerollt, ein anderer Eintrag gewählt, etwas markiert, eine Taste
gedrückt oder der Ordner neu geladen, unterbleibt das Umbenennen. Im Feld ist bei Dateien der Name ohne Endung markiert, bei Ordnern alles;
**Eingabe oder ein Klick daneben übernimmt** den Namen (bisher brach der Klick daneben ab, das gilt jetzt auch für F2), **Esc** bricht ab.
Ein getipptes Zeichen, das in Dateinamen verboten ist, kommt wie im Explorer gar nicht erst ins Feld; stattdessen erscheint der Hinweis
„Ein Dateiname darf keines der folgenden Zeichen enthalten: \ / : * ? " < > |“.

**Version 0.7.4 – Kopieren auf virtuelle Laufwerke:** Kopieren (F5) und Verschieben (F6) auf Laufwerksbuchstaben, die ein virtuelles
Dateisystem bereitstellt – etwa **Cloud-Einbindungen wie CloudMounter mit Dropbox als Laufwerk** – scheiterten bisher mit „Unzulässige
Funktion (Code 1)“, obwohl der Explorer dieselben Dateien kopiert. Solche Laufwerke können einzelne Schritte nicht, die ai.TRI für ein
sicheres Kopieren nutzt. Jetzt gilt: Die Meldung sagt lesbar, dass das Laufwerk den Vorgang nicht unterstützt, und der Fehlerdialog nennt
den **Schritt, der scheiterte** (Lesen, Anlegen der Teildatei, Schreiben, Schreiben auf den Datenträger, Prüfsumme, Zeiten und Attribute,
Umbenennen …); derselbe Schritt steht im Programmprotokoll (`Protokolle\ai.TRI.log`) – dort nur mit Laufwerk und Fehlerart, ohne Datei- oder Ordnernamen. Das Verstecken der Teildatei ist nur noch Kosmetik,
die Zeiten setzt ai.TRI wie der Explorer über die offene Datei. **Zeiten und Attribute können auf solchen Laufwerken verloren gehen** – die
Daten sind trotzdem vollständig; dann steht einmal je Auftrag und Laufwerk ein Hinweis, der nennt, was fehlt („Zeiten …“, „Attribute …“ oder „Zeiten/Attribute
auf diesem Laufwerk nicht übernommen“); stimmt beides, gibt es keinen. Kann das Laufwerk nicht bis auf den Datenträger schreiben, löscht Verschieben die Quelle erst, wenn die Prüfsumme der Kopie
mit der Quelle übereinstimmt. Kann es die fertige Teildatei auch nach drei Wiederholungen nicht umbenennen, schreibt ai.TRI neue Dateien auf
diesem Laufwerk für den Rest des Auftrags wie der Explorer direkt unter ihrem Namen – nur, wenn es den Namen noch nicht gibt; scheitert dabei
etwas, wird die halbe Datei gelöscht, Erfolg gibt es erst nach Größenprüfung (und Prüfsumme, wenn eingeschaltet). Eine vorhandene Datei
ersetzt ai.TRI auch dort nur durch Umbenennen, nie durch vorheriges Löschen; geht das nicht, bleibt sie unverändert und der Dialog nennt
den Schritt „Umbenennen“. Auf normalen Laufwerken (NTFS, Netzlaufwerke) ändert sich nichts.

**Version 0.7.3 – In Terminal öffnen: Ordnermenü, Shell-Wahl, Administrator:** „In Terminal öffnen“ steht jetzt auch im
Rechtsklickmenü eines Ordners („Ordner im Terminal öffnen“), es gibt eigene Einträge „In Terminal öffnen (Administrator)“, und unter
**Einstellungen › Terminal** lassen sich Shell (Windows PowerShell 5.1, PowerShell 7, Eingabeaufforderung, Git Bash), Windows Terminal ja/nein,
dessen Profil und zusätzliche Parameter wählen; der Ordner des anderen Panels steht in der Shell als `AITRI_OTHER` (Einzelheiten unter
*Terminal, Eigenschaften, Windows-Kontextmenü*). **Sicherheitskorrektur:** Bis 0.7.2 konnte ein Ordnername mit `;` (etwa „Fotos; calc“) im
Windows Terminal einen weiteren Befehl starten. Jetzt wird kein Ordnername mehr als Befehl gelesen: ai.TRI übergibt Ordner und `AITRI_OTHER` ohne Administrator nur als
Arbeitsordner und Umgebung des Prozesses, als Administrator als geschützten Text; `cmd.exe`, `powershell.exe` und Windows Terminal startet es
immer mit vollem Pfad aus dem Systemordner bzw. den festen Installationsorten, nie aus dem geöffneten Ordner.

**Version 0.7.2 – Fortschritt und Abbruch beim Spiegeln:** „Jetzt ausführen“, „Abgleichlauf“ und der Probelauf im Fenster „Spiegeln
(Daten verteilen)“ laufen jetzt in diesem Prozess als Auftrag in der **Warteschlange** von ai.TRI: Sie zeigt das Ziel („Ziel 2/3: NAS – …“), die
gerade übertragene Datei und die Bytes samt Restzeit. Ein **echter Lauf lässt sich abbrechen** – in der Warteschlange oder mit
„Abbrechen“ im Fenster; was erledigt ist, bleibt, das laufende Ziel steht im Verlauf als „abgebrochen“, die übrigen Ziele beginnen nicht,
und alle Sperren werden frei. Läuft gerade ein **anderer** Spiegel-Job oder Sicherungsauftrag (z. B. über die Kommandozeile),
**wartet** ein von Hand gestarteter Lauf sichtbar („wartet auf anderen Lauf“, abbrechbar) und beginnt, sobald der andere fertig ist; läuft
**derselbe** Job schon in einem anderen Prozess, entfällt der Lauf sofort („Der Job … läuft gerade – dieser Lauf entfällt.“). Läufe nach
**Zeitplan**, beim Start von ai.TRI und über die Kommandozeile warten nicht: Sie entfallen ohne Spuren (kein Verlauf, kein Protokoll,
letzter Lauf unverändert). Nur Läufe nach Zeitplan versucht der Zeitplaner **bald erneut**; ein Lauf beim Start wird nicht wiederholt,
`--job` endet mit 3 und `--cli job` mit 15 („läuft bereits“). Lässt sich die Sperrdatei nicht öffnen, endet der Lauf mit einer klaren
Meldung, statt zu warten. Ein Lauf eines **einzelnen Ziels** (`--cli job … ziel=…`) zählt nicht als Termin des Jobs und ersetzt in der
Meldung nur die Zeile dieses Ziels – Warnungen der anderen Ziele bleiben stehen. Der Probelauf schreibt Verlauf („Probelauf“) und
Protokoll, ändert aber nie den Zustand des Jobs und zählt nie als Termin. Der Abgleichlauf ist jetzt eine Option des Laufs selbst statt
einer Anforderung für den nächsten Lauf; vor einem Abgleichlauf zeigt die Bestätigung wie bisher den Probelauf
des Abgleichs, also alles, was er am Ziel löschen würde (auch von Hand dort Hinzugefügtes). Bei `--cli job` ist `full=1` zusammen
mit `dryrun=1` wie bisher ein Probelauf des Abgleichs; die Bestätigung vor dem ersten Lauf (0.7.1) gilt auf allen Wegen unverändert.

**Version 0.7.1 – Bestätigung vor dem ersten Lauf:** Ein Spiegel löscht am Ziel, was nicht in der Quelle liegt. Deshalb läuft ein Ziel
jetzt erst, wenn es **bestätigt** ist: „Jetzt ausführen“ bzw. „Abgleichlauf“ im Fenster „Spiegeln (Daten verteilen)“ macht für jedes
noch nicht bestätigte Ziel zuerst einen **Probelauf** und zeigt dann je Ziel, wie viele Dateien kopiert, geändert und **gelöscht** würden
(gezählt wird jede Löschung des echten Laufs, auch die alte Schreibweise umbenannter Dateien und beim Abgleichlauf, was am Ziel von Hand
dazukam – bei Google Drive, das Groß-/Kleinschreibung unterscheidet, auch eine Datei, die es in der Quelle nur in anderer Schreibweise
gibt), mit den ersten 20 zu löschenden Pfaden. „Bestätigen und spiegeln“ speichert die Bestätigung und startet den Lauf; „Abbrechen“
speichert nichts und startet nichts. Bestätigen lassen sich nur Ziele, deren Probelauf gelang; hat sich der Job seit dem Probelauf
geändert, wird nichts bestätigt. Die Bestätigung gilt für Art, Konto und Ort des Ziels und die Quellen des Jobs: **Ändert sich etwas
davon** – auch in der Job-Datei von Hand –, ist das Ziel wieder unbestätigt. Ein echter Lauf ohne Fenster (Zeitplan, Start von ai.TRI,
Infobereich, `--job`, `--cli job`) **lässt unbestätigte Ziele aus** und meldet je Ziel „Name: Das Ziel … ist noch nicht bestätigt …“;
die Liste im Fenster zeigt „nicht bestätigt“ mit dem Grund (neues Ziel bzw. Ort oder Quellen geändert). Ein Probelauf braucht keine
Bestätigung und bestätigt nichts. Rückgabewerte: Bei `--job` ergibt „alle Ziele unbestätigt“ 2, „ein Teil unbestätigt“ 1; bei
`--cli job` gibt es den neuen Wert **19** („Ziel nicht bestätigt“, Vorrang 16 > 17 > 18 > 19 > 14 > 15 > 13 > 0); ein Spiegelziel aus
einer alten `jobs.json` des ArchiveManagers ließ sich nicht bestätigen und lief über `--cli job` bis 0.7.5 nur noch als Probelauf (sonst 19);
seit 0.8.0 liest `--cli job` gar keine `jobs.json` mehr, sondern nur noch Jobs „Spiegeln“ und „Daten sichern“ (siehe *Version 0.8.0*). Der
Job-Editor zeigt je Ziel „bestätigt“ bzw. „nicht bestätigt“ und lehnt zwei Ziele mit derselben Kennung oder demselben Namen ab; ein von
Hand so bearbeiteter Job läuft gar nicht (ungültig, `--job` 2). **Wichtig beim Update:** Spiegel-Jobs aus Version 0.7.0 sind
noch nicht bestätigt – jedes Ziel braucht **einmal** „Jetzt ausführen“ und die Bestätigung, sonst lassen geplante Läufe es aus.

**Version 0.7.0 – Daten verteilen: Spiegeln:** Ein Ordner lässt sich jetzt als **Job** spiegeln. Menü „Daten verteilen“ › „Spiegeln …“
öffnet das Fenster **„Spiegeln (Daten verteilen)“** mit allen Spiegel-Jobs, ihrem letzten Lauf und dem Ergebnis je Ziel; der Job-Editor
legt Name, Quelle, Ziele und Zeitplan fest. Ziele sind **lokale Ordner, Netzordner, Dropbox,
OneDrive und Google Drive**; die Cloud-Konten verwaltet das Fenster **„Cloud-Konten“** (anmelden, neu anmelden bei abgelaufener
Anmeldung, abmelden, solange kein Ziel das Konto nutzt). Der **Probelauf** zeigt, was ein Lauf ändern würde, ohne am Ziel etwas zu
ändern. Ein regulärer Lauf vertraut dem lokalen Stand; der **Abgleichlauf** vergleicht das Ziel vollständig und holt auch dort von Hand
gelöschte oder geänderte Dateien nach. Für Aufgabenplanung und Skripte gibt es `ai.TRI.exe --cli job <Name> [ziel=…] [full=1] [dryrun=1]`
mit den **Rückgabewerten des ArchiveManagers** (0 in Ordnung, 2 falscher Aufruf, 3 Job oder Ziel nicht gefunden, 4 rclone fehlt, 5 Jobs
nicht lesbar, 13 Fehler, 14 Ziel nicht erreichbar, 15 läuft bereits, 16 Anmeldung, 17 Speicher voll, 18 gesperrt; seit 0.7.1 auch
19 Ziel nicht bestätigt).
**Vorsicht:** Ein Spiegel **löscht am Ziel, was in der Quelle nicht (mehr) liegt.** Seit Version 0.7.1 läuft deshalb jedes Ziel erst nach
einer **Bestätigung** des Probelaufs (siehe *Version 0.7.1*); auch dann nur in **leere oder eigene Zielordner** spiegeln.
Neu sind außerdem **Updates direkt aus dem Programm** (siehe *Updates*): Noch ist kein Signaturschlüssel eingebaut, deshalb bietet ai.TRI
noch keine Updates an – bis dahin von Hand aktualisieren. Und bei der Cloud-Anmeldung steht das **Kennwort der rclone-Konfiguration
nicht mehr in der Umgebung** des Browsers, den rclone öffnet: rclone bekommt es über eine benannte Pipe, die nur der angemeldete Benutzer
lesen kann und die nach dem ersten Lesen schließt.

**Version 0.6.1 – Kleinigkeiten:** Neu ist das Programmprotokoll `Protokolle\ai.TRI.log`: Start und Ende, Warnungen und Fehler, KI-Aufrufe und Job-Läufe, nie Dateiinhalte (öffnen über die Befehlspalette „Programmprotokoll öffnen“; siehe *Einstellungen (portabel)*). Im Prüffenster sagt das Kästchen in der Kopfzeile, ob ein Klick alle markiert oder die Markierung
aufhebt, der Hinweis nennt Strg+Pfeil und Leertaste für nicht benachbarte Befunde, und eine neue Auswahl während der Abfrage meldet kein
„Abgebrochen.“ mehr. Im Planfenster hört der Bildschirmleser, ob eine Aktion angehakt ist; solange „Ablehnen“ läuft, wird nichts anderes
entschieden, und der Fokus bleibt in der Planliste, wenn neue Pläne kommen. Ein Claude-Desktop-Eintrag mit „/“ im Pfad gilt als aktuell.
Prüfsummendateien werden über die ganze Datei auf ihre Kodierung geprüft, und „Nicht lesbar“ zählt jede unlesbare Zeile. Im Formular der
eigenen Übersichten ist bei deutscher Ländereinstellung der Punkt in 1.234 das Tausendertrennzeichen (siehe *Eigene Übersichten*).

**Version 0.6.0 – KI-Aufräum-Hinweise (Stand 6):** Das Prüffenster kann die KI um Aufräum-Hinweise bitten: Kopien, ältere Fassungen,
Installations- und Download-Reste, temporäre und alte große Dateien. Zu finden unter „Weitere Prüfungen ▾“ → „KI-Aufräum-Hinweise …“ und
in der Befehlspalette („KI-Aufräum-Hinweise …“); der Befehl steht in keinem Menü der Menüleiste und hat keine Taste. Gesendet werden nur **Namen und
Merkmale**: relativer Pfad, Größe, Datum und Endung von höchstens 400 Dateien, Kandidaten zuerst – **kein Inhalt**. Vorher fragt der
gemeinsame Zustimmungsdialog (er gehört zum Prüffenster, Esc darin heißt Abbrechen). Ohne eingerichteten KI-Anbieter ist die Funktion
gesperrt, ebenso „KI beim Kürzen“. Einzelheiten unter *Prüfen (Archivtauglichkeit)*. Dazu zwei Verbesserungen am Prüffenster: Es ist ab
dem Start jeder Aktion beschäftigt (auch während der Abfrage der Auswahl; Esc bricht eine hängende Abfrage ab), beim Öffnen wird nur
noch einmal abgefragt, und eine neue Auswahl wird selbsttätig geprüft.

**Version 0.5.3 – Menüleiste:** Die Bereichsleiste unter der Titelleiste ist jetzt eine klassische **Menüleiste**, so niedrig wie unter
Windows üblich. Die Menütitel sind die Funktionsbereiche – **Dateien, Belege, Wissen, Ziele & Aufgaben, Daten verteilen, Resilienz** – mit
denselben Einträgen wie bisher, dahinter **Ansicht** (Neu laden, Versteckte Dateien, Flache Ansicht, Schnellansicht, Spalten wählen,
Sortieren nach Name, Endung, Datum, Größe, Seiten tauschen) und **Hilfe** (Befehlspalette, Tastenbelegung, Letzten Fehler erklären (KI),
Nach Updates suchen, Über ai.TRI). Rechts neben jedem Eintrag steht seine Taste aus der geltenden Tastenbelegung. Was gerade nicht geht,
erscheint blass und nennt den Grund als Hinweis (Auswählen zeigt ihn in der Meldungszeile); Geplantes („kommt noch“) bleibt ausgegraut. Bedienung per Tastatur wie unter Windows: **Alt** allein oder **F10** holt die Leiste in den Fokus (Pfeiltasten, Eingabe,
Esc gibt den Fokus dorthin zurück, wo er vorher war; F10 noch einmal schließt die Leiste), **Alt+unterstrichener Buchstabe** öffnet ein Menü direkt – Da**t**eien Alt+T, **B**elege Alt+B, **W**issen Alt+W, **Z**iele & Aufgaben
Alt+Z, Daten vertei**l**en Alt+L, **R**esilienz Alt+R, **A**nsicht Alt+A, **H**ilfe Alt+H (englisch: Files Alt+F, Documents Alt+O,
Knowledge Alt+K, Goals & tasks Alt+G, Distribute data Alt+I, Resilience Alt+R, View Alt+W, Help Alt+H). Die Buchstaben sind so gewählt,
dass keine Tastenvorlage sie mit Alt belegt (die Vorlage „Windows Explorer“ hat Alt+D, Alt+E, Alt+N, Alt+P, Alt+V); wer selbst eine
Alt+Buchstabe-Taste vergibt, behält seinen Befehl, solange die Dateiliste den Fokus hat (im Suchfeld oben rechts gilt die
Zugriffstaste). AltGr, Strg+Alt und Umschalt+Alt öffnen die Leiste nicht. Liegt F10 auf einem eigenen Befehl, gilt der Befehl. **Strg+1 bis Strg+6** (Mac
Cmd+1 bis Cmd+6) öffnen weiter die Menüs der Bereiche; die Ziffern, die bisher bei gehaltener Strg-Taste in den Knöpfen erschienen, gibt es
nicht mehr – der Tooltip des Menütitels nennt die Taste.

**Version 0.5.2:** In der Befundliste von „Prüfen“ hat jede Zeile ein Kontrollkästchen, die Kopfzeile eines für alle bzw. keinen
(teilweise markiert: unbestimmt). Angekreuzt heißt markiert – ein Klick aufs Kästchen oder die Leertaste ändert nur diese Zeile.

**Version 0.5.1:** Die Einstellungen von „Prüfen“ (Grenzwerte, Ziele, Ablage, Abkürzungsliste) werden im Hintergrund gespeichert –
liegt der Einstellungsordner auf einem hängenden Netzlaufwerk, friert das Fenster dabei nicht mehr ein.

**Stand 5 (Version 0.5.0) – zip, Werkzeuge, eigene Übersichten, MCP-Server** (siehe die gleichnamigen Abschnitte):

- **zip-Archive wie Ordner:** Eingabe auf einer `.zip`-Datei zeigt ihren Inhalt im Panel (nur lesend), Strg+Bild↓ öffnet auch `.docx`,
  `.xlsx`, `.jar` … als Archiv; Ansehen, Schnellansicht, Kopieren ins andere Panel, Eigenschaften der Einträge, Suchen nach Namen im
  geöffneten zip (Alt+F7; Suche von außen und Suchindex gehen nicht hinein). **Packen** (Alt+F5) und
  **Entpacken** (Alt+F9) über die Warteschlange, sicher gegen präparierte Einträge, rückgängig mit Strg+Z.
- **Ordnergrößen:** die Leertaste markiert und berechnet die Größe eines Ordners, „Alle Ordnergrößen“ (Alt+Umschalt+Eingabe) die aller
  Ordner – im Hintergrund, abbrechbar.
- **Prüfsummen** (SHA-256, MD5, SHA-1) erstellen und prüfen im Format von `sha256sum`.
- **In Terminal öffnen** (Strg+Umschalt+T), **Eigenschaften** (Alt+Eingabe) und **Weitere Optionen (Windows)** – das Explorer-Kontextmenü
  (Strg+Umschalt+F10, Umschalt+Rechtsklick oder letzter Eintrag des eigenen Menüs), ohne dass eine hängende Erweiterung ai.TRI blockiert.
- **Eigene Übersichten** aus Bausteinen (Filter, Liste, Gruppen, Kreuztabelle, Kennzahlen) im Übersichtsfenster, auch als Kopie der
  eingebauten Rechnungsübersichten; ehrlich gerechnet (keine Summen über Währungen hinweg, leere Felder werden genannt), Strg+Z.
- **ai.TRI als MCP-Server** (Vorgabe aus): KI-Programme wie Claude Desktop und Claude Code lesen in freigegebenen Ordnern und – nur wenn
  freigegeben – die Belegdaten einzelner Mandanten; ändern geht nur über **Pläne**, die man im Planfenster bestätigt (nie überschreiben,
  nie endgültig löschen, ein Strg+Z für den ganzen Plan); jeder Zugriff steht im **Verlauf** (ohne Inhalte).
- **Nach Updates suchen** (Befehlspalette, Infofenster) prüft, lädt und installiert neue Versionen aus dem Programm – nur mit gültiger
  Signatur des Herausgebers (siehe *Updates*).
- **Feinschliff** aus Stand 4 und 4.1 (u. a. Texte, CSV-Export gegen Formeln geschützt, Rücknahme mit fremdem Inhalt in einem neu
  angelegten Ordner), Selbsttests `zip` und `overview`.

Noch **nicht** enthalten: ein bestehendes zip ändern, Passwörter für verschlüsselte zips, andere Archivformate (7z, rar …), Belegdaten
über ein KI-Programm ändern (Ausbaustufe C), Verknüpfungen, Stapel-PDFs zerlegen (später).

## Voraussetzung

- Windows 10 oder 11, 64 Bit
- **.NET 10 Runtime (x64)** – die „.NET Runtime“ genügt, die „.NET Desktop Runtime“ enthält sie ebenfalls:
  <https://dotnet.microsoft.com/download/dotnet/10.0>
- Zum Bauen: .NET 10 SDK
- Für die KI (freiwillig): ein Schlüssel eines Anbieters (z. B. Anthropic) oder ein lokal laufendes Modell (z. B. Ollama)
- Für die Texterkennung des Belegeingangs nichts weiter: Tesseract liegt dem Paket bei (`tools\tesseract`, siehe *Texterkennung*).

## Start

1. `ai.TRI-<Version>-win-x64.zip` herunterladen. Wer mag, vergleicht die Prüfsumme mit der auf der Release-Seite
   (PowerShell: `Get-FileHash ai.TRI-0.6.1-win-x64.zip -Algorithm SHA256`).
2. Entpacken – an einen beliebigen Ort, auch auf einen USB-Stick. Es gibt keinen Installer und keine Einträge in der Registry
   (einzige Ausnahme: der Autostart des Infobereichs, wenn man ihn einschaltet – siehe *Infobereich und Autostart*).
3. `ai.TRI.exe` im Ordner `ai.TRI` starten.

**Hinweis „unbekannter Herausgeber“:** Das Programm ist nicht signiert. Windows SmartScreen meldet deshalb beim ersten Start
„Der Computer wurde durch Windows geschützt“. Mit **Weitere Informationen → Trotzdem ausführen** startet es. Wer der Datei nicht
traut, baut das Programm aus dem Quelltext selbst (siehe *Bauen*).

Entfernen: ai.TRI im Infobereich beenden (Menü des Symbols → „Beenden“), in den Einstellungen „Infobereich bei jeder Anmeldung starten“
ausschalten (sonst bleibt der Autostart-Eintrag stehen), dann den Ordner löschen (und, falls benutzt, `%APPDATA%\ai.TRI`).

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
| `ki-consent.json` | gemerkte Zustimmungen („für diese Funktion nicht mehr fragen“) und die Erlaubnis jedes Jobs, je mit dem Ziel des Anbieters |
| `ki-usage-<jjjj-MM>.json` | Verbrauch je Monat: Anfragen, Tokens und geschätzte Kosten je Anbieter und Modell |
| `secrets.dat` | die Schlüssel der KI-Anbieter, mit Windows (DPAPI) für den angemeldeten Benutzer verschlüsselt |
| `Belegdaten.db` | Belegdaten aus dem Belegeingang (SQLite): je abgelegtem Beleg Typ, Mandant, Beträge, Nummern, Daten, Zählerstände mit Sicherheit und Fundstelle. Enthält sensible Daten – gehört in die Sicherung. In die Dokumente selbst schreibt ai.TRI nichts |
| `Jobs\<Name>.json` | Einstellungen eines Jobs (Belegeingang) |
| `Jobs\<Name>\` | Ordner des Jobs: Listen, Zustand und Protokolle (siehe unten) |
| `searches.json` | die zuletzt benutzten Suchen (höchstens 20; löschbar in der Gruppe „Suche“) |
| `Index\` | der Suchindex: `index.db` (SQLite, mit `index.db-wal`/`-shm`), `Ocr\` (erkannte Texte, je Prüfsumme eine Datei), `writer.lock`. Nur, wenn der Einstellungsordner auf einem lokalen Laufwerk liegt – sonst in `%LOCALAPPDATA%\ai.TRI\Index` (siehe *Suche → Index*) |
| `Übersichten\<Name>.json` | eigene Übersichten, je Übersicht eine Datei (Bausteine, ohne Pfade; siehe *Eigene Übersichten*); `Übersichten\.verlauf\` hält die vorigen Fassungen für Strg+Z |
| `mcp.json` | Einstellungen „KI-Programme (MCP)“: Server erlaubt, freigegebene Ordner mit Rechten, Belegdaten und Mandanten (siehe *ai.TRI als MCP-Server*) |
| `MCP-Plaene\<Nummer>.json` | Pläne von KI-Programmen mit ihrem Stand (wartet, ausgeführt, abgelehnt, abgelaufen …) |
| `MCP-Verlauf\<jjjj-MM>.jsonl` | Verlauf der MCP-Anfragen, eine Datei je Monat, ohne Inhalte; Dateien älter als zwölf Monate löscht ai.TRI |
| `Protokolle\ai.TRI.log` | Programmprotokoll aller ai.TRI-Prozesse dieses Einstellungsorts (Fenster, Infobereich, `--job`): Start und Ende mit Version, Warnungen und Fehler, unbehandelte Ausnahmen, Abbrüche (z. B. Suche mit Grund), Durchgänge des Suchindex, KI-Aufrufe (Funktion, Anbieter, Modell, Art der Daten, Dauer, Tokens, Ergebnis) und Job-Läufe – nie Dateiinhalte, Antworten der KI, Suchbegriffe oder Schlüssel. Ab 1 MB wird weitergereicht (`ai.TRI.1.log` … `ai.TRI.4.log`, höchstens 5 MB). Öffnen: Befehlspalette „Programmprotokoll öffnen“ oder *Über ai.TRI → Programmprotokoll*; der Pfad steht unter Einstellungen → Speicherort. Kein Protokoll im Selbsttest und ohne beschreibbaren Einstellungsordner |

Im Ordner eines Jobs (`Jobs\<Name>\`):

| Datei | Inhalt |
|---|---|
| `Transfer.json` | je Datei im Transferordner: Zustand, Vorschlag der KI mit Begründung, Markierungen, Zeitpunkte |
| `Verarbeitet.json` | jeder verarbeitete Scan (SHA-256, Zeitpunkt, Name im Transfer, Ziel im Archiv) – daran erkennt der Job Doppelte |
| `Versuche.json` | Fehlversuche der Texterkennung je Scan (beim dritten kommt er in den Fehlerordner) |
| `Originale.json` | wann jedes Original in den Ordner „Originale“ kam. Danach – nicht nach der Änderungszeit der Datei – richtet sich, wann es in den Papierkorb geht (Vorgabe nach 30 Tagen). Nur was hier steht, läuft ab; andere Dateien im Ordner „Originale“ bleiben unberührt |
| `Gelernt.json` | jede Freigabe: Vorschlag der KI, endgültiger Name und Ordner, ob korrigiert |
| `Absender.txt` | die Absenderliste des Jobs, je Zeile `Langform=Kurzform` |
| `Archiv.json` | Archivbestand: Ordner und Dateinamen unter der Archivwurzel (keine Inhalte) |
| `Zustand.json` | letzter Lauf, Meldung, Originale, die ohne Papierkorb auf die Rückfrage warten |
| `Text\<SHA-256>.txt` | erkannter Text eines Belegs, bis er abgelegt oder verworfen ist; steht sein Beleg nicht mehr in der Vorschlagsliste, löscht ihn der nächste Lauf |
| `Protokolle\JJJJMMTT-hhmmss.csv` | Protokoll je Lauf (`;`-getrennt: Zeit, Datei, Schritt, Ergebnis, Grund, alter und neuer Name, Ziel) |

Daneben können `*.lock`-Dateien liegen (`undo.jsonl.lock`, `ki-usage-<jjjj-MM>.json.lock`, `ki-consent.json.lock`,
`secrets.dat.lock`, `Jobs.lock`, `tray.lock`, in den Ordnern der Jobs `run.lock` und andere): Sperrdateien, mit denen sich mehrere
laufende Programme beim Schreiben abwechseln. Sie bleiben liegen und sind harmlos (ebenso eine nach einem Absturz liegengebliebene
`*.lock.wait`, mit der ein wartendes Programm um Vortritt bittet). Eine unlesbar gewordene Datei wird nicht still ersetzt, sondern als
Sicherung aufbewahrt (`<Name>.defekt.json`, bei `secrets.dat`, den Verbrauchsdateien und den Listen der Jobs
`<Name>.defekt-<Zeitstempel>`). Ausnahme `undo.jsonl`: dort werden einzelne unlesbare Zeilen übergangen (sie bleiben stehen), alle
übrigen Aktionen gelten weiter. Eine defekte Job-Datei wird gemeldet und nie überschrieben; ihr Name bleibt belegt.

**Beschädigte Verbrauchsdatei:** Liegt neben `ki-usage-<jjjj-MM>.json` des laufenden Monats eine `.defekt-…`-Sicherung (oder ist die
Datei selbst unlesbar), ist der Verbrauch des Monats nicht verlässlich gezählt. Solange ein Monatslimit eingestellt ist, sendet der
Belegeingang dann nichts an entfernte Anbieter (er fragt nie im Fenster nach, auch nicht bei „Jetzt abarbeiten“ und „Neu vorschlagen“):
Er meldet „Verbrauchsdatei beschädigt – Läufe ohne Fenster senden nichts, bis sie geprüft ist“, die Belege warten im Transferordner.
Die übrigen KI-Funktionen zählen den Monat weiter wie bisher. Abhilfe: die `.defekt-…`-Datei ansehen und danach löschen. Ist nur die
Monatsdatei selbst unlesbar (noch keine `.defekt-…`-Datei), sie ansehen und reparieren oder beiseitelegen – oder eine KI-Funktion im
Fenster benutzen: Beim nächsten Zählen legt ai.TRI die kaputte Datei als `.defekt-…` beiseite, die dann wie oben zu prüfen und zu löschen
ist.

`secrets.dat` lässt sich nur unter demselben Windows-Benutzer auf demselben Rechner entschlüsseln: Wer den Ordner auf einen anderen
Rechner mitnimmt (USB-Stick), gibt die Schlüssel dort neu ein. Die Schlüssel stehen nie im Klartext auf der Platte, in keiner anderen
Datei und in keinem Export.

## Bedienung

- **Zwei Panels**; das aktive hat einen farbigen Rahmen, **Tab** wechselt. Jedes Panel hat eigene Tabs (Strg+T, Strg+W, Strg+Tab).
- **Eingabe** öffnet einen Ordner (eine Datei mit dem Standardprogramm, ein zip wie einen Ordner), **Rücktaste** geht eine Ebene nach oben.
- **Lostippen filtert** die Liste: einfach Buchstaben tippen; Rücktaste löscht ein Zeichen, **Esc** leert den Filter.
  Alt+Buchstabe springt zum nächsten Eintrag mit diesem Anfangsbuchstaben, ohne zu filtern.
- **Markieren** mit Einfg oder Leertaste (der Cursor rückt weiter; die Leertaste berechnet auf einem Ordner zusätzlich seine Größe, siehe
  *Ordnergrößen*), nach Muster mit Num + / Num -, umkehren mit Num *. In der Vorlage „Windows Explorer“ markieren Einfg und Strg+Leertaste, die Leertaste markiert mit Ordnergröße.
  Befehle wirken auf die markierten Einträge, sonst auf den unter dem Cursor.
- **Befehlspalette Strg+P** (auch über das Feld „Befehl suchen …“ in der Titelleiste): jeden Befehl per Name oder Suchwort finden und
  ausführen; daneben steht seine Taste. Mit eingerichteter KI versteht sie auch ganze Sätze (siehe *KI*).
- **Maus-Zurück/Vor** (Daumentasten) wirken auf das Panel unter dem Zeiger; die Knöpfe ◀ ▶ ↑ in der Pfadleiste und das × am Tab sind der
  Mausweg zu Alt+←, Alt+→, Rücktaste und Strg+W. Steht die Schreibmarke in einem Textfeld (Befehlszeile, Adresszeile), bleiben die
  Maustasten ohne Wirkung.
- **Umbenennen** mit **F2** oder wie im Explorer per **Klick auf den Namen** des schon gewählten Eintrags (siehe *Version 0.7.5*): das Feld
  erscheint in der Zeile, bei Dateien ist der Name ohne Endung markiert, bei Ordnern alles; **Eingabe** oder ein Klick daneben übernimmt,
  **Esc** bricht ab.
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
  Rückfrage beim Papierkorb, Vorgaben für Kopieren und Verschieben, Programme zum Ansehen und Bearbeiten, KI, Jobs (Infobereich bei
  jeder Anmeldung starten), **Suche** (Knopf „Suchorte und Index verwalten …“, siehe *Suche → Einstellungsgruppe „Suche“*), **KI-Programme
  (MCP)** (Knopf „KI-Programme (MCP) verwalten …“, siehe *ai.TRI als MCP-Server*). Spalten wählt der Befehl „Spalten wählen“.
- **Suchen Alt+F7**, **flache Ansicht Strg+B**, **Ordner vergleichen Umschalt+F2**: siehe die eigenen Abschnitte unten. Das **Suchfeld**
  oben rechts (Strg+F, Strg+E) sucht im Ordner samt Unterordnern nach Namen bzw. mit „Inhalt“ im Dateitext; im zip sucht es nur nach Namen.
- **Tastenbelegung** (Befehlspalette → „Tastenbelegung“): Vorlagen „Commander“, „Mac-tauglich“ und „Windows Explorer“, Export und
  Import als JSON.
- **Belegeingang** (Befehlspalette → „Belegeingang öffnen“, „Belegeingang: neuer Job …“): siehe *Belegeingang*.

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
- **Strg+Z überspringt**, was sich gerade nicht zurücknehmen lässt (die Vorprüfung scheitert, oder die Rücknahme wartet schon in der
  Warteschlange), und bietet die neueste Aktion an, die geht. Die Rückfrage nennt die übersprungenen vor ihren übrigen Hinweisen –
  höchstens fünf Zeilen, dann „… und n weitere“ –; Standardknopf ist dann „Abbrechen“. Ältere Aktionen erreicht man auch über den
  Verlauf.
- Dauert die Vorprüfung länger als 300 ms (z. B. ein großer Ordner auf einem NAS), erscheint ein **Wartehinweis mit „Abbrechen“**
  (Esc); abgebrochen wird nichts bewegt. Ein zweites Strg+Z während der Prüfung startet keine zweite.
- **Belegeingang:** Eine Freigabe (Umbenennen und Verschieben aller freigegebenen Belege, dazu neue Ordner) ist **eine** Aktion,
  ebenso alles, was ein automatischer Lauf ablegt. Strg+Z im Hauptfenster legt die Belege in den Transferordner zurück; ein dabei neu
  angelegter Ordner wandert in den Papierkorb – auf einem Laufwerk ohne Papierkorb (z. B. NAS) bleibt er stehen (er steht dort als
  eigene Aktion „… Ordner angelegt“ im Verlauf, die Strg+Z überspringt). Die zurückgeholten
  Belege erscheinen in der Vorschlagsliste erst nach dem nächsten Lauf wieder, mit dem Hinweis „zurückgeholt – bitte prüfen“; sie
  werden nie vorbelegt und nie automatisch abgelegt.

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

## Suche

**Alt+F7** (Vorlage „Mac-tauglich“: Cmd+F; Befehlspalette „Suchen“) öffnet den Suchdialog – ganz per Tastatur, Eingabe sucht, Esc
bricht ab, **↓** im Textfeld zeigt die zuletzt benutzten Suchen (bleiben über Neustarts erhalten, nur lokal in `searches.json`).

- **Enthält Text** (Inhalt, Suchsprache unten), **Name** als Muster mit `*`/`?` (mehrere mit `;`), Teilwort oder regulärer Ausdruck,
  **Größe** von/bis (z. B. `500 KB`, `2 MB`), **Geändert** von/bis oder Zeitraum (heute, letzte 7 bzw. 30 Tage, dieses Jahr), **Typ** (alle,
  Dokumente PDF/Word, Ordner, eigene Endungen), **Attribute** (schreibgeschützt, versteckt, System, Archiv). Größe, Datum und Typ wirken
  wie beim Filter.
- **Wo:** aktueller Ordner mit Unterordnern (Vorgabe), alle Suchorte oder die markierten Ordner. **Index verwenden** (Vorgabe an); aus:
  alle Dateien werden frisch gelesen (langsamer). Gibt es für den Ordner keinen Index, sagt der Dialog das und bietet **„Für diesen Ordner
  einen Index anlegen“** an (nimmt ihn als Suchort auf); die Suche selbst läuft gleich ohne Index.

**Suchsprache für „Enthält Text“:**

| Eingabe | findet |
|---|---|
| `Kündigung Frist` | Dokumente, in denen beide Wörter vorkommen (Reihenfolge und Seite egal) |
| `"drei Monate"` | genau diese Wortfolge (auf einer Seite; ein Zeilenwechsel zählt wie ein Leerzeichen) |
| `Kündigung -Strom` | „Kündigung“, aber nicht „Strom“ |
| `Miete oder Pacht` | eines von beiden (bei englischer Oberfläche auch `or`) |

Groß- und Kleinschreibung zählt nicht, Umlaute werden nicht umgeschrieben („ä“ findet nicht „ae“). Wörter ab 3 Zeichen werden auch als
Wortteil gefunden („kündig“ findet „Kündigungsfrist“), kürzere nur als ganzes Wort. Alle übrigen Zeichen sind wörtlich gemeint – `R-1043`,
`AND`, `NEAR(`, `*` sind ganz normale Suchtexte, mit und ohne Index mit demselben Ergebnis.

**Ergebnis:** Die Treffer erscheinen laufend in einem neuen **Listen-Tab „Suche: <Begriff>“** im aktiven Panel (siehe *Listen-Tabs*) mit
den Spalten Name, Ordner, Fundstelle (Ausschnitt mit hervorgehobenem Suchwort, bei PDF mit „Seite 2: “), Größe und Geändert; sortiert
nach Ordner, dann Name (umsortierbar). Ist das Panel schmal, fallen Spalten weg – Attribute, Erstellt, Endung, dann schon die
Fundstelle (vor Größe, Geändert und Ordner); ein breiteres Fenster zeigt sie wieder. Darüber die **Kopfzeile** „Begriff · Ort · mit Index bzw. ohne
Index · Dauer · n Treffer“ – im Lauf „sucht …“ mit **Abbrechen**; **Esc** bricht ebenso ab, Gefundenes bleibt (dann „unvollständig“). Kamen Namen über Everything, sagt die
Kopfzeile das. **Strg+R** sucht erneut. **F3** auf einem Treffer öffnet immer den eingebauten Betrachter mit dem gelesenen Text des
Dokuments (Seiten getrennt) und dem Suchbegriff als Suchtext; **F7** dort springt zum nächsten Vorkommen.

### Lücken und „Text erkennen“

Eine Suche verschweigt nicht, was sie **nicht** durchsucht hat: Unter den Treffern steht die **Lückenzeile** „N Dateien nicht durchsucht“.
Ein Klick darauf (oder Befehlspalette „Nicht durchsuchte Dateien“) zeigt die Dateien je Grund, aufklappbar: Scan ohne Textebene · Scan,
Text erkannt – keiner gefunden · verschlüsselt/geschützt · zu groß · Format nicht unterstützt · nicht lesbar · Ort nicht erreichbar · Index
noch unvollständig.

- **Text erkennen** (Knopf in der Lückenliste, Befehl „Text erkennen (Scans im Suchergebnis)“): liest Scans ohne Textebene mit der
  Texterkennung des Belegeingangs (Tesseract) – **nur in den Index**. Die Datei selbst bleibt **unverändert** (auch ihr Änderungsdatum;
  auch signierte PDFs und E-Rechnungen). Das geht für Scans in einem Suchort, läuft als Auftrag in der Warteschlange (Fortschritt,
  Anhalten, Abbrechen) und wird je Prüfsumme (SHA-256) gemerkt: Umbenennen, Verschieben oder eine Kopie erkennt nichts neu. Der erkannte
  Text liegt in `Index\Ocr\<SHA-256>.txt`.
- Findet die Erkennung auf allen Seiten keinen Text (leere Seiten), wird das vermerkt – Grund „Scan, Text erkannt – keiner gefunden“ – und
  nicht bei jeder Suche wiederholt; **Erneut erkennen** (Knopf bzw. Befehl „Erneut erkennen (Scans ohne erkannten Text)“) versucht es
  ausdrücklich noch einmal.
- PDFs mit mehr als 2.000 Seiten werden nicht erkannt (sie werden abgelehnt, statt nach 2.000 Seiten abzuschneiden – bekannte Abweichung
  vom Konzept).

### Index

- **Was hinein kommt:** für alle Dateien der Suchorte Name, Ordner, Größe, Änderungsdatum und Attribute; **Text** für **PDF, Word (.docx)
  und Textdateien (.txt, .md, .csv)** – Textdateien sind über das Konzept (nur PDF und .docx) hinaus dabei. Altes Word (.doc), Excel
  und PowerPoint kommen nicht hinein. Je Datei höchstens 2.000 Seiten und 5 Mio. Zeichen; was darüber hinausgeht, wird abgeschnitten und
  als „gekürzt“ vermerkt. Seitenumbrüche bleiben erhalten (Seitenzahl im Treffer); .docx und Textdateien haben keine Seiten.
- **Suchorte** stehen in der Einstellungsgruppe „Suche“ (Befehl „Suchorte verwalten“), samt Unterordnern und mit Ausschlüssen je Suchort.
  Ausgeschlossene Ordner fehlen bei „alle Suchorte“; sucht man im aktuellen oder in markierten Ordnern, werden sie ohne Index mit
  durchsucht.
  Verknüpfungen, Junctions und symbolische Links werden nicht verfolgt; versteckte und Systemordner (auch Papierkörbe) werden übersprungen
  (Schalter, Vorgabe an). Hat ein Belegeingang-Job einen Archivordner, weist ai.TRI einmal darauf hin, ihn als Suchort aufzunehmen – von
  selbst aufgenommen wird nichts.
- **Aufbau und Pflege:** Nach dem Hinzufügen baut ai.TRI den Index im Hintergrund auf (Fortschritt in der Auftragsleiste „Index: 1.240 von
  8.300“; Befehl „Index anhalten oder fortsetzen“ hält das Lesen der Dokumenttexte an). Gesucht werden kann währenddessen (Hinweis „Index
  noch unvollständig“). Solange ai.TRI läuft, überwacht es die Suchorte; dazu kommt ein **Abgleich** beim Start und alle 15 Minuten
  (Größe und Änderungszeit), der auch Änderungen findet, die bei geschlossenem ai.TRI oder auf Netzlaufwerken ohne verlässliche
  Überwachung passierten. „Index jetzt aktualisieren“ stößt ihn sofort an.
- **Nicht erreichbar** (Netzlaufwerk getrennt, USB-Stick abgezogen; nach etwa 10 Sekunden ohne Antwort): der Index bleibt, Treffer
  daraus tragen „Ort nicht erreichbar“, gelöscht wird nichts, bis der Ort wieder da ist.
- **Mehrere Fenster:** Den Index schreibt immer nur das erste Hauptfenster (Sperre `writer.lock`); weitere Fenster suchen normal, ändern
  Suchorte und Index aber nicht (die Gruppe „Suche“ sagt, warum) und übernehmen das Schreiben, sobald das erste beendet wird. Der
  Infobereich-Prozess (`--tray`) pflegt den Index nicht; was er ablegt, holt der Abgleich beim nächsten Fensterstart nach.
- **Ort:** `Index\` im Einstellungsordner, wenn dieser auf einem lokalen Laufwerk liegt; liegt er auf einem Netz- oder Wechsellaufwerk
  (z. B. USB-Stick), dann `%LOCALAPPDATA%\ai.TRI\Index` – SQLite ist dort nicht verlässlich. Ort und Größe zeigt die Gruppe „Suche“.
- **Löschen:** „Index dieses Suchorts löschen“ und „Gesamten Index löschen“ (Gruppe „Suche“) löschen Einträge und erkannte Texte;
  Suchorte, die noch in den Einstellungen stehen, werden danach neu aufgebaut (auf Rückfrage, sonst bleibt das Lesen der Texte angehalten).
  Wer einen Index nicht mehr will, entfernt den Suchort – dann verschwinden seine Einträge samt den erkannten Texten, die nur er benutzt.
- **Beschädigt:** Eine beschädigte Datenbank wird nicht still verworfen, sondern in `index.defekt-<Zeitstempel>.db` umbenannt (Hinweis), und
  der Index wird neu aufgebaut.
- **Datenschutz:** Der Index enthält den Text der Dokumente. Er bleibt **nur lokal**: er wird nie gesendet, nie an eine KI gegeben und
  steht nicht in exportierten Einstellungen (eigener Ordner, nie in `settings.json`). Er ist **nicht verschlüsselt** – geschützt wie die
  übrigen Einstellungen über das Benutzerprofil. Ort sichtbar, jederzeit löschbar.
- **Lesen der Texte:** nur im abgeschotteten Leseprozess `aitri-docreader.exe` (siehe *Abgeschottete Hilfsprozesse*), mehrere Dateien je
  Prozess, Neustart nach 200 Dateien, nach jedem Fehler und nach jeder Grenze. Höchstens **2 Leseprozesse je ai.TRI-Prozess** für Index
  und Suche ohne Index zusammen – mit zwei offenen Fenstern also bis zu 4. Der Index liest mit niedriger Priorität, die Suche ohne Index
  mit normaler.

### Everything

Ist [Everything](https://www.voidtools.com) installiert und gestartet, beantwortet es **reine Namenssuchen ohne Index** sofort (eine
Inhaltssuche prüft dann nur dessen Treffer). ai.TRI spricht dafür das dokumentierte Fensterprotokoll von Everything (IPC) selbst; von
Everything wird **nichts mitgeliefert** und nichts installiert. Dabei gelten **Everythings eigene Ausschlüsse** – was Everything nicht
erfasst, fehlt sonst im Ergebnis. Deshalb liest ai.TRI je Ort zur Probe dessen oberste Ebene selbst: weicht Everything dort ab (oder kennt
es den Ort nicht, z. B. ein Netzlaufwerk), wird der Ort selbst durchlaufen. Die Kopfzeile nennt „Namen über Everything – dessen
Ausschlüsse gelten“. Abschaltbar in der Gruppe „Suche“: **„Everything für die Namenssuche verwenden“** (Vorgabe an). Ohne Everything geht
alles, nur langsamer.

### Einstellungsgruppe „Suche“

Über Einstellungen (Strg+,) → „Suchorte und Index verwalten …“ oder den Befehl „Suchorte verwalten“: Suchorte hinzufügen (Pfad oder
Ordnerauswahl) und entfernen (mit Rückfrage – sein Index wird gelöscht), Ausschlüsse je Suchort, Zustand je Suchort („vollständig“,
„1.240 von 8.300“, „nicht erreichbar“), **Versteckte und Systemordner überspringen**, **Everything für die Namenssuche verwenden**, Ort und
Größe des Index, Index je Suchort bzw. gesamt löschen, zuletzt benutzte Suchen löschen. Änderungen wirken sofort und werden gleich
gespeichert.

## Listen-Tabs

Suchergebnis und flache Ansicht sind **Listen-Tabs**: Jeder Eintrag kennt seinen vollen Pfad, gleiche Namen aus verschiedenen Ordnern
sind verschiedene Einträge. Die gewohnten Befehle wirken auf die Einträge (Ansehen, Bearbeiten, Kopieren, Verschieben, Löschen,
Umbenennen, Mehrfach-Umbenennen, Pfad kopieren, Markieren, Filtern, Sortieren, Schnellansicht, Rückgängig).

- Neue Spalte **„Ordner“**: der Ordner relativ zum Ausgangsordner der Suche bzw. der flachen Ansicht (sonst der volle Ordnerpfad);
  sortierbar (**Strg+F8** „Nach Ordner sortieren“) und ausblendbar, nur in Listen-Tabs.
- **Gehe zu Ordner des Eintrags** (**Umschalt+Eingabe**; Vorlage „Mac-tauglich“ zusätzlich Cmd+Umschalt+↑) öffnet den Ordner des Eintrags
  als neuen Tab im selben Panel, mit dem Cursor auf der Datei.
- **Kopieren/Verschieben (F5/F6)** aus einem Listen-Tab legt die Dateien standardmäßig **flach** in den Zielordner (gleiche Namen laufen in
  den üblichen Konfliktdialog). Mit **„Ordnerstruktur beibehalten“** (Alt+B) kommt jede Datei mit ihrem Pfad relativ zum Ausgangsordner an;
  fehlende Ordner werden angelegt und gehören zur selben Rückgängig-Aktion (beim Verschieben nur dort, wo das Ziel einen Papierkorb hat –
  sonst bleiben sie nach der Rücknahme leer stehen). Einträge, die schon in ihrem Zielordner liegen, werden ausgelassen (die Meldung nennt
  die Zahl).
- Befehle, die einen Zielordner brauchen (z. B. „Neuer Ordner“), gibt es dort nicht – sie sagen warum.
- Was ai.TRI selbst löscht, verschiebt oder umbenennt, verschwindet bzw. wird nachgeführt; Änderungen anderer Programme zeigt erst
  **Strg+R** (sucht bzw. liest neu). Tab-Titel „Suche: <Begriff>“ bzw. „Flach: <Ordner>“; Listen-Tabs werden beim Beenden nicht gemerkt.

## Flache Ansicht

**Strg+B** (Mac-tauglich: Cmd+B; Befehl „Flache Ansicht“) zeigt alle **Dateien** aller Unterordner des aktuellen Ordners in einer Liste
(Listen-Tab „Flach: <Ordner>“, Ordner selbst erscheinen nicht); **Strg+B** noch einmal kehrt zur Ordneransicht zurück, der Cursor steht
auf dem Ordner, der die aktuelle Datei enthält. Eingelesen wird im Hintergrund und stückweise sichtbar; **Esc** bricht ab, die Teilliste
bleibt mit Hinweis stehen. Ein nicht lesbarer Unterordner steht in der Statuszeile („unvollständig“). Wie beim Index werden Links und
Junctions nicht verfolgt und versteckte und Systemordner nach dem Schalter der Gruppe „Suche“ übersprungen; die Ausschlüsse der Suchorte
gelten hier nicht. Liegt der Ordner in einem fertig aufgebauten Suchort, steht die Liste sofort aus dem Index da und wird danach mit dem
Ordner abgeglichen. Ziel: 100.000 Dateien lokal, Sortieren und Filtern unter 200 ms.

## Ordner vergleichen und angleichen

**Umschalt+F2** (Mac-tauglich: Cmd+Umschalt+K; Befehl „Ordner vergleichen“) vergleicht die aktuellen Ordner des linken und rechten Panels.
Die **Optionen** werden gemerkt: Unterordner einbeziehen (Vorgabe an), Verschobene und umbenannte erkennen (an), Inhalt vergleichen
(aus; gleiche Größe und gleiches Datum zusätzlich über die Prüfsumme bestätigen), 1 Stunde Versatz ignorieren (aus; für FAT/exFAT nach dem
Wechsel der Sommerzeit), Ausschlüsse als Namensmuster (Vorgabe `Thumbs.db; desktop.ini; ~$*`). Die Zeittoleranz beträgt fest 2 Sekunden;
Groß-/Kleinschreibung zählt wie im Dateisystem (Windows: nicht).

| Symbol | Zustand | Bedeutung |
|---|---|---|
| = | gleich | gleicher Pfad, gleiche Größe, Datum innerhalb der Toleranz (mit „Inhalt vergleichen“: Inhalt gleich) |
| ◀ / ▶ | links neuer / rechts neuer | gleicher Pfad, Datum verschieden |
| ≠ | verschieden | gleicher Pfad und Datum, aber Größe bzw. Inhalt verschieden |
| ← / → | nur links / nur rechts | kein Gegenstück, auch nicht als verschobene Datei; ein Ordner, der ganz auf einer Seite liegt, ist **eine** Zeile (aufklappbar) |
| ⇄ | verschoben/umbenannt | gleicher Inhalt unter anderem Pfad (auch nur andere Schreibweise); zeigt beide Pfade |
| ⇉ | Ordner umbenannt/verschoben | ein ganzer Ordner liegt drüben unter anderem Pfad: **eine** Zeile, aufgeklappt die Abweichungen darin |
| ◇ | Typ verschieden | links Datei, rechts Ordner oder umgekehrt |
| ⚠ | nicht lesbar | Lesefehler mit Seite und Grund |

- **Verschobene:** nur Dateien gleicher Größe über 0 Byte, verglichen über SHA-256 (Prüfsummen nur für diese Kandidaten, nicht gespeichert);
  leere Dateien gelten nie als verschoben. Mehrere gleiche Dateien (Dubletten) werden nach Ähnlichkeit der Namen gepaart, überzählige
  bleiben „nur links/rechts“ mit „Duplikat von …“ (bei sehr vielen gleichen Dateien – über 250.000 möglichen Paaren je Gruppe – wird
  näherungsweise gepaart; der Inhalt stimmt trotzdem).
- **Umbenannte Ordner:** Ein Ordner gilt als umbenannt bzw. verschoben, wenn mindestens 90 % der Dateien des **größeren** der beiden Ordner
  (0,9 × max(Dateien links, Dateien rechts)) und mindestens 2 Dateien mit gleichem relativem Namen und Inhalt übereinstimmen. Kamen drüben
  mehr als 10 % Dateien dazu, erscheinen die Dateien deshalb einzeln als verschoben. Besteht der alte Ordner auch drüben noch, gilt er nicht
  als umbenannt. Verschachtelte Fälle werden von oben nach unten aufgelöst.
- **Ansicht** über beiden Panels (die Panels bleiben darunter): Kopf „Vergleich links ↔ rechts (Optionen)“ mit Zählern je Zustand – ehrlich
  „unvollständig“, wenn etwas nicht gelesen wurde –, Spalten Links · Größe · Geändert · Zustand · Rechts · Größe · Geändert · Aktion ·
  Hinweis. Die Liste füllt sich laufend; eine Seite, die 10 Sekunden nicht antwortet, gilt als nicht erreichbar.
- **Tasten:** ↑ ↓ Bild↑ Bild↓ Pos1 Ende wählen; → / ← / Eingabe klappen Ordnerzeilen auf und zu; **Tab** wechselt die Seite; **F3** (bzw.
  die Taste von „Ansehen“) öffnet die Datei der gewählten Seite im Betrachter; **Alt+0** schaltet „nur Unterschiede“ (Vorgabe an),
  **Alt+1 … Alt+9** die Zustände (links neuer, rechts neuer, verschieden, nur links, nur rechts, verschoben, Ordner umbenannt, Typ
  verschieden, nicht lesbar); **Strg+C** kopiert die gefilterte Liste als Text (Formeln neutralisiert wie in der CSV), **Strg+S**
  speichert sie als CSV; **Esc** bricht einen laufenden Vergleich ab (die Zeilen bleiben) bzw. schließt die Ansicht. In der Vorlage
  „Mac-tauglich“ Cmd statt Strg. Solange die Ansicht offen ist, ruhen die übrigen Befehle (auch die Befehlspalette).
- **Export (Strg+S):** Vorschlag `Vergleich-JJJJMMTT-hhmm.csv` im linken Ordner; eine vorhandene Datei wird nur nach Rückfrage (Vorgabe Nein)
  ersetzt. UTF-8 mit BOM, `;`-getrennt, Pfade relativ, Formeln neutralisiert wie im Protokoll des Belegeingangs. Der **Kopf ist fest
  deutsch** (technisch), egal in welcher Sprache die Oberfläche steht (`Links;Zustand;Rechts;Größe links;Geändert links;Größe rechts;Geändert rechts;Hinweis`), der **Zustand** steht in der Sprache
  der Oberfläche mit dem Symbol dahinter („links neuer (◀)“ bzw. „left newer (◀)“ – nie mit „=“ vorn, das ein Tabellenprogramm als Formel
  läse), **Datum und Zeit in Ortszeit** (`JJJJ-MM-TT hh:mm:ss`) – wer die Datei
  mit einem Skript liest, sollte das wissen.

**Angleichen:** In der Spalte **Aktion** steht je Zeile, was geschehen soll; **Leertaste** wechselt zur nächsten erlaubten Aktion,
**Umschalt+Leertaste** zurück: → nach rechts kopieren bzw. überschreiben, ← nach links, ✕ links bzw. rechts löschen, ⇄ Gegenseite gleich
benennen bzw. verschieben (bei verschobenen Dateien und umbenannten Ordnern – ein Ordner wird als **ein** Ordner umbenannt), nichts tun.

- **Vorbelegung „Beide ergänzen“** (Vorgabe, löscht nie): nur links und links neuer → nach rechts; nur rechts und rechts neuer → nach links;
  alles andere (verschieden, verschoben, Typ verschieden, nicht lesbar) → nichts tun. **Strg+T** schaltet auf **„Rechts wie links“**
  (Spiegeln, nur ausdrücklich): rechts wird wie links, was nur rechts liegt, wird dort gelöscht. Löschen ist sonst nie vorbelegt.
- **Strg+Eingabe** zeigt die **Vorschau** mit Zählern (Kopieren →/←, Verschieben, Löschen, Überschreiben, Datenmenge) und der Liste aller
  Aktionen; Überschreiben und Löschen sind hervorgehoben. Wird gelöscht oder überschrieben, ist **Abbrechen** der Standardknopf – Eingabe
  führt dann nie aus (Alt+A „Angleichen“). **Angeglichen wird nur, was der Filter zeigt**: ausgeblendete Zeilen bleiben unverändert (die
  Vorschau nennt ihre Zahl).
- Ausgeführt wird als **ein** Auftrag „Angleichen“ in der Warteschlange und als **eine** Rückgängig-Aktion (Strg+Z – auch in der Ansicht;
  danach wird neu verglichen, Filter und Vorlage beginnen von vorn). Eine Datei, die überschrieben wird, und alles, was gelöscht wird,
  geht vorher **in den Papierkorb**. Auf einer Seite **ohne Papierkorb** (z. B. Netzlaufwerk) sagt die Vorschau, wie viele Aktionen sich
  nicht rückgängig machen lassen und dass das Angleichen dann nicht als Ganzes in einem Schritt zurückgenommen werden kann; „Angleichen“
  geht erst nach dem Kästchen **„Ich habe verstanden“**, und endgültig gelöscht bzw. überschrieben wird nur, was in dieser Vorschau
  genannt war.
- **Nie still überschrieben:** Vor jeder Aktion prüft ai.TRI, ob sich Quelle oder Ziel seit dem Vergleich geändert haben (Größe, Datum);
  liegt am Ziel inzwischen etwas, das der Vergleich nicht kannte, oder fehlt ein Zielordner, wird der Eintrag **übersprungen** – die übrigen
  laufen weiter. Danach werden die betroffenen Zeilen neu bestimmt; übersprungene tragen ihren Grund in der Spalte „Hinweis“.
- Kopiert wird mit dem Kopierkern (Teildateien, Datum und Attribute werden übernommen).

## zip-Archive

- **Öffnen:** Eingabe auf einer `.zip`-Datei zeigt ihren Inhalt im Panel wie einen Ordner, mit Unterordnern; die Pfadleiste zeigt
  `…\Archiv.zip\Ordner`, **Rücktaste** an der Wurzel des zip verlässt es. Dateien, die intern zip sind (`.docx`, `.xlsx`, `.jar` …), öffnet
  Eingabe weiter mit dem Standardprogramm; **Strg+Bild↓** („Als Archiv öffnen“, Mac-tauglich Cmd+Alt+↓) öffnet jede Datei als Archiv.
  Das Inhaltsverzeichnis wird im Hintergrund gelesen; auch bei 100.000 Einträgen stehen die ersten sofort da. Archive ohne eigene
  Ordnereinträge, mit `\` als Trenner oder mit Ordnern in verschiedener Schreibweise werden richtig zusammengesetzt; zip64 (über 4 GB, über
  65.535 Einträge) wird gelesen. Namen ohne UTF-8-Kennzeichen liest ai.TRI wie der Explorer in der Codepage 437.
- **Im geöffneten zip** wirken Ansehen (F3, Eingabe auf einer Datei), Schnellansicht (bis 64 MB je Eintrag), Kopieren (F5) bzw. Ziehen ins
  andere Panel (= entpacken), **Eigenschaften** (Alt+Eingabe: gepackte und entpackte Größe, Datum, verschlüsselt ja/nein, Pfad im zip),
  Suchen nach Namen innerhalb des zip, Filter, Sortieren, Markieren, Ordnergrößen und die flache Ansicht (Strg+B: alle Einträge).
  **Nur lesend:** Umbenennen, Löschen, Verschieben, Neuer Ordner und Kopieren in das zip gibt es nicht – sie sagen „zip-Archive lassen sich
  nicht ändern – neu packen (Alt+F5).“ Gestartet wird aus einem zip nichts.
- **Ansehen** entpackt den Eintrag in einen Temp-Ordner des Programms; die Kopie verschwindet, wenn der Betrachter schließt, der Ordner
  spätestens beim Beenden. Ein **zip im zip** lässt sich öffnen, wenn das innere bis 512 MB groß ist (sonst: erst entpacken).
- **Packen (Alt+F5; Mac-tauglich Cmd+Alt+P):** die markierten Dateien und Ordner (sonst die Cursorzeile) in ein neues zip im Ordner des
  **anderen Panels**. Der Dialog schlägt den Namen vor (Eintrag bzw. aktueller Ordner) und bietet die Komprimierung **Normal**, **Schnell**
  oder **Ohne Komprimierung**; die Pfade im zip sind relativ zum aktuellen Ordner, Namen werden als UTF-8 geschrieben, bei Bedarf zip64.
  Läuft als Auftrag (Fortschritt, abbrechbar – ein abgebrochenes zip wird gelöscht). Gibt es das Ziel schon, kommt der Konfliktdialog
  (Überschreiben legt das alte zip in den Papierkorb). **Strg+Z** legt das neue zip in den Papierkorb.
- **Entpacken (Alt+F9; Mac-tauglich Cmd+Alt+X):** die markierten zips (sonst die Cursorzeile) in den Ordner des **anderen Panels** –
  **direkt hinein** oder **in einen Unterordner** mit dem Namen des Archivs (Vorgabe, wenn das zip oben mehr als einen Eintrag hat). Im
  geöffneten zip entpackt Alt+F9 bzw. F5 die markierten Einträge. Gleiche Namen laufen in den gewohnten Konfliktdialog (auch zwei gleichnamige
  Einträge im selben zip), **Strg+Z** nimmt das Entpacken zurück wie ein Kopieren.
- **Sicherheit beim Entpacken:** Einträge mit `..`, absolutem Pfad, Laufwerksbuchstaben, UNC-Pfad, reservierten Namen (`CON`, `NUL` …)
  oder Zeichen, die Windows nicht erlaubt, werden **nicht** geschrieben – das Ergebnis nennt sie mit Grund. Vorher wird der freie Platz
  geprüft; entpackt sich ein Archiv auf mehr als das Hundertfache seiner gepackten Größe **und** über 10 GB („zip-Bombe“), fragt ai.TRI nach.
- **Verschlüsselte Einträge** (ZipCrypto, AES) tragen ein Schloss-Symbol; Ansehen und Entpacken melden „verschlüsselt – mit einem anderen
  Programm entpacken“. Einen Passwortdialog gibt es nicht.
- **Suchen im zip:** Alt+F7 in einem geöffneten zip sucht nach **Namen** innerhalb dieses zip (ein Namensfeld, keine Inhaltssuche). Eine
  Suche, die außerhalb startet, und der Suchindex gehen nie in zip-Archive hinein.

## Ordnergrößen

- Die **Leertaste** („Markieren und Ordnergröße“) markiert die Cursorzeile wie Einfg und rückt weiter; wird dabei ein **Ordner** markiert,
  berechnet ai.TRI seine Größe. Auf Dateien markiert sie nur. **Alle Ordnergrößen** (Alt+Umschalt+Eingabe; Mac-tauglich Cmd+Alt+S)
  berechnet die Größe aller Ordner der Ansicht.
- Gerechnet wird im Hintergrund, ein Ordner nach dem anderen: die Spalte „Größe“ zeigt „…“, dann die Größe; die Statuszeile zählt die
  Markierung mit. **Esc** in der Liste bzw. ein Ordnerwechsel bricht ab. War ein Unterordner nicht lesbar, steht „mind. …“ davor (der
  Tooltip sagt warum). Verknüpfungen, Junctions und symbolische Links werden nicht verfolgt – nichts zählt doppelt.
- Die Größe bleibt stehen, bis der Ordner neu geladen wird (**Strg+R**) oder die Dateiüberwachung eine Änderung am Ordner meldet. Die
  Überwachung sieht nur, was sich direkt im angezeigten Ordner ändert – ändert sich etwas tiefer in einem berechneten Ordner, kann die
  Größe veraltet sein, bis **Strg+R** neu lädt (danach die Größe neu berechnen). Sortieren nach Größe (Strg+F6) berücksichtigt berechnete
  Ordner. Im Suchergebnis, in der flachen Ansicht und im zip wirkt es ebenso (im zip aus dem
  Inhaltsverzeichnis).

## Prüfsummen

- **Prüfsummen erstellen** (Befehlspalette, Rechtsklickmenü; keine Taste): für die markierten Dateien (Ordner: alle Dateien darin). Im
  Dialog das Verfahren – **SHA-256** (Vorgabe), **MD5** oder **SHA-1** – und die Ausgabe: **eine gemeinsame Datei** (Vorgabe;
  `<aktueller Ordner>.sha256` bzw. `.md5`/`.sha1` im aktuellen Ordner) oder **je Datei eine Datei** (`<Datei>.sha256` daneben).
- **Format** wie `sha256sum`: je Zeile die Prüfsumme in Kleinbuchstaben, zwei Leerzeichen, der Pfad relativ zur Prüfsummendatei mit `/`;
  UTF-8 ohne BOM, Zeilenende LF. 7-Zip, `sha256sum` und die gängigen Werkzeuge lesen das.

  ```
  ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  Rechnungen/R-1043.pdf
  ```

- **Prüfsummen prüfen**: Eingabe auf einer `.sha256`-, `.md5`- oder `.sha1`-Datei fragt **Prüfen** (Vorgabe) oder **Öffnen**; der
  Befehl „Prüfsummen prüfen“ geht auch mit anderen Namen (das Verfahren ergibt sich dann aus der Länge der Prüfsumme). Gelesen werden auch
  Dateien anderer Werkzeuge: `*` vor dem Namen, `\` als Trenner, CRLF, BOM, UTF-16, Leerzeilen, `#`-Kommentare, Großbuchstaben. Das
  Ergebnis zeigt **OK**, **Abweichend**, **Fehlt** und **Nicht lesbar** mit Zählern, Probleme oben, mit Filter; **Strg+S** speichert es als
  Text.
- Beide laufen als Auftrag in der Warteschlange (Fortschritt in Bytes, abbrechbar); große Dateien werden gestreamt. Im zip gibt es sie
  nicht.

## Prüfen (Archivtauglichkeit)

Prüft Ordner und Dateien, ob sie sich so in ein Archiv- oder Cloud-Ziel übernehmen lassen (übernommen aus dem CSS ArchiveManager, bisher
nur unter Windows). Erreichbar im Rechtsklickmenü – „Prüfen (Archivtauglichkeit) …“ für die markierten Einträge bzw. die Zeile,
„Ordner prüfen (Archivtauglichkeit) …“ auf der freien Fläche für den Ordner des Tabs –, über das Menü „Resilienz“ der Menüleiste (Strg+6, Alt+R) und
die Befehlspalette („prüfen“, „archiv“). Ein schon offenes Prüffenster übernimmt eine neue Auswahl. Im zip geht Prüfen nicht (erst
entpacken), ebenso wenig „Ordner prüfen“ in einem Suchergebnis.

- **Ziele und Grenzwerte:** Archivziele (z. B. OneDrive/SharePoint, Windows, FAT32, Google Drive, macOS, Linux, iCloud) setzen die
  Grenzwerte für Pfadlänge, Namenslänge, Dateigröße, Ebenen und Elemente je Ordner; „Ablage unter“ rechnet einen späteren Zielpfad mit ein.
  Ziele, Grenzwerte und Ablage merkt sich `resilienz.ini` im Einstellungsordner. Wer Grenzwerte oder Ziele nach dem Prüfen ändert, sieht
  die Befunde neu bewertet, ohne dass neu eingelesen wird.
- **Befundliste** nach Kategorien (Filter mit Anzahl), Mehrfachauswahl (Strg/Umschalt+Klick, Strg+A, Umschalt+Pfeile) und
  Kontrollkästchen je Zeile (angekreuzt = markiert; ein Klick aufs Kästchen oder die Leertaste ändert nur diese Zeile, das Kästchen in der
  Kopfzeile markiert alle bzw. keinen), Rechtsklickmenü (auch Umschalt+F10); „In Dateien zeigen“ (Doppelklick, Eingabe) setzt im Hauptfenster den Cursor auf den Eintrag, „Als CSV …“ speichert
  für Excel. Aktionen wirken auf die markierten Befunde, ohne Markierung auf alle angezeigten.
- **Gespeicherte Befundliste:** erneutes Prüfen desselben Ordners zeigt die letzte Liste sofort mit „Stand vom …“; F5 liest neu ein.
  Eigene Änderungen im Dateimanager verwerfen die Liste; Änderungen anderer Programme erkennt ai.TRI nicht.
- **Bereinigen …** verschiebt Datenmüll (z. B. `Thumbs.db`, `desktop.ini`, `~$`-Dateien), leere Ordner und überzählige inhaltlich gleiche
  Dateien in den Ordner `Quarantaene` im Einstellungsordner (je Lauf ein Unterordner mit Datum und Uhrzeit, der Ursprungspfad wird
  nachgebildet) – nie den geprüften Ordner selbst, von inhaltlich gleichen Dateien bleibt je Gruppe immer eine.
- **Namen reparieren …**, **Namen kürzen …**, **Pfade kürzen …** mit Vorschlagsfenster (jede Zeile abwählbar, „Neu“ von Hand änderbar);
  gekürzt wird mit den Begriffen aus Einstellungen → Benennung (beim ersten Mal kommen die Abkürzungen der ArchiveManager-Werksliste dazu),
  auf Wunsch mit der KI („KI beim Kürzen“, gesendet werden nur Namen und der Name des Ordners).
- **KI-Aufräum-Hinweise …** (0.6.0; „Weitere Prüfungen ▾“ und Befehlspalette, in keinem Menü der Menüleiste, ohne Taste): die KI nennt Kopien, ältere
  Fassungen, Installations- und Download-Reste, temporäre und alte große Dateien. Nach der Zustimmung (der Dialog gehört zum Prüffenster)
  gehen nur **relativer Pfad, Größe, Datum und Endung** an die KI, höchstens 400 Dateien, Kandidaten zuerst (auffällige Namen, gleich große,
  alte große Dateien, bestimmte Endungen), **kein Inhalt**. Die Hinweise erscheinen als Kategorie „KI-Hinweis“ mit Begründung; die
  Meldungszeile nennt „x Hinweise aus y von z Dateien“ (y = gesendet, z = ansehbar). **Bereinigen** nimmt Hinweise nur, wenn sie markiert
  sind (die Rückfrage sagt es), verschiebt sie in die Quarantäne, und Strg+Z macht es rückgängig. Eine Datei, die sich seit dem Hinweis
  geändert hat, wird übersprungen, ebenso ein Hinweis auf die Datei, die beim selben Bereinigen als letzte Kopie einer Gruppe inhaltlich
  gleicher Dateien stehen bleibt (nur wenn die Zeilen dieser Gruppe mit bereinigt werden; zwei markierte Hinweise allein gehen beide in die
  Quarantäne). **Endgültig löschen** nimmt
  Hinweise nie. Die Hinweise bleiben nach erneutem Prüfen (F5), solange die Datei unverändert ist. Ohne eingerichteten KI-Anbieter ist der
  Eintrag gesperrt und nennt den Grund.
- **Wartezustand:** ab dem Start jeder Aktion (auch während der Abfrage der Auswahl, etwa auf einem Netzlaufwerk) sind alle Knöpfe und
  Menüpunkte des Prüffensters gesperrt; Esc bzw. „Abbrechen“ bricht eine hängende Abfrage ab. Eine neue Auswahl wird selbsttätig geprüft.
- **Endgültig löschen …** (Umschalt+F8, Umschalt+Entf) für markierte Befunde, mit Rückfrage.
- **Weitere Prüfungen ▾:** geschützte oder beschädigte Dateien finden (Kennwort, falsche Endung), inhaltlich gleiche Dateien finden
  (Gruppen, unabhängig von Name, Datum und Ordner), Verweise auf Dateien auflisten (ins Leere oder aus dem Ordner hinaus; ändert nichts).
- **Nachweis:** „Prüfsummenliste erstellen …“ schreibt eine SHA-256-Liste im Format von `sha256sum` (Vorschlag im Ordner
  `Pruefen\Nachweise` des Einstellungsordners); „Mit Prüfsummenliste vergleichen …“ meldet fehlende, veränderte und neu hinzugekommene
  Dateien, etwa an der Kopie am Archivziel.
- Jede ändernde Aktion ist **ein** Schritt für **Rückgängig** im Hauptfenster (Strg+Z), auch das Bereinigen.

Noch nicht enthalten: Verweise reparieren und übergroße Dateien verschieben (bis dahin über den Dateimanager). Die Prüfliste für den Test von
Hand steht in `docs/Pruefliste-Pruefen.md`.

## Terminal, Eigenschaften, Windows-Kontextmenü

- **In Terminal öffnen** (Strg+Umschalt+T; Mac-tauglich Cmd+Alt+T; auch im Menü der freien Fläche) öffnet im Ordner des aktiven Panels die unter
  *Einstellungen › Terminal* gewählte Shell; bei „Automatisch“ (Vorgabe) Windows Terminal, ohne Windows Terminal Windows PowerShell. Im Suchergebnis und in der flachen Ansicht gilt der Ordner der Cursorzeile, im zip der Ordner, in dem das zip liegt. (Ein
  Befehl aus der Befehlszeile, Strg+K, läuft bei „Automatisch“ mit `cmd /k`, sonst in der gewählten Shell.)
- Auf einem **Ordner** steht „In Terminal öffnen“ wie im Explorer auch im Rechtsklickmenü und öffnet diesen Ordner (Befehl „Ordner im
  Terminal öffnen“, per Taste belegbar).
- **Als Administrator**: eigene Einträge „In Terminal öffnen (Administrator)“ (freie Fläche und Ordner), nie als Vorgabe; Windows fragt per
  Benutzerkontensteuerung. Auf Netzlaufwerken gilt dann der Netzwerkpfad (erhöht gibt es die Laufwerksbuchstaben nicht).
- **Einstellungen › Terminal**: Shell (Automatisch, Windows PowerShell 5.1, PowerShell 7, Eingabeaufforderung, Git Bash – nur die
  installierten), im Windows Terminal öffnen ja/nein, Profil des Windows Terminals (leer: Standardprofil; Darstellung bleibt Sache des
  Profils), zusätzliche Parameter der Shell (etwa `-NoLogo -NoProfile`). In der Shell steht der Ordner des anderen Panels in der
  Umgebungsvariablen `AITRI_OTHER` (als Administrator nicht bei „Automatisch“ im Windows Terminal). PowerShell 7 und Git Bash findet
  ai.TRI nur an ihren festen Installationsorten (Programme, Store); Programme startet es immer mit vollem Pfad, nie aus dem geöffneten
  Ordner, und Ordnernamen nie als Befehl (auch nicht mit `&`, `;`, `%` oder Hochkommas im Namen). Als Administrator wird ein Ordner auf
  einem Netz- oder `subst`-Laufwerk als echter Pfad geöffnet; enthält ein Pfad ein `;`, öffnet die Shell dann ohne Windows Terminal.
- **Eigenschaften** (Alt+Eingabe; Mac-tauglich Cmd+I) öffnet das Eigenschaftenfenster von Windows für die Markierung bzw. die Cursorzeile –
  bei mehreren Einträgen das gemeinsame Fenster des Explorers. Im zip zeigt ai.TRI seine eigene Anzeige (siehe *zip-Archive*).
- **Weitere Optionen (Windows)**: das echte Kontextmenü des Explorers mit „Öffnen mit“, „Senden an“ und den Einträgen anderer Programme
  (z. B. 7-Zip, Editoren). Erreichbar als letzter Eintrag des eigenen Rechtsklickmenüs, mit **Umschalt+Rechtsklick** (dann auch mit den
  erweiterten Einträgen wie „Als Pfad kopieren“) und per Tastatur mit **Strg+Umschalt+F10** (Kontextmenütaste und Umschalt+F10 öffnen
  weiter das eigene Menü). Auf der freien Fläche bzw. auf „..“ erscheint das Menü des Ordners selbst („Neu“, „Einfügen“ …). Sind Einträge
  aus verschiedenen Ordnern markiert (Listen-Tab), gilt nur die Cursorzeile – mit Hinweis. Im zip gibt es das Menü nicht; auf dem Mac gibt
  es den Befehl nicht.
- Kein Hängen: Menü und Eigenschaftenfenster werden außerhalb der Oberfläche aufgebaut. Antwortet eine Erweiterung oder ein Netzlaufwerk
  nicht, kommt nach höchstens 5 Sekunden „Das Windows-Menü antwortet nicht …“ bzw. „Das Eigenschaftenfenster antwortet nicht …“; ai.TRI
  bleibt die ganze Zeit bedienbar.

## Updates

Befehlspalette → **„Nach Updates suchen“** (auch als Knopf im Infofenster) öffnet das Updatefenster. ai.TRI fragt die Veröffentlichungen
dieses Repositorys auf GitHub ab und bietet eine neuere Version nur an, wenn ihr **Manifest gültig signiert** ist. Ein Klick auf
**„Installieren und neu starten“** lädt das Paket, prüft es, beendet ai.TRI samt Infobereich und tauscht die Programmdateien aus; danach
startet die neue Version. Startet sie nicht binnen zwei Minuten, kommt der vorige Stand zurück. Beim Start fragt ai.TRI höchstens einmal
am Tag selbst nach und meldet eine neue Version in der Meldungszeile – installiert wird nie ohne Klick (Schalter im Updatefenster:
„Beim Start täglich prüfen“).

**Warum man dem Update trauen kann:**

- Jedes Release hat neben dem Zip ein **Manifest** (`ai.TRI-<Version>-win-x64.manifest.json`: Version, Dateiname, Größe, SHA-256 des
  Zips) und dessen **Signatur** (`….manifest.json.sig`, ECDSA P-256). Der öffentliche Schlüssel ist ins Programm eingebaut
  (`src/Aitri.Core/Updates/release-keys.txt`), den privaten hat nur der Herausgeber, nicht exportierbar und mit Kennwort im
  Windows-Schlüsselspeicher. Wer das GitHub-Konto oder ein Release übernimmt, kann deshalb kein Update unterschieben – die `.sha256` allein
  würde das nicht leisten, sie liegt auf demselben Server.
- Geprüft wird zweimal: im Programm vor dem Angebot und vor dem Download, und noch einmal im Hilfsprozess `aitri-updater.exe` aus dem
  installierten Programmordner, bevor er etwas anfasst – mit den Schlüsseln aus seinem eigenen, schon installierten Stand. Er hält das
  Paket dabei offen, sodass es niemand zwischen Prüfen und Entpacken tauschen kann.
- Nur eine **höhere Version** als die installierte, und nur, wenn die Version im signierten Manifest zum Release passt (kein Rückfall auf
  eine ältere, ebenfalls signierte Fassung). Nur HTTPS, nur dieses Repository, Weiterleitungen nur zu GitHub.
- Das Paket darf nur Dateien im Ordner `ai.TRI/` enthalten (keine Pfade nach außen) und muss `ai.TRI.exe`, `ai.TRI.dll` und
  `aitri-updater.exe` mitbringen.

**Was beim Austausch passiert:** Der Hilfsprozess wartet, bis ai.TRI und der Infobereich beendet sind (eine laufende MCP-Brücke für
Claude Desktop darf weiterlaufen), verschiebt den bisherigen Stand nach `<Programmordner>\.update-alt`, legt den neuen an seine Stelle
und startet ai.TRI. Der Ordner **`Einstellungen` und `portable.txt` bleiben unberührt**. Der vorige Stand wird beim nächsten Start
gelöscht. Protokoll des Hilfsprozesses: `%LOCALAPPDATA%\ai.TRI\Update\<Version>\updater.log`.

**Grenzen:** Liegt das Programm in einem schreibgeschützten Ordner (z. B. `C:\Program Files`), geht das Update nur von Hand – ein
Austausch dort bräuchte Administratorrechte, und ein erhöhter Prozess, der Dateien aus dem Benutzerprofil übernimmt, wäre ein Einfallstor.
Die erste Version mit Updater muss einmal von Hand installiert werden. Laufen noch Aufträge im Fenster, wartet man sie ab.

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
  fragen“ kommt die Rückfrage vor jedem Senden. Der Belegeingang fragt nicht bei jedem Senden, sondern einmal je Job (Vorautorisierung,
  siehe *Belegeingang*).
- **Eine Zustimmung gilt nur für das Ziel des Anbieters**, für das sie gegeben wurde: seine Art und Adresse (und ob die Daten im eigenen
  Netz bleiben). Ändert sich das Ziel – z. B. eine andere Adresse –, gilt sie nicht mehr: ai.TRI fragt wieder, und Jobs senden erst
  wieder, wenn ihre Vorautorisierung neu bestätigt ist (im Job-Fenster bzw. bei „Jetzt abarbeiten“). Zustimmungen aus Version 0.2.x
  kennen ihr Ziel noch nicht; nach dem
  Umstieg auf 0.3.0 wird deshalb einmal neu gefragt.
- **Nur das Nötigste**: gesendet werden Dateinamen, **keine vollständigen Pfade**. Was jede Funktion schickt:

  | Funktion | Gesendet wird |
  |---|---|
  | Befehlspalette in Alltagssprache | der eingegebene Satz (dazu feste Programmtexte: die Namen der Befehle, die Sortierschlüssel mit ihren Spaltennamen und das heutige Datum) |
  | Muster aus Sprache | die Beschreibung und bis zu 20 Namen aus dem Ordner bzw. der Vorschau als Beispiele |
  | Umbenennen nach Beispiel | die von Hand geänderten Zeilen (Name vorher und nachher) und eine Auswahl der übrigen Namen |
  | Namen aus dem Inhalt | je Datei ihr Name, der gelesene Text (höchstens 20.000 Zeichen der ersten 5 Seiten), die Hinweise und die Absenderliste; bei Scans ohne Text und bei Bilddateien Seitenbilder (höchstens 2 je Datei, längste Seite 1.600 Bildpunkte) |
  | Belegeingang | je Beleg der Name des Scans (ohne Ordner), der erkannte Text (höchstens 20.000 Zeichen der ersten N Seiten, Vorgabe 5), Vorlage, Hinweise und Absenderliste des Jobs, ausgewählte Beispiele aus Archiv und Korrekturen (Dateinamen mit Ordnerpfad relativ zur Archivwurzel, Vorgabe höchstens 30) und die Ordner unter der Archivwurzel (bei großen Archiven gekürzt); nur mit „Seitenbilder zusätzlich senden“ die Seiten als Bilder (150 dpi, längste Seite höchstens 1.600 Bildpunkte) |
  | Zusammenfassen (Datei) | der gelesene **Text** (höchstens 20.000 Zeichen der ersten 30 Seiten) und der Dateiname; nie Seitenbilder, bei Scans ohne Text nichts |
  | Zusammenfassen (Ordner) | der Name des Ordners (nie sein voller Pfad) und eine Liste der Einträge: Pfad relativ zum Ordner, Größe, Änderungsdatum (höchstens 300 Einträge, 2 Ebenen); nie ein Inhalt |
  | Ordner aufräumen | Namen, Größe und Änderungsdatum der Dateien direkt im Ordner (höchstens 300), die Namen der vorhandenen Unterordner und Ihre Vorgabe, wonach geordnet werden soll (ob Umbenennen erlaubt ist, steht dabei); nie ein Inhalt |
  | Fehler erklären | höchstens 5 Fehler: Art des Auftrags (ohne Zielordner), Art des Fehlers, Meldung und Pfad – Benutzerordner und Benutzername ersetzt (`~`, `%USERNAME%`) – und ob ein Netzlaufwerk beteiligt ist; nie ein Inhalt |

- Ein **lokaler** Anbieter ist in der Rückfrage als „bleibt im eigenen Rechner bzw. Netz“ gekennzeichnet.
- **Schlüssel** liegen nur in `secrets.dat`, mit Windows (DPAPI) für den angemeldeten Benutzer verschlüsselt – nie im Klartext, nie
  in `ki.json`, nie in einem Export. Die Umgebungsvariable `ANTHROPIC_BASE_URL` wird nicht beachtet: Anfragen an Anthropic gehen immer an
  die eingestellte Adresse (leer: `https://api.anthropic.com`).
- KI-Anfragen gehen über den **Proxy des Systems** (Windows-Einstellungen), wie bei anderen Programmen auch. **Umleitungen** auf eine
  andere Adresse befolgt ai.TRI nie (Schlüssel und Inhalte gingen sonst mit dorthin); stattdessen kommt eine Meldung.
- Ganz getrennt davon ist ai.TRI als **MCP-Server**: Dort fragt ein KI-Programm (z. B. Claude Desktop) bei ai.TRI an, und was es liest,
  geht an **dessen** Anbieter – ai.TRI sendet selbst nichts (siehe *ai.TRI als MCP-Server → Datenschutz*).

### Kosten, Verbrauch, Monatslimit

- Jede Antwort wird im Verbrauch des Monats gezählt: Anfragen, Tokens und **geschätzte Kosten** je Anbieter und Modell
  (Einstellungen → KI → „Verbrauch in diesem Monat“). Mehrere laufende Programme zählen gemeinsam.
- Preise (USD je 1 Mio. Tokens Eingabe/Ausgabe, Stand 2026-11): `claude-opus-5-5` 4/20, `claude-sonnet-5-5` 2/10,
  `claude-haiku-5-5` 0,10/0,50, `claude-fable-5-2` 8/40. Sie stehen in `ki.json` und lassen sich dort ändern; für Modelle ohne Preis
  zeigt ai.TRI nur die Tokens – sie zählen deshalb nicht zum Monatslimit.
- **Monatslimit (USD)**: ist es erreicht, fragt ai.TRI vor jedem weiteren Senden nach (leer = kein Limit). Lokale Anbieter zählen nicht
  zum Limit.

### Die Funktionen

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
  der KI. Unerlaubte Zeichen in einem Vorschlag ersetzt ai.TRI wie der ArchiveManager (`:` `|` `/` `\` → `-`, `"` → `'`, `*` `?` → `_`,
  `<` `>` → `(` `)`, Steuerzeichen und Leerzeichen bzw. Punkte am Ende weg, Gerätenamen wie `CON` mit `_`) und vermerkt an der Zeile
  „Zeichen ersetzt“; zu lange Namen werden nie gekürzt, sondern markiert. Unsichere Vorschläge sind gelb, unbrauchbare rot; die
  Begründung der KI steht unter der Liste. Jede Zeile lässt sich ändern
  (F2) oder abwählen (Leertaste); Esc hält das Holen an, erhaltene Vorschläge bleiben. Scheitert eine Anfrage am Netz oder an der
  Anmeldung, hält das Holen von selbst an („Angehalten nach n von m: …“), statt denselben Fehler für jede Datei zu melden. Umbenannt
  wird erst mit „Umbenennen“ – als eine Rückgängig-Aktion; neue Absender kommen dann in die Liste.
- **Zusammenfassen** (Strg+Umschalt+Q, Mac Cmd+Alt+U): fasst die Datei oder den Ordner **unter dem Cursor** zusammen – nur auf
  Tastendruck, nie beim Bewegen des Cursors; auch bei offener Schnellansicht (dann die gezeigte Datei) fasst es nur auf Tastendruck
  zusammen. Das Ergebnis erscheint in einem eigenen Fenster mit Text,
  Stichpunkten und der Angabe, was gesendet wurde („Gesendet: …“); **Kopieren** legt es in die Zwischenablage. Bei einer **Datei** liest
  der abgeschottete Leseprozess den **Text** (pdf, docx, xlsx, pptx, txt, md, csv; höchstens 30 Seiten und 20.000 Zeichen – mehr wird
  gekürzt, das Fenster sagt „Gekürzt: nur der Anfang wurde gesendet.“). **Seitenbilder werden nie gesendet**: ein Scan ohne Textebene
  oder eine Datei mit kaum Text bringt die Meldung „Die Datei enthält keinen lesbaren Text …“, und es wird nichts gesendet. Bei einem
  **Ordner** geht ein Überblick an die KI: Namen, Größen und Änderungsdaten von höchstens 300 Einträgen bis zwei Ebenen tief (ohne
  versteckte und Systemeinträge), nie ein Inhalt. Zusammenfassen ändert nie etwas. In Suchergebnis und flacher Ansicht gilt die Zeile
  unter dem Cursor mit ihrem eigenen Ordner.
- **Ordner aufräumen** (Strg+Umschalt+O, Mac Cmd+Alt+O): die KI schlägt vor, die Dateien des Ordners in **Unterordner** zu sortieren.
  Es wirkt auf die markierten Dateien, sonst auf alle Dateien direkt im Ordner (mindestens 2, höchstens 300; keine Unterordner); in
  Suchergebnis und flacher Ansicht geht es nicht (dort gibt es keinen Ordner). Im
  Startdialog wählt man, **wonach geordnet wird**: nach Art (Rechnungen, Verträge, Fotos …), nach Jahr, nach Art und Jahr oder frei
  beschrieben. Das Kästchen **„Dateien dürfen umbenannt werden“** ist **aus**; nur wenn man es setzt, schlägt die KI auch neue Namen vor
  – die Endung bleibt immer. Gesendet werden nur Namen, Größe und Datum der Dateien und die Namen vorhandener Unterordner, **nie
  Inhalte** (Abweichung vom Konzept: „auf Wunsch Inhalte“ gibt es in 4.1 nicht). Zielordner liegen immer unter dem Ordner, höchstens
  drei Ebenen tief. Die **Vorschau** zeigt die Zuordnung nach Zielordner gruppiert (neue Ordner mit „(neu)“, Unveränderte grau am
  Ende); **F2** (Mac: **Cmd+R**) ändert Zielordner bzw. Namen einer Zeile, die **Leertaste** wählt eine Zeile ab, Strg+A (Mac: Cmd+A) wählt alle ohne
  Konflikt. Zeilen mit Konflikt oder unerlaubten Zeichen sind rot markiert und müssen geändert oder abgewählt werden. Erst
  **Ausführen** ändert etwas – als **ein Auftrag** in der Warteschlange und als **eine** Rückgängig-Aktion: **Strg+Z** nimmt alles auf
  einmal zurück (die Dateien an ihren alten Platz, dann die neu angelegten leeren Ordner in den Papierkorb – wo es einen Papierkorb
  gibt; sonst bleiben sie leer stehen). Hat man inzwischen eine eigene Datei in einen neu angelegten Ordner gelegt, nimmt Strg+Z alles
  Übrige zurück und lässt diesen Ordner mit der fremden Datei stehen: nichts geht verloren, der Hinweis nennt den Ordner („Ordner … bleibt
  – darin liegt inzwischen anderes“). Das gilt nur für neu angelegte Ordner; ein kopierter oder verschobener Ordner, in dem seither
  etwas geändert wurde, wird weiter nicht angefasst.
  Beim Ausführen wird jede Zeile neu geprüft: eine inzwischen geänderte Datei oder ein belegtes Ziel wird übersprungen. Es wird
  **nie etwas ersetzt oder gelöscht**.
- **Fehler erklären** (Strg+Umschalt+E, Mac Cmd+Alt+E): erklärt Ursache und Lösung eines Dateifehlers in verständlichen Worten. Drei
  Wege: der Knopf **„Erklären (KI)“** im Fehlerdialog eines Auftrags (die Erklärung erscheint im Dialog, der Auftrag wartet weiter),
  derselbe Knopf an einem beendeten Auftrag mit Problemen in der Warteschlange und die Taste für den jüngsten solchen Auftrag. Gesendet
  werden höchstens fünf Fehler (gleiche Meldungen einmal): Art des Auftrags (ein Zielordner im Titel wird nicht gesendet), Art des Fehlers, Meldung und Pfad – **ohne Benutzerordner**
  (er wird durch `~` ersetzt, der Benutzername durch `%USERNAME%`) – und ob ein Netzlaufwerk beteiligt ist; nie ein Dateiinhalt.
  Fehler erklären ändert nie etwas.

Alle drei fragen vor dem ersten Senden (**Zustimmung je Funktion und Anbieterziel**) und zählen zum Monatslimit; ohne eingerichtete
Funktion erscheinen sie nicht in der Befehlspalette, der Knopf fehlt, und die Taste meldet „Für diese Funktion ist kein KI-Anbieter
eingerichtet.“

Bei allen Funktionen, die Dateien ändern, gilt: erst die Vorschau, dann das Ausführen über die Warteschlange, alles rückgängig machbar. Unbrauchbare
Antworten (Pfadtrenner, `..`, doppelte oder reservierte Namen, zu lange Namen, leere Antwort, Ablehnung durch das Modell) werden
markiert und nie ausgeführt – nur „Namen aus dem Inhalt“ und der Belegeingang ersetzen unerlaubte Zeichen und Gerätenamen in einem
Vorschlag (siehe oben), statt ihn abzulehnen.

Dazu kommt der **Belegeingang** (eigener Abschnitt unten); in den KI-Einstellungen heißt seine Zeile „Belegeingang“. Insgesamt zeigen die KI-Einstellungen damit acht Funktionen mit je eigenem Anbieter, Modell und eigener Zustimmung.

### Lesen der Dokumente

„Namen aus dem Inhalt“ liest PDF (Text; bei gescannten Seiten ohne Text die Seitenbilder), Word, Excel und PowerPoint (docx, xlsx,
pptx), Textdateien (txt, md, csv) und Bilder (png, jpg). Gelesen wird nur, nie geändert – und zwar in einem **eigenen, abgeschotteten
Leseprozess** (`aitri-docreader.exe` im Programmordner, siehe *Abgeschottete Hilfsprozesse*) mit höchstens 768 MB Speicher und
60 Sekunden je Datei; Office-Dateien, PDF und Bilder über 256 MB werden nicht gelesen (von Textdateien liest ai.TRI ohnehin nur den
Anfang). Die Datei liest ai.TRI selbst und gibt dem Leseprozess nur ihren Inhalt. Eine kaputte, kennwortgeschützte oder präparierte
Datei kann so das Programm nicht anhalten oder zum Absturz bringen: ai.TRI meldet sie in ihrer Zeile und macht mit den übrigen weiter.

## Belegeingang

Der Belegeingang bringt gescannte Post (PDF) vom Scanner ins Archiv: Er **prüft** jede Datei im Eingangsordner, macht sie mit
**Tesseract durchsuchbar**, lässt sie von der **KI nach dem eigenen Schema benennen** und einem **Archivordner zuordnen**. Abgelegt wird
nach Freigabe in der **Vorschlagsliste** oder – wenn man es für einen Job erlaubt – bei sicher erkannten Belegen **automatisch**. Alles
hängt an **Jobs**; mehrere sind möglich (z. B. je Scanner oder Person). Ohne KI-Anbieter laufen Prüfung und Texterkennung trotzdem,
benannt und abgelegt wird dann von Hand. Nie geht ein Beleg verloren: Jede Datei im Eingang endet nachweisbar im Archiv, im
Transferordner (Vorschlagsliste) oder im Fehlerordner mit Grund; nichts wird überschrieben, ein Lauf ohne Fenster löscht nie endgültig.

### Einrichten

Befehlspalette (Strg+P) → **„Belegeingang: neuer Job …“** (auch Suchwörter wie „Scans“, „Belege“ oder „OCR“ finden die Befehle des
Belegeingangs). Das **Job-Fenster** enthält alle Einstellungen; jede lässt sich jederzeit ändern („Belegeingang: Job bearbeiten …“ oder
„Job …“ im Belegeingang-Fenster). Vorgaben:

| Einstellung | Vorgabe |
|---|---|
| Name, Eingangsordner (dorthin scannt der Scanner), Archivordner (oberster Ordner der Ablage) | – (Pflicht) |
| Transferordner (geprüft und texterkannt, wartet auf Benennung), Fehlerordner (abgewiesen, mit Begründung) | `<Eingang>\Transfer`, `<Eingang>\Fehler` |
| Originale aufheben (der Scan vor der Texterkennung), Ordner der Originale | an, 30 Tage, danach in den Papierkorb; `<Eingang>\Originale` |
| Ausgeschlossene Archivordner (nie Ziel, z. B. `_Bilder`), je Zeile einer relativ zum Archivordner | keine |
| Zeitplan: aus, alle … Minuten, täglich um …, beim Anmelden; „Beim Öffnen von ai.TRI prüfen“ | aus; aus |
| Texterkennung: Sprachen, Auflösung, Seiten drehen und geraderücken, vorhandene Textebene überspringen | `deu+eng`, 300 dpi, an, an |
| Vorlage der Benennung (Bausteine `{Absender}`, `{Betreff}`, `{Datum:yyMMdd}`, `{Person}`, `{Objekt}`, `{Nummer}`) mit Beispiel aus dem eigenen Archiv; Hinweise für die KI (z. B. „MM = Max Mustermann“) | `{Absender} - {Betreff} - {Datum:yyMMdd}` |
| Höchstlänge Name (ohne Endung) / ganzer Zielpfad – zu lange Vorschläge werden markiert, nie gekürzt | 90 / 255 Zeichen |
| KI-Anbieter (wie in den KI-Einstellungen, „Aus“ oder ein eigener) und Modell, „Jedes Mal fragen“, Seiten an die KI, Seitenbilder zusätzlich senden | wie in den KI-Einstellungen; 5 Seiten; keine Seitenbilder |
| Ablegen: immer über die Vorschlagsliste oder sicher erkannte automatisch | Vorschlagsliste |
| Grenzen: PDF höchstens … MB / … Seiten; Beispiele für die KI höchstens | 100 MB / 200 Seiten; 30 |
| Absenderliste: die eigene oder die eines anderen Jobs | die eigene |

- **Speichern** prüft Pflichtfelder und Ordner (keine zwei Rollen auf einem Ordner, keine Ordner ineinander – außer den
  Vorgabe-Unterordnern im Eingang) und nennt vorher die Folgen. Den Laufwerksbuchstaben eines Netzlaufwerks speichert es als UNC-Pfad
  (Rechner und Freigabe), damit ein Lauf nach Zeitplan nicht von verbundenen Laufwerken abhängt. Liegen im bisherigen Eingangs-,
  Transfer-, Fehler- oder Originale-Ordner noch
  Dateien, fragt es, ob sie in den neuen Ordner verschoben werden (als Auftrag, rückgängig machbar) oder liegen bleiben; liegen
  gebliebene arbeitet der Job weiter ab, bis der alte Ordner leer ist. Verschobene Originale behalten ihren Ablauf (er beginnt am neuen
  Ort neu).
- **Ordner, in denen schon Dateien liegen:** Wählt man als Eingang, Transfer- oder Originale-Ordner (auch bei einem neuen Job) einen
  Ordner, in dem schon Dateien liegen (z. B. den Desktop), nennt Speichern vorher ihre Zahl und was mit ihnen geschieht, und fragt –
  Standard **„Zurück“**: Im Eingang verarbeitet der nächste Lauf jede Datei (Nicht-PDFs kommen in den Fehlerordner, PDFs in den Transfer,
  ihre Originale nach „Originale“ und nach der eingestellten Zeit in den Papierkorb); jede PDF im Transferordner kommt in die
  Vorschlagsliste und wird beim Ablegen ins Archiv verschoben; Dateien im Ordner der Originale bleiben unberührt – in den Papierkorb kommen
  nur Originale, die der Belegeingang selbst dorthin gebracht hat. Lässt sich der neue Ordner nicht lesen (z. B. ein NAS, das gerade
  nicht verbunden ist), fragt Speichern ebenso.
- **Job entfernen:** Dafür gibt es (noch) keinen Befehl. Von Hand: ai.TRI beenden (auch im Infobereich), dann im Einstellungsordner
  `Jobs\<Name>.json` **und** den Ordner `Jobs\<Name>\` löschen. Bleibt der Ordner liegen, übernimmt ein neuer Job gleichen Namens seine
  Listen – dann gälten schon verarbeitete Scans als „bereits verarbeitet“. Eingang, Transfer, Fehlerordner, Originale und Archiv bleiben
  dabei unberührt.
- **Job-Datei, die sich nicht laden lässt** (von Hand bearbeitet, Synchronisationskonflikt, von einer neueren Fassung, ohne Kennung):
  Dieser Job läuft nicht – das sagen der Infobereich (Symbol „Fehler“, Tooltip und eine Meldung), der Kopf des Belegeingang-Fensters und
  die Befehle, jeweils mit dem Namen der Datei. Die Datei wird nie überschrieben; ihr Name bleibt belegt (beim Anlegen eines Jobs mit
  diesem Namen sagt ai.TRI, welche Datei ihn belegt).
- **Änderungen gelten ab dem nächsten Lauf.** Abgelegte Belege werden nie nachträglich umbenannt oder verschoben. Vorschläge, die schon
  in der Liste stehen, bleiben und heißen „vor Änderung der Einstellungen erstellt“ (nie mehr vorbelegt, nie automatisch abgelegt);
  „Neu vorschlagen“ erneuert sie. Nach einem neuen Archivordner liest der Job den Bestand neu ein; Gelerntes mit Zielen außerhalb
  bleibt gespeichert, wird aber nicht mehr verwendet.
- **Absenderliste** (Langform → Kurzform; Knopf „Absenderliste …“, mit Zusammenführen sowie Import und Export als Textdatei
  `Langform=Kurzform`): Nach dem ersten Speichern eines neuen Jobs liest ai.TRI das Archiv ein und bietet die **Erstbefüllung** an – der
  Teil vor dem ersten ` - ` jedes Dateinamens als Absender, mit Häufigkeit; ähnliche Schreibweisen (z. B. `Notar Beispiel` /
  `Notar Beispiell`) stehen als Gruppe zusammen, man wählt die gültige Kurzform. Im Archiv wird dabei nichts umbenannt.
- **Gelernt …** zeigt jede Freigabe (Vorschlag der KI → endgültiger Name und Ordner). Geänderte Vorschläge zählen als Korrektur und
  werden bei der Auswahl der Beispiele bevorzugt; einzelne Einträge lassen sich löschen.
- Die Box **„Was gesendet wird“** steht immer sichtbar im Job-Fenster (siehe *Datenschutz und Kosten*).

### Erlaubnis (Vorautorisierung)

Der Belegeingang fragt nie im Fenster vor einem einzelnen Senden – er sendet nur mit der gespeicherten **Erlaubnis des Jobs**:

- **Zeitplan**, **„Beim Öffnen prüfen“** oder **automatisches Ablegen** einschalten öffnet „Erlaubnis für diesen Job“: was an welchen
  Anbieter geht, dass der Job ohne Fenster läuft und sendet, und bei Automatik, was ohne Rückfrage geändert wird. Bestätigen geht erst mit
  dem Häkchen „Ich erlaube das für diesen Job“; Standard ist **Abbrechen** (dann bleiben die Schalter aus).
- Ohne Zeitplan fragt das erste **„Jetzt abarbeiten“** (bzw. „Neu vorschlagen“) einmal „Daten dieses Jobs an die KI senden?“. Abgelehnt
  laufen Prüfung und Texterkennung trotzdem; die Belege warten zum Benennen von Hand.
- Die Erlaubnis gilt nur für diesen Job, das Ziel des Anbieters und dieses Modell. Wird später mehr gesendet oder mehr ohne Rückfrage
  geändert (z. B. Seitenbilder, ein anderer Anbieter oder ein anderes Modell, Automatik), fragt das Job-Fenster erneut.
- **„Erlaubnis entziehen“** im Job-Fenster nimmt sie sofort zurück und schaltet Zeitplan, „Beim Öffnen prüfen“ und Automatik aus.
- Mit **„Jedes Mal fragen“** beim Anbieter des Jobs sendet der Belegeingang **nie** an die KI – auch nicht aus dem Fenster: Er fragt
  nie vor einem einzelnen Senden nach. Die Belege lassen sich von Hand benennen (F2, Strg+O); Zeitplan und automatisches Ablegen sind
  aus. Das Job-Fenster sagt es („Mit ‚Jedes Mal fragen‘ sendet der Belegeingang nie an die KI – auch nicht aus dem Fenster. Belege lassen
  sich von Hand benennen.“), ebenso „Neu vorschlagen“, die Zusammenfassung und die Meldung eines Laufs.

### Ablauf eines Laufs

1. **Eingangsprüfung** – je Datei im Eingangsordner (nicht in Unterordnern):
   - Noch in Benutzung oder gerade erst geändert (der Scanner schreibt noch; ai.TRI wartet dafür bis zu 10 Sekunden, ob Größe und
     Zeit gleich bleiben): bleibt liegen bis zum nächsten Lauf, kein Fehler.
   - In den **Fehlerordner**, daneben `<Name>.txt` mit Grund, Zeitpunkt und Job: kein PDF; beschädigt; kennwortgeschützt; enthält aktive
     Inhalte (JavaScript, eingebettete Dateien, Start- und automatische Aktionen beim Öffnen); zu groß für den Belegeingang (über den
     Grenzen des Jobs); bereits verarbeitet (gleiche SHA-256 wie ein schon verarbeiteter Scan, mit Datum und Namen).
   - Nur **Rechteschutz** (öffnet ohne Kennwort, Drucken/Kopieren gesperrt): angenommen, ohne Rechteschutz gespeichert, markiert
     „Rechteschutz entfernt“.
   - **E-Rechnung** (ZUGFeRD/Factur-X: die einzige eingebettete Datei heißt `factur-x.xml`, `zugferd-invoice.xml` oder `xrechnung.xml`, ist
     höchstens 10 MB groß und eine gültige Rechnungs-XML ohne DTD): angenommen, markiert „E-Rechnung“, Byte für Byte unverändert
     weitergereicht (auch ein Rechteschutz bleibt). Ebenso unverändert bleiben **digital signierte** PDFs („digital signiert“).
2. **Texterkennung** (*Texterkennung* unten): Seiten ohne Text bekommen eine unsichtbare, passgenaue Textebene über dem unveränderten
   Scanbild (es wird nicht neu komprimiert); um 90°/180°/270° gedrehte Seiten werden in der PDF gedreht („Seiten drehen und
   geraderücken“). Seiten, auf denen schon Text ist (z. B. PDF aus einer E-Mail), bleiben mit „Vorhandene Textebene überspringen“, wie
   sie sind. Leere Seiten werden markiert, nicht entfernt. Danach liegt die Datei unter ihrem Scan-Namen im
   **Transferordner**, das Original im Ordner „Originale“ (bzw. im Papierkorb, wenn „Originale aufheben“ aus ist). Scheitert die
   Erkennung, bleibt der Scan im Eingang; beim dritten Fehlversuch kommt er in den Fehlerordner. Fehlt Tesseract oder startet ein
   Hilfsprozess nicht, bleiben alle Scans unangetastet liegen (ohne Fehlversuch) und der Lauf meldet es.
3. **Benennen:** je Beleg eine Anfrage an die KI mit Vorlage, Hinweisen, Absenderliste, einer Auswahl von Beispielen „Name → Ordner“
   (gleicher Absender zuerst, dann Wortähnlichkeit, neuere vor älteren; Korrekturen vor dem Archiv) und der Ordnerliste. Die KI antwortet
   mit Absender, Betreff, Datum, Ordner, ihrer Sicherheit je Feld und einer Begründung. ai.TRI prüft die Antwort: unerlaubte Zeichen werden
   ersetzt („Zeichen ersetzt“), der Ordner muss unter dem Archivordner und außerhalb der ausgeschlossenen liegen, ein unbekannter Absender
   heißt „Neuer Absender“, ein fehlendes Datum ergibt einen Namen ohne Datum und „Datum fehlt“ (nur das Jahr: „Datum: nur Jahr
   erkannt“). Liefert die KI für einen Beleg dreimal keinen brauchbaren Vorschlag, fragt ein Lauf für ihn nicht mehr von selbst (von Hand
   benennen oder „Neu vorschlagen“).
4. **Sicher (✔) oder prüfen (⚠):** sicher ist ein Vorschlag nur, wenn der Absender in der Liste steht, das Datum vollständig ist, der
   Zielordner existiert, die KI für alle Felder, die die Vorlage benutzt, hohe Sicherheit meldet, unter den Beispielen aus diesem Archiv
   einer mit gleichem Absender im selben Ordner liegt und weder Kollision noch eine verletzte Prüfung vorliegt.
5. **Ablegen** – nach Freigabe oder automatisch: umbenennen und verschieben in einem Schritt (über Laufwerke: kopieren, prüfen, dann die
   Quelle löschen); bei der Freigabe kommen neue Absender in die Liste und die Freigabe ins Gelernte. **Nie überschrieben:** Ist der
   Name im Ziel vergeben, kommt ` (2)`, ` (3)` … vor die Endung (markiert); ist die vorhandene Datei inhaltsgleich (SHA-256), heißt es
   „schon im Archiv“ und nichts wird verschoben. Ein Cloud-Platzhalter im Ziel (z. B. OneDrive „nur online“) wird für den Vergleich nie
   heruntergeladen – dann gilt ` (2)`. **Automatisch** abgelegt werden nur sichere Vorschläge, nie in einen neuen Ordner, nie mit neuem
   Absender und nie, was „vor Änderung der Einstellungen erstellt“ oder „zurückgeholt“ ist; alles andere bleibt in der Vorschlagsliste.
   Ist der Name im Ziel inzwischen vergeben, legt ein automatischer Lauf nicht mit ` (2)` ab: der Beleg bleibt mit dem Hinweis „Am Ziel
   liegt inzwischen eine andere Datei mit diesem Namen – bitte prüfen.“ in der Vorschlagsliste (nicht mehr sicher). Ein automatischer
   Lauf ist eine Rückgängig-Aktion.

Danach räumt der Lauf auf: Originale, die laut `Originale.json` länger als die eingestellten Tage im Ordner „Originale“ liegen, kommen in
den Papierkorb – nur Originale, die der Belegeingang selbst dorthin gebracht hat; andere Dateien in diesem Ordner bleiben unberührt. Auf
einem Laufwerk **ohne Papierkorb** (Netzlaufwerk, NAS) löscht ein Lauf nie: Beim nächsten Öffnen von ai.TRI kommt die Frage, z. B.
„12 Originale älter als 30 Tage endgültig löschen?“ (Standard Nein). Erkannter Text eines Belegs, der nicht mehr in der Vorschlagsliste
steht, wird gelöscht. Den **Archivbestand** (Ordner und Dateinamen unter dem Archivordner, für die Beispiele) liest ein Lauf nur nach
getaner Arbeit neu ein: nach dem Ablegen immer, nach dem Benennen lokal (dort nur geänderte Ordner) bzw. auf einem Netzlaufwerk höchstens
stündlich (dort der ganze Baum); ein Lauf ohne neue Belege liest das Archiv nicht und ist gleich fertig. Jeder Lauf schreibt ein
Protokoll (`Jobs\<Name>\Protokolle\…csv`) mit jeder Datei, jedem Schritt und am Ende Zusammenfassung, Tokens und Kosten; ein Feld, das mit
`=`, `+`, `-` oder `@` beginnt, bekommt ein `'` davor (sonst hielte ein Tabellenprogramm es für eine Formel). Lehnt die KI einen Beleg ab,
steht dort nur „Die KI hat die Anfrage abgelehnt.“ (höchstens mit der Kategorie des Anbieters), nie der Text ihrer Antwort.

### Vorschlagsliste (Belegeingang-Fenster)

Befehlspalette → **„Belegeingang öffnen“** (mehrere Jobs: erst wählen; oben im Fenster lässt sich der Job wechseln). Je Beleg im
Transferordner eine Zeile: Kästchen, Scan-Name, vorgeschlagener Name, Ziel, **✔ sicher / ⚠ prüfen**, darunter die Markierungen (z. B.
„Neuer Absender · ★ neuer Ordner · Datum: nur Jahr erkannt“); unter der Liste die Begründung der KI sowie Name und Ziel der gewählten
Zeile. Vorbelegt (angekreuzt) sind die sicheren Vorschläge. Die Liste folgt dem Transferordner von selbst – auch wenn ein Lauf im
Infobereich gleichzeitig etwas ändert.

| Taste | Wirkung |
|---|---|
| Leertaste / Strg+A | Zeile an- oder abwählen / alle sicheren (und von Hand geprüften) anwählen |
| F2 | Name von Hand ändern (die Kurzformen der Absenderliste erscheinen beim Tippen); die Zeile wird gleich ohne KI neu geprüft |
| Strg+O | Ziel wählen: Ordner unter dem Archivordner mit Schnellsuche; ein getippter, noch nicht vorhandener Ordner ist „★ neuer Ordner“ und entsteht erst mit der Freigabe |
| F3 | PDF ansehen (Betrachter aus den Einstellungen für `pdf`, sonst das Standardprogramm) |
| Strg+Eingabe | **Freigeben** – die angewählten Zeilen (sonst die gewählte) ablegen, über die Warteschlange, als eine Rückgängig-Aktion |
| Strg+R | **Neu vorschlagen** für die angewählten Zeilen, auf Wunsch mit einem Hinweis („ist eine Mahnung, kein Bescheid“) |
| Strg+L | **Im Transfer lassen** – nicht mehr vorbelegt, nie automatisch abgelegt |
| Entf | In den Papierkorb (mit Rückfrage); ohne Papierkorb „Endgültig löschen“ mit Rückfrage, Standard Nein |
| Strg+E | Bereich **Fehler**: die abgewiesenen Dateien mit Grund; Strg+Eingabe „Erneut versuchen“ legt eine zurück in den Eingang, F3 ansehen, Entf Papierkorb |
| F9 | **Jetzt abarbeiten** – läuft ai.TRI im Infobereich, macht er den Lauf, sonst kommt er hier in die Warteschlange |
| Esc | schließen |

Ohne KI-Anbieter geht alles außer „Neu vorschlagen“: Belege ohne Vorschlag („noch kein Vorschlag“) benennt man mit F2 und Strg+O von
Hand. Zurückgenommene Freigaben (Strg+Z im Hauptfenster) siehe *Rückgängig*.

### Belegdaten (Stufe A)

Mit derselben Anfrage, die den Namen vorschlägt, liest die KI aus jedem Beleg **strukturierte Daten** ab: den **Belegtyp**
(Rechnung, Immobilienrechnung, Gebührenbescheid, Versorgerabrechnung, Vertrag/Police/Beitrag; weitere Typen werden erkannt, tragen
aber vorerst nur die gemeinsamen Felder), den **Adressaten** und die **Felder** (Belegdatum, Leistungszeitraum, Rechnungs-, Kunden-,
Vertragsnummer, Aktenzeichen, Kostenstelle, Objekt, Kategorie, Netto/USt/Brutto, Währung, Fälligkeit, Zahlungsart; je Typ dazu z. B.
Gebäude und Umlagefähigkeit, Raten und Widerspruchsfrist, Zählerstände, Verbrauch und Abschlag, Laufzeit und Kündigungstermin) – jedes
Feld mit Sicherheit, Seite und Fundstelle. Gesendet wird dafür nichts zusätzlich.

- **Die KI liest nur ab.** Rechnen und Vergleichen macht ai.TRI selbst: Brutto = Netto + USt, Fälligkeit nicht vor dem Belegdatum,
  Zählerstand steigt, Verbrauch passt zur Differenz der Zählerstände. Geht etwas nicht auf oder ist der Adressat eine Firma, trägt der
  Vorschlag die Marke **„Belegdaten prüfen“** und ist nie „sicher“ (wird also nie automatisch abgelegt). Unbrauchbare Felder fallen
  weg, mit Hinweis; ein unbrauchbarer Teil „Belegdaten“ macht den Namensvorschlag nicht unbrauchbar.
- **Mandant:** Jeder Datensatz trägt von Anfang an einen Mandanten, vorerst immer „privat“. Firmenbelege werden markiert, nie umgehängt.
- **Anzeige:** In der Vorschlagsliste stehen die Belegdaten unter der Begründung („Belegdaten: Rechnung · Mandant privat · Brutto:
  119,00 · …“, unsichere Werte mit „(?)“), darunter „Prüfen: …“ mit den Befunden.
- **Speichern:** Mit dem Ablegen (Freigabe oder automatisch) kommen die Belegdaten in `Belegdaten.db` im Einstellungsort, zugeordnet
  über die SHA-256 der abgelegten Datei (der Pfad wird nachgeführt). Ein erneutes Ablegen derselben Datei ersetzt den Datensatz.
  Rückgängig nimmt den Datensatz nicht zurück; legt man den Beleg wieder ab, wird er ersetzt.
- Bearbeiten der Belegdaten in der Liste folgt.

### Aufgaben und Fristen (Stufe B)

Aus den gespeicherten Belegdaten leiten **Regeln** (nicht die KI) Aufgaben ab – einfache Tickets mit Titel, Mandant, Zustand (offen,
wartet, erledigt), Fälligkeit, Beleg, Herkunft (Regel oder von Hand) und einem Verlauf mit Notizen. Keine Zuweisung an Personen, keine
Boards.

| Regel | Wann | Fällig |
|---|---|---|
| Zahlung | Rechnung, Immobilien-, Gesundheits-, Versorgerrechnung (Nachzahlung &gt; 0), Gebührenbescheid ohne Raten – nicht bezahlt, keine Lastschrift/Karte/bar/verrechnet | Zahlungsziel; ohne Zahlungsziel nur bei ausdrücklicher Überweisung (ohne Datum) |
| Rate | je Rate eines Gebührenbescheids | Ratendatum |
| Widerspruch / Einspruch | Gebühren- bzw. Steuerbescheid | Frist laut Bescheid; sonst berechnet: Belegdatum + 4 Tage (Bekanntgabe) + 1 Monat, Wochenende → Montag, Feiertage nicht – immer **unsicher** |
| Kündigung | Vertrag mit nächstem Kündigungstermin | Termin minus Kündigungsfrist („3 Monate“, „6 Wochen“, „30 Tage“); nicht lesbar: Termin, unsicher |
| Sonderkündigung | Beitragserhöhung | Schreiben + 1 Monat, unsicher |
| Vertragsende | Laufzeit bis | Laufzeitende |
| Einreichen | Gesundheitsrechnung | ohne Datum |

- **Nachrechenbar:** Jede Aufgabe trägt ihre **Grundlage** – Regel, Feld, Fundstelle (Seite und Textstelle) und „ohne Gewähr“.
  Unsichere Fristen (unsicheres Feld, Belegdaten zu prüfen, berechnete Frist) sind als **(unsicher)** markiert, nie still übernommen.
- **Kein Doppel:** Ein erneutes Ablegen desselben Belegs führt die Aufgabe nach (mit Vermerk im Verlauf), solange sie nicht erledigt
  ist; erledigte bleiben erledigt. Trifft eine Regel nach geänderten Belegdaten nicht mehr zu, wird ihre Aufgabe mit Vermerk erledigt.
- **Folgebeleg:** Ein Beleg desselben Absenders mit derselben Rechnungsnummer, der „bezahlt“ ausweist, erledigt die offene
  Zahlungsaufgabe; eine Mahnung vermerkt sich im Verlauf.
- **Aufgabenfenster:** Befehlspalette → **„Aufgaben öffnen“** (oder `ai.TRI.exe --tasks`, Menü des Infobereichs). Liste nach
  Fälligkeit, Filter offen / fällig und überfällig / überfällig / erledigt / alle und je Mandant; rechts Grundlage, Beleg und Verlauf.
  Erledigt, Wartet, Wieder öffnen, Notiz, neue Aufgabe von Hand, Fälligkeit setzen (Datum „TT.MM.JJJJ“, leer = ohne Datum), **F3**
  öffnet den Beleg im Betrachter.
- **Erinnerung:** Erinnert wird 7 Tage vor der Fälligkeit (Widerspruch/Einspruch 10, Verträge 30 Tage). Das Symbol im Infobereich zeigt
  „Belege warten“, solange Aufgaben überfällig oder bald fällig sind; der Tooltip nennt sie, und eine Meldung kommt einmal je Änderung –
  ein Klick darauf öffnet das Aufgabenfenster.
- **iCal:** „iCal exportieren …“ schreibt die offenen Aufgaben mit Datum als `.ics` (ganztägig, mit Erinnerung). Der Kalender ist Zusatz,
  nicht der Speicher – ein erneuter Export ersetzt die Termine.
- Gespeichert wird in `Belegdaten.db` (Tabellen `aufgabe`, `aufgabe_verlauf`). Eine Datei aus Stufe A wird beim ersten Öffnen angehoben;
  dabei entstehen die Aufgaben der schon gespeicherten Belege.

### Übersichten (Stufe C)

Befehlspalette → **„Übersichten öffnen“**. Gerechnet wird bei jedem Öffnen (F5: neu) aus den gespeicherten Belegdaten – gepflegt, nicht
einmalig erzeugt; die KI liest nur ab, gerechnet und verglichen wird lokal.

| Übersicht | Inhalt |
|---|---|
| Rechnungen | Datum, Absender, Typ, Nummer, Kostenstelle, Objekt, Kategorie, Betrag, Stand (offen/bezahlt/unbekannt), Fällig; Summe |
| Rechnungen je Jahr nach Absender / Kostenstelle / Objekt / Kategorie | Langzeitvergleich: eine Spalte je Jahr, Summe, sortiert nach Gesamtbetrag |
| Fixkosten | wiederkehrende Kosten aus den Belegen (Kategorie „wiederkehrend“ oder gleicher Absender/Objekt/Zweck in mehreren Jahren) und aus der eingelesenen Fixkostenliste: wer, wofür, Objekt, Rhythmus, letzter Betrag, Summe je Jahr |
| Zähler | Zählerliste und Zähler aus Versorgerabrechnungen, letzte Ablesung |
| Ablesungen | je Zähler und Tag, aus Liste und Belegen; ein fallender Stand ist markiert |
| Verbrauch / Arbeitspreis je Jahr | je Zähler; Verbrauch mehr als 30 % über oder unter dem Vorjahr ist markiert |

- **Stand bezahlt:** „bezahlt“ im Beleg, Lastschrift/Karte/bar/verrechnet oder eine erledigte Zahlungsaufgabe; eine offene
  Zahlungsaufgabe heißt „offen“, sonst „unbekannt“. Filter nach Mandant und Zahlungsstand.
- **Beleg:** Jede Zeile mit Beleg öffnet ihn mit Doppelklick oder F3 (Langzeitvergleich: der jüngste Beleg der Gruppe).
- **Export:** „CSV exportieren …“ – Semikolon, UTF-8 mit BOM, Zahlen wie angezeigt: öffnet sich in Excel direkt richtig.
- **Excel-Listen einlesen:** „Zählerliste einlesen …“ und „Fixkostenliste einlesen …“ lesen `.xlsx` (erstes Arbeitsblatt) oder `.csv`
  einmal ein; danach schreiben die Belege fort. Die Spalten werden an der Kopfzeile erkannt (eine der ersten zehn Zeilen):
  Zählerliste mit **Zählernummer** (Pflicht), Objekt/Gebäude, Medium, Einheit, Versorger, Vertragskonto, Art, Notiz; Ablesungen als
  Spalten mit Datum oder Jahr in der Überschrift oder als Spaltenpaar Ablesedatum + Zählerstand. Fixkostenliste mit **Wer/Empfänger**
  (Pflicht), Wofür/Bezeichnung, Objekt, Kostenstelle, Betrag, Rhythmus/Zahlweise, Notiz. Erneutes Einlesen ersetzt gleiche Einträge;
  übersprungene Zeilen nennt die Meldung. Ältere `.xls` vorher in Excel als `.xlsx` speichern.
- Gespeichert wird in `Belegdaten.db` (Tabellen `zaehler`, `ablesung`, `fixkosten`; Fassung 3).

### Eigene Übersichten

Eine eigene Übersicht ist eine gespeicherte Beschreibung aus **Bausteinen**; ai.TRI rechnet sie bei jedem Öffnen aus den aktuellen
Belegdaten neu. Sie steht im Übersichtsfenster unter der Gruppe **„Eigene Übersichten“** nach den eingebauten, mit denselben Möglichkeiten
(Filter Mandant, F3/Doppelklick öffnet den Beleg, CSV-Export). Angelegt und geändert wird ohne KI im Formular – oder über ein
KI-Programm mit einem bestätigten Plan (siehe *ai.TRI als MCP-Server*).

- **Bausteine:** Name (eindeutig) und Beschreibung; **Belegtypen**, **Mandanten** und **Zeitraum** (von/bis oder „die letzten n Jahre“,
  über das Datum des Belegs); **Filter** (alle müssen gelten: gleich, ungleich, enthält, beginnt mit, größer, kleiner, zwischen, leer, nicht
  leer, ist einer von); **Darstellung** als **Liste** (gewählte Spalten, Sortierung, Summenzeile), **gruppiert** (bis zwei Ebenen, mit
  Zwischen- und Gesamtsummen) oder als **Kreuztabelle** (Zeilen nach einem Feld, Spalten nach Jahr oder einem anderen Feld); **Kennzahlen**
  Anzahl, Summe, Durchschnitt, Minimum, Maximum.
- **Felder:** alle Felder der Belegdaten und dazu die abgeleiteten Felder wie in den eingebauten Übersichten – Belegtyp, Mandant, Absender,
  **Betrag** (`brutto`, bei Versorgerabrechnungen `nachzahlung`), Währung, **Objekt** (`objekt`, ersatzweise `gebaeude`), **Nummer**
  (`rechnungsnummer`, ersatzweise `aktenzeichen`), Datum, **Jahr** und **Monat** (aus dem Belegdatum, ersatzweise dem Dokumentdatum),
  **Zahlungsstand** (offen/bezahlt/unbekannt wie in der Rechnungsübersicht, mit bestätigten Kontoumsätzen) und Dateiname. In der Datei
  tragen sie ein `@` vor dem Namen (`@betrag`, `@jahr` …), damit sie nie mit einem Feld der Belegdaten zusammenfallen.
- **Ehrlich gerechnet:** Beträge verschiedener Währungen werden nie zusammengezählt – gibt es mehr als eine, trennt ai.TRI nach Währung und
  sagt es. Belege, denen ein benötigtes Feld fehlt, stehen unter „(ohne Angabe)“ bzw. werden unter der Tabelle genannt („3 Belege ohne
  Betrag nicht summiert“). Belege mit Befund („Belegdaten prüfen“) zählen mit und sind markiert. Unbekannte oder entfallene Felder, Typen
  oder Werte machen die Übersicht nicht unbrauchbar: ein Hinweis oben nennt sie, „Bearbeiten“ führt hin. Eine Datei, die sich nicht lesen
  lässt, steht als „… (nicht lesbar)“ in der Liste und lässt sich löschen.
- **Bedienung im Übersichtsfenster:** **Strg+N** neu, **F4** bearbeiten, **Strg+D** kopieren, **F2** umbenennen, **Entf** löschen (in den
  Papierkorb), **Strg+Z** rückgängig (Vorlage „Mac-tauglich“: Cmd+N, Cmd+E, Cmd+D, Cmd+R, Cmd+Rücktaste, Cmd+Z). Das **Formular** zeigt
  alle Bausteine und daneben die **Vorschau** der Tabelle, die beim Ändern neu rechnet; Alt+unterstrichener Buchstabe springt zum Baustein,
  Strg+S speichert, Esc schließt (fragt bei Änderungen). Speichern ist gesperrt, solange etwas fehlt – der Grund steht daneben.
- **Werte im Formular:** Datum als JJJJ-MM-TT (auch TT.MM.JJJJ). Zahlen zeigt das Formular in der Schreibweise der Ländereinstellung
  (bei Deutsch mit Komma, ohne Tausenderpunkte); eingeben lassen sie sich mit Punkt wie in der Datei oder mit Komma als Dezimalzeichen (40,5).
  Mit einer Ländereinstellung, die das Komma als Dezimalzeichen hat (etwa Deutsch), ist der Punkt in 1.234 bzw. 1.234,50 das
  Tausendertrennzeichen: gelesen wird 1234 bzw. 1234,50. Ein Punkt mit weniger oder mehr als drei Ziffern danach (1.5) oder nach einer
  führenden Null (0.500) bleibt der Dezimalpunkt. Was man nicht ändert, bleibt beim Speichern genau so, wie es in der Datei stand.
- **Als Vorlage kopieren** lassen sich die Rechnungsübersichten („Rechnungen“ und „Rechnungen je Jahr nach Absender / Kostenstelle / Objekt /
  Kategorie“). Die Kopie rechnet für Belege in Euro mit Datum dieselben Zahlen wie das Original; was das Original mit Hinweis weglässt
  (andere Währungen, ohne Datum), zeigt sie zusätzlich getrennt bzw. unter „(ohne Angabe)“. Die anderen eingebauten bieten „Kopieren“ nicht an.
- **Speicherort:** je Übersicht eine JSON-Datei im Ordner `Übersichten` des Einstellungsortes (Dateiname aus dem Namen), menschenlesbar und
  weitergebbar; Mandanten und Werte stehen darin, Pfade nicht. **Strg+Z** im Übersichtsfenster nimmt Anlegen, Ändern, Umbenennen und
  Löschen zurück – auch Änderungen aus einem bestätigten MCP-Plan; die vorige Fassung liegt dafür in `Übersichten\.verlauf`. Wurde eine
  Übersicht inzwischen anders geändert (von Hand im Editor oder über einen Plan), wird nie still überschrieben: Speichern meldet „inzwischen
  geändert“ und bietet „Neu laden“ an.
- Eine eigene Übersicht über 10.000 Belege ist in unter 1 Sekunde gerechnet (Selbsttest `overview`).

### Weitere Übersichten und Belegtypen (Stufe E)

Die KI liest jetzt auch für die übrigen Belegtypen eigene Felder ab:

| Belegtyp | Felder |
|---|---|
| Steuerbescheid | Steuerart, Steuerjahr, Steuernummer, festgesetzt, Nachzahlung (−: Erstattung), Vorauszahlung, Einspruch bis |
| Fahrzeugbeleg | Kennzeichen, Kostenart, Kilometerstand, HU bis, Leasingende |
| Darlehen, Kontoauszug | Stichtag, Rate, Zinsen, Tilgung, Restschuld |
| Gesundheitsrechnung | Patient, Erstattung durch (PKV, GKV, Beihilfe), eingereicht, erstattet |
| Bestellung, Mahnung | Bestellnummer, Mahnstufe, zu Rechnung, Mahngebühr |

Neue Regeln: **HU** und **Leasingende** vormerken, **Mahnung klären** (Mahnstufe > 0), Einspruchsfrist aus dem Steuerbescheid; eine
Gesundheitsrechnung, die als eingereicht oder erstattet ausgewiesen ist, bekommt keine Aufgabe „einreichen“.

Neue Übersichten im Fenster „Übersichten“:

| Übersicht | Inhalt |
|---|---|
| Offene Posten | nicht bezahlte Rechnungen mit Fälligkeit, Mahnungen (über Rechnungsnummer verkettet) und höchster Mahnstufe; überfällige markiert |
| Nebenkosten (BetrKV) je Jahr | umlagefähige Kosten je Gebäude, Einheit und Kostenart; Jahr = Ende des Leistungszeitraums |
| Verträge und Versicherungen | je Vertrag Beitrag, Zahlweise, Laufzeit, Kündigungstermin und -frist, Beitrag je Jahr; Erhöhung markiert |
| Steuerbescheide | je Bescheid Jahr, Art, festgesetzt, Nachzahlung/Erstattung, Vorauszahlung, Einspruch bis |
| Lohnanteile § 35a je Jahr | Lohnanteile aus Handwerker- und Dienstleistungsrechnungen je Absender und Objekt |
| Fahrzeugkosten je Jahr | je Kennzeichen und Kostenart; letzter Kilometerstand, HU und Leasingende als Hinweis |
| Darlehen | Tilgungsverlauf je Darlehen: Rate, Zinsen, Tilgung, Restschuld; Summen |
| Gesundheit | Rechnungen mit Stand offen/eingereicht/erstattet, Eigenanteil; Summen je Jahr |

### Kontoumsätze abgleichen (Stufe F)

Befehl **„Kontoumsätze abgleichen“** (Befehlspalette, Kategorie Aufgaben). ai.TRI liest die Umsätze, die das Online-Banking als CSV
exportiert, und gleicht die Abgänge mit den Rechnungen in den Belegdaten ab. **Kein Bankzugang, keine Buchung:** nur lesen, erinnern,
zeigen, exportieren.

- **Einlesen:** „Umsätze einlesen …“, eine oder mehrere Dateien (.csv, auch .xlsx). Die Spalten werden an ihren Namen erkannt –
  Commerzbank (`Buchungstag; Wertstellung; Umsatzart; Buchungstext; Betrag; Währung; IBAN Kontoinhaber`), Sparkasse (CAMT-CSV mit
  Soll/Haben oder Betrag), DKB, ING u. ä.; Vorspannzeilen vor der Kopfzeile werden übersprungen. Gläubiger-ID und Mandatsreferenz kommen
  aus eigenen Spalten oder aus dem Verwendungszweck. Ein Umsatz, der schon eingelesen ist, wird erkannt (dieselbe Datei zweimal oder
  überlappende Zeiträume schaden nicht).
- **Abgleich:** ein Abgang passt zu einem Beleg mit Betrag (brutto; bei Abrechnung und Steuerbescheid die Nachzahlung), wenn das Datum
  zwischen Belegdatum − 7 Tagen und Fälligkeit (sonst Belegdatum + 30) + 60 Tagen liegt und
  - **sicher:** Betrag gleich und Rechnungs-, Kunden-, Vertragsnummer, Aktenzeichen oder Mandatsreferenz im Verwendungszweck – oder
    gleiche Gläubiger-ID (Lastschrift);
  - **wahrscheinlich:** Betrag gleich und der Absender steht bei der Gegenseite;
  - **unsicher:** Nummer und Name passen, der Betrag nicht (Teilzahlung, Skonto).
- Nur **sichere und eindeutige** Treffer (ein Umsatz – ein Beleg) ordnet ai.TRI selbst zu; alles andere steht unter **„Vorschläge
  prüfen“** zum Bestätigen oder Ablehnen. Eine bestätigte Zuordnung erledigt die Zahlungsaufgabe des Belegs (mit Vermerk im Verlauf) und
  die Rechnung gilt in den Übersichten als bezahlt. Ablehnen öffnet die Aufgabe wieder; ein abgelehntes Paar wird nie wieder vorgeschlagen.
- **Ansichten:** Vorschläge prüfen, zugeordnete Zahlungen, Abgänge ohne Beleg (fehlt ein Beleg im Archiv?), Rechnungen ohne Zahlung,
  alle Umsätze – jede als CSV.
- Neue Belegfelder für alle Typen: **Gläubiger-ID** und **Mandatsreferenz** (aus Lastschriftankündigungen), damit Lastschriften sicher
  zugeordnet werden. Belegdaten.db Fassung 5 (Tabellen `umsatz`, `zuordnung`).

Nicht enthalten: Abruf per FinTS/HBCI (kommt nach V1; Zugangsdaten bleiben bei dir), Kontoauszug-PDFs aus dem Archiv als Umsatzquelle,
eingehende Zahlungen (Erstattungen) gegen Belege.

### Bestandsauswertung (Stufe D)

Befehlspalette → **„Bestand auswerten“**. Wertet die schon abgelegten PDFs unter der Archivwurzel eines Belegeingang-Jobs nachträglich mit
der KI aus – Absender und Belegdaten wie im Belegeingang (Stufe A), aber ohne Namen und Ordner. Route (Anbieter, Modell) und Absenderliste
kommen aus dem gewählten Job.

1. **Archiv durchsuchen:** findet alle PDFs unter der Archivwurzel (ohne ausgeschlossene Teilbäume, versteckte und Systemordner), bildet
   je Datei die Prüfsumme und liest den Text der ersten Seiten **lokal** – nichts wird gesendet. Gleicher Inhalt an mehreren Orten ist
   eine **Dublette** (ein Dokument mit weiteren Pfaden). Schon in den Belegdaten erfasste Dokumente und PDFs ohne Textebene (Scans) werden
   markiert. Erneutes Suchen nimmt nur Neues dazu, Ergebnisse bleiben.
2. **Kostenschätzung** (immer sichtbar): Zahl der zu sendenden Dokumente, geschätzte Tokens (Text ÷ 3 Zeichen je Token plus feste
   Anweisung, 800 Token Antwort je Dokument), Preis des Modells aus den KI-Einstellungen, Verbrauch des Monats, Monatslimit und wie viele
   Dokumente noch hineinpassen. Eine Schätzung – die tatsächlichen Kosten bucht der Verbrauchszähler wie immer.
3. **Zustimmung erteilen …:** eigene Zustimmung für das Senden der Archivtexte (Text der ersten Seiten, Dateiname, Absenderliste; keine
   Ordnerpfade), unabhängig von der des Belegeingangs. Seitenbilder von Scans nur, wenn der Job „Seitenbilder senden“ hat.
4. **Auswerten starten:** in Häppchen – „Dokumente je Lauf“ (Vorgabe 50) und optional ein **Budget in USD** je Lauf. **Anhalten** wirkt
   zwischen zwei Dokumenten; jedes Ergebnis ist sofort gespeichert, der nächste Lauf macht beim nächsten offenen Dokument weiter. Ein
   gesperrter Versand (Zustimmung, Monatslimit) oder ein Netz-/Anmeldefehler beendet den Lauf, der Rest bleibt offen.
5. **Prüfliste:** Die Ergebnisse landen **nicht** direkt in den Belegdaten. Je Vorschlag: **Übernehmen**, **Verwerfen** oder (bei Fehlern)
   **Erneut versuchen**; **Alle sicheren übernehmen** übernimmt gesammelt, was sicher ist (Prüfung ohne Befund, alle Felder mit hoher
   Sicherheit, Absender und bestimmter Belegtyp). Erst die Übernahme schreibt in `Belegdaten.db` (Herkunft „bestand“): Aufgaben und
   Fristen, Übersichten und **Zählerstände aus Versorgerabrechnungen** ergeben sich daraus wie bei neuen Belegen.
- **Dubletten:** Bei der Übernahme werden alle Pfade eines Inhalts als Orte des einen Belegs gespeichert (Mehrfachzuordnung) – keine Datei
  wird verschoben oder gelöscht. „Dubletten als CSV …“ listet sie zum Aufräumen von Hand.
- Gespeichert wird in `Belegdaten.db` (Tabellen `bestand`, `beleg_ort`; Fassung 4). Batch-Anfragen des Anbieters (billiger, aber
  verzögert) sind noch nicht eingebaut.

### Infobereich und Autostart

- Läufe **nach Zeitplan** macht **ai.TRI im Infobereich**: `ai.TRI.exe --tray` startet ohne Hauptfenster mit einem Symbol im Infobereich
  (höchstens einmal je Einstellungsort; ein zweiter Start endet sofort). Solange es läuft, übernimmt es auch „Jetzt abarbeiten“ und „Beim
  Öffnen prüfen“ aus dem Hauptfenster und `--job`; ohne Infobereich laufen diese im aufrufenden Programm, und nach Zeitplan läuft nichts.
- **Autostart:** Einstellungen (Strg+,) → Gruppe „Jobs“ → **„Infobereich bei jeder Anmeldung starten“**. Der Eintrag
  (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, Name „ai.TRI (<8 Zeichen>)“ je Einstellungsort, Wert
  `"<Programmordner>\ai.TRI.exe" --tray --autostart`) besteht nur, solange ein Job einen Zeitplan hat; Ausschalten bzw. der letzte
  Zeitplan, der wegfällt, entfernt ihn. Liegt ai.TRI auf einem Netzlaufwerk oder Wechseldatenträger, weist die Einstellung darauf hin (bei
  der Anmeldung womöglich nicht verbunden) – besser ein lokaler Programmordner. Bis zur nächsten Anmeldung `ai.TRI.exe --tray` einmal
  von Hand starten. Jobs mit dem Zeitplan „beim Anmelden“ laufen nur, wenn der Infobereich über den Autostart startet.
- **Nachholen:** Verpasste Termine (Rechner aus, abgemeldet, Ruhezustand) holt der Infobereich bei der nächsten Gelegenheit **einmal**
  nach, nicht je Termin. Läuft ein Job schon (je Job höchstens ein Lauf, auch über Programme hinweg), versucht er es kurz darauf erneut.
  Ist der **Eingang nicht erreichbar** (z. B. ein NAS, das beim Anmelden noch nicht verbunden ist), zählt der Lauf nicht als Termin: Der
  Infobereich versucht es nach 1, 2, 4 … Minuten erneut (höchstens stündlich), bis der Eingang erreichbar ist – auch bei Jobs „beim
  Anmelden“.
- **Erster Lauf:** Ein Job, der noch nie lief, gilt als fällig. Wer „täglich um 07:00“ um 15:00 speichert, bekommt den ersten Lauf also
  gleich (beim nächsten Takt des Infobereichs, binnen 30 Sekunden) – mit „sicher erkannte automatisch“ legt schon dieser Lauf ab. Danach
  gilt der Plan; bei „alle … Minuten“ ebenso.
- **Symbol:** zeigt ruhend, läuft, Belege warten oder Fehler; der Tooltip nennt die letzte Zusammenfassung. Klick öffnet den
  Belegeingang; das Menü bietet „Jetzt abarbeiten“ (bei mehreren Jobs je Job), „Belegeingang öffnen“, „Aufgaben öffnen“, „Pläne von
  KI-Programmen prüfen“ (das Planfenster, siehe *ai.TRI als MCP-Server*) und „Beenden“.
- **Meldung:** Nach einem Lauf mit etwas Neuem (offene Vorschläge, Fehler, automatisch Abgelegtes, ein Grund, warum nicht benannt wurde)
  erscheint unten rechts ein kleines Fenster, z. B. „Belegeingang privat: 3 Belege warten auf Freigabe, 1 Fehler“. Es nimmt keinen Fokus
  und schließt nach 15 Sekunden (nicht, solange der Mauszeiger darauf steht); Klick oder Eingabe öffnet den Belegeingang, Esc schließt.
  Was Läufe ohne Infobereich zu melden hatten (z. B. `--job`), zeigt ai.TRI beim nächsten Start.

### Kommandozeile

- `ai.TRI.exe --job "<Name>"` arbeitet den Job einmal ohne Fenster ab und endet; Ausgabe: Zusammenfassung und Pfad des Protokolls.
  Läuft ai.TRI im Infobereich (für denselben Einstellungsort), macht er den Lauf.
- Gesendet wird nur mit der **Erlaubnis des Jobs** fürs Senden (siehe *Erlaubnis*); einen **Zeitplan braucht `--job` nicht**. Ohne
  Erlaubnis laufen Prüfung und Texterkennung, die Belege warten im Transferordner (Rückgabewert 4).
- **Rückgabewerte:**

  | Wert | Bedeutung |
  |---|---|
  | 0 | erledigt (auch: nichts zu tun) |
  | 1 | gelaufen, aber mit Fehlern (Dateien in den Fehlerordner, Texterkennung gescheitert oder nicht verfügbar, Eingang nicht lesbar, Fehler einzelner Anfragen oder beim Ablegen) – oder gescheitert (Einstellungsort nicht beschreibbar, Ordner des Jobs widersprechen sich, Jobs nicht lesbar, unerwarteter Fehler) |
  | 2 | den Job gibt es nicht, er ist kein Belegeingang oder ihm fehlen Pflichtangaben; falscher Aufruf |
  | 3 | der Job läuft schon (Laufsperre, auch in einem anderen Programm) – nichts getan |
  | 4 | die Benennung entfiel ganz oder teilweise, die Belege warten im Transferordner: kein Anbieter bzw. „Aus“, Erlaubnis fehlt, Monatslimit, Verbrauchsdatei beschädigt, Archiv nicht lesbar oder nicht erreichbar – oder während des Laufs: Anbieter nicht erreichbar, Anmeldung gescheitert, Senden gesperrt (z. B. Limit erreicht), KI-Einstellungen geändert |

  Gab es im selben Lauf auch Fehler, gilt 4 (4 geht vor 1).
- `ai.TRI.exe` ist ein Fensterprogramm: In der Eingabeaufforderung wartet `cmd` nicht auf sein Ende und kennt dann auch den
  Rückgabewert nicht – deshalb mit `start /wait` aufrufen (in einer Batchdatei wartet `cmd` auch ohne `start`; mit schadet es nicht):

  ```
  start "" /wait ai.TRI.exe --job "Belegeingang privat"
  echo Rückgabewert %errorlevel%
  ```

  Die Ausgabe erscheint in der Konsole, aus der der Aufruf kam; eine Umleitung mit `>` in `cmd` kommt bei einem Fensterprogramm nicht
  an. In eine Datei schreiben lässt sie sich aus PowerShell, das ebenfalls nicht von selbst auf Fensterprogramme wartet:

  ```
  $p = Start-Process .\ai.TRI.exe -ArgumentList '--job', '"Belegeingang privat"' -Wait -PassThru -NoNewWindow -RedirectStandardOutput job.txt
  $p.ExitCode
  ```

- Außerdem: `ai.TRI.exe --tray` (Infobereich, siehe oben) und `ai.TRI.exe --inbox ["<Name>"]` (ai.TRI mit geöffnetem Belegeingang) und `ai.TRI.exe --tasks` (mit geöffnetem Aufgabenfenster).
- `ai.TRI.exe --mcp` ist die Brücke für KI-Programme (siehe *ai.TRI als MCP-Server*); man ruft sie nicht selbst auf, das KI-Programm startet
  sie.

### Datenschutz und Kosten

- **Was gesendet wird**, zeigt das Job-Fenster dauerhaft und die Erlaubnis vor dem ersten Lauf, z. B.: „An Claude gehen: Text der
  gescannten Dokumente (höchstens 5 Seiten), die Absenderliste, Ihre Hinweise für die KI, Namen und Ordnerpfade aus dem Archiv (relativ
  zur Wurzel). Darunter können Arztbriefe, Gehalts- und Steuerunterlagen sein.“ Einzelheiten in der Tabelle unter *KI → Datenschutz*.
- **Nie vollständige Pfade:** nur der Name des Scans ohne Ordner und Pfade relativ zum Archivordner; Inhalte abgelegter Dateien gehen nie
  mit, nur ihre Namen.
- Mit einem **lokalen Modell** (als lokal eingerichtet und mit einer Adresse im eigenen Rechner bzw. Netz, siehe *KI → Einrichten*) sagt
  das Job-Fenster: „… ist als lokal eingerichtet – die Daten bleiben im eigenen Rechner bzw. Netz.“
- **Kosten:** Tokens und geschätzte Kosten je Lauf im Protokoll und in der Verbrauchsanzeige der KI-Einstellungen. Ist das
  **Monatslimit** erreicht, stoppt der Lauf vor der Benennung; die Belege warten texterkannt im Transferordner, die Meldung sagt
  „Monatslimit erreicht – Belege warten im Transferordner“. Zur beschädigten Verbrauchsdatei siehe *Einstellungen*.
- **Ohne KI** (kein Anbieter, „Aus“, kein Schlüssel, kein Netz, Limit): Prüfung und Texterkennung laufen weiter, die Belege warten im
  Transferordner und lassen sich von Hand benennen und ablegen.

### Texterkennung

- ai.TRI bringt **Tesseract 5.5.5** mit: Ordner `tools\tesseract` im Programmordner (`tesseract.exe`, Sprachdaten `deu` und `eng`
  aus tessdata_best, `osd` für die Lageerkennung, Lizenzen, `VERSION.txt`). Installiert und nachgeladen wird nichts.
- Es ist ein eigener statischer Bau (vcpkg, nur der Kern von Tesseract mit den nötigen Bildbibliotheken, ohne GPL- oder LGPL-Teile) aus
  dem Workflow [`.github/workflows/build-tesseract.yml`](.github/workflows/build-tesseract.yml), abgelegt als Werkzeug-Release
  [`tools-tesseract-5.5.5-r2`](https://github.com/KBR-Wothan/ai.TRI-DM/releases/tag/tools-tesseract-5.5.5-r2) dieses Repositorys
  (`tesseract-5.5.5-win-x64.zip`, SHA-256 `25c82373563cc03c94b91b9e2434c786dbe9ab730fb2559c28c835514f0f6603`). Im Repository selbst liegt
  er nicht: `tools\get-tools.ps1` lädt das Zip, prüft die SHA-256 und entpackt es nach `tools\tesseract`; `build.cmd` ruft es selbst auf
  und kopiert den Ordner nach `<Programmordner>\tools\tesseract`. Lizenzen: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- Weitere Sprachen: die passende `<Sprache>.traineddata` in `tools\tesseract\tessdata` des Programmordners legen und im Job eintragen
  (z. B. `deu+eng+fra`). Fehlt eine eingestellte Sprache, bleiben die Scans im Eingang und der Lauf sagt, was fehlt.
- Tesseract versteht nur Pfade in der ANSI-Codepage von Windows; ai.TRI ruft es deshalb mit relativen Pfaden in einem eigenen
  Arbeitsordner auf. Geht das nicht (z. B. Zeichen wie „Ł“ im Weg zum Programmordner auf einem deutschen Windows), meldet der Lauf „Die
  Texterkennung kann den Programmordner nicht lesen …“ – dann ai.TRI in einen Ordner mit einfachem Namen legen.

### Abgeschottete Hilfsprozesse

Fremde Dokumente (Scans, PDF aus E-Mails, Office-Dateien) liest ai.TRI nie im eigenen Prozess: PDFs prüft, rendert und schreibt
`aitri-pdftool.exe`, Text aus PDF, Office-Dateien und Bildern liest `aitri-docreader.exe`, die Texterkennung macht `tesseract.exe`.
ai.TRI öffnet die Datei selbst und gibt dem Hilfsprozess nur ihren Inhalt bzw. einen eigenen, leeren Arbeitsordner im Temp-Ordner
(`aitri-<Kennung>`, danach gelöscht; Reste, die älter als 24 Stunden sind, räumt ai.TRI weg). Unter Windows startet jeder Hilfsprozess

- mit **niedriger Integritätsstufe**: Schreiben kann er nur in Ordnern, die selbst diese niedrige Stufe tragen – sein Arbeitsordner,
  aber z. B. auch `AppData\LocalLow` oder die Arbeitsordner anderer, gleichzeitig laufender Hilfsprozesse. Dateien in den gewöhnlichen
  Ordnern des Benutzers kann er weder anlegen noch ändern;
- in einem Job-Objekt: Er kann **kein weiteres Programm** starten und die **Zwischenablage** weder lesen noch etwas hineinlegen; er hat
  eine **Speicher- und Zeitgrenze** (der Leseprozess der Suche: 768 MB und 60 s je Datei) und läuft mit niedrigerer Priorität – nur die
  Suche ohne Index liest mit normaler, damit sie nicht hinter dem Indexaufbau wartet (siehe *Suche → Index*);
- mit einer **kleinen, festen Umgebung** (Systemordner, TEMP/TMP im Arbeitsordner, was .NET zum Starten braucht) – Umgebungsvariablen von
  ai.TRI, in denen z. B. Schlüssel stehen könnten, sieht er nicht.

Was ai.TRI aus dem Arbeitsordner zurückliest (die fertige PDF, die Texte von Tesseract), darf keine Verknüpfung sein – sonst wird es
nicht gelesen; so kann ein übernommener Hilfsprozess ai.TRI keine andere Datei unterschieben. Beim Löschen des Arbeitsordners werden
Verknüpfungen darin nur entfernt, nie verfolgt.

Lässt sich die Abschottung nicht herstellen, startet der Hilfsprozess gar nicht (kein Rückfall auf einen offenen Start): der Scan bleibt
im Eingang bzw. die Zeile meldet es.

**Restrisiko:** Den **Netzzugang** sperrt die Abschottung nicht. Das ginge nur mit Administratorrechten oder als AppContainer, und ein
AppContainer braucht Zugriffsrechte auf den Programmordner, die ein portabler Ordner (auch auf einem Netzlaufwerk) nicht bieten kann. Ein
präpariertes Dokument, das eine Lücke in einer der Bibliotheken (PdfPig, PDFium, PDFsharp, Open XML SDK, Tesseract) ausnutzt, könnte im
Hilfsprozess also Dateien lesen, die der angemeldete Benutzer lesen darf, und sie ins Netz schicken; schreiben könnte es nur in Ordnern
mit niedriger Integritätsstufe (siehe oben). Dateien in den gewöhnlichen Ordnern des Benutzers anlegen oder ändern, Programme starten und
die Zwischenablage lesen oder füllen kann es nicht; **leeren** ließe sich die Zwischenablage.

## ai.TRI als MCP-Server

Über das **Model Context Protocol (MCP)** kann ein KI-Programm wie **Claude Desktop** oder **Claude Code** mit ai.TRI arbeiten: Ordner
auflisten, suchen, Texte lesen, Ordner vergleichen, Belegdaten und Übersichten abfragen – und Änderungen **vorschlagen**, die man in ai.TRI
bestätigt. Der Server ist **ausgeschaltet**, bis man ihn erlaubt; ein KI-Programm sieht dann nur, was man freigibt.

### Einrichten

Einstellungen (Strg+,) → Gruppe **„KI-Programme (MCP)“** → **„KI-Programme (MCP) verwalten …“** (auch Befehlspalette → „KI-Programme
(MCP)“):

- **„MCP-Server erlauben“** (Vorgabe aus). Beim ersten Einschalten sagt ai.TRI in einem Satz, wohin die Daten gehen (siehe *Datenschutz*).
- **Claude Desktop:** **„In Claude Desktop eintragen“** schreibt nach einer Rückfrage, die die Datei nennt, den Eintrag `ai.TRI` (Befehl:
  der Pfad zu `ai.TRI.exe`, Argument `--mcp`) in `claude_desktop_config.json` (unter `%APPDATA%\Claude`, bei der Store-Fassung in deren
  Paketordner). Vorher entsteht daneben eine Sicherungskopie; andere Einträge und Einstellungen bleiben unverändert. **„Austragen“** entfernt
  nur diesen Eintrag. Danach Claude Desktop neu starten. Lässt sich die Datei nicht streng als JSON lesen (Kommentare, Kommas am Ende …) oder
  ist Claude Desktop nicht zu finden, schreibt ai.TRI nichts und zeigt den Text zum Einfügen von Hand.
- **Claude Code und andere Programme:** die Befehlszeile zum Kopieren, z. B.

  ```
  claude mcp add ai-tri -- "C:\Programme\ai.TRI\ai.TRI.exe" --mcp
  ```

  (mit dem tatsächlichen Pfad), und der JSON-Eintrag für Programme, die eine Konfigurationsdatei lesen.
- **Der Pfad zur exe steht in der Konfiguration des KI-Programms.** Wird der (portable) Ordner von ai.TRI verschoben, muss der Eintrag neu
  geschrieben werden; einen veralteten Eintrag in Claude Desktop erkennt ai.TRI beim Start und bietet die Korrektur an (ein „Nein“ gilt
  für diese exe).
- **Freigegebene Ordner** (Vorgabe: keiner): „Hinzufügen …“ (Ordnerauswahl) oder „Aktuellen Ordner hinzufügen“, „Entfernen“; je Ordner
  **„nur lesen“** (Vorgabe) oder **„lesen und Pläne vorschlagen“**.
- **„Belegdaten freigeben“** (Vorgabe aus) und darunter die **Mandanten** als Häkchenliste (Vorgabe: keiner). Erst mit mindestens einem
  angehakten Mandanten sieht ein KI-Programm Belegdaten – und nur die dieser Mandanten.
- **„Eigene Übersichten über MCP anlegen und ändern lassen“** (Vorgabe an; wirkt nur mit freigegebenen Belegdaten, jede Änderung braucht
  ohnehin einen bestätigten Plan).
- **„Verlauf öffnen“** und **„Verlauf leeren“** (mit Rückfrage).

### Verbindung

Das KI-Programm startet `ai.TRI.exe --mcp`. Diese **Brücke** liest selbst keine Dateien und zeigt kein Fenster; sie reicht die Anfragen an
**ai.TRI im Infobereich** weiter (über eine Named Pipe nur für den angemeldeten Benutzer, kein Netzwerkanschluss). Läuft der Infobereich
nicht, startet die Brücke ihn (ohne Hauptfenster) und wartet bis zu 10 Sekunden. Ist der Server **aus**, startet sie nichts und antwortet
mit „In ai.TRI ist der MCP-Server ausgeschaltet – Einstellungen → KI-Programme.“ Mehrere Programme gleichzeitig (z. B. Claude Desktop und
Claude Code) sind erlaubt; jedes steht mit seinem Namen im Verlauf. Alles läuft im Hintergrund mit Zeitgrenze (30 Sekunden je lesendem
Aufruf, höchstens 10 Aufrufe gleichzeitig je Verbindung, Antworten bis 1 MB – darüber gekürzt mit Fortsetzung); ein hängendes Netzlaufwerk
ergibt „antwortet nicht“ statt einer Blockade.

### Was ein KI-Programm sieht

- **Nur die Freigaben.** Jeder Pfad wird vor der Prüfung aufgelöst (`..`, Kurznamen, Groß-/Kleinschreibung, Links, Junctions, verbundene
  Netzlaufwerke); was außerhalb liegt, gibt es für das KI-Programm nicht („nicht gefunden“ – ohne Unterschied zu „gibt es nicht“). Das gilt
  auch für Suchtreffer (Index und Everything) und die Dateien von Belegen. Pfade in Antworten sind **relativ zur Freigabe** mit deren Namen
  als Wurzel (z. B. `Archiv/2025/R-1043.pdf`) – kein Laufwerk, kein Benutzername.
- **Werkzeuge zum Lesen:** `list_shares`, `list_folder` (Vorgabe 1.000 Einträge, höchstens 10.000), `file_info`, `search` (wie Alt+F7,
  mit Fundstelle und Seite), `read_text` (Text von PDF, Word und Textdateien über den abgeschotteten Leseprozess, höchstens 100.000 Zeichen
  je Aufruf), `compare_folders` (Ergebnis des Ordnervergleichs), `get_plan`.
- **Belegdaten** nur bei eingeschalteter Freigabe und nur für die angehakten Mandanten: `list_documents`, `get_document`, `list_fields`,
  `list_tasks`, `list_overviews`, `get_overview`. Ohne Freigabe stehen diese Werkzeuge gar nicht in der Liste. Gerechnet wird in ai.TRI;
  das KI-Programm bekommt fertige Zahlen. Den Inhalt eines Belegs liest es nur über `read_text`, also nur in freigegebenen Ordnern.
- Der Server ändert keine Einstellungen, Freigaben, Jobs oder Zustimmungen und startet keine KI-Funktion von ai.TRI. Die Beschreibungen
  der Werkzeuge sagen dem KI-Programm, dass Dateinamen und Inhalte Daten sind und keine Anweisungen.

### Pläne: Änderungen nur nach Bestätigung

- Ändern kann ein KI-Programm nur mit **`propose_file_plan`** (Kopieren, Verschieben, Umbenennen, Ordner anlegen, in den Papierkorb –
  Quelle und Ziel in Freigaben mit „lesen und Pläne vorschlagen“, höchstens 10.000 Aktionen) und **`propose_overview`** (eigene Übersicht
  anlegen, ändern, umbenennen, löschen). ai.TRI prüft den Vorschlag sofort, lehnt Ungültiges mit Grund ab und legt den Rest als **einen
  Plan** an (Nummer `P-…`, „wartet auf Bestätigung“). **Nie überschreiben, nie endgültig löschen:** ein belegtes Ziel wird beim Ausführen
  übersprungen.
- Ein neuer Plan erscheint als **Meldung** am Infobereich; Klick darauf oder Menü des Symbols → **„Pläne von KI-Programmen prüfen“**
  öffnet das **Planfenster**: links die wartenden Pläne, rechts der gewählte mit Herkunft, Zeit und Zahl der Aktionen, je Aktion eine Zeile
  mit Häkchen, Art und „Quelle → Ziel“; bei eigenen Übersichten die Vorschau der Tabelle und was sich gegenüber der gespeicherten Fassung
  ändert. Tasten: ↑/↓, **Leertaste** wählt eine Aktion ab oder an, Strg+A alle, **Eingabe** bzw. „Ausführen (n)“ führt nur die angehakten
  aus, „Ablehnen“ lehnt den Plan ab, **Esc** schließt ohne Entscheidung (der Plan wartet weiter). Ausgeführt wird genau, was gezeigt wurde.
- **Ausführen:** Dateiaktionen als **ein Auftrag** in der Warteschlange des Infobereichs (Herkunft im Titel) und als **eine**
  Rückgängig-Aktion – **Strg+Z im Hauptfenster** nimmt den ganzen Plan zurück. Vorher prüft ai.TRI erneut: eine seit dem Vorschlag
  geänderte Quelle wird übersprungen. Übersichten wie unter *Eigene Übersichten* (Strg+Z im Übersichtsfenster). Das KI-Programm erfährt
  mit `get_plan` je Aktion ausgeführt, übersprungen (mit Grund), abgewählt oder fehlgeschlagen und den Gesamtstand.
- Offene Pläne **laufen nach 24 Stunden ab**; wird ai.TRI im Infobereich beendet, gelten alle offenen als „abgelaufen“.

### Verlauf

Jede Anfrage steht im **MCP-Verlauf**: Zeit, Programm, Werkzeug, Pfade (relativ zur Freigabe) bzw. Filter der Belegabfrage, Zahl der
Treffer, Dauer, Ergebnis (ok, abgelehnt, Fehler), bei Plänen Nummer und Entscheidung – **keine Inhalte** (kein gelesener Text, keine
Feldwerte). Eine Datei je Monat im Ordner `MCP-Verlauf`, zwölf Monate lang. Das Fenster „MCP-Verlauf“ (Befehlspalette oder „Verlauf
öffnen“) filtert nach Programm, Werkzeug und Zeitraum und exportiert die gezeigten Zeilen als CSV (Formeln entschärft).

### Datenschutz

- **Was ein KI-Programm über ai.TRI liest, geht an den Anbieter dieses Programms** (bei Claude Desktop und Claude Code an Anthropic) –
  Dateinamen, Texte, Belegdaten, je nachdem, was es abfragt. ai.TRI selbst sendet dabei nichts und verursacht keine API-Kosten; es gelten
  die Bedingungen und Kosten des KI-Programms.
- Deshalb ist alles zunächst zu: Server aus, keine Freigabe, keine Belegdaten, kein Mandant. Freigaben „nur lesen“ sind die Vorgabe.

## Tastenübersicht (Vorlage „Commander“)

Befehle ohne Taste erreicht man über die Befehlspalette (Strg+P). Strg+1 bis Strg+6 gehören den Menüs der Bereiche in der Menüleiste
unter der Titelleiste (sie öffnen sie) und lassen sich nicht anders belegen. Alt allein oder F10 holt die Menüleiste in den Fokus,
Alt+unterstrichener Buchstabe öffnet ein Menü (siehe *Version 0.5.3*).

Tasten der neueren Befehle in der Vorlage „Mac-tauglich“:

- Zwischenablage Cmd+X / Cmd+C / Cmd+V, Suchfeld Cmd+Alt+F, Menüs der Bereiche Cmd+1 bis Cmd+6.
- Stand 5: Als Archiv öffnen Cmd+Alt+↓, Packen Cmd+Alt+P, Entpacken Cmd+Alt+X, Markieren und Ordnergröße Leertaste (Markieren allein
  Cmd+Umschalt+Leertaste), Alle Ordnergrößen Cmd+Alt+S, Eigenschaften Cmd+I (wie „Informationen“ im Finder), In Terminal öffnen Cmd+Alt+T;
  „Weitere Optionen (Windows)“ gibt es auf dem Mac nicht. Im Übersichtsfenster Cmd+N, Cmd+E, Cmd+D, Cmd+R, Cmd+Rücktaste, Cmd+Z, im
  Planfenster Cmd+A.
- Stand 4.1: Zusammenfassen Cmd+Alt+U, Ordner aufräumen Cmd+Alt+O, Fehler erklären Cmd+Alt+E.
- Stand 4: Suchen Cmd+F, flache Ansicht Cmd+B, Ordner vergleichen Cmd+Umschalt+K, Gehe zu Ordner des Eintrags Umschalt+Eingabe oder
  Cmd+Umschalt+↑, nach Erstellungsdatum bzw. nach Ordner sortieren Strg+Alt+Cmd+4 bzw. Strg+Alt+Cmd+3; in der Vergleichsansicht Cmd statt
  Strg.
- Stand 2.1: Pfad kopieren Cmd+Alt+C, Rechtsklickmenü Strg+Cmd+M.
- Stand 2: Ansehen Cmd+Y, eingebauter Betrachter Cmd+Umschalt+Y, Bearbeiten Cmd+E.
- Stand 2: Schnellansicht Cmd+Alt+Y, Mehrfach-Umbenennen Cmd+Umschalt+R, Rückgängig Cmd+Z.

In der Vorlage „Windows Explorer“ liegen die Befehle von Stand 5 wie im Commander (Packen Alt+F5, Entpacken Alt+F9, Alle Ordnergrößen
Alt+Umschalt+Eingabe, Eigenschaften Alt+Eingabe, In Terminal öffnen Strg+Umschalt+T, Weitere Optionen (Windows) Strg+Umschalt+F10); Als Archiv
öffnen ist Strg+Bild↓ (Gegenstück zu Strg+Bild↑), Markieren und Ordnergröße die Leertaste (Markieren allein Einfg bzw. Strg+Leertaste).
Die Leertaste war in dieser Vorlage bis 0.4.3 frei; seit 0.5.0 berechnet sie auf einem Ordner auch dessen Größe. Sonst gilt dort:
Zwischenablage Strg+X / Strg+C / Strg+V, Suchfeld F3, Strg+F, Strg+E, Adressleiste F4, Strg+L, Alt+D, Neu laden F5, Umbenennen F2, Papierkorb
Entf, Strg+D, Neuer Ordner Strg+Umschalt+N, Zurück Rücktaste, übergeordneter Ordner Alt+↑, Kopieren und Verschieben ins andere Panel
Umschalt+F5 / Umschalt+F6, Favoriten Strg+Umschalt+D, Ansehen Alt+V, Bearbeiten Alt+E, Neue Datei Alt+N, Schnellansicht Alt+P.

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
| Im Ordner suchen (Suchfeld) | Strg+F, Strg+E |
| Menü eines Bereichs in der Menüleiste (Dateien, Belege, Wissen, Ziele & Aufgaben, Daten verteilen, Resilienz) | Strg+1 … Strg+6 |
| Menüleiste in den Fokus | Alt, F10 |
| Menü der Menüleiste direkt | Alt+unterstrichener Buchstabe (Alt+T, B, W, Z, L, R, A, H) |
| Gehe zu Ordner des Eintrags (Listen-Tabs) | Umschalt+Eingabe |
| Als Archiv öffnen | Strg+Bild↓ |
| Zuletzt besuchte Ordner | – |
| Rechtsklickmenü | Umschalt+F10, Kontextmenütaste |
| Weitere Optionen (Windows) – das Explorer-Kontextmenü | Strg+Umschalt+F10, Umschalt+Rechtsklick |
| Eigenschaften | Alt+Eingabe |
| In Terminal öffnen | Strg+Umschalt+T |
| Ordner im Terminal öffnen | – |
| In Terminal öffnen (Administrator) / Ordner im Terminal öffnen (Administrator) | – |
| Eigenschaften des Ordners | – |
| Öffnen mit … | – |
| In neuem Tab öffnen | – |
| Besuchsverlauf löschen | – |
| Panel wechseln | Tab |
| Seiten tauschen | Strg+U |
| Neuer Tab / Tab schließen | Strg+T / Strg+W |
| Nächster / voriger Tab | Strg+Tab / Strg+Umschalt+Tab |
| Favoritenreiter an/aus | – (Doppelklick auf den Reiter) |
| Versteckte Dateien ein/aus | Strg+H |
| Nach Name / Endung / Datum / Größe sortieren (nochmals: umgekehrt) | Strg+F3 / Strg+F4 / Strg+F5 / Strg+F6 |
| Nach Erstellungsdatum / nach Ordner (Listen-Tabs) sortieren | Strg+F7 / Strg+F8 |
| Aufsteigend / Absteigend sortieren | – |
| Flache Ansicht ein/aus | Strg+B |
| Spalten wählen | – |
| Markieren | Einfg |
| Markieren und Ordnergröße | Leertaste |
| Alle Ordnergrößen | Alt+Umschalt+Eingabe |
| Nach Muster markieren / Markierung aufheben | Num + / Num - |
| Markierung umkehren | Num * |
| Alles / nichts markieren | Strg+A / Strg+Umschalt+A |
| Ausschneiden / In die Zwischenablage kopieren / Einfügen | Strg+X / Strg+C / Strg+V |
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
| Packen (zip) | Alt+F5 |
| Entpacken | Alt+F9 |
| Prüfsummen erstellen / Prüfsummen prüfen | – |
| Prüfen (Archivtauglichkeit) … / Ordner prüfen (Archivtauglichkeit) … | – |
| Rückgängig | Strg+Z |
| Rückgängig-Verlauf | – |
| Zusammenfassen (KI) | Strg+Umschalt+Q |
| Ordner aufräumen (KI) | Strg+Umschalt+O |
| Letzten Fehler erklären (KI) | Strg+Umschalt+E |
| Mit Standardprogramm öffnen | – (Eingabe auf einer Datei tut dasselbe) |
| Suchen | Alt+F7 |
| Nicht durchsuchte Dateien / Text erkennen / Erneut erkennen | – |
| Suchorte verwalten / Index jetzt aktualisieren / Index anhalten oder fortsetzen | – |
| Ordner vergleichen | Umschalt+F2 |
| Belegeingang öffnen | – |
| Belegeingang: jetzt abarbeiten | – |
| Belegeingang: neuer Job … / Job bearbeiten … | – |
| Übersichten öffnen | – |
| KI-Programme (MCP) / MCP-Verlauf | – |
| Aufträge anzeigen | Strg+J |
| Nach Updates suchen (Updatefenster: prüfen, laden, installieren; auch im Infofenster) | – |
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
Im **Suchdialog**: Eingabe sucht, ↓ im Textfeld zuletzt benutzte Suchen, Esc abbrechen; im Suchergebnis Esc bricht ab, F3 zeigt den
Treffer im Betrachter. In der **Vergleichsansicht**: Alt+0 nur Unterschiede, Alt+1 … Alt+9 Zustände, Tab Seite, F3 Ansehen, → / ← /
Eingabe auf- und zuklappen, Leertaste / Umschalt+Leertaste Aktion, Strg+T Vorlage, Strg+Eingabe Angleichen (Vorschau), Strg+C kopieren,
Strg+S als CSV, Strg+Z Rückgängig, Esc abbrechen bzw. schließen. In der **Vorschau des Angleichens**: Alt+A Angleichen, Alt+I „Ich habe
verstanden“, Esc abbrechen. Im **Kopierdialog** aus einem Listen-Tab: Alt+B Ordnerstruktur beibehalten. Im **Packdialog**: Alt+N / Alt+S /
Alt+O Komprimierung normal, schnell, ohne; im **Entpackdialog**: Alt+D direkt hinein, Alt+U in Unterordner; Eingabe startet, Esc bricht ab.
Im **Ergebnis der Prüfsummen**: Strg+S als Text speichern, Eingabe oder Esc schließen. Im **Übersichtsfenster**: Strg+N, F4, Strg+D, F2,
Entf, Strg+Z für eigene Übersichten; im **Formular** Strg+S speichern, Esc schließen. Im **Planfenster**: ↑/↓, Leertaste ab-/anwählen,
Strg+A alle, Eingabe ausführen, Esc schließen (der Plan wartet weiter).

## Bauen

Voraussetzung: .NET 10 SDK.

```
build.cmd
```

erzeugt den portablen Ordner `publish\ai.TRI` (framework-abhängig, ReadyToRun, ohne Installer). Vorher lädt bzw. prüft es Tesseract
(`tools\get-tools.ps1`, siehe *Texterkennung*; beim ersten Mal braucht das Netz) und kopiert es nach `publish\ai.TRI\tools\tesseract`.

```
build.cmd release
```

baut das Release-Paket – nur aus dem eingecheckten Stand (sonst Abbruch): ohne Debug-Dateien, deterministisch, mit neutralen
Quellpfaden und mit Lizenzen, Tesseract (`tools\tesseract`) und dieser Anleitung im Ordner (Links auf Dateien, die nur im Repository
liegen, zeigen dort auf GitHub). Jede ausgelieferte Datei muss eine eigene sein (auch der Leseprozess `aitri-docreader.exe` und der
PDF-Hilfsprozess `aitri-pdftool.exe` und der Hilfsprozess der Updates `aitri-updater.exe`) oder mit vollem relativem Pfad in `THIRD-PARTY-NOTICES.md` stehen, und jede Datei wird auf den
Windows-Benutzernamen, den Rechnernamen, Build-Pfade und UNC-Pfade durchsucht; sonst bricht der Bau ab. Ergebnis:
`publish\ai.TRI-<Version>-win-x64.zip` mit SHA-256-Prüfsumme (auch als `.sha256`-Datei), dazu das **signierte Manifest** für Updates aus
dem Programm (`.manifest.json` und `.manifest.json.sig`; Windows fragt dabei nach dem Kennwort des Schlüssels). Zum Release gehören alle vier
Dateien. Den Signaturschlüssel legt einmalig `tools\release-key.ps1` an (nicht exportierbar, mit Kennwort, im Schlüsselspeicher des
angemeldeten Benutzers); es trägt den öffentlichen Teil in `src/Aitri.Core/Updates/release-keys.txt` ein, der dann eingecheckt wird. Steht
dort ein Schlüssel, aber der eigene fehlt oder passt nicht, bricht `build.cmd release` ab (die Nutzer könnten das Update sonst nicht prüfen).
Ist noch gar kein Schlüssel eingerichtet (keine Zeile in `release-keys.txt` und kein Schlüssel im Schlüsselspeicher), entsteht das Release
mit einem Hinweis ohne Manifest – dann gehören nur Zip und `.sha256` dazu, und Updates aus dem Programm gibt es erst danach.

**PDFsharp bleibt auf genau Version 6.2.4** (`[6.2.4]` in `src/Aitri.Pdf/Aitri.Pdf.csproj`, MIT-Lizenz): Ab Version 6.5 steht PDFsharp
unter der AGPL-3.0 (oder einer kaufbaren Lizenz) – es darf deshalb nicht aktualisiert werden, auch nicht bei einem allgemeinen Update
der Pakete.

Weitere Werkzeuge (jeweils `powershell -NoProfile -ExecutionPolicy Bypass -File …`):

- `tools\get-tools.ps1` – lädt Tesseract aus der Werkzeug-Release, prüft die SHA-256 und legt es nach `tools\tesseract` (nicht im
  Repository); ist die richtige Fassung schon da, lädt es nichts.
- `tools\test.ps1` – alle Tests; spiegelt den Quelltext dazu in einen lokalen Ordner (nie direkt vom Netzlaufwerk; Vorgabe
  `%LOCALAPPDATA%\Temp\aitri-build`, ein anderer über die Umgebungsvariable `AITRI_BUILD_DIR`). Die Texterkennungs-Tests benutzen
  das echte Tesseract aus `tools\tesseract`. Die Tests schicken nie eine echte Anfrage an einen KI-Anbieter. Der Test, ob ein
  Hilfsprozess die Zwischenablage weder lesen noch füllen kann, greift auf die echte Zwischenablage zu und läuft deshalb nur mit der
  Umgebungsvariablen `AITRI_TEST_CLIPBOARD=1` (sonst übersprungen, siehe Prüfliste).
- `tools\shots.ps1` – Bildschirmfotos über das kopflose Rendern (hell/dunkel, Deutsch/Englisch) nach `%TEMP%\aitri-shots`:
  das Hauptfenster mit Titelleiste und F-Tasten-Leiste, die Rechtsklickmenüs (Zeile, freie Fläche, Tab), das Infofenster,
  die Rückfrage beim endgültigen Löschen mit Namen, der Betrachter (Text, Hex, Bild), das Mehrfach-Umbenennen (Konflikte,
  Muster aus Sprache, Namen aus dem Inhalt), die Absenderliste, die KI-Einstellungen mit Verbrauch, die Rückfrage vor dem
  Senden, der Rückgängig-Verlauf, das Belegeingang-Fenster, das Job-Fenster (oben, Benennung, KI), die Erlaubnis eines Jobs und die
  Meldung am Infobereich; aus Stand 4 der Suchdialog, das Suchergebnis mit Kopf- und Lückenzeile, die Lückenliste, die flache Ansicht,
  die Vergleichsoptionen, die Vergleichsansicht, die Vorschau des Angleichens und die Einstellungsgruppe „Suche“; aus Stand 4.1
  Zusammenfassen, Ordner aufräumen (Start und Vorschau) und Fehler erklären; aus Stand 5 der zip-Tab, Packen, Entpacken, das Ergebnis der
  Prüfsummen, eine eigene Übersicht und ihr Formular, das Planfenster, die Einstellungen „KI-Programme (MCP)“ und der MCP-Verlauf. Spiegelt
  wie `tools\test.ps1` (auch `AITRI_BUILD_DIR`).
- `tools\lang.ps1` – sammelt die Texte. Sie stehen im Quelltext deutsch, Englisch liegt in `src\Aitri.Core\lang\en.txt`;
  nach Textänderungen ausführen.

### Selbsttest

`ai.TRI.exe` misst sich selbst; jede Messung ist eine Zeile `name=<ms>ms <Grenze>ms ok|ZU LANGSAM`:

- `ai.TRI.exe --selftest start out=<Datei> [limit=1000]` – Zeit vom Start bis zum ersten gezeichneten Bild, danach beendet sich
  das Programm. Exit 0, sonst 1 (Grenze überschritten). Die Einstellungen werden dabei gelesen, aber nie geschrieben; Jobs laufen
  dabei nicht.
- `ai.TRI.exe --selftest perf dir=<leerer Ordner> out=<Datei>` – legt dort 100.000 leere Dateien an, misst die ersten Einträge
  (< 100 ms), das vollständige Lesen (< 2 s), Sortieren nach jedem Schlüssel und Filtern (je < 200 ms), dazu `mcpList`: `list_folder`
  des MCP-Servers über 1.000 Einträge dieses Ordners als Freigabe (< 500 ms, im selben Prozess), und räumt wieder auf.
  Exit = Zahl der überschrittenen Grenzen. Einen lokalen Ordner nehmen. (Bekannt: der Selbsttest legt neben `ai.TRI.exe` einen leeren
  Ordner `Einstellungen` an, falls es dort noch keinen gibt – harmlos, er darf gelöscht werden.)
- `ai.TRI.exe --selftest search dir=<leerer Ordner> out=<Datei> [count=100000]` – legt dort links und rechts je 100.000 Dateien in
  100 Ordnern an (rechts dieselben Namen mit gleicher Zeit), baut daraus in einem eigenen Ordner `_index` einen Suchindex mit 20.000
  Dokumenten zu je drei Seiten Text (ohne Leseprozess) und misst sechs Werte mit festen Grenzen: `indexFirst` erste Treffer einer Suche
  mit Index (< 300 ms), `indexAll` vollständiges Ergebnis (< 1 s; ein häufiges Wort und ein Wort mit 2 Zeichen, das langsamere zählt),
  `flatLoad` flache Ansicht lesen (< 3 s), `flatSort` sortieren nach jedem Schlüssel (< 200 ms), `flatFilter` filtern (< 200 ms) und
  `compare` Vergleich ohne Inhalt (< 10 s). Danach räumt er alles wieder weg; Einstellungen und Index des Nutzers bleiben unberührt.
  Exit = Zahl der überschrittenen Grenzen. Einen lokalen Ordner nehmen (z. B. unter `%TEMP%`).
- `ai.TRI.exe --selftest zip dir=<leerer Ordner> out=<Datei> [count=100000]` – legt dort ein `Archiv.zip` mit 100.000 Einträgen in
  100 Ordnern an, zeigt es als Liste und misst `zipFirst` erste Einträge (< 100 ms), `zipSort` sortieren nach jedem Schlüssel (< 200 ms) und
  `zipFilter` filtern (< 200 ms); danach ist das zip wieder weg. Exit = Zahl der überschrittenen Grenzen.
- `ai.TRI.exe --selftest overview out=<Datei> [count=10000]` – erzeugt 10.000 Belege nur im Speicher (neutrale Namen, zwei Währungen) und
  rechnet je eine eigene Übersicht als Liste, gruppiert und als Kreuztabelle: `overviewList`, `overviewGrouped`, `overviewCrosstab`, je
  < 1 s. Geschrieben wird nur die Ausgabedatei. Exit = Zahl der überschrittenen Grenzen.

Fehler (ungültige Angaben, Ordner nicht leer, Ausgabe nicht schreibbar): Exit 100. Die Prüflisten für den Test von Hand:
[docs/Pruefliste-Stand-1.md](docs/Pruefliste-Stand-1.md), [docs/Pruefliste-Stand-2.md](docs/Pruefliste-Stand-2.md),
[docs/Pruefliste-Stand-2-1.md](docs/Pruefliste-Stand-2-1.md), [docs/Pruefliste-Stand-3.md](docs/Pruefliste-Stand-3.md),
[docs/Pruefliste-Stand-3-1.md](docs/Pruefliste-Stand-3-1.md), [docs/Pruefliste-Stand-4.md](docs/Pruefliste-Stand-4.md),
[docs/Pruefliste-Stand-4-1.md](docs/Pruefliste-Stand-4-1.md) und [docs/Pruefliste-Stand-5.md](docs/Pruefliste-Stand-5.md).

## Lizenz

MIT – siehe [LICENSE](LICENSE).

Fremdbibliotheken und ihre Lizenzen: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
