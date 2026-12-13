# Konzept: Stand 5 von ai.TRI – zip, Werkzeuge, eigene Übersichten, MCP-Server (Ende Version 1)

Stand: 2026-12-13 · Status: **Entwurf** (zur Freigabe durch den Autor)

Gehört zu: [ai.TRI DATAmanager – Konzept](2026-12-09-dateimanager-design.md) (Hauptkonzept). Begriffe wie Kern, Plattformschicht, Warteschlange, Rückgängig, Leseprozess, Befehlsmodell und die Grundregeln der KI (5.7a) sind dort definiert und gelten hier unverändert, soweit dieses Konzept nichts anderes sagt. Es präzisiert die Abschnitte 5.5 (zip-Archive, Ordnergrößen, Prüfsummen, Terminal, Explorer-Kontextmenü, Eigenschaften) und 5.7a (MCP-Server) und setzt auf Stand 4/4.1 ([Suche und Vergleich](2026-12-11-suche-vergleich-design.md)) und den Stufen A–F „Daten aus Belegen“ (Belegdaten, Aufgaben, Übersichten, Kontoumsätze) auf.

## 1. Absicht und Anlass

Stand 5 schließt **Version 1** ab. Er hat zwei Teile:

1. **Werkzeuge, die jeder Dateimanager braucht** und die noch fehlen: zip-Archive wie Ordner, Ordnergrößen, Prüfsummen, Terminal, Eigenschaften und das Windows-Kontextmenü. Dazu der Feinschliff aus den offenen Punkten von Stand 4 und 4.1.
2. **ai.TRI als MCP-Server.** Der Autor will in Claude Desktop (oder Claude Code) Fragen an sein Archiv und seine Belege stellen und Claude dort ordnen lassen – ohne dass ein KI-Programm unbeaufsichtigt Dateien ändert. ai.TRI bringt dafür mit, was ein KI-Programm allein nicht hat: den Suchindex, die **Belegdaten** (Rechnungen, Fristen, Übersichten, Kontoumsätze), Änderungen nur nach Bestätigung und Rückgängig. Claude rechnet, vergleicht und formuliert dabei über das Abo des Autors; ai.TRI selbst fragt keinen KI-Anbieter an und verursacht dafür keine API-Kosten.

Wichtiger als das Ändern einzelner Belegdaten ist dem Autor, dass Claude **Übersichten aus den Belegen anlegen und ändern** kann, die in ai.TRI **gespeichert** bleiben und sich bei neuen Belegen selbst aktualisieren (Beispiel: „Handwerkerleistungen je Objekt und Jahr, nur §35a-fähige Anteile, mit Summe“). Deshalb bringt Stand 5 **eigene Übersichten** – anlegbar und änderbar über MCP und, ohne KI, in einem Formular in ai.TRI.

## 2. Ziele, Nicht-Ziele, Anti-Ziele

**Ziele**
1. **zip-Archive wie Ordner**: öffnen, ansehen, herauskopieren; packen (Alt+F5) und entpacken (Alt+F9).
2. **Ordnergrößen** einzeln und für alle Ordner des Panels, im Hintergrund.
3. **Prüfsummen** erstellen (SHA-256, MD5, SHA-1) und prüfen.
4. **Terminal hier**, **Eigenschaften** (Windows-Fenster), **Weitere Optionen (Windows)** im Rechtsklickmenü.
5. **Eigene Übersichten**: aus Bausteinen beschrieben, gespeichert, bei jedem Öffnen neu gerechnet; anlegen, ändern, kopieren, umbenennen, löschen in ai.TRI und über MCP.
6. **MCP-Server (Ausbaustufe B)**: KI-Programme lesen Dateien in freigegebenen Ordnern und – getrennt freigegeben – Belegdaten; sie ändern Dateien und eigene Übersichten **nur über einen Plan**, den der Nutzer in ai.TRI bestätigt; alles steht im Verlauf.
7. **Feinschliff**: die offenen Punkte aus den Protokollen von Stand 4 und 4.1 (6.3), „Nach Updates suchen“.

**Nicht-Ziele (Stand 5)**
- **Belegdaten über MCP ändern** (als bezahlt markieren, Felder korrigieren, Aufgaben anlegen/erledigen) und **Bestandsauswertung über ein KI-Programm**: Ausbaustufe C, liegt als C1 in `docs/Ideensammlung.md` (Entscheidung des Autors). Stand 5 baut den Plan aber so, dass C später nur neue Aktionsarten hinzufügt (5.6.6).
- Ein bestehendes zip ändern (Dateien hinzufügen oder darin löschen); andere Archivformate (7z, rar, tar, gz) – Hauptkonzept „Später“.
- Übersichten in Alltagssprache **in ai.TRI** (über den eigenen KI-Anbieter, Weg A) und Diagramme.
- Neue fest eingebaute Übersichten; die Übersichten aus Stufe C/E bleiben, wie sie sind.
- ai.TRI im Explorer-Kontextmenü eintragen oder als Standard-Dateimanager registrieren (Hauptkonzept, Nicht-Ziel).
- Ein MCP-Zugang aus dem Netz (nur lokal, nur der angemeldete Windows-Nutzer).

**Anti-Ziele (wäre ein Fehlschlag, auch wenn es technisch läuft)**
- Ein KI-Programm **ändert etwas** (Datei, eigene Übersicht), ohne dass der Nutzer den Plan gesehen und bestätigt hat, oder eine solche Änderung ist nicht rückgängig zu machen.
- Ein KI-Programm **sieht etwas außerhalb der Freigaben**: Dateien außerhalb der freigegebenen Ordner (auch nicht über `..`, Verknüpfungen, Junctions, symbolische Links, Suchtreffer, Everything oder Pfade in Belegdaten), Belegdaten bei ausgeschalteter Freigabe oder Belegdaten eines nicht freigegebenen Mandanten.
- Der MCP-Server ist ohne Zutun des Nutzers an, oder er ist von einem anderen Windows-Benutzer oder aus dem Netz erreichbar.
- Eine MCP-Anfrage **friert die Oberfläche ein** oder hält eine laufende Kopie an.
- Entpacken schreibt **außerhalb des Zielordners** (Einträge mit `..`, absoluten Pfaden, Laufwerksbuchstaben) oder überschreibt ohne Konfliktdialog.
- Eine eigene Übersicht **rechnet still falsch**: Beträge verschiedener Währungen werden ohne Hinweis addiert, oder Belege fehlen ohne Hinweis, weil ein Feld leer ist.
- Eine eigene Übersicht wird nach einem Update **unbrauchbar**, ohne dass ai.TRI sagt, was nicht mehr passt.
- Der Start dauert wegen Stand 5 länger als bisher (der MCP-Server und die Übersichten laden erst bei Bedarf).

## 3. Rahmenbedingungen

- Alles aus dem Hauptkonzept gilt: .NET 10, Avalonia, portabler Ordner, keine Telemetrie, Deutsch/Englisch, Mac-Portierbarkeit (Windows-Eigenheiten nur in `Aitri.Platform.Windows`), freizügige Lizenzen.
- Die Belegdaten liegen in `Belegdaten.db` (SQLite, Stufe A–F) im Einstellungsort; Stand 5 ändert ihr Schema **nicht**. Eigene Übersichten lesen die Belegdaten nur.
- Für Prozessgrenzen gibt es schon eine lokale Named Pipe nur für den aktuellen Benutzer (`JobChannel`, `PipeOptions.CurrentUserOnly`), über die `ai.TRI.exe --job` mit der laufenden Instanz spricht. Die MCP-Brücke nutzt dasselbe Muster.
- Das Befehlsmodell hat bereits die Kennzeichnung `McpExposed`; bisher ist kein Befehl damit markiert.
- Version nach Stand 5: **0.5.0** (Festlegung des Konzeptautors; ob und wann daraus „1.0.0“ wird, entscheidet der Autor nach seinem Test von Hand).

## 4. Ansätze

**Verbindung zwischen KI-Programm und ai.TRI** – entschieden: **a)**

| | Ablauf | Für | Gegen |
|---|---|---|---|
| **a) Brücke zur laufenden Instanz** | Das KI-Programm startet `ai.TRI.exe --mcp` (MCP über stdio). Dieser kleine Prozess öffnet keine Oberfläche, sondern reicht jede Anfrage über die Named Pipe an die laufende ai.TRI weiter (und startet sie, falls nötig). | Bestätigen bleibt immer in ai.TRI; kein offener Netzwerkanschluss; so im Hauptkonzept vorgeschlagen; Claude Desktop und Claude Code richten stdio-Server einfach ein | Zwei Prozesse; die Brücke muss Abbrüche beider Seiten sauber behandeln |
| b) ai.TRI als lokaler HTTP-Server | ai.TRI öffnet einen Anschluss auf `localhost` | Ein Prozess | Offener Anschluss, für andere lokale Programme und Benutzer erreichbar, wenn man nicht sehr aufpasst; Einrichtung in Claude Desktop umständlicher |
| c) Eigenständiger Server ohne Oberfläche | `--mcp` arbeitet selbst auf Dateien und Datenbank | Unabhängig von der Oberfläche | Pläne brauchen das Bestätigen in ai.TRI; zwei Schreiber auf Index und Belegdaten – scheidet aus |

**Beschreibung einer eigenen Übersicht** – entschieden: **a)**

| | Ablauf | Für | Gegen |
|---|---|---|---|
| **a) Bausteine** | Quelle, Filter, Gruppierung, Spalten, Kennzahlen, Sortierung als lesbare JSON-Datei; ai.TRI rechnet | Im Formular ohne KI änderbar; sicher (nichts wird ausgeführt); übersteht Änderungen am Datenbankschema, weil die Bausteine auf Feldnamen der Belegdaten zeigen, nicht auf Tabellen | Was die Bausteine nicht können, geht erst mit einem neuen Baustein |
| b) SQL-Abfrage, die das KI-Programm schreibt | ai.TRI führt eine nur lesende Abfrage auf `Belegdaten.db` aus | Sehr flexibel | Nur mit KI änderbar; bricht bei jeder Schemaänderung; Fehler schwer zu erklären |

**Ein bestehendes zip ändern** – Festlegung: **nicht in Version 1** (Hauptkonzept 5.11 überlässt es dem Umsetzer). Kopieren oder Verschieben **in** ein geöffnetes zip meldet „zip-Archive lassen sich nicht ändern – neu packen (Alt+F5)“.

## 5. Festlegungen

### 5.1 zip-Archive

- **Öffnen:** Enter (bzw. der Befehl „Öffnen“) auf einer `.zip`-Datei zeigt ihren Inhalt im Panel wie einen Ordner, mit Unterordnern; Pfadleiste `…\Archiv.zip\Ordner\`; „Hoch“ an der Wurzel des zip verlässt es. Andere Endungen, die zip sind (`.docx`, `.xlsx`, `.jar` …), öffnen weiterhin mit dem Standardprogramm; Strg+Bild↓ öffnet sie als Archiv (Festlegung des Konzeptautors).
- **Im geöffneten zip** wirken: Ansehen (F3, Schnellansicht), Kopieren (F5) ins andere Panel oder per Ziehen, Eigenschaften der Einträge (eigene Anzeige: Größe gepackt/entpackt, Datum, Verschlüsselung), Suche nach Namen innerhalb des zip, Filter, Sortieren, Markieren. Ändernde Befehle (Umbenennen, Löschen, Verschieben, Neuer Ordner, in das zip kopieren) sind nicht verfügbar und nennen den Grund.
- **Ansehen** einer Datei im zip entpackt sie in einen Temp-Ordner des Programms und löscht ihn beim Schließen des Betrachters bzw. spätestens beim Beenden.
- **Verschachtelte zips** (zip im zip) lassen sich öffnen, wenn das innere zip bis 512 MB groß ist (wird in den Temp-Ordner entpackt); sonst Hinweis.
- **Packen (Alt+F5):** markierte Dateien und Ordner (bzw. die Cursorzeile) in ein neues zip im **anderen Panel**. Dialog: Name (Vorschlag: Name des Eintrags bzw. des aktuellen Ordners), Kompression (normal/schnell/keine), „Ordnerpfade relativ zum aktuellen Ordner speichern“ (immer an; Festlegung). Läuft über die Warteschlange, mit Fortschritt, abbrechbar (ein abgebrochenes zip wird gelöscht). Existiert das Ziel schon: Konfliktdialog (Überschreiben über den Papierkorb, Umbenennen, Abbrechen). Rückgängig: das neue zip in den Papierkorb.
- **Entpacken (Alt+F9):** die markierten zips (bzw. die Cursorzeile) ins **andere Panel**; im geöffneten zip: die markierten Einträge (dann gleich F5). Dialog: Ziel „direkt hinein“ oder „in Unterordner mit dem Namen des Archivs“ (Vorgabe: Unterordner, wenn das zip mehr als einen Eintrag auf oberster Ebene hat). Läuft über die Warteschlange mit dem gewohnten Konfliktdialog; Rückgängig wie beim Kopieren.
- **Sicherheit beim Entpacken:** Einträge mit `..`, absolutem Pfad, Laufwerksbuchstaben, UNC-Pfad, reservierten Namen oder Zeichen, die Windows nicht erlaubt, werden **nicht** geschrieben, sondern im Ergebnis mit Grund genannt. Das entpackte Gesamtvolumen wird vorher gegen den freien Platz geprüft (wie beim Kopieren). Für Archive, deren entpackte Größe das Hundertfache der gepackten und mehr als 10 GB übersteigt, fragt ai.TRI nach (Schutz vor „zip-Bomben“).
- **Verschlüsselte Einträge** (ZipCrypto/AES) werden angezeigt (Spalte bzw. Symbol „verschlüsselt“); Ansehen und Entpacken melden „verschlüsselt – mit einem anderen Programm entpacken“. Ein Passwortdialog kommt nicht in Version 1.
- **Namen:** Einträge mit UTF-8-Kennzeichen werden als UTF-8 gelesen, andere mit der Codepage 437 (wie der Explorer); beim Packen wird UTF-8 geschrieben.
- **zip64** (über 4 GB, über 65.535 Einträge) wird gelesen und beim Packen bei Bedarf geschrieben.
- **Große Archive:** Das Inhaltsverzeichnis wird im Hintergrund gelesen; die ersten Einträge erscheinen wie bei Ordnern nach < 100 ms; Archive mit 100.000 Einträgen sortieren/filtern wie Ordner (< 200 ms).
- **Suche (Alt+F7) und Index** gehen nicht in zip-Archive hinein (wie bisher; Festlegung).
- Als Listenquelle reiht sich das zip in die vorhandenen Listenarten ein (Ordner, Suchergebnis, flache Ansicht); flache Ansicht (Strg+B) innerhalb eines zip zeigt alle Einträge.

### 5.2 Ordnergrößen

- **Leertaste** auf einem Ordner markiert ihn (wie bisher) **und** berechnet seine Größe (Verhalten des Total Commanders; Hauptkonzept 5.5). Auf Dateien bleibt es beim Markieren.
- **„Alle Ordnergrößen“ (Alt+Umschalt+Enter)** berechnet die Größen aller Ordner des Panels.
- Läuft im Hintergrund, Ordner für Ordner; die Größenspalte zeigt „…“, dann die Größe; die Statuszeile die Summe der Markierung. Abbrechbar (Esc in der Liste bzw. Ordnerwechsel bricht ab). Unlesbare Unterordner: Größe mit Zusatz „mind.“ und Hinweis im Tooltip.
- Ergebnis bleibt bis zum nächsten Neuladen des Ordners bzw. bis die Dateiüberwachung eine Änderung darin meldet; Sortieren nach Größe berücksichtigt berechnete Ordnergrößen.
- Verknüpfungen, Junctions und symbolische Links werden nicht verfolgt (zählen nicht doppelt).
- In Listen-Tabs (Suchergebnis, flache Ansicht) und im geöffneten zip wirkt es ebenso (im zip aus dem Inhaltsverzeichnis).

### 5.3 Prüfsummen

- **„Prüfsummen erstellen“** (Befehlspalette und Rechtsklickmenü; keine Standardtaste): für die markierten Dateien (Ordner: alle Dateien darin, rekursiv). Dialog: Verfahren SHA-256 (Vorgabe), MD5 oder SHA-1; „eine gemeinsame Datei“ (Vorgabe; Name `<aktueller Ordner>.sha256` bzw. `.md5`/`.sha1` im aktuellen Ordner) oder „je Datei eine“ (`<Datei>.sha256`).
- **Format:** je Zeile `<hex in Kleinbuchstaben><zwei Leerzeichen><relativer Pfad mit />`, UTF-8 ohne BOM, Zeilenende LF – das Format von `sha256sum`, das auch 7-Zip und gängige Werkzeuge lesen.
- **„Prüfsummen prüfen“**: auf einer `.sha256`/`.md5`/`.sha1`-Datei (Enter auf einer solchen Datei fragt „Prüfen / Öffnen“, Festlegung) liest sie, rechnet nach und zeigt eine Ergebnisliste: in Ordnung, abweichend, fehlt, nicht lesbar; mit Zählern und Export als Text. Gelesen werden auch die Formate mit `*` vor dem Namen (Binärmodus) und mit `\` als Trenner. Das Verfahren ergibt sich aus der Endung, sonst aus der Länge der Prüfsumme.
- Beide laufen über die Warteschlange, mit Fortschritt (Bytes), abbrechbar; große Dateien werden gestreamt.

### 5.4 Windows-Anbindung

- **Terminal hier (Strg+Umschalt+T):** öffnet Windows Terminal im Ordner des aktiven Panels, sonst PowerShell (vorhandenes `IShell.RunInTerminal` ohne Befehl). In zip-Archiven und Listen-Tabs: der Ordner der Cursorzeile bzw. der Ordner, in dem das zip liegt.
- **Eigenschaften (Alt+Enter):** öffnet das Windows-Eigenschaftenfenster für die Markierung bzw. Cursorzeile (mehrere Einträge: das gemeinsame Fenster des Explorers). Im zip: die eigene Anzeige aus 5.1.
- **Weitere Optionen (Windows):** letzter Eintrag des eigenen Rechtsklickmenüs (Ideensammlung A2). Öffnet das echte Explorer-Kontextmenü für die Markierung bzw. Cursorzeile (Öffnen mit, Senden an, Einträge anderer Programme). **Umschalt+Rechtsklick** öffnet es direkt; Tastatur: **Strg+Umschalt+F10** (Kontextmenütaste und Umschalt+F10 öffnen weiterhin das eigene Menü). Das Menü wird erst beim Öffnen aufgebaut; hängt eine Erweiterung (z. B. auf einem Netzlaufwerk), bleibt die Oberfläche bedienbar (Aufbau außerhalb des UI-Threads bzw. mit Zeitlimit und Hinweis). Nicht in zip-Archiven.
- Mac: diese drei Befehle sind Teil der Plattformschicht; auf dem Mac später Terminal.app, Informationen-Fenster, kein Explorer-Menü (Befehl erscheint dort nicht).

### 5.5 Eigene Übersichten

**Was eine eigene Übersicht ist.** Eine gespeicherte Beschreibung aus Bausteinen, die ai.TRI bei jedem Öffnen aus den aktuellen Belegdaten neu rechnet. Sie steht im Übersichtsfenster unter einer eigenen Gruppe „Eigene Übersichten“ neben den eingebauten Übersichten, mit denselben Möglichkeiten (Filter Mandant, F3/Doppelklick öffnet den Beleg, CSV-Export).

**Bausteine** (Festlegung des Konzeptautors; Umfang so, dass die eingebauten „Rechnungen“-Übersichten und die Beispiele des Autors damit beschreibbar sind):
- **Name** (eindeutig unter den eigenen Übersichten) und optionale **Beschreibung**.
- **Quelle:** in Stand 5 **„Belege“** – je Beleg alle Felder der Belegdaten (gemeinsame Felder und Typfelder aus `DocTypes`) plus abgeleitete Felder mit denselben Regeln wie die eingebauten Übersichten: Belegtyp, Mandant, Absender, **Betrag** (`brutto`, bei Versorgerabrechnungen `nachzahlung`), **Objekt** (`objekt`, ersatzweise `gebaeude`), **Nummer** (`rechnungsnummer`, ersatzweise `aktenzeichen`), **Jahr** und **Monat** (aus `belegdatum`, ersatzweise dem Dokumentdatum), **Zahlungsstand** (offen/bezahlt/unbekannt, wie die eingebaute Rechnungsübersicht ihn ermittelt, einschließlich bestätigter Kontoumsätze aus Stufe F), Dateiname. Weitere Quellen (Aufgaben, Ablesungen, Fixkostenliste) sind im Format vorgesehen, kommen aber später.
- **Filter:** Liste von Bedingungen, alle müssen gelten: Feld · Vergleich (gleich, ungleich, enthält, beginnt mit, größer, kleiner, zwischen, leer, nicht leer, ist einer von) · Wert(e). Dazu feste Filter: Belegtypen (Mehrfachauswahl), Mandanten, Zeitraum (von/bis bzw. „letzte n Jahre“).
- **Darstellung:**
  - **Liste**: eine Zeile je Beleg, gewählte Spalten (Felder), Sortierung, optional Summenzeile für Betragsfelder.
  - **Gruppiert**: Zeilen nach bis zu zwei Feldern gruppiert (z. B. Objekt, dann Absender); je Gruppe Kennzahlen; Zwischen- und Gesamtsummen.
  - **Kreuztabelle**: Zeilen nach einem Feld, **Spalten nach Jahr** (wie „Rechnungen je Jahr nach …“) oder nach einem anderen Feld; eine Kennzahl je Zelle; Zeilen- und Spaltensummen.
- **Kennzahlen:** Anzahl, Summe, Durchschnitt, Minimum, Maximum eines Betrags- oder Zahlenfeldes.
- **Ehrlichkeit beim Rechnen:**
  - Beträge **verschiedener Währungen** werden nie zusammengezählt: gibt es mehr als eine Währung, wird nach Währung getrennt (zusätzliche Gruppierungsebene bzw. Spalte) und ein Hinweis gezeigt.
  - Belege, bei denen ein für Gruppierung oder Kennzahl benötigtes Feld **leer** ist, erscheinen in einer Gruppe „(ohne Angabe)“ bzw. werden gezählt und im Hinweis unter der Tabelle genannt („3 Belege ohne Betrag nicht summiert“).
  - Belege mit Befund („Belegdaten prüfen“) werden mitgerechnet und in der Liste markiert, wie in den eingebauten Übersichten.
- **Speicherort:** je Übersicht eine JSON-Datei im Ordner `Übersichten` des Einstellungsortes (Dateiname aus dem Namen, unzulässige Zeichen ersetzt), mit Formatversion. Menschenlesbar und weitergebbar; Mandanten und Werte stehen darin, Pfade nicht.
- **Robustheit:** Unbekannte oder entfallene Felder, Belegtypen oder Werte machen die Übersicht nicht unbrauchbar: ai.TRI zeigt sie mit einem Hinweis oben („Feld ‚xyz‘ gibt es nicht mehr – Filter ignoriert“) und bietet „Bearbeiten“ an. Eine Datei, die sich nicht lesen lässt, erscheint als Eintrag mit Fehlerhinweis und lässt sich löschen.
- **In ai.TRI (ohne KI):** Neu, Bearbeiten (Formular mit allen Bausteinen, Vorschau der Tabelle live), Kopieren, Umbenennen, Löschen (in den Papierkorb). Eingebaute Übersichten lassen sich **als Vorlage kopieren**, soweit sie sich mit den Bausteinen beschreiben lassen (mindestens: Rechnungen und Rechnungen je Jahr nach Absender/Kostenstelle/Objekt/Kategorie); die anderen bieten „Kopieren“ nicht an. Alles per Tastatur bedienbar.
- **Rückgängig:** Anlegen, Ändern, Umbenennen und Löschen einer eigenen Übersicht sind mit Strg+Z im Übersichtsfenster rückgängig zu machen (die vorige Fassung der Datei bleibt dafür erhalten); dasselbe gilt für Änderungen aus einem bestätigten MCP-Plan.
- **Leistung:** Eine eigene Übersicht über 10.000 Belege ist in < 1 s gerechnet.

### 5.6 MCP-Server

#### 5.6.1 Einrichten

- Einstellungsgruppe **„KI-Programme (MCP)“**: Schalter **„MCP-Server erlauben“** (Vorgabe aus). Darunter:
  - **„In Claude Desktop eintragen“**: schreibt den Eintrag `ai.TRI` (Befehl: Pfad zu `ai.TRI.exe`, Argument `--mcp`) in die Konfiguration von Claude Desktop, nach Rückfrage, die die Datei nennt; bestehende Einträge bleiben unverändert; vorher wird eine Sicherungskopie der Datei angelegt. „Austragen“ entfernt nur diesen Eintrag. Ist Claude Desktop nicht gefunden: Hinweis mit dem Text zum Einfügen.
  - **Für Claude Code und andere Programme:** die Befehlszeile zum Kopieren (`claude mcp add ai-tri -- "<Pfad>\ai.TRI.exe" --mcp`) und der JSON-Eintrag.
  - Hinweis, dass der Pfad zur exe in der Konfiguration steht: wird der portable Ordner verschoben, muss der Eintrag neu geschrieben werden (ai.TRI erkennt beim Start einen veralteten Eintrag in Claude Desktop und bietet die Korrektur an).
  - **Freigegebene Ordner:** Liste (Vorgabe leer), Hinzufügen per Ordnerauswahl oder aktuellem Panel, Entfernen. Je Eintrag **„nur lesen“** (Vorgabe) oder **„lesen und Pläne vorschlagen“**.
  - **Belegdaten freigeben:** Schalter (Vorgabe aus); darunter die **Mandanten** als Häkchenliste (Vorgabe: keiner angehakt). Erst mit mindestens einem Mandanten sieht ein KI-Programm Belegdaten.
  - **Eigene Übersichten über MCP anlegen und ändern lassen:** Schalter (Vorgabe an, wirkt nur mit freigegebenen Belegdaten; jede Änderung braucht ohnehin einen bestätigten Plan).
  - **Verlauf öffnen** und **Verlauf leeren**.
- Beim ersten Einschalten erklärt ai.TRI in einem Satz: Was ein KI-Programm über ai.TRI liest, geht an den Anbieter dieses Programms (bei Claude Desktop an Anthropic); ai.TRI selbst sendet dabei nichts.
- Ist der Server aus, antwortet die Brücke jedem KI-Programm mit einem klaren Fehler („In ai.TRI ist der MCP-Server ausgeschaltet – Einstellungen → KI-Programme“) und listet keine Werkzeuge.

#### 5.6.2 Verbindung

- `ai.TRI.exe --mcp` spricht MCP über stdio (JSON-RPC) mit dem KI-Programm und reicht jede Anfrage über die Named Pipe der laufenden Instanz weiter (nur aktueller Benutzer, wie `JobChannel`). Die Brücke selbst liest weder Dateien noch Datenbank und zeigt kein Fenster.
- **Gastgeber ist der Infobereich-Prozess** (`--tray`, Festlegung des Konzeptautors). Er hält schon die Named Pipe, läuft genau einmal je Benutzer und unabhängig davon, wie viele Hauptfenster offen sind. Läuft er nicht, startet die Brücke ihn (ohne Hauptfenster; wie beim Autostart der Jobs) und wartet bis 10 s auf die Verbindung. Für MCP bekommt er:
  - **lesenden** Zugriff auf den Suchindex (Schreiber bleibt das erste Hauptfenster, Stand 4; fehlt der Index noch, sucht `search` ohne Index wie Alt+F7 „ohne Index“);
  - eine eigene Warteschlange (`JobQueue` aus dem Kern) für bestätigte Dateipläne; Fortschritt und Ergebnis zeigt das Planfenster. Weil Pläne nie überschreiben (5.6.5), braucht er keinen Konfliktdialog: ein belegtes Ziel wird übersprungen;
  - das Planfenster und die Vorschau eigener Übersichten (Avalonia-Fenster wie die vorhandenen Meldungsfenster des Infobereichs).
  - Rückgängig läuft über das gemeinsame Rückgängig-Protokoll: Ein im Infobereich ausgeführter Plan lässt sich auch im Hauptfenster mit Strg+Z zurücknehmen.
- Alle Werkzeuge laufen in ai.TRI **außerhalb des UI-Threads**, mit Zeitlimit (Vorgabe 30 s je lesendem Aufruf; Netzlaufwerke wie im Hauptkonzept: hängt ein Pfad, Antwort „antwortet nicht“ statt Blockade). Mehrere gleichzeitige Verbindungen (z. B. Claude Desktop und Claude Code) sind erlaubt; jede wird im Verlauf mit dem Namen des Programms aus der MCP-Anmeldung (`clientInfo`) geführt.
- Wird ai.TRI beendet, während ein Plan offen ist, gilt er als „abgelaufen“; das KI-Programm erhält bei der nächsten Abfrage diesen Stand.

#### 5.6.3 Sichtbarkeit (für alle Werkzeuge)

- **Pfade:** Jeder Pfad in einer Anfrage wird normalisiert (lange Pfade, `.`/`..`, Groß-/Kleinschreibung, 8.3-Kurznamen) und muss **nach Auflösen** von Junctions und symbolischen Links in einem freigegebenen Ordner liegen. Beim Auflisten und Suchen werden Einträge, die per Link/Junction aus der Freigabe herausführen, als Link angezeigt, aber nicht betreten. Suchtreffer (Index und Everything) werden gegen dieselbe Regel geprüft.
- **Pfade in Antworten** sind relativ zur Freigabe mit deren Anzeigenamen als Wurzel (z. B. `Archiv/2025/Rechnung.pdf`); der vollständige Pfad wird nicht genannt (Festlegung des Konzeptautors; vermeidet Benutzernamen in Pfaden). Anfragen akzeptieren dieselbe Schreibweise.
- **Belegdaten:** nur bei eingeschalteter Freigabe und nur Belege der freigegebenen Mandanten. Der Dateipfad eines Belegs wird nur genannt, wenn die Datei in einem freigegebenen Ordner liegt; sonst nur der Dateiname und „Datei nicht freigegeben“. Den **Inhalt** eines Belegs liest ein KI-Programm nur über `read_text`, also nur in freigegebenen Ordnern.
- Was außerhalb der Freigaben liegt, wird behandelt, als gäbe es es nicht („nicht gefunden“ – keine Unterscheidung zwischen „gibt es nicht“ und „nicht freigegeben“).

#### 5.6.4 Lesende Werkzeuge

Namen auf Englisch (Konvention bei MCP), Beschreibungen auf Englisch; Inhalte wie in ai.TRI.

| Werkzeug | Was es liefert |
|---|---|
| `list_shares` | Die freigegebenen Ordner (Anzeigename, Rechte) und ob Belegdaten freigegeben sind (mit Mandanten) |
| `list_folder` | Einträge eines Ordners (Name, Art, Größe, Änderungsdatum), optional rekursiv mit Tiefe und Höchstzahl (Vorgabe 1.000, höchstens 10.000; darüber Hinweis „gekürzt“) |
| `file_info` | Größe, Datumswerte, Attribute, Art, bei Belegen: dass Belegdaten vorhanden sind |
| `search` | Suche wie Alt+F7: Name (Muster), Inhalt (über den Index, sonst frisch gelesen), Größe, Datum; nur in Freigaben; Treffer mit Fundstelle und Seite; Höchstzahl wie oben |
| `read_text` | Text einer Datei (PDF, Word, Text; über den abgeschotteten Leseprozess bzw. den Index), seitenweise mit `offset`; höchstens 100.000 Zeichen je Aufruf |
| `compare_folders` | Ergebnis des Ordnervergleichs (Stand 4) zweier Ordner in Freigaben: Zustände je Eintrag, erkannte Verschiebungen/Umbenennungen, Zähler |
| `list_documents` | Belege mit Filtern (Zeitraum, Belegtyp, Absender, Mandant, Zahlungsstand, Feldbedingungen wie bei eigenen Übersichten); je Beleg die wichtigsten Felder; Höchstzahl 500 je Aufruf mit Fortsetzung |
| `get_document` | Ein Beleg mit allen Feldern, Sicherheit, Befunden, zugeordneten Aufgaben und Kontoumsätzen |
| `list_fields` | Der Feldkatalog: Belegtypen, Felder mit Art und erlaubten Werten, abgeleitete Felder (für Filter und eigene Übersichten) |
| `list_tasks` | Aufgaben und Fristen (offen/fällig/überfällig/erledigt, je Mandant) |
| `list_overviews` | Eingebaute und eigene Übersichten (Name, Art, bei eigenen die Beschreibung) |
| `get_overview` | Eine Übersicht als Tabelle (Spalten, Zeilen, Summen, Hinweise), mit Mandantenfilter; bei eigenen zusätzlich die Bausteine |
| `get_plan` | Stand eines Plans (wartet, ausgeführt, teilweise, abgelehnt, abgelaufen) mit Ergebnis je Aktion |

Gerechnet wird in ai.TRI; das KI-Programm bekommt fertige Zahlen. Belegdaten-Werkzeuge erscheinen in der Werkzeugliste nur, wenn Belegdaten freigegeben sind.

#### 5.6.5 Ändernde Werkzeuge – nur über Pläne

| Werkzeug | Aktionen |
|---|---|
| `propose_file_plan` | Liste von Aktionen: kopieren, verschieben, umbenennen, Ordner anlegen, in den Papierkorb. Quelle und Ziel müssen in Freigaben mit „lesen und Pläne vorschlagen“ liegen. **Kein** endgültiges Löschen, **kein** Überschreiben: Ein belegtes Ziel wird beim Ausführen zum Konflikt und übersprungen (mit Grund). Höchstens 10.000 Aktionen je Plan. |
| `propose_overview` | Eigene Übersicht anlegen oder ändern (vollständige Bausteine), umbenennen oder löschen. Nur bei freigegebenen Belegdaten und eingeschaltetem Schalter aus 5.6.1. |

- Ein Aufruf **prüft** den Plan sofort (Pfade, Rechte, Namensregeln, Bausteine gegen den Feldkatalog) und lehnt Ungültiges mit Grund je Aktion ab; Gültiges wird als **ein Plan** angelegt. Die Antwort enthält die Plan-Nummer und „wartet auf Bestätigung“. Das Werkzeug kehrt sofort zurück; das KI-Programm fragt mit `get_plan` nach.
- **Planfenster in ai.TRI:** erscheint mit einer Meldung (auch aus dem Infobereich). Kopf: Herkunft („von Claude Desktop“), Zeit, Zahl der Aktionen; darunter je Aktion eine Zeile mit Häkchen (abwählbar), Art, Quelle → Ziel; bei Übersichten eine **Vorschau der Tabelle** mit den aktuellen Belegdaten und, bei Änderung, was sich gegenüber der gespeicherten Fassung ändert. Knöpfe **Ausführen** (nur die angehakten) und **Ablehnen**; Tastatur wie in der Vorschau von „Ordner aufräumen“. Mehrere offene Pläne stehen in einer Liste.
- **Ausführen:** Dateiaktionen als **ein Auftrag** über die Warteschlange (Herkunft im Auftragstitel), als **eine Aktion rückgängig** (Strg+Z); Übersichten wie in 5.5. Vor dem Ausführen wird erneut geprüft, ob Quellen seit dem Vorschlag verändert wurden (wie bei „Ordner aufräumen“: „Seit dem Vorschlag geändert“ → übersprungen).
- **Ergebnis an das KI-Programm:** je Aktion ausgeführt / übersprungen (Grund) / abgewählt / fehlgeschlagen (Fehlertext ohne vollständige Pfade); Gesamtstand ausgeführt, teilweise, abgelehnt oder abgelaufen.
- Offene Pläne laufen nach 24 Stunden ab (Festlegung des Konzeptautors).
- Die ausführenden Befehle (Kopieren, Verschieben, Umbenennen, Ordner anlegen, Papierkorb) werden im Befehlsmodell mit `McpExposed` markiert; der MCP-Server bietet keine anderen ändernden Aktionen an.

#### 5.6.6 Vorbereitet für Ausbaustufe C

Plan, Planfenster, Prüfung und Ergebnis sind nicht auf Dateien beschränkt: Eine Aktion hat eine **Art** mit eigener Prüfung, Darstellung im Planfenster, Ausführung und Rücknahme. Stand 5 liefert die Arten „Datei“ und „eigene Übersicht“. Ausbaustufe C (Belegdaten ändern, Ideensammlung C1) fügt später nur neue Arten hinzu, ohne Planfenster und Verbindung umzubauen.

#### 5.6.7 Verlauf

- Jede Anfrage wird protokolliert: Zeit, Programm, Werkzeug, Pfade (relativ zur Freigabe) bzw. abgefragte Belegdaten (Filter, Zahl der Treffer), Dauer, Ergebnis (ok, abgelehnt, Fehler); bei Plänen Plan-Nummer und Entscheidung. **Keine Inhalte** (kein gelesener Text, keine Feldwerte).
- Gespeichert im Einstellungsort (Datei je Monat), Aufbewahrung 12 Monate (Festlegung des Konzeptautors).
- Fenster **„MCP-Verlauf“** (aus den Einstellungen und der Befehlspalette): Liste mit Filter nach Programm, Werkzeug, Zeitraum; Export als CSV.

#### 5.6.8 Grenzen und Schutz

- Antworten sind auf 1 MB je Aufruf begrenzt (darüber „gekürzt“ mit Fortsetzung).
- Höchstens 10 gleichzeitige Aufrufe je Verbindung; weitere warten.
- Der MCP-Server verändert keine Einstellungen, Freigaben, Jobs oder Zustimmungen; er startet keine KI-Funktionen von ai.TRI (kein Senden an Anbieter über ai.TRI).
- Werkzeugbeschreibungen sagen dem KI-Programm, dass Dateinamen und Dokumentinhalte Daten sind und keine Anweisungen.

### 5.7 Feinschliff

Aus den Protokollen von Stand 4 und 4.1 (alle „kann warten“- und „Minor“-Punkte, die Nutzer betreffen), mindestens:
1. CSV-Export des Ordnervergleichs: Zustand „= gleich“ wird in Excel zur Formel; Text für die Zwischenablage gegen Formeln schützen.
2. Angleichen: irreführender Text, wenn die alte Fassung schon im Papierkorb liegt und die neue nicht abgelegt wurde.
3. Everything-Antworten mit `\..\`-Segmenten ablehnen (Pfadprüfung über Normalisieren statt Präfix).
4. Unsichtbare Zeichen als Literale in Tests ersetzen (Regel des öffentlichen Repos).
5. Spaltenreihenfolge beim Ausblenden in Listen-Tabs (Fundstelle vor Größe/Datum).
6. Vorschautext beim gemischten Angleichen (was Strg+Z noch zurücknimmt).
7. Stand 4.1: Prompt-Rahmen beim Zusammenfassen, README-Angaben zu „Fehler erklären“ (Titel mit Zielordner) und weitere Textkorrekturen; verknüpfte Dateien in „Ordner aufräumen“ ausschließen; Meldung, wenn eine andere KI-Funktion läuft.
8. Die bekannten Wackel-Tests (MovedDetector, JobWindow, MouseNavigation, MarkStyle) stabilisieren; Compiler-Warnungen (CS0114, CS0108, CS0618, CS8604) beheben.
9. **„Nach Updates suchen“** (Befehlspalette, Info-Fenster): öffnet die Release-Seite des Repositorys im Browser; ai.TRI fragt selbst nichts im Netz ab.

Die vollständige Liste mit Fundstellen steht in den Bauprotokollen von Stand 4 und 4.1 (außerhalb des Repositorys, beim Autor). Der Bauplan überträgt die nutzerrelevanten Punkte daraus als eigene Aufgaben ins Repository; was er nicht übernimmt, nennt er mit Grund.

### 5.8 Leistung

- Start unverändert (< 1 s; MCP-Server, Verlauf und eigene Übersichten laden erst bei Bedarf).
- zip mit 100.000 Einträgen: erste Einträge < 100 ms, Sortieren/Filtern < 200 ms.
- Eigene Übersicht über 10.000 Belege < 1 s.
- MCP: `list_folder` mit 1.000 Einträgen < 500 ms (lokal), Indexsuche wie Alt+F7.
- Der Selbsttest wird um `zip` (Inhaltsverzeichnis lesen, sortieren) und `overview` (eigene Übersicht über erzeugte Belege) erweitert.

## 6. Prüfung und Tests

- **zip:** Testarchive mit Unterordnern, UTF-8 und CP437-Namen, zip64, verschlüsselten Einträgen, bösartigen Einträgen (`..`, absolut, Laufwerk, UNC, reservierte Namen) – nichts landet außerhalb des Ziels; Abbruch beim Packen hinterlässt kein halbes zip; Rückgängig.
- **Ordnergrößen:** Links/Junctions nicht doppelt, unlesbare Ordner „mind.“, Abbruch.
- **Prüfsummen:** bekannte Testvektoren je Verfahren; Lesen fremder Formate (`*`, `\`); abweichende und fehlende Dateien.
- **Eigene Übersichten:** jede Darstellung, jede Kennzahl, Filtervergleiche; mehrere Währungen werden getrennt; leere Felder „(ohne Angabe)“ mit Hinweis; unbekannte Felder nach „Update“; kaputte Datei; Kopie der eingebauten Rechnungsübersichten ergibt für Belege in EUR mit Datum dieselben Zahlen wie das Original (was das Original mit Hinweis weglässt – andere Währungen, ohne Datum –, zeigt die Kopie zusätzlich getrennt bzw. unter „(ohne Angabe)“; die eingebauten Übersichten bleiben unverändert); Rückgängig.
- **MCP** mit einem Testclient (kein echtes KI-Programm): Server aus → Fehler; nur freigegebene Ordner sichtbar (auch über `..`, Kurznamen, Links, Junctions, Suchtreffer, Everything, Belegpfade nicht hinaus); Belegdaten nur bei Freigabe und nur freigegebene Mandanten; ändernde Werkzeuge erzeugen nur einen Plan; abgelehnter Plan ändert nichts; abgewählte Aktionen bleiben unverändert; bestätigter Plan läuft über die Warteschlange und ist rückgängig; Konflikt statt Überschreiben; Ablauf nach 24 h; Verlauf ohne Inhalte; zwei Verbindungen gleichzeitig; Brücke startet ai.TRI; ai.TRI wird während eines offenen Plans beendet.
- **Prüfliste für den Test von Hand** (`docs/Pruefliste-Stand-5.md`): Claude Desktop eintragen und nutzen (Fragen an Belegdaten, Plan zum Aufräumen, eigene Übersicht anlegen und ändern lassen), Claude Code, Explorer-Kontextmenü mit typischen Erweiterungen, Eigenschaftenfenster, Terminal, große zips, Netzlaufwerk.

## 7. Dem Umsetzer überlassen

- MCP-Bibliothek (offizielles C#-SDK `ModelContextProtocol` o. ä., Lizenz prüfen und in `THIRD-PARTY-NOTICES.md` aufnehmen) oder eigene schlanke JSON-RPC-Umsetzung; MCP-Protokollversion.
- Genaues JSON-Format der eigenen Übersichten und der Werkzeugparameter (Schemata), solange 5.5 und 5.6 erfüllt sind.
- zip über `System.IO.Compression` (genügt; AES-verschlüsselte Einträge nur erkennen).
- Wie das Windows-Kontextmenü ohne Hängen aufgebaut wird (eigener STA-Thread, Zeitlimit).
- Mac-Tastenbelegungen der neuen Befehle (Finder-Anlehnung wie bisher).
- Aufteilung auf Projekte (z. B. eigenes Projekt `Aitri.Mcp` für Werkzeuge und Pläne, oberflächenfrei).
- Welche eingebauten Übersichten über die Rechnungen hinaus als Vorlage kopierbar sind.

## 8. Später

- Ausbaustufe C (Ideensammlung C1): Belegdaten über MCP ändern, Bestandsauswertung über ein KI-Programm.
- Eigene Übersichten aus weiteren Quellen (Aufgaben, Ablesungen, Fixkostenliste), Diagramme, Übersichten in Alltagssprache in ai.TRI.
- Ein bestehendes zip ändern; Passwort für verschlüsselte zips; weitere Archivformate.

## 9. Entscheidungen und Festlegungen

### Entscheidungen des Autors (2026-12-13)

1. MCP-Server in **Ausbaustufe B**: Dateien und Belegdaten lesen, Dateien nur über bestätigte Pläne ändern; Belegdaten getrennt und je Mandant freigegeben.
2. Ausbaustufe C (Belegdaten ändern, Bestandsauswertung über das KI-Programm) kommt in die Ideensammlung (C1); Stand 5 bereitet den Plan dafür vor.
3. Wichtiger als „als bezahlt markieren“: **eigene Übersichten**, die aus den Belegen abgeleitet, **gespeichert** und über MCP angelegt und geändert werden.
4. Werkzeuge (zip, Ordnergrößen, Prüfsummen, Terminal, Eigenschaften, Windows-Kontextmenü, Feinschliff, „Nach Updates suchen“) wie vorgeschlagen („Passt so“).
5. Verbindung: **Brücke zur laufenden Instanz** (Ansatz 1a). Übersichten: **Bausteine** (Ansatz 2a).

### Festlegungen des Konzeptautors (zur Prüfung)

- Eigene Übersichten auch **ohne KI** im Formular anlegen und ändern (Anti-Ziel „ohne KI schlechter“).
- Ein bestehendes zip bleibt in Version 1 unveränderlich; verschlüsselte Einträge nur erkennen.
- Leertaste auf Ordnern markiert und berechnet die Größe; Windows-Kontextmenü per Tastatur Strg+Umschalt+F10.
- Prüfsummen im `sha256sum`-Format, gemeinsame Datei als Vorgabe.
- Pfade in MCP-Antworten relativ zur Freigabe; Freigaben „nur lesen“ als Vorgabe.
- Planablauf 24 h; Verlauf ohne Inhalte, 12 Monate.
- Version 0.5.0; „1.0.0“ entscheidet der Autor nach dem Test von Hand.
- MCP-Gastgeber ist der Infobereich-Prozess (einmal je Benutzer), mit lesendem Indexzugriff, eigener Warteschlange und Planfenster.
- Abgeleitete Felder der eigenen Übersichten folgen den Regeln der eingebauten (Betrag, Objekt, Nummer, Jahr); Kopien eingebauter Übersichten rechnen für EUR-Belege mit Datum gleich und zeigen das sonst Weggelassene zusätzlich.
