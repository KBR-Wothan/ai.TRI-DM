# Konzept: ai.TRI DATAmanager – Dateimanager mit zwei Panels („Best of“), zusammen mit dem CSS ArchiveManager in einem Programm

Stand: 2026-12-09 · Status: **freigegeben** (Autor, 2026-12-09) · ergänzt 2026-12-10: Belegeingang als Stand 3 ([eigenes Konzept](2026-12-10-belegeingang-design.md)), Vorautorisierung durch Jobs (5.7a), Grundsatz „Jobs immer änderbar“ (5.6)

**Name: ai.TRI DATAmanager**, Kurzform **ai.TRI DM** (gesprochen „Ai-tri“ wie „Eitri“; Entscheidung des Autors 2026-12-09, Schreibweise und Kurzform 2026-12-10 – vorher „AI.tri datamanager“). Nach Eitri, dem Zwergenschmied der nordischen Sage, der mit Brokkr die unzerstörbaren Schätze der Götter schmiedete (Mjölnir, Draupnir, Skidbladnir) – Sinnbild für ein Werkzeug, das Dateien bearbeitet und sicher verwahrt, sodass nichts verloren geht. Das „AI“ im Namen steht für die KI-Funktionen, das strategische Alleinstellungsmerkmal (5.7a). Schreibweise: Titelleiste, README und Releases „ai.TRI DATAmanager“, wo es knapp sein muss „ai.TRI DM“; im Fließtext der Konzepte kurz „ai.TRI“. Technisch `ai.TRI` (exe `ai.TRI.exe`, Einstellungsordner `ai.TRI`); öffentliches GitHub-Repository `ai.TRI-DM` (Konto des Autors, angelegt 2026-12-10). Im Code ist der Namensraum `Aitri`, weil ein Punkt dort `AI` und `tri` als zwei Ebenen trennen würde.

## 1. Absicht und Anlass

Ein Dateimanager mit zwei Panels im Stil der bekannten Commander-Programme. Er vereint die beliebtesten und wichtigsten Funktionen von Total Commander, Far Manager, Midnight Commander, Double Commander, Directory Opus, OneCommander und TeraCopy und ergänzt sie um moderne Bedienelemente (Befehlspalette, Schnellsprung, Filter durch Lostippen).

Schwerpunkte des Autors:
1. **Schnelligkeit** – beim Start, beim Öffnen großer Ordner, bei Dateioperationen.
2. **Bedienfreundlichkeit** – alles auffindbar, ohne Kürzel auswendig zu kennen.
3. **Mausfreies Arbeiten** – jede Funktion ist ohne Maus gleichwertig erreichbar.
4. **Ohne Installation** – ein Ordner, den man entpackt und aus dem man die exe startet.

**Strategisches Alleinstellungsmerkmal:** viele **KI-gestützte Komfortfunktionen**, eingebaut über die Schnittstellen der KI-Anbieter und zusätzlich als MCP-Server für KI-Programme wie Claude Desktop und Claude Code (5.7a). Der Commander ist das Fundament, die KI macht ai.TRI besonders.

**Ein Programm mit dem CSS ArchiveManager** (Entscheidung des Autors 2026-12-09; eine frühere Überlegung, beide getrennt zu halten, ist damit überholt). Beide arbeiten auf Ordnern und Dateien und brauchen dieselben Grundlagen (lange Pfade, ungewöhnliche Namen, rclone/Cloud, Prüfsummen, Rückgängig); die geplante Vergleichsansicht der Sicherung ist im Kern bereits ein Zwei-Panel-Commander; und die WinForms-Oberfläche des ArchiveManagers müsste für den Mac ohnehin neu entstehen. Das gemeinsame Programm hat drei Bereiche (5.2a): **Dateien** (der Commander), **Prüfen** (heutiger ArchiveManager) und **Sichern** (Sicherung des ArchiveManagers). Der Commander entsteht zuerst; Prüfen und Sichern ziehen danach um (Abschnitt 6).

Vorgabe für alle Programme des Autors: **so bauen, dass eine spätere Portierung auf macOS möglichst einfach ist.** Der Mac muss in der ersten Version nicht laufen.

## 2. Ziele, Nicht-Ziele, Anti-Ziele

**Ziele (Version 1 = Bereich „Dateien“)**
1. Hauptfenster mit zwei Panels, Tabs, Pfadleiste, Befehlszeile und F-Tasten-Leiste (5.2).
2. Vollständige Tastaturbedienung, Befehlspalette, Schnellsprung, Filter durch Lostippen, frei belegbare Tasten (5.3).
3. Dateioperationen im Hintergrund mit Warteschlange, Konfliktlösung, Prüfung, Papierkorb, Rückgängig, Mehrfach-Umbenennen (5.4).
4. Werkzeuge: Betrachter, externe Betrachter je Dateityp, Schnellansicht, Suche, flache Ansicht, Ordnervergleich mit Angleichen, zip-Archive wie Ordner, Ordnergrößen, Prüfsummen, Terminal hier, Explorer-Kontextmenü, Eigenschaften (5.5).
5. Heller und dunkler Modus, Deutsch und Englisch, Einstellungen neben der exe (5.6).
6. Windows 10 und 11, .NET 10, portabler Ordner ohne Installation (3).
7. KI-Grundlage, eingebaute KI-Funktionen der Stände 2–4 (einschließlich Belegeingang) und MCP-Server (5.7a).
8. Die Umschaltung der Bereiche ist von Anfang an angelegt (5.2a); in Version 1 gibt es nur „Dateien“ – Prüfen und Sichern erscheinen erst, wenn sie da sind (keine Platzhalter).

**Auslieferung in Zwischenständen** (Entscheidung des Autors 2026-12-09) – jeder Stand ist für sich nutzbar und wird veröffentlicht:
1. Panels, Tabs, Navigation, Tastatur, Befehlspalette, Schnellsprung, Filter; Kopieren, Verschieben, Löschen über die Warteschlange mit Konflikten; Einstellungen, hell/dunkel, Sprachen. *Ab hier alltagstauglich.* Befehlsmodell und Plattformschicht entstehen hier vollständig, nicht vorläufig.
2. Rückgängig, Mehrfach-Umbenennen, Betrachter, externe Betrachter je Dateityp, Schnellansicht, Bearbeiten mit externem Editor. **KI:** Grundlage (Anbieter, Nachfrage, Verbrauch), Befehlspalette in Alltagssprache, Muster aus Sprache, Umbenennen nach Beispiel, Namen aus dem Inhalt. *Muss die Anforderungen des Belegeingangs erfüllen* (Belegeingang-Konzept, Abschnitt 3: strukturierte Antworten und Seitenbilder, Vorautorisierung für Läufe ohne Fenster, Verbrauch über Prozesse hinweg, zusammengesetzte Rückgängig-Aktionen, gemeinsame Benennung mit Vorlage, Absenderliste und Hinweisen).
3. **Belegeingang** (Entscheidung des Autors 2026-12-10; [eigenes Konzept](2026-12-10-belegeingang-design.md)): Scans aus einem Eingangsordner prüfen, mit Tesseract durchsuchbar machen, von der KI nach Schema benennen und dem Archiv zuordnen lassen, mit Vorschlagsliste oder automatisch, lernend aus Archiv und Korrekturen. Bringt das allgemeine **Job-Modell mit Zeitplan, Nachholen und Infobereich-Betrieb** mit (bisher mit „Sichern“ geplant) sowie den PDF-Teil der Inhaltsprüfung und die Zeichenreparatur für Namen aus dem ArchiveManager.
4. Suche (mit Everything), flache Ansicht, Ordnervergleich und Angleichen. **KI:** Zusammenfassen, Ordner aufräumen, Fehler erklären.
5. zip-Archive, Ordnergrößen, Prüfsummen, Terminal, Kontextmenü, Eigenschaften, Feinschliff. **KI:** MCP-Server. *Ende Version 1.*
6. **Bereich „Prüfen“**: alle Funktionen des heutigen ArchiveManagers (Abschnitt 6), mit KI-Aufräum-Hinweisen; die KI-Kürzung zieht in die gemeinsame KI-Grundlage um.
7. **Bereich „Sichern“**: Sicherung mit Aufträgen, Cloud-Zielen, Spiegeln und Vergleichsansicht (Abschnitt 6), auf dem Job-Modell und dem Infobereich aus Stand 3. Danach ersetzt das gemeinsame Programm den WinForms-ArchiveManager.

**Später** (nach Stand 7, jeweils mit eigener Oberfläche, wenn sie kommen)
- Vorschau für PDF und Office-Dateien.
- Dateien vergleichen (Textunterschiede nebeneinander).
- Archive außer zip: 7z, rar (nur lesen), tar, gz – Öffnen, Packen, Entpacken.
- Verbindungen über rclone im Bereich „Dateien“: SFTP, FTP, WebDAV, Dropbox, OneDrive, Google Drive als Panels (Konten und Einrichtung aus dem Bereich „Sichern“ werden mitbenutzt).
- Erweiterungen durch Dritte (Plugins).
- macOS (und ggf. Linux).

**Nicht-Ziele**
- Kein Ersatz für Explorer-Integration (kein „Als Standard-Dateimanager“ registrieren, keine Shell-Erweiterung).
- Kein eingebauter Texteditor – F4 öffnet einen externen Editor.
- Keine ausgegrauten Knöpfe oder Platzhalter für spätere Funktionen.

**Anti-Ziele** – gescheitert, auch wenn es technisch läuft, wenn …
- die Oberfläche **einfriert**: beim Öffnen eines Ordners, bei einem hängenden Netzlaufwerk, während einer Kopie, bei einer Rückfrage;
- eine Funktion **nur mit der Maus** erreichbar ist;
- eine KI – eingebaut oder über MCP – **Dateien ändert, ohne dass der Nutzer den Vorschlag gesehen und bestätigt hat**, oder eine KI-Änderung nicht rückgängig zu machen ist;
- Daten **an einen KI-Anbieter gehen, ohne dass der Nutzer weiß, was und wohin**, oder ein KI-Programm über MCP Ordner außerhalb der Freigaben sieht;
- ai.TRI **ohne KI** (kein Schlüssel, kein Netz) schlechter läuft als ein Dateimanager ohne KI;
- wer nur **prüfen oder sichern** will (die heutige Zielgruppe des ArchiveManagers), erst den Commander verstehen muss: Prüfen und Sichern bleiben mit der Maus genauso geführt bedienbar wie heute, und das Programm startet im zuletzt benutzten Bereich;
- beim Umzug eine Funktion des ArchiveManagers **verloren geht** oder vorhandene Daten (Einstellungen, Abkürzungen, Aufträge, Stände, Protokolle, Sicherungen an den Zielen) nicht weiter genutzt werden können;
- Dateien **still** verloren gehen oder überschrieben werden: jede Operation endet mit einem sichtbaren Ergebnis, Fehler werden mit Datei und Grund genannt;
- endgültiges Löschen ohne Rückfrage passiert oder der Papierkorb umgangen wird, ohne dass der Nutzer das gewählt hat;
- ein Start länger als **1 Sekunde** bis zum bedienbaren Fenster dauert (Folgestart auf einem üblichen Büro-Rechner mit SSD; der erste Start nach dem Hochfahren darf bis **2 Sekunden** dauern – Entscheidung des Autors 2026-12-09) oder ein Ordner mit 100.000 Einträgen beim Scrollen ruckelt;
- das Programm Einträge in der Registry oder Dateien außerhalb seines Einstellungsortes hinterlässt (ausgenommen Papierkorb, Temp-Ordner während einer Operation, die vom Nutzer gewählten Ziele, der vom Nutzer ausgelöste MCP-Eintrag in der Konfiguration eines KI-Programms, 5.7a, und der vom Nutzer eingeschaltete Autostart-Eintrag für den Infobereich-Betrieb der Jobs, Stand 3);
- Windows-Eigenheiten so tief im Code stecken, dass eine Mac-Fassung die Oberfläche oder die Logik neu schreiben müsste.

## 3. Rahmenbedingungen

- **Plattform:** Windows 10/11 (x64, auf Wunsch arm64). macOS später.
- **Laufzeit:** .NET 10 wird vorausgesetzt (framework-abhängig veröffentlicht). Fehlt sie, zeigt Windows beim Start der exe von sich aus ein Fenster mit dem Hinweis auf die benötigte Runtime und dem Download-Link von Microsoft. Dafür wird nichts gebaut.
- **Oberfläche:** Avalonia (MIT-Lizenz), weil dieselbe Oberfläche später auch unter macOS läuft (Entscheidung des Autors, Abschnitt 4).
- **Verteilung:** ein **portabler Ordner** (zip zum Entpacken): die exe plus die wenigen nativen Bibliotheken von Avalonia/Skia daneben, ohne Installer, nichts in der Registry. *Entscheidung des Konzeptautors:* Eine einzelne exe würde diese Bibliotheken bei jedem ersten Start in einen bleibenden Ordner unter `%TEMP%` entpacken – das widerspräche „keine Dateien außerhalb des Einstellungsortes“ und verlangsamte den ersten Start. „Ohne Installation“ ist mit dem Ordner erfüllt.
- **Öffentlich** (Entscheidung des Autors 2026-12-09): öffentliches GitHub-Repository mit Releases wie beim ArchiveManager. Daraus folgt: eigene Lizenz für das Programm (Vorschlag MIT), Datei mit den Lizenzen aller Fremdbibliotheken im Release, Klärung, ob die Everything-SDK-Bibliothek weitergegeben werden darf (sonst Anbindung über das von Everything mitgelieferte `es.exe` bzw. die laufende Everything-Instanz), Hinweis in der README zur Windows-Warnung „unbekannter Herausgeber“ bei der nicht signierten exe (Code-Signatur ist kein Ziel von Version 1). Keine Daten, Pfade oder Namen des Autors im Repository.
- **Lizenzen:** nur Bibliotheken mit freizügigen Lizenzen (MIT, BSD, Apache), die eine Weitergabe der exe erlauben.
- **Sprachen:** Deutsch (Quelltexte) und Englisch, mit dem Sprachverfahren des ArchiveManagers (`L.T`/`L.F`, `lang\en.txt`, `tools\lang.ps1`).
- **Neues Repository** für das gemeinsame Programm, gleiche Arbeitsweise wie beim ArchiveManager (xUnit-Tests, `build.cmd`, Tests nur von lokaler Kopie, nicht vom Netzlaufwerk). Neues Repository: `ai.TRI-DM` auf GitHub (öffentlich, angelegt 2026-12-10); es hält die WinForms-Geschichte aus dem Avalonia-Programm heraus. Das Repository des ArchiveManagers (`CSS-ArchiveManager`) bleibt bis zur Ablösung für Wartungs-Releases bestehen und **wird nach der Integration in ai.TRI auf GitHub gelöscht** (Entscheidung des Autors 2026-12-10; das Löschen selbst erst nach ausdrücklicher Bestätigung zu diesem Zeitpunkt).

## 4. Ansätze und Entscheidung

| Weg | Beschreibung | Für | Gegen |
|---|---|---|---|
| A – WinForms | Panels selbst gezeichnet, wie die Oberfläche des ArchiveManagers | Schnellster Start, bekannte Technik, Oberflächenteile des ArchiveManagers übernehmbar | Nur Windows: Für den Mac müsste die Oberfläche komplett neu entstehen |
| B – WPF | Windows-Oberfläche mit Themes | In der .NET Desktop Runtime enthalten, gute Darstellung | Nur Windows, langsamerer Start |
| C – Terminal | Oberfläche im Konsolenfenster | Läuft sofort auch auf dem Mac, schnell gebaut | Keine Vorschau, kein Drag & Drop, Aussehen begrenzt |
| **D – Avalonia** | Eine grafische Oberfläche für Windows, macOS, Linux | Oberfläche nur einmal bauen, modern, gute Virtualisierung großer Listen | Etwas langsamerer Start als WinForms, neue Technik |
| E – Kern gemeinsam, Oberfläche je Plattform | WinForms jetzt, Mac-Oberfläche später | Schnellster Start unter Windows | Die Oberfläche – der größte Teil – entstünde zweimal |

**Entschieden (Autor, 2026-12-09): Weg D – Avalonia.** Ausschlaggebend ist die Vorgabe der späteren Mac-Portierung.

## 5. Festlegungen

### 5.1 Aufbau und Plattformschicht

- **Drei Schichten:**
  1. **Kern** (keine Oberfläche, keine Plattformaufrufe): Ordnermodell, Sortierung, Filter, Auswahl, Warteschlange der Operationen, Konfliktregeln, Rückgängig-Verlauf, Mehrfach-Umbenennen, Vergleich, Suche, Einstellungen, Tastenbelegung, Befehle, KI-Anbindung (Anbieter, Nachfrage, Verbrauch, Auswerten und Prüfen der KI-Antworten), MCP-Server (Werkzeuge, Freigaben, Pläne, Verlauf).
  2. **Plattformschicht** (schmale Schnittstellen, je Plattform eine Fassung): geschützte Ablage von Schlüsseln, Ordner auflisten, Dateiinfo, Kopieren/Verschieben/Löschen auf Dateiebene, Papierkorb, Laufwerke und Netzlaufwerke, Symbole je Dateityp, Kontextmenü des Systems, Eigenschaftenfenster, „Wer sperrt diese Datei?“, Terminal öffnen, Datei mit Standardprogramm öffnen.
  3. **Oberfläche** (Avalonia): Fenster, Panels, Dialoge, Tastaturverarbeitung. Greift nur auf den Kern zu, nie direkt auf die Plattform.
- In Kern und Oberfläche: **kein** P/Invoke, keine Windows-Pfadannahmen (kein festes `\`, keine Laufwerksbuchstaben als Pflicht, Groß-/Kleinschreibung je Dateisystem), keine Registry.
- **Befehle als Grundlage:** Jede Funktion ist ein benannter Befehl (Kennung, Anzeigename, Standardtaste je Vorlage, Bedingung, wann er verfügbar ist, ob er Dateien ändert, ob er für den MCP-Server freigegeben ist). Tastatur, Befehlspalette, F-Tasten-Leiste, Menüs und Kontextmenü rufen dieselben Befehle auf. Das garantiert, dass nichts nur mit der Maus geht.

### 5.2 Hauptfenster

```
┌ ◀ ▶  C:\Projekte\Kunde A ▸ 2026 ▸ Angebote ─────────┬ D:\Sicherung ─────────────────────┐
│ [Angebote] [Rechnungen] [+]                        │ [Sicherung] [+]                    │
│ Name                     Größe     Geändert         │ Name               Größe  Geändert │
│ ..                                                  │ ..                                 │
│ ▸ Entwürfe               <Ordner>  08.12. 14:02     │ ▸ 2025             <Ordner>        │
│ ■ Angebot-123.pdf        1,2 MB    09.12. 09:15     │   Archiv.zip       45 MB  …        │
│ ■ Angebot-124.docx         88 KB   09.12. 10:40     │                                    │
│   Kalkulation.xlsx        230 KB   07.12. 16:22     │                                    │
├─ Filter: angeb ─────────── 2 von 14 markiert, 1,3 MB┴────────────────────────────────────┤
│ C:\Projekte\Kunde A\2026\Angebote>                                                       │
│ F3 Ansehen  F4 Bearbeiten  F5 Kopieren  F6 Verschieben  F7 Ordner  F8 Löschen  Strg+P …   │
└──────────────────────────────────────────────────────────────────────────────────────────┘
```

- **Zwei Panels** mit je eigenen **Tabs**. Ein Panel ist aktiv (deutlich hervorgehoben), das andere ist Ziel für Kopieren/Verschieben.
- **Spalten:** Name, Erweiterung (abschaltbar), Größe, Geändert; weitere (Erstellt, Attribute, Typ) über die Spaltenauswahl. Sortierung per Klick oder Tastatur (Strg+F3 Name, Strg+F4 Erweiterung, Strg+F5 Datum, Strg+F6 Größe). Ordner immer oben.
- **Pfadleiste:** jeder Teil anklickbar (Untermenü mit Geschwisterordnern), Strg+L macht sie zur Texteingabe mit Vervollständigung.
- **Statuszeile je Panel:** Filter, Anzahl markiert/gesamt, Größe der Markierung, freier Platz.
- **Befehlszeile** unten, **F-Tasten-Leiste** ganz unten (zeigt die Belegung mit gedrückter Umschalt-/Alt-/Strg-Taste).
- **Laufwerkswahl** Alt+F1 / Alt+F2 (links/rechts): Laufwerke, Netzlaufwerke, Favoriten.
- **Hidden/System-Dateien** ein- und ausblendbar (Strg+H).
- Fenstergröße, Spaltenbreiten, offene Tabs und Pfade werden beim Beenden gemerkt und beim Start wiederhergestellt.

### 5.2a Bereiche

```
[ Dateien | Prüfen | Sichern ]
```
- Eine schmale Umschaltung oben unter der Titelleiste (Strg+1 / Strg+2 / Strg+3 sind dafür reserviert; die Favoriten-Tasten aus 5.3 liegen deshalb auf Alt+1 … Alt+9). Ein Bereich erscheint erst, wenn es ihn gibt; in Version 1 ist die Leiste ausgeblendet.
- **Dateien** – der Commander (5.2–5.5).
- **Prüfen** – Funktionen des heutigen ArchiveManagers. Sie arbeiten auf dem Ordner bzw. der Auswahl, die im aktiven Panel von „Dateien“ steht, und lassen sich von dort direkt aufrufen (Befehlspalette, z. B. „Prüfen: Audit dieses Ordners“). Ergebnislisten bieten „In Dateien zeigen“.
- **Sichern** – Aufträge, Ziele, Läufe, Verlauf. Die Vergleichsansicht Quelle ↔ Ziel öffnet sich als Tab im Bereich „Dateien“ (linkes Panel Quelle, rechtes Panel Ziel, nur lesend), mit den Zuständen aus dem Sicherungskonzept.
- Alle Bereiche nutzen dieselbe Statuszeile, dieselbe Warteschlange für lange Vorgänge, dieselbe Befehlspalette und dasselbe Rückgängig-Prinzip.
- Das Programm startet im zuletzt benutzten Bereich.

### 5.3 Bedienung und Tastatur

- **Lostippen filtert:** Buchstaben grenzen die Liste des aktiven Panels sofort ein (Teilstring, ohne Groß-/Kleinschreibung); Esc hebt den Filter auf, Rücktaste löscht Zeichen. Mit Alt+Buchstabe springt man stattdessen zum ersten passenden Eintrag (Commander-Gewohnheit), ohne zu filtern.
- **Befehlspalette Strg+P** (Mac: Cmd+Umschalt+P): Suche über alle Befehle nach Name, auch mit Tippfehlern/Teilwörtern; zeigt Tastenkürzel daneben; zuletzt benutzte Befehle oben.
- **Schnellsprung Strg+G:** Teile eines Ordnernamens tippen → Treffer aus Favoriten, Verlauf und häufig/zuletzt besuchten Ordnern, gewichtet nach Häufigkeit und Aktualität. Enter wechselt dorthin. Der Besuchsverlauf wird lokal in den Einstellungen gespeichert und ist löschbar.
- **Favoriten Strg+D:** Liste bearbeitbarer Lieblingsordner mit eigener Taste je Eintrag (Alt+1 … Alt+9 frei belegbar; Strg+1 … Strg+3 schalten die Bereiche um, 5.2a).
- **Markieren:** Einfg und Leertaste (Leertaste berechnet bei Ordnern die Größe), Umschalt+Pfeile, Num+ / Num− (Muster, z. B. `*.pdf`), Num* (umkehren), Strg+A. Markierung bleibt beim Sortieren und Filtern erhalten.
- **Navigation:** Enter öffnet Ordner/Datei (Datei mit Standardprogramm, Archiv als Ordner), Rücktaste eine Ebene höher, Alt+←/→ zurück/vor, Strg+Bild↑ zum übergeordneten Ordner, Strg+\ zur Wurzel.
- **Panels:** Tab wechselt das aktive Panel, Strg+U tauscht die Seiten, Strg+← / Strg+→ öffnet den Ordner unter dem Cursor im anderen Panel; Strg+T neuer Tab, Strg+W Tab schließen, Strg+Tab nächster Tab.
- **Befehlszeile:** Tippen bei Fokus in der Befehlszeile; Strg+Enter übernimmt den Namen unter dem Cursor, Strg+Umschalt+Enter den vollständigen Pfad. Ausführen im aktuellen Ordner über die System-Shell; Ausgabe in einem eigenen Fenster (Terminal), damit nichts blockiert.
- **Tastenbelegung frei einstellbar** über ein Fenster mit Suche (Befehl → Taste, Konflikte werden angezeigt). Vorlagen: **„Commander“** (F-Tasten, Standard unter Windows) und **„Mac-tauglich“** (Cmd-Kürzel statt F-Tasten). Export/Import als Datei.
- **Fokus ist immer sichtbar.** Jeder Dialog ist komplett mit Tastatur bedienbar (Tab-Reihenfolge, Enter = Standardknopf, Esc = Abbrechen, Zugriffstasten mit Alt).

**Standardbelegung (Auszug, Vorlage „Commander“ / Vorlage „Mac-tauglich“)**

| Befehl | Commander | Mac-tauglich |
|---|---|---|
| Ansehen | F3 | Cmd+Y |
| Bearbeiten | F4 | Cmd+E |
| Neue Datei | Umschalt+F4 | Cmd+Alt+N |
| Kopieren | F5 | Cmd+Umschalt+C |
| Verschieben | F6 | Cmd+Umschalt+M |
| Umbenennen | F2 / Umschalt+F6 | Enter (auf Mac üblich) bzw. Cmd+R |
| Neuer Ordner | F7 | Cmd+Umschalt+N |
| Löschen (Papierkorb) | F8 / Entf | Cmd+Rücktaste |
| Endgültig löschen | Umschalt+F8 / Umschalt+Entf | Cmd+Alt+Rücktaste |
| Befehlspalette | Strg+P | Cmd+Umschalt+P |
| Schnellsprung | Strg+G | Cmd+G |
| Suche | Alt+F7 | Cmd+F |
| Schnellansicht | Strg+Q | Cmd+Alt+Y |
| Mehrfach-Umbenennen | Strg+M | Cmd+Umschalt+R |
| Rückgängig | Strg+Z | Cmd+Z |

Die Mac-Spalte ist ein Vorschlag; sie wird erst mit der Mac-Fassung endgültig und muss mit den Systemkürzeln von macOS abgeglichen werden.

### 5.4 Dateioperationen

- **Warteschlange im Hintergrund:** Kopieren, Verschieben, Löschen, Packen, Entpacken werden Aufträge. Aufträge laufen **nacheinander**; ein Auftrag kann auf Wunsch „sofort parallel“ gestartet werden (z. B. kleine Kopie auf ein anderes Laufwerk). Anhalten, Fortsetzen, Abbrechen je Auftrag und für alle.
- **Anzeige:** schmaler Balken in der Statuszeile (Gesamtfortschritt, Geschwindigkeit, Restzeit), ausklappbar zur Liste aller Aufträge mit aktueller Datei. Nach Ende: Ergebnis je Auftrag (✔ / ⚠ mit Fehlerliste), bleibt sichtbar, bis es weggeklickt wird.
- **Kopierdialog (F5/F6):** zeigt Quelle, Ziel (vorbelegt mit dem anderen Panel, bearbeitbar), Anzahl/Größe; Optionen: Prüfsumme nach dem Kopieren, Zeitstempel und Attribute übernehmen, nur neuere überschreiben. Enter startet sofort.
- **Verschieben** innerhalb desselben Laufwerks ist eine Umbenennung (sofort); über Laufwerke hinweg Kopieren + Prüfen + Löschen der Quelle erst nach erfolgreicher Kopie der jeweiligen Datei.
- **Konflikte:** Rückfrage mit Name, Größe und Datum beider Seiten (neuere Seite hervorgehoben). Antworten: Überschreiben, Überspringen, Umbenennen (Vorschlag „Name (2).ext“), Nur wenn neuer, jeweils auch „für alle weiteren dieses Auftrags“. Die Rückfrage hält **nur ihren** Auftrag an; die Oberfläche und andere Aufträge laufen weiter.
- **Fehler einzelner Dateien** (gesperrt, keine Rechte, Pfad zu lang am Ziel, Platte voll): Rückfrage Wiederholen / Überspringen / Alle überspringen / Abbrechen; bei „gesperrt“ nennt sie das sperrende Programm (Windows: Restart-Manager-API). Ohne Antwort innerhalb des Auftrags läuft nichts weiter, die Oberfläche bleibt bedienbar.
- **Platz am Ziel** wird vor dem Start geprüft; reicht er nicht, Hinweis mit fehlender Menge und Rückfrage.
- **Unterbrochene Kopie:** halb geschriebene Zieldateien werden beim Abbrechen entfernt (Kopie läuft in eine temporäre Datei neben dem Ziel und wird erst am Ende umbenannt).
- **Löschen:** Standard Papierkorb (F8/Entf, Rückfrage abschaltbar). Endgültig (Umschalt+F8) immer mit Rückfrage, die Anzahl Dateien/Ordner und Gesamtgröße nennt. Netzlaufwerke ohne Papierkorb: Hinweis, dass endgültig gelöscht wird.
- **Rückgängig (Strg+Z):** für Umbenennen (auch mehrfach), Verschieben, Kopieren (= Kopie löschen, in den Papierkorb), neuer Ordner/neue Datei, Löschen in den Papierkorb (= wiederherstellen). Nicht für endgültiges Löschen und Überschreiben (das wird im Konfliktdialog gesagt). Ein Verlaufsfenster zeigt die letzten 100 Aktionen; jede lässt sich einzeln zurücknehmen, solange die betroffenen Dateien seither unverändert sind (sonst Hinweis statt Rücknahme). Der Verlauf überdauert einen Neustart.
- **Umbenennen** direkt in der Liste (F2/Umschalt+F6): Name ohne Erweiterung markiert, Tab springt zur Erweiterung, Enter übernimmt, Esc bricht ab; ungültige Zeichen werden sofort gemeldet.
- **Mehrfach-Umbenennen (Strg+M):** Vorlage aus Bausteinen (`[N]` Name, `[E]` Erweiterung, `[C]` Zähler mit Start/Schritt/Stellen, `[D]`/`[T]` Datum/Zeit der Datei, Teilbereiche `[N2-5]`), Suchen/Ersetzen mit optionalen regulären Ausdrücken, Groß-/Kleinschreibung. **Vorschau** alt → neu für alle markierten Dateien, Konflikte und ungültige Namen rot; Ausführen nur ohne Konflikte. Als eine Aktion rückgängig machbar. Vorlagen speicherbar.
- **Lange Pfade und ungewöhnliche Namen** (über 260 Zeichen, Leerzeichen oder Punkt am Ende, reservierte Namen wie `CON`) werden überall korrekt gelistet, kopiert, verschoben, gelöscht und umbenannt (Windows-Fassung der Plattformschicht auf Basis von `Native.cs` des ArchiveManagers).
- **Drag & Drop** zwischen Panels und mit anderen Programmen (Standard: Kopieren, Umschalt: Verschieben, Alt: Verknüpfung), geht über dieselbe Warteschlange.
- **Neue Datei** (Umschalt+F4), **Verknüpfung** und **symbolischer Link** über die Befehlspalette.

### 5.5 Werkzeuge (Version 1)

- **Betrachter (F3):** eigenes Fenster; Text mit Kodierungserkennung (UTF-8/16, ANSI), Zeilenumbruch umschaltbar, auch Dateien über 1 GB (seitenweise gelesen, nie ganz im Speicher); Bilder (gängige Formate, Zoom); Hex-Ansicht für alles andere. Suche (F7, Weitersuchen Umschalt+F7), Esc schließt. N/P blättert zur nächsten/vorigen Datei des Panels.
- **Schnellansicht (Strg+Q):** das inaktive Panel zeigt den Inhalt der Datei unter dem Cursor (gleiche Darstellung wie der Betrachter, schreibgeschützt) und wechselt beim Bewegen mit; bei Ordnern Anzahl und Größe. Erneut Strg+Q beendet.
- **Externe Betrachter je Dateityp** (Wunsch des Autors „Integration von Viewern“; Auslegung des Konzeptautors): In den Einstellungen lässt sich je Dateityp (Erweiterungen, z. B. `pdf`, `jpg;png;heic`) ein externes Programm als Betrachter eintragen, z. B. SumatraPDF oder IrfanView, mit Argumenten (`%1` = Datei). F3 öffnet dann dieses Programm; Umschalt+F3 öffnet immer den eingebauten Betrachter. Ohne Eintrag gilt der eingebaute.
- **Bearbeiten (F4):** öffnet den in den Einstellungen gewählten Editor (Standard: System-Standardprogramm für Text). Mehrere Editoren nach Dateityp möglich.
- **Suche (Alt+F7):** Name (Muster, Teilstring, regulärer Ausdruck), Inhalt (Text, mit Kodierung, Groß-/Kleinschreibung), Größe, Datum, Attribute; ab dem aktuellen Ordner oder ausgewählten Orten. Treffer erscheinen **laufend** als Liste in einem Panel („Suchergebnis“-Tab); dort wirken alle Befehle (Kopieren, Löschen, Ansehen, Gehe zu Ordner). Abbrechbar. Ist **Everything** installiert und läuft, beantwortet dessen Index die Namenssuche sofort; Inhaltssuche filtert dann nur diese Treffer.
- **Flache Ansicht (Strg+B):** alle Dateien aller Unterordner in einer Liste, mit Spalte „Ordner“; beliebig tief, abbrechbar beim Einlesen.
- **Ordner vergleichen und angleichen:** vergleicht die beiden Panels (rekursiv wählbar) nach Name, Größe, Datum (Toleranz 2 s), optional Inhalt; Ergebnisliste mit Symbol je Eintrag (gleich, nur links, nur rechts, links neuer, rechts neuer). Pro Eintrag Richtung wählbar (→, ←, ignorieren, löschen); Vorschau der Aktionen mit Zählern; Ausführen über die Warteschlange.
- **zip-Archive wie Ordner:** Enter öffnet ein zip als Ordner (lesen, Dateien herauskopieren, ansehen). Packen (Alt+F5) markierter Dateien in ein neues zip, Entpacken (Alt+F9) ins andere Panel. Ändern innerhalb eines bestehenden zip (hinzufügen/löschen) in Version 1 nur durch Neu-Packen – Entscheidung des Umsetzers, ob das in V1 kommt.
- **Ordnergrößen:** Leertaste auf einem Ordner oder Befehl „Alle Ordnergrößen“ (Alt+Umschalt+Enter); im Hintergrund, abbrechbar, Ergebnis in der Größenspalte.
- **Prüfsummen:** erstellen (SHA-256, MD5, SHA-1) als `.sha256`-Datei o. ä. und prüfen gegen eine solche Datei; Ergebnisliste.
- **Terminal hier** (Befehl, Standard Strg+Umschalt+T, Windows: Windows Terminal, sonst PowerShell), **Explorer-Kontextmenü** (Umschalt+F10 bzw. Kontextmenütaste, Windows), **Eigenschaften** (Alt+Enter, System-Eigenschaftenfenster).

### 5.6 Aussehen, Sprachen, Einstellungen

- **Heller und dunkler Modus**, Standard: wie das Betriebssystem. Akzentfarbe für das aktive Panel. Schriftart und -größe der Listen einstellbar; Zeilenhöhe kompakt/normal.
- **Symbole** je Dateityp vom System (Windows-Shell), im Hintergrund geladen und zwischengespeichert; bis sie da sind, ein neutrales Symbol.
- **Sprachen** Deutsch und Englisch, beim ersten Start nach Systemsprache, umschaltbar.
- **Einstellungsort:** Ordner `Einstellungen` neben der exe, wenn er beschreibbar ist (portabel, z. B. USB-Stick); sonst `%APPDATA%\ai.TRI` (Mac später: `~/Library/Application Support/ai.TRI`). Liegt eine Datei `portable.txt` neben der exe, wird nur der Ordner neben der exe benutzt; ist er nicht beschreibbar, Hinweis beim Start.
- **Einstellungsformat:** Textdateien (JSON), menschenlesbar; Tastenbelegung und Favoriten als eigene Dateien zum Weitergeben.
- **Einstellungsfenster** mit Suche, alle Optionen per Tastatur erreichbar.
- **Grundsatz für alle Jobs** (Entscheidung des Autors 2026-12-10; gilt für jede Funktion mit Jobs bzw. Aufträgen, z. B. Belegeingang, Sichern, und für alle künftigen): **Einstellbar heißt beim Einrichten und jederzeit später.** Jede Einstellung, die beim Einrichten eines Jobs abgefragt wird, lässt sich später im Job-Fenster ändern. Änderungen gelten ab dem nächsten Lauf; ein laufender Lauf wird nicht verändert. Jede Funktion legt in ihrem Konzept fest, was eine Änderung mit Vorhandenem macht (bereits verarbeitete Dateien, offene Vorschläge, Dateien in bisherigen Ordnern, gespeicherter Zustand) und sagt es dem Nutzer beim Speichern. Wo eine Änderung aus Sicherheitsgründen nur auf einem bestimmten Weg geht (z. B. ein Sicherungsziel an einen anderen Ort: als neues Ziel statt Umbiegen des alten), bietet das Job-Fenster genau diesen Weg an – die Änderung bleibt möglich. Erweitert eine Änderung, was an einen KI-Anbieter gesendet oder ohne Rückfrage geändert wird, ist die Vorautorisierung des Jobs erneut zu bestätigen (5.7a).

### 5.7 Schnelligkeit

- **Start:** bedienbares Fenster in unter 1 s (Ziel 0,5 s). Mittel: ReadyToRun-Vorkompilierung, kompilierte Avalonia-Bindungen, nur das Nötigste beim Start laden (Symbole, Verlauf, Everything-Anbindung danach). Ob NativeAOT nutzbar ist, prüft der Umsetzer (5.11).
- **Ordner einlesen** im Hintergrund, Ergebnisse stückweise anzeigen (erste Einträge nach < 100 ms auch bei großen Ordnern). Das Panel zeigt „wird gelesen …“ und bleibt bedienbar; Wechsel in einen anderen Ordner bricht das laufende Lesen ab.
- **Netzlaufwerke/hängende Pfade:** Zugriffe mit Zeitlimit; ein hängender Pfad blockiert nur sein Panel, mit Hinweis „Antwortet nicht – weiter warten / abbrechen“.
- **Große Listen:** Virtualisierung, Sortieren und Filtern von 100.000 Einträgen in < 200 ms.
- **Automatische Aktualisierung:** Änderungen im angezeigten Ordner (durch andere Programme) erscheinen ohne Neuladen (Dateisystem-Überwachung, gebündelt), Cursor und Markierung bleiben erhalten. Strg+R lädt manuell neu.
- **Messbar:** Ein Selbsttest (Kommandozeile `--selftest`, Muster des ArchiveManagers) misst Startzeit, Einlesen eines Testordners mit 100.000 Dateien sowie Sortieren/Filtern und meldet Überschreitungen.

### 5.7a KI-Funktionen (strategisches Alleinstellungsmerkmal)

**Entschieden (Autor, 2026-12-09):** Der strategische USP von ai.TRI sind **viele KI-gestützte Komfortfunktionen**. Der Commander ist das solide Fundament; die KI macht ai.TRI besonders. Angebunden wird KI auf **zwei Wegen zugleich (Weg C)**:

| Weg | Was passiert | Für | Gegen |
|---|---|---|---|
| A – ai.TRI ruft die KI selbst auf (API) | Eingebaute Funktionen, z. B. „Namen vorschlagen“, Alltagssprache in der Befehlspalette | Direkt in Panels, Vorschau und Rückgängig eingebettet, schnell | Braucht API-Schlüssel oder lokales Modell; kostet je Anfrage |
| B – ai.TRI ist ein MCP-Server | Claude Desktop, Claude Code oder andere KI-Programme bearbeiten Dateien über die sichere Schicht von ai.TRI | Kein eigener Schlüssel nötig; ganze Aufgaben; ai.TRI sorgt für Sicherheit | Dialog läuft außerhalb von ai.TRI |
| **C – beides** | Kleine Komfortfunktionen eingebaut (A), große Aufgaben von außen (B) | Vereint beides | Am meisten Aufwand, verteilt auf Zwischenstände |

**Grundregeln** (gelten für A und B)
1. **Ohne KI voll nutzbar.** Fehlt Schlüssel, Modell oder Verbindung, erscheinen die KI-Befehle nicht bzw. melden klar, was fehlt; nichts anderes ist betroffen.
2. **Erst Vorschau, dann Ausführen.** Jeder KI-Vorschlag, der Dateien ändert, erscheint als Liste „alt → neu“ bzw. als Zielbaum; ausgeführt wird erst nach Bestätigung, über die Warteschlange, und er ist rückgängig machbar (5.4). Auch einzelne Einträge des Vorschlags lassen sich abwählen oder von Hand ändern.
3. **Der Nutzer weiß, was gesendet wird.** Vor dem ersten Senden je Funktion (und auf Wunsch jedes Mal) zeigt ai.TRI, **welche Art von Daten** (Namen, Dateiliste, Inhalt) an **welchen Anbieter** geht; abschaltbar je Funktion. Gesendet wird immer nur das Nötigste (z. B. Namen ohne vollständige Pfade, wo es reicht). Lokale Modelle sind als solche gekennzeichnet („verlässt den Rechner nicht“).
4. **Anbieter frei wählbar:** Anthropic (Claude), OpenAI-kompatible Schnittstellen (deckt viele Anbieter ab) und lokale Modelle (z. B. Ollama, LM Studio). Je Funktion lässt sich ein Anbieter/Modell festlegen (z. B. Namen aus Inhalt lokal, Ordner aufräumen mit Claude).
5. **Kosten sichtbar:** Verbrauchsanzeige je Monat (Anfragen, Tokens, geschätzte Kosten je Anbieter), optionales Monatslimit, bei dessen Erreichen KI-Funktionen nach Rückfrage pausieren.
6. **Schlüssel geschützt:** API-Schlüssel nie im Klartext auf der Platte (Windows: DPAPI über die Plattformschicht; Mac später: Schlüsselbund). Nicht in exportierten Einstellungen.
7. **Nichts wird still gesendet:** Kein Hintergrund-Senden ohne Auslösen durch den Nutzer (auch kein „vorsorgliches“ Zusammenfassen beim Scrollen).
8. **Vorautorisierung durch Jobs** (Entscheidung des Autors 2026-12-10): Schaltet der Nutzer in einem Job einen Zeitplan oder einen automatischen Modus ein, **genehmigt er damit im Voraus** das Senden und die KI-Änderungen dieses Jobs. Das Einschalten ist die Bestätigung im Sinne der Regeln 2 und 7 und der Anti-Ziele – kein Widerspruch. Voraussetzungen: Vorgabe aus; beim Einschalten zeigt das Job-Fenster, was gesendet und was ohne Rückfrage geändert wird, und verlangt eine ausdrückliche Bestätigung; automatisch nur, was die Funktion als sicher einstuft; alles rückgängig machbar und protokolliert; jederzeit abschaltbar; erweitert eine spätere Änderung das Gesendete oder Geänderte, ist erneut zu bestätigen (5.6). Erste Anwendung: Belegeingang (Stand 3).

**Eingebaute Funktionen (Weg A)**

| Funktion | Was der Nutzer tut / sieht | Stand | Gesendet wird |
|---|---|---|---|
| Grundlage | Anbieter einrichten (mit Verbindungstest), Nachfrage-Einstellungen, Verbrauchsanzeige, Monatslimit | 2 | – |
| **Befehlspalette in Alltagssprache** | Eingabe wie „alle PDFs über 5 MB von letzter Woche“ → wird zu Filter/Suche/Auswahl; „markiere alle Rechnungen“ → Auswahl. Vor dem Ausführen wird der übersetzte Befehl angezeigt (z. B. „Filter: *.pdf, Größe > 5 MB, Geändert ≥ 02.12.2026“); nur lesende/auswählende Befehle laufen nach Enter direkt, ändernde nach Bestätigung. | 2 | der Satz, Spaltennamen, Liste der verfügbaren Befehle |
| **Muster aus Sprache** | Beschreibung statt regulärem Ausdruck in Markieren (Num+), Mehrfach-Umbenennen, Suche; das erzeugte Muster ist sichtbar und bearbeitbar, mit Live-Treffern | 2 | der Satz, einige Beispielnamen |
| **Umbenennen nach Beispiel** | Im Mehrfach-Umbenennen 2–3 Dateien von Hand umbenennen → die KI leitet eine Regel ab und füllt die Vorschau für die übrigen | 2 | Dateinamen (alt/neu) der markierten Dateien |
| **Namen aus dem Inhalt** | Zusätzliche Quelle im Mehrfach-Umbenennen: „Scan_0042.pdf“ → „2025-03-12 Rechnung Telekom.pdf“ nach einer wählbaren Vorlage (z. B. `Datum Art Absender`) | 2 | Text der Datei (PDF/Office/Text, gekürzt) bzw. Bild |
| **Belegeingang** | Job: Scans prüfen, Texterkennung, Benennen nach Schema, Ablage im Archiv mit Vorschlagsliste oder automatisch, Lernen aus Archiv und Korrekturen ([eigenes Konzept](2026-12-10-belegeingang-design.md)) | 3 | erkannter Text (bzw. Seitenbilder), Absenderliste, Hinweise, Namen und relative Ordnerpfade des Archivs |
| **Zusammenfassen** | In der Schnellansicht auf Tastendruck (Standard Strg+Umschalt+Q) eine kurze Zusammenfassung des Dokuments; bei Ordnern ein Überblick („was liegt hier“) | 4 | Inhalt (gekürzt) bzw. Dateiliste |
| **Ordner aufräumen** | Vorschlag einer Ordnerstruktur (nach Art, Jahr, Kunde … oder frei beschrieben) als Baum mit Zuordnung jeder Datei; einzelne Zuordnungen änderbar; Ausführen über Warteschlange, als eine Aktion rückgängig | 4 | Namen, auf Wunsch Inhalte |
| **Fehler erklären** | Bei Fehlern im Ergebnis einer Operation: „Erklären“ → Ursache und Lösungsvorschlag in verständlichen Worten | 4 | Fehlermeldung, Pfad |
| **Aufräum-Hinweise** | Doppelte Dateien, Datenmüll, alte große Dateien mit Begründung; zusammen mit dem Bereich „Prüfen“ | 6 | Namen und Merkmale (Größe, Datum, Typ) |

Die bestehende KI-Kürzung des ArchiveManagers (Ai.cs, Claude) zieht mit Stand 6 in dieselbe Grundlage um (gemeinsame Anbieter-Einstellungen, ein Schlüssel).

**MCP-Server (Weg B, Stand 5 – Ende Version 1)**
- ai.TRI stellt sich KI-Programmen (Claude Desktop, Claude Code und andere MCP-fähige Programme) als **MCP-Server** zur Verfügung. Einschalten in den Einstellungen; dort auch eine Anleitung bzw. ein Knopf, der den Eintrag für Claude Desktop erzeugt.
- **Zugriff nur auf freigegebene Ordner** (Liste in den Einstellungen; Standard: keine). Alles außerhalb existiert für das KI-Programm nicht.
- **Lesende Werkzeuge:** Ordner auflisten, Dateiinfo, suchen (Name/Inhalt, auch mit Everything), Inhalt als Text lesen (mit Größenlimit), Unterschiede zweier Ordner.
- **Ändernde Werkzeuge** (Kopieren, Verschieben, Umbenennen, Ordner anlegen, Löschen in den Papierkorb) führen **nicht** direkt aus: Sie legen einen **Plan** an, der in ai.TRI in einem eigenen Fenster erscheint (Liste der Aktionen, Herkunft „von Claude Desktop“, abwählbar). Erst nach Bestätigung durch den Nutzer läuft er über die Warteschlange und ist rückgängig machbar. Das KI-Programm erhält das Ergebnis (ausgeführt / abgelehnt / teilweise) zurück. Endgültiges Löschen und Überschreiben bietet der MCP-Server nicht an.
- Läuft ai.TRI nicht, startet die Verbindung es (ein MCP-Aufruf braucht die laufende Oberfläche für Bestätigungen).
- Jede MCP-Anfrage wird in einem einsehbaren **Verlauf** protokolliert (Zeit, Programm, Werkzeug, Pfade), damit nachvollziehbar ist, was ein KI-Programm gelesen oder vorgeschlagen hat.
- Die Werkzeuge entstehen aus dem Befehlsmodell (5.1); was dort als „für MCP freigegeben“ markiert ist, wird angeboten.

**Später:** Suche nach Bedeutung (lokaler Inhaltsindex, z. B. „Vertrag mit drei Monaten Kündigungsfrist“), Fragen an markierte Dateien („Welche Rechnung liegt über 1.000 €?“), Bilder beschreiben und verschlagworten.

### 5.8 Sicherheit und Datenschutz

- Keine Netzwerkzugriffe außer: auf Pfade, die der Nutzer öffnet; Anfragen an KI-Anbieter, die der Nutzer auslöst und eingerichtet hat (5.7a); und – nur wenn der Nutzer es auslöst – Öffnen des Download-Links für Updates im Browser. **Keine Telemetrie.**
- Der MCP-Server ist nur lokal erreichbar (kein offener Netzwerkanschluss nach außen) und standardmäßig aus.
- Updates: Version 1 prüft nicht automatisch. Ein Befehl „Nach Updates suchen“ öffnet die Release-Seite im Browser (Entscheidung, ob das in V1 kommt: Umsetzer).
- Befehlszeile und Terminal führen nur aus, was der Nutzer eintippt.

### 5.9 Code aus dem CSS ArchiveManager

> **Erledigt (0.8.0):** Der Umzug ist mit U0–U6 abgeschlossen. Prüfen (U3), Spiegeln (U4) und Sichern mit Zeitreise und verschlüsselten
> Zielen (U5, Stand 8) laufen in ai.TRI; die Übernahme von Abkürzungen und Ideenspeicher ist der Befehl „Aus dem CSS ArchiveManager
> übernehmen …“ (U6). `legacy/ArchiveManager/` ist gelöscht, die Geschichte bleibt über die Tags `archivemanager-*`.

> **Geändert 2026-12-13:** Der Umzug kommt **früh, vor Stand 5**, als eigene Reihe U0–U6 nach
> `docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md` (Oberflächen in der Reihenfolge Prüfen, Verteilen, Sichern;
> kein Parallelbetrieb, weil der ArchiveManager nicht produktiv genutzt wird; Git-Geschichte unter `legacy/ArchiveManager/` übernommen,
> Tags `archivemanager-*`; altes Repository wird am Ende nach Bestätigung des Autors gelöscht). Wo dieser Abschnitt davon abweicht, gilt der Plan.

Der Code zieht in das neue Repository um (Kopie mit Herkunftsvermerk im Commit; der ArchiveManager bleibt bis zur Ablösung eigenständig lauffähig):
- **Stand 1:** `Native.cs` → Windows-Fassung der Plattformschicht (lange Pfade, Auflisten, Info, Verschieben, Löschen, Fehlertexte; der WinForms-abhängige Teil entfällt). `Lang.cs` und `tools\lang.ps1` → Sprachverfahren (ohne WinForms-Bezug); die vorhandenen englischen Übersetzungen werden übernommen.
- **Stand 3 (Belegeingang):** aus `Content.cs` der PDF-Teil der Inhaltsprüfung und aus `Rules.cs` die Zeichenreparatur `RepairName` – nur diese Teile; der Rest folgt mit Stand 6.
- **Stand 6 (Prüfen):** die oberflächenfreie Logik von Audit, Prüfen, Bereinigen, Umbenennen/Kürzen mit Abkürzungen und KI, Nachweis, Zurücknehmen (`Engine.cs`, `Rules.cs`, `Content.cs`, `Refs.cs`, `Abbr.cs`, `Words.cs`, `Ai.cs`, `Cache.cs` u. a.). Wo sie heute mit WinForms verflochten ist, wird sie beim Umzug getrennt.
- **Stand 7 (Sichern):** der Sicherungskern aus Stufe 1 und 2 (`Backup*.cs`, `TargetFs`, `Rclone*.cs`, `MirrorRun`, `RunHistory`, `BackupQueue`, `TargetCompare`, `JobCheck`) – unverändert, weil er nach Abschnitt 6 schon oberflächenfrei gebaut wird.
- Arbeitsweise: `build.cmd`, `tools\test.ps1`, Selbsttests, Bildschirmfotos nur von eigenen Fenstern (bei Avalonia über das kopflose Rendern, nie vom Bildschirm).

### 5.10 Prüfung und Tests

- **Kern:** xUnit-Tests für Sortierung, Filter, Auswahl, Muster, Konfliktregeln, Warteschlange (Reihenfolge, Anhalten, Abbrechen), Rückgängig (inkl. „seither verändert“), Mehrfach-Umbenennen (Bausteine, reguläre Ausdrücke, Konflikte), Vergleich (Toleranz, Richtungen), Tastenbelegung (Konflikte, Vorlagen), Einstellungsort (portabel/APPDATA).
- **Plattformschicht Windows:** Tests mit langen Pfaden, ungewöhnlichen Namen, gesperrten Dateien, Papierkorb, abgebrochener Kopie (keine Reste am Ziel).
- **Oberfläche:** Avalonia-Headless-Tests für Tastaturwege der wichtigsten Abläufe (Ordner wechseln, filtern, markieren, F5 → Kopie fertig, Strg+Z), und eine automatische Prüfung, dass **jeder Befehl eine Taste oder einen Eintrag in der Befehlspalette hat**.
- **Leistung:** Selbsttest aus 5.7 mit festen Grenzwerten.
- **KI ohne echte Anbieter:** ein nachgebauter Anbieter im Test (feste Antworten) für Übersetzen der Alltagssprache in Befehle, Muster, Umbenennen nach Beispiel, Namen aus Inhalt, Aufräum-Vorschlag. Geprüft wird: Vorschau erscheint, nichts geändert ohne Bestätigung, Rückgängig funktioniert, ungültige oder widersprüchliche KI-Antworten (doppelte Zielnamen, unerlaubte Zeichen, Pfade außerhalb des Ordners) werden abgefangen und markiert, Nachfrage vor dem Senden greift, Monatslimit greift, ohne Anbieter erscheinen keine KI-Befehle.
- **MCP-Server:** Tests mit einem MCP-Testclient: nur freigegebene Ordner sichtbar (auch über `..`, Links und Junctions nicht hinaus), ändernde Werkzeuge erzeugen nur einen Plan, abgelehnter Plan ändert nichts, bestätigter Plan läuft über die Warteschlange und ist rückgängig machbar, Verlauf wird geschrieben.
- Echte Anbieter (Claude, ein OpenAI-kompatibler, ein lokales Modell) und Claude Desktop prüft der Autor anhand einer Prüfliste, die der Umsetzer schreibt.
- Bildschirmfotos der Hauptansichten (hell/dunkel, Deutsch/Englisch) über kopfloses Rendern zum Ansehen durch den Autor.

### 5.11 Dem Umsetzer überlassen

- Programmsymbol (Vorschläge an den Autor, der entscheidet; naheliegend: Hammer/Amboss).
- KI-Anbindung: eigene schlanke HTTP-Anbindung oder Bibliotheken (z. B. offizielles Anthropic-SDK, `Microsoft.Extensions.AI`), solange alle drei Anbieterarten aus 5.7a abgedeckt sind; Wahl der Standardmodelle je Funktion (jeweils aktuelle Modelle des Anbieters, im Programm änderbar).
- MCP: Bibliothek (z. B. offizielles C#-MCP-SDK) und Verbindungsart (z. B. `ai.TRI.exe --mcp` als stdio-Brücke zur laufenden Instanz über eine lokale Named Pipe), solange 5.7a und 5.8 erfüllt sind.
- Wie Text aus PDF/Office-Dateien für „Namen aus dem Inhalt“ und „Zusammenfassen“ gewonnen wird (Bibliothek mit freizügiger Lizenz), und wie viel davon gesendet wird.
- Projekt- und Dateiaufteilung innerhalb der drei Schichten; MVVM-Bibliothek ja/nein.
- Ob NativeAOT mit Avalonia und den Windows-Shell-Aufrufen (Kontextmenü, Symbole, Papierkorb) praktikabel ist; sonst ReadyToRun.
- Anbindung an Everything (SDK-DLL oder Kommandozeilenprogramm `es.exe`), inkl. Lizenzprüfung der SDK-Weitergabe.
- zip-Bibliothek (System.IO.Compression genügt für V1; SharpCompress für spätere Formate).
- Genaue Farben, Abstände, Schriften im Rahmen von 5.6.
- Ob Bearbeiten innerhalb bestehender zip-Archive und „Nach Updates suchen“ schon in V1 kommen.

## 6. Weg des CSS ArchiveManagers in das gemeinsame Programm

> **Erledigt (0.8.0):** Weg A ist zu Ende gegangen – Stufe 2 im ArchiveManager, danach Umzug als Reihe U0–U6; der WinForms-ArchiveManager
> ist abgelöst (U6), `legacy/ArchiveManager/` gelöscht. Die Vorgaben unten galten bis zur Ablösung.

**Entschieden (Autor, 2026-12-09): Weg A.**

> **Geändert 2026-12-13:** Der Umzug kommt **früh, vor Stand 5**, als eigene Reihe U0–U6 nach
> `docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md` (Oberflächen in der Reihenfolge Prüfen, Verteilen, Sichern;
> kein Parallelbetrieb, weil der ArchiveManager nicht produktiv genutzt wird; Git-Geschichte unter `legacy/ArchiveManager/` übernommen,
> Tags `archivemanager-*`; altes Repository wird am Ende nach Bestätigung des Autors gelöscht). Wo dieser Abschnitt davon abweicht, gilt der Plan.

| Weg | Ablauf | Für | Gegen |
|---|---|---|---|
| **A – Stufe 2 der Sicherung wie geplant im ArchiveManager fertigstellen, danach umziehen** | Der WinForms-ArchiveManager bekommt Sicherung mit Oberfläche, Cloud-Zielen, Spiegeln und Vergleichsansicht (Version 1.8.0). Danach nur noch Wartung; Prüfen und Sichern ziehen als Stände 6 und 7 um (vor Einfügen des Belegeingangs: 5 und 6). | Sichern über die Oberfläche in Tagen statt Monaten; der Kern (Tasks 1–7 des Stufe-2-Plans) zieht unverändert um | Die WinForms-Fenster der Tasks 8–11 werden später ersetzt |
| B – nur den Kern von Stufe 2 bauen, Oberfläche gleich im neuen Programm | | Keine doppelte Oberfläche | Sichern über die Oberfläche erst in Monaten; bricht die Regel „jede Funktion mit ihrer Oberfläche“ |
| C – Stufe 2 anhalten, sofort mit dem neuen Programm beginnen | | Schnellster Weg zum Gesamtprogramm | Sichern über die Oberfläche am spätesten |

**Reihenfolge:** Stufe 2 im ArchiveManager → Stände 1–5 (Bereich „Dateien“ mit Belegeingang als Stand 3, Version 1) → Stand 6 (Prüfen) → Stand 7 (Sichern) → Ablösung des WinForms-ArchiveManagers → Löschen des GitHub-Repositorys `CSS-ArchiveManager` (nach Bestätigung durch den Autor; vorher in dessen README auf ai.TRI verweisen). Ob die Stände 1–5 parallel zur Stufe 2 beginnen, entscheidet der Autor bei der Planung (beide Arbeiten berühren keine gemeinsamen Dateien).

**Vorgaben für den ArchiveManager bis zur Ablösung** (gelten ab sofort für neuen Code, auch in Stufe 2):
- Logik in eigenen Klassen ohne WinForms-Bezug; Fenster enthalten nur Darstellung und Weiterleitung.
- Windows-Aufrufe nur über `Native.cs`; DPAPI nur an einer Stelle gekapselt (Mac-Ersatz später: Schlüsselbund).
- Pfade nie mit festem `\` zusammensetzen, wo `Path.Combine`/`Native.Join` möglich ist.

**Übernahme vorhandener Daten beim Umzug:** Das gemeinsame Programm liest beim ersten Start mit Bereich „Prüfen“ bzw. „Sichern“ die Daten des ArchiveManagers und übernimmt sie, ohne die Originale zu ändern: Einstellungen und Abkürzungen aus `CSS ArchiveManager.ini` (neben der alten exe – Pfad wird abgefragt, wenn nicht gefunden), KI-Schlüssel (DPAPI, gleicher Windows-Benutzer), Ideenspeicher aus `%LOCALAPPDATA%\CSS ArchiveManager\Woerter`, Aufträge, Konten, rclone-Konfiguration, Stände, Verlauf und Protokolle aus `%APPDATA%\CSS ArchiveManager`. Sicherungen an den Zielen (`aktuell`/`versionen`/`_archivemanager`, Spiegel mit `_ArchiveManager-Spiegel.txt`) bleiben im Format unverändert gültig; die festen Namen am Ziel ändern sich nicht. Protokoll-CSV-Dateien früherer Umbenennungen bleiben mit „Zurücknehmen“ verwendbar.
