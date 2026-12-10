# Konzept: Belegeingang in ai.TRI – vom Scanner ins Archiv

Stand: 2026-12-10 · Status: **freigegeben** (Autor, 2026-12-10)

Gehört zu: [ai.TRI DATAmanager – Konzept](2026-12-09-dateimanager-design.md). Begriffe wie Kern, Plattformschicht, Warteschlange, Rückgängig, KI-Grundlage und Grundregeln (5.7a) sind dort definiert und gelten hier unverändert, soweit dieses Konzept nichts anderes sagt.

## 1. Absicht und Anlass

Der Autor scannt seine **private Eingangspost** aus allen Kanälen: Rechnungen, Arztbriefe, Abrechnungen von Strom und Gas, Versicherungs- und Behördenbriefe, Notarpost usw. Heute benennt und sortiert er jeden Scan von Hand in ein über Jahre gewachsenes, thematisch gegliedertes Archiv. Das soll ai.TRI übernehmen: Scans prüfen, durchsuchbar machen, **genau so benennen, wie der Autor es selbst tun würde**, und dem richtigen Archivordner zuordnen.

Der Belegeingang ist zugleich das erste große Vorzeigestück des strategischen Alleinstellungsmerkmals „KI-Komfortfunktionen“ (Hauptkonzept 1 und 5.7a).

**Der Ablauf:**

1. **Scannen** (außerhalb von ai.TRI): Der Scanner legt jedes Dokument als eigene PDF mit fortlaufendem Namen in einen Eingangsordner (z. B. `Scan`).
2. **Eingangsprüfung:** ai.TRI prüft jede PDF (gültig, unbeschädigt, unbedenklich, fertig geschrieben).
3. **Texterkennung:** Die PDF bekommt eine durchsuchbare Textebene (Tesseract) und wandert in einen Zwischenordner (z. B. `Transfer`).
4. **Benennen:** Claude (bzw. der gewählte KI-Anbieter) liest den Inhalt und schlägt einen Namen nach dem Schema des Autors vor.
5. **Ablegen:** Die KI schlägt den Archivordner vor. Je nach Job verschiebt ai.TRI sicher erkannte Dokumente automatisch (5a), oder alles erscheint in einer Vorschlagsliste zur Freigabe (5b). Aus den Korrekturen des Autors lernt ai.TRI.

Ausgelöst wird der Ablauf nach Zeitplan (Job) oder per Knopf.

## 2. Ziele, Nicht-Ziele, Anti-Ziele

**Ziele**
1. Ein **Job „Belegeingang“** mit Eingangs-, Transfer-, Fehler- und Archivordner, Zeitplan, Texterkennungs-, Benennungs- und Ablage-Einstellungen; mehrere solche Jobs möglich (z. B. je Person oder Scanner).
2. Auslösen **nach Zeitplan** (ohne Fenster) und **per Knopf/Befehl** in ai.TRI.
3. **Eingangsprüfung** mit klarer Begründung je abgewiesener Datei.
4. **Texterkennung** mit Tesseract, Einstellungen im Job, Original-Scanbild unverändert, unsichtbare, passgenaue Textebene.
5. **Benennung nach Schema** `Absender - Worum geht's - JJMMTT` (einstellbar), mit einer **Absenderliste** für einheitliche Kurzformen.
6. **Ablagevorschlag** in den bestehenden Archivbaum, **neue Ordner nur als Vorschlag**.
7. **Vorschlagsliste** zum Prüfen, Ändern und Freigeben; Ausführen über die Warteschlange, **rückgängig machbar**.
8. **Lernen** aus dem vorhandenen Archiv (Namen und Pfade) und aus jeder Korrektur, ohne Modelltraining.
9. Optional je Job: **automatisches Ablegen** sicher erkannter Dokumente (5a).

**Nicht-Ziele (erste Fassung)**
- **Stapel-PDFs zerlegen** (mehrere Dokumente in einer PDF) – kommt in einer späteren Version (Abschnitt 8).
- Andere Eingangskanäle als ein Ordner (E-Mail-Postfach, Scanner-Ansteuerung, Cloud-Eingänge). Wer PDFs aus E-Mails in den Eingangsordner legt, bekommt sie ebenso verarbeitet.
- Andere Formate als PDF im Eingang (Bilder, Office-Dateien) – werden mit Begründung abgewiesen.
- GoBD/revisionssichere Archivierung, Aufbewahrungsfristen, Verfahrensdokumentation (Autor: spielt keine Rolle).
- Bestehendes Archiv umbenennen oder umsortieren (siehe „Später“: einheitliche Namen im Bestand).
- Steuerung des Scanners.

**Anti-Ziele** – gescheitert, auch wenn es technisch läuft, wenn …
- ein Dokument **verloren geht** oder unbemerkt liegen bleibt: Jede Datei im Eingang endet nachweisbar im Archiv, in der Vorschlagsliste oder im Fehlerordner mit Grund;
- die KI **etwas erfindet** (Datum, Absender, Vertragsnummer), statt Unsicherheit zu melden;
- dieselbe Stelle mal `Notar Beispiel`, mal `Notar Beispiell` heißt, weil die Absenderliste nicht durchgesetzt wird;
- ein Dokument automatisch in einen **neuen** Ordner wandert oder ein Ordner ohne Freigabe angelegt wird;
- eine Datei im Archiv **überschrieben** wird;
- der Autor nicht weiß, **welche Inhalte an welchen Anbieter** gehen (Arztbriefe!);
- eine PDF verarbeitet wird, die der Scanner **noch schreibt**;
- die Texterkennung das Scanbild sichtbar verschlechtert oder die Datei unbrauchbar macht.

## 3. Rahmenbedingungen

- Teil von **ai.TRI** (Avalonia, .NET 10, portabler Ordner, Windows zuerst, Mac-tauglich gebaut). Logik im Kern, Windows-Eigenheiten in der Plattformschicht.
- **Einordnung in die Stände (Entscheidung des Autors 2026-12-10, Weg C):** Der Belegeingang wird **Stand 3** von ai.TRI, direkt nach Stand 1 und Stand 2. Die bisherigen Stände 3–6 rücken je um eins nach (4–7). Aus späteren Ständen werden dafür vorgezogen:
  - das **Job-Modell mit Zeitplan, Nachholen und Infobereich-Betrieb** (bisher mit „Sichern“, Stand 6). Es entsteht hier allgemein, sodass „Sichern“ es später mitbenutzt;
  - die **PDF-Prüfung** aus der Inhaltsprüfung des ArchiveManagers (`Content.cs`, bisher „Prüfen“, Stand 5) – nur der für PDFs nötige Teil;
  - die **Zeichenreparatur für Namen** (`Rules.RepairName` des ArchiveManagers) – nur sie. Die regelbasierte Kürzung mit Abkürzungsliste, der Ideenspeicher und die KI-Kürzung bleiben bei „Prüfen“ (neu Stand 6) (Festlegung des Konzeptautors; Längen regelt 5.5).
  - Aus Stand 2 vorausgesetzt: KI-Grundlage (Anbieter, Schlüssel, Nachfrage, Verbrauch, Monatslimit), Rückgängig-Verlauf, externer Betrachter je Dateityp (für die PDF-Ansicht aus der Vorschlagsliste).
- **Anforderungen an Stand 2** (Festlegung des Konzeptautors; der Plan für den Belegeingang entsteht erst, wenn Konzept/Plan von Stand 2 diese Punkte enthalten):
  - KI-Anbindung mit **strukturierter Antwort** (festes JSON-Schema) und **Seitenbildern als Eingabe**;
  - **Nachfrage vor dem Senden** auch für Läufe ohne Fenster: Die Zustimmung wird je Job einmal im Job-Fenster als Vorautorisierung erteilt und gespeichert (5.8, 5.9); ohne gespeicherte Zustimmung endet ein Lauf ohne Fenster vor Schritt 4;
  - **Verbrauch und Monatslimit über Prozesse hinweg** (Lauf ohne Fenster und offenes Programm schreiben in denselben Zähler, mit Dateisperre);
  - **Rückgängig-Verlauf mit zusammengesetzten Aktionen** (Ordner anlegen + umbenennen + verschieben als eine Aktion), den ein Lauf ohne Fenster und das offene Programm gemeinsam beschreiben;
  - **„Namen aus dem Inhalt“ (Stand 2) und der Belegeingang benutzen dieselbe Benennung**: Vorlage mit Bausteinen, Absenderliste, Hinweise für die KI. Stand 2 baut sie, der Belegeingang erweitert sie um Ablage, Lernen und Jobs.
- **Texterkennung: Tesseract** (Entscheidung des Autors 2026-12-10). Lizenz Apache 2.0. Wird wie rclone von `tools\get-tools.ps1` geladen, per Prüfsumme geprüft und neben die exe gelegt (Ordner `tools\tesseract\` mit Sprachdaten `deu`, `eng` und `osd`); nicht Teil des Repositorys. Keine Installation. **Bezug** (Entscheidung des Autors 2026-12-10): eigener statischer Bau mit vcpkg (nur der Kern von Tesseract) über GitHub Actions, abgelegt als Werkzeug-Release im eigenen Repository. Das Windows-Paket der UB Mannheim scheidet aus, weil es beim Start GPL- und LGPL-Bibliotheken braucht (u. a. `libjbig`, `libiconv`).
- **Keine GoBD-Pflichten:** Die Texterkennung darf die PDF direkt verändern; ein unverändertes Original muss nicht dauerhaft aufbewahrt werden.
- Bibliotheken nur mit freizügigen Lizenzen (Hauptkonzept 3). Zum Umwandeln von PDF-Seiten in Bilder und zum Zusammensetzen der Textebene kommen z. B. PDFium (BSD/Apache) und PdfSharp (MIT) in Frage; Wahl beim Umsetzer (Abschnitt 7).

## 4. Ansätze

**Wo gebaut wird** (Entscheidung des Autors 2026-12-10):

| Weg | Für | Gegen |
|---|---|---|
| A – jetzt im WinForms-ArchiveManager, mit Oberfläche | in wenigen Tagen nutzbar | Vorschlagsliste und Job-Fenster entstehen zweimal |
| B – Kern jetzt im ArchiveManager, Oberfläche in ai.TRI | keine doppelte Oberfläche | im Alltag erst mit ai.TRI nutzbar; Bedienung bis dahin nur über die Kommandozeile |
| **C – als Stand 3 in ai.TRI vorziehen** | sauberster Weg; erstes KI-Vorzeigestück von ai.TRI | wartet auf Stand 1 und die KI-Grundlage von Stand 2 (grob ein bis zwei Wochen Arbeit) |

**Entschieden: C.**

**Texterkennung** (Entscheidung des Autors 2026-12-10):

| Weg | Für | Gegen |
|---|---|---|
| A – Texterkennung des Betriebssystems (Windows.Media.Ocr / Apple Vision) | nichts herunterzuladen, offline, kostenlos | wenige Einstellungen, schwächer bei schlechten Vorlagen, zwei Umsetzungen |
| **B – Tesseract, mitgeliefert** | sehr gute Erkennung, viele Einstellungen, gleiche Ergebnisse auf Windows und Mac | 50–100 MB zusätzlich, Seiten selbst in Bilder wandeln und PDF zusammensetzen, unter Windows kein offizielles Paket ohne Installation |
| C – Claude schreibt den Text ab | kein Werkzeug, beste Erkennung | ohne Wortpositionen trifft das Markieren nicht, viel teurer, offline unmöglich |
| (verworfen) OCRmyPDF | bestes Ergebnis | braucht Python und Ghostscript, passt nicht zu „ohne Installation“ |

**Entschieden: B – Tesseract.**

**Lernen** (Festlegung des Konzeptautors): **Beispiele statt Training.** Passende Paare „Name → Ordner“ aus dem Archiv und aus Korrekturen werden je Anfrage lokal ausgewählt und mitgeschickt. Verworfen: ein eigenes trainiertes Modell (aufwendig, undurchsichtig, braucht viele Daten) und ein Vektorindex mit Embeddings (zusätzlicher Anbieter, für die erste Fassung unnötig; siehe „Später“).

## 5. Festlegungen

### 5.1 Der Job „Belegeingang“

Ein Job ist eine Einstellungsdatei (JSON) im Einstellungsort von ai.TRI, Unterordner `Jobs`. Felder (Bezeichnungen im Programm auf Deutsch/Englisch):

| Einstellung | Bedeutung | Vorgabe |
|---|---|---|
| Name | z. B. „Belegeingang privat“ | – |
| Eingangsordner | dorthin scannt der Scanner | – (Pflicht) |
| Transferordner | geprüfte, texterkannte PDFs, die auf Benennung/Ablage warten | `<Eingang>\Transfer`, wird bei Bedarf angelegt |
| Fehlerordner | abgewiesene PDFs mit Begründungsdatei | `<Eingang>\Fehler`, wird bei Bedarf angelegt |
| Originale aufheben | Scan vor der Texterkennung für N Tage in `<Eingang>\Originale`, danach in den Papierkorb | an, 30 Tage |
| Archivordner (Wurzel) | oberster Ordner der Ablage; Vorschläge liegen immer darunter | – (Pflicht) |
| Ausgeschlossene Archivordner | Teilbäume, die nie Ziel sein dürfen (z. B. `_Bilder`) | leer |
| Zeitplan | aus / alle N Minuten / täglich um … / beim Anmelden | aus |
| Beim Öffnen von ai.TRI prüfen | Eingang beim Programmstart einmal abarbeiten | aus |
| Texterkennung | Sprachen, Auflösung, Seiten drehen/geraderücken, vorhandene Textebene überspringen (5.4) | `deu+eng`, 300 dpi, an, an |
| Namensschema | Vorlage und Anweisungen (5.5) | Schema des Autors |
| Höchstlänge | Dateiname ohne Endung / ganzer Zielpfad; je Job frei einstellbar (Entscheidung des Autors 2026-12-10) | 90 / 255 Zeichen |
| KI-Anbieter und Modell | aus der KI-Grundlage | Standard der Grundlage |
| Was die KI bekommt | erkannter Text (Vorgabe) oder zusätzlich die PDF-Seiten als Bild; höchstens N Seiten | Text, 5 Seiten |
| Ablegen | „immer Vorschlagsliste“ (5b) oder „sicher erkannte automatisch“ (5a) | Vorschlagsliste |

**Einstellbar heißt: beim Einrichten und jederzeit später** – Grundsatz für alle Jobs in ai.TRI (Entscheidung des Autors 2026-12-10, Hauptkonzept 5.6). Für den Belegeingang heißt das: Jede Einstellung aus der Tabelle lässt sich später im Job-Fenster ändern – auch Hinweise für die KI, Absenderliste und Gelerntes (5.6, 5.7). Änderungen gelten ab dem nächsten Lauf; ein laufender Lauf wird nicht verändert. Folgen für Vorhandenes (Festlegungen des Konzeptautors):
- **Bereits abgelegte Dateien** werden nie nachträglich umbenannt oder verschoben (z. B. nach Änderung von Namensschema oder Höchstlänge); das gehört zu „Einheitliche Namen im Bestand“ (Abschnitt 8).
- **Vorschläge, die schon in der Vorschlagsliste stehen,** bleiben, wie sie sind, und werden markiert („vor Änderung der Einstellungen erstellt“); „Neu vorschlagen“ erzeugt sie mit den neuen Einstellungen.
- **Ordner ändern** (Eingang, Transfer, Fehler, Originale): Liegen im bisherigen Ordner noch Dateien, fragt das Job-Fenster, ob sie in den neuen Ordner verschoben werden oder im alten liegen bleiben; bleiben sie, zeigt der Job sie weiter an, bis sie abgearbeitet sind.
- **Archivwurzel ändern:** Der Beispielbestand wird neu eingelesen; Gelerntes mit Zielen außerhalb der neuen Wurzel wird nicht mehr verwendet, aber nicht gelöscht.
- **Zeitplan, automatischen Modus oder KI-Anbieter ändern:** Wird damit mehr gesendet oder mehr ohne Rückfrage geändert als bisher (z. B. Seitenbilder statt Text, anderer Anbieter, automatischer Modus an), ist die Vorautorisierung erneut zu bestätigen (5.8).

**Auslöser**
- **Per Knopf/Befehl:** „Belegeingang: jetzt abarbeiten“ (Befehlspalette, Knopf im Belegeingang-Fenster, Rechtsklick auf den Job).
- **Nach Zeitplan: ai.TRI im Infobereich** (Festlegung des Konzeptautors, im Einklang mit der Entscheidung des Autors für die Sicherung im ArchiveManager, dort 3.3 und AN-30 ff.; die Windows-Aufgabenplanung ist dort verworfen). `ai.TRI.exe --tray` startet ohne Hauptfenster mit Symbol im Infobereich (Mac später: Menüleiste und LaunchAgent); höchstens eine Instanz je Benutzer.
  - **Autostart** bei der Anmeldung, einschaltbar im Job-Fenster bzw. in den Einstellungen (Windows: `HKCU\…\Run` über die Plattformschicht). Das ist eine **Ausnahme** von „keine Einträge außerhalb des Einstellungsortes“ (Hauptkonzept 2, Anti-Ziele) in derselben Art wie der MCP-Eintrag: vom Nutzer ausgelöst, sichtbar, entfernbar; beim Ausschalten bzw. wenn kein Job mehr einen Zeitplan hat, wird der Eintrag entfernt.
  - Liegt die exe auf einem Netzlaufwerk oder Wechseldatenträger, weist das Job-Fenster beim Einschalten des Autostarts darauf hin, dass das Laufwerk bei der Anmeldung evtl. noch nicht verbunden ist (bekanntes Problem aus dem ArchiveManager), und empfiehlt einen lokalen Programmordner.
  - **Nachholen:** Verpasste Termine (Rechner aus, abgemeldet, Energiesparen) werden bei der nächsten Gelegenheit einmal nachgeholt, nicht je verpasstem Termin.
  - Das Symbol zeigt den Zustand (ruhend, läuft, Belege warten, Fehler); sein Menü: „Jetzt abarbeiten“, „Belegeingang öffnen“, „Beenden“.
  - Das **allgemeine Job-Modell und der Infobereich-Betrieb entstehen hier so, dass „Sichern“ sie übernimmt** (Zeitplan, Nachholen, Anstecken-Erkennung kommt mit „Sichern“ dazu). Das Dateiformat der Sicherungsaufträge des ArchiveManagers muss dafür nicht schon jetzt gelesen werden; die Übernahme regelt Stand 7.
- **Kommandozeile:** `ai.TRI.exe --job "<Name>"` arbeitet einen Job einmal ohne Fenster ab und endet (für Tests und eigene Automatisierung). Läuft der Infobereich-Prozess, übergibt der Aufruf an ihn.
- **Laufsperre:** Je Job läuft höchstens ein Lauf. Läuft der Infobereich-Prozess, führt **er** alle Läufe aus; das Hauptfenster und `--job` beauftragen ihn über eine lokale Verbindung (Named Pipe wie beim MCP-Server). Ohne Infobereich-Prozess führt der aufrufende Prozess den Lauf selbst aus, geschützt durch eine Sperre, die alle Prozesse sehen.
- **Protokoll und Meldung:** Jeder Lauf schreibt ein Protokoll (`Jobs\<Name>\Protokolle\JJJJMMTT-hhmmss.csv`: Datei, Schritt, Ergebnis, Grund, alter/neuer Name, Ziel). Nach einem Lauf mit offenen Vorschlägen oder Fehlern zeigt das Infobereich-Symbol eine **Meldung** („3 Belege warten auf Freigabe, 1 Fehler“), deren Klick ai.TRI im Belegeingang öffnet; ohne Infobereich zeigt ai.TRI es beim nächsten Start.

### 5.2 Eingangsprüfung (Schritt 2)

Je PDF im Eingangsordner (nicht rekursiv; die Unterordner `Transfer`, `Fehler`, `Originale` werden nie als Eingang gelesen):

1. **Fertig geschrieben?** Die Datei lässt sich exklusiv öffnen, und Größe und Änderungszeit sind über mindestens 10 s unverändert. Sonst: liegen lassen, beim nächsten Lauf erneut (kein Fehler).
2. **PDF?** Dateisignatur `%PDF-`, Endung `.pdf`. Andere Dateien: in den Fehlerordner („kein PDF“).
3. **Lesbar?** Die PDF lässt sich mit der PDF-Bibliothek öffnen, hat mindestens eine Seite, jede Seite lässt sich als Bild darstellen. Sonst: Fehlerordner („beschädigt: …“).
4. **Kennwortgeschützt?** Braucht die PDF ein Kennwort zum Öffnen: Fehlerordner („kennwortgeschützt“). Hat sie nur einen **Rechteschutz** (Öffnen ohne Kennwort, aber Drucken/Kopieren/Ändern gesperrt, häufig bei Rechnungen aus E-Mails), wird sie angenommen; beim Schreiben der Textebene wird sie ohne Rechteschutz gespeichert, und die Vorschlagsliste markiert „Rechteschutz entfernt“ (Festlegung des Konzeptautors: es sind die eigenen Belege des Autors, und das spätere „Prüfen“ würde den Rechteschutz im Archiv ohnehin bemängeln).
5. **Unbedenklich?** Enthält die PDF JavaScript, eingebettete Dateien, Start-Aktionen (`/Launch`) oder automatische Aktionen beim Öffnen (`/OpenAction` mit Skript), geht sie in den Fehlerordner („enthält aktive Inhalte: …“). Von einem Scanner kommt so etwas nicht; landet eine PDF aus einer E-Mail im Eingang, ist das ein Warnsignal.
   **Ausnahme E-Rechnung** (Festlegung des Konzeptautors, 2026-12-10): Eine eingebettete Rechnungs-XML nach ZUGFeRD bzw. Factur-X gilt als unbedenklich, wenn
   - sie die **einzige** eingebettete Datei ist,
   - `factur-x.xml`, `zugferd-invoice.xml` oder `xrechnung.xml` heißt (Groß-/Kleinschreibung egal),
   - höchstens 10 MB groß ist und
   - sich vollständig als XML mit dem Wurzelelement einer Rechnung lesen lässt (`CrossIndustryInvoice`, bei ZUGFeRD 1.0 `CrossIndustryDocument`).

   Die XML wird nur gelesen; DTDs und Verweise auf externe Dateien werden nicht aufgelöst, eine XML mit DTD gilt als nicht lesbar. Weitere eingebettete Dateien, eine anders benannte oder nicht lesbare XML sowie JavaScript und Aktionen führen weiterhin in den Fehlerordner. Angenommene E-Rechnungen markiert die Vorschlagsliste mit „E-Rechnung“; die Markierung verhindert „sicher“ nicht.
6. **Grenzen:** über 100 MB oder über 200 Seiten → Fehlerordner („zu groß für den Belegeingang“); beide Werte im Job änderbar.
7. **Doppelt?** Gleicher SHA-256 wie eine Datei, die dieser Job schon verarbeitet hat (Liste im Job-Ordner): Fehlerordner („bereits verarbeitet am … als …“).

Im Fehlerordner liegt neben jeder Datei eine gleichnamige `.txt` mit Grund und Zeitpunkt. Aus der Vorschlagsliste lassen sich Fehler-Dateien ansehen, erneut versuchen oder in den Papierkorb legen.

### 5.3 Ordner und Dateiwege

```
Scan\                  ← Eingang (Scanner schreibt hierher)
Scan\Originale\        ← Scan vor der Texterkennung, N Tage
Scan\Transfer\         ← geprüft + texterkannt, wartet auf Benennung/Ablage
Scan\Fehler\           ← abgewiesen, mit Begründung
Archiv\…               ← Ziel (Archivordner-Wurzel)
```

- Im Transferordner behält die Datei ihren Scan-Namen, bis sie abgelegt wird. Erst beim Ablegen werden Umbenennen und Verschieben **ein** Vorgang (Warteschlange, ein Eintrag im Rückgängig-Verlauf).
- Zu jeder Datei im Transferordner hält der Job einen Eintrag (Zustand, KI-Vorschlag, Begründung, Sicherheit, Zeitpunkte) in `Jobs\<Name>\Transfer.json`. Dateien, die von Hand in den Transferordner gelegt oder dort umbenannt wurden, werden beim nächsten Lauf erkannt und neu vorgeschlagen.
- **Nie überschreiben:** Gibt es am Ziel schon eine Datei gleichen Namens, wird ` (2)`, ` (3)` … vor der Endung angehängt und in der Vorschlagsliste markiert. Ist die vorhandene Datei inhaltsgleich (SHA-256), wird stattdessen „bereits im Archiv“ gemeldet und nichts verschoben. Ist die vorhandene Datei ein Cloud-Platzhalter (z. B. OneDrive „nur online“), wird sie für den Vergleich **nicht** heruntergeladen; es bleibt bei ` (2)` (Festlegung des Konzeptautors).
- **Speicherorte** (Festlegungen des Konzeptautors): Eingang, Transfer und Archiv dürfen lokal, auf einem Netzlaufwerk/NAS oder in einem Cloud-Ordner liegen.
  - Liegen Transfer und Ziel auf verschiedenen Laufwerken, ist Ablegen „Kopieren + Prüfen + Löschen der Quelle“ (Hauptkonzept 5.4), sonst eine Umbenennung.
  - **Ohne Papierkorb** (Netzlaufwerk): Abgelaufene Originale werden **nicht** gelöscht, sondern beim nächsten Öffnen von ai.TRI zur Rückfrage angeboten („12 Originale älter als 30 Tage endgültig löschen?“). „In den Papierkorb“ in der Vorschlagsliste wird dort zu „Endgültig löschen“ mit Rückfrage. Ein Lauf ohne Fenster löscht nie endgültig.
  - Der Zeitplan-Lauf greift über UNC-Pfade zu; im Job gespeicherte Laufwerksbuchstaben eines Netzlaufwerks werden beim Speichern in den UNC-Pfad aufgelöst (Windows-Plattformschicht), damit der Lauf nicht von verbundenen Laufwerken abhängt.
  - Das Neu-Einlesen des Archivbaums durchläuft auf Netzlaufwerken den ganzen Baum (die Änderungszeit eines Ordners zeigt nur direkte Änderungen); es läuft im Hintergrund und darf den Lauf nicht verzögern: Ein Lauf benutzt den zuletzt fertigen Stand.

### 5.4 Texterkennung (Schritt 3)

- Seiten mit der PDF-Bibliothek in Bilder wandeln (Auflösung aus dem Job), Tesseract je Seite aufrufen, Ergebnis mit Wortpositionen (hOCR oder Tesseract-PDF-Ausgabe), daraus eine **unsichtbare Textebene** über die **unveränderten** Originalseiten legen. Das Scanbild wird nicht neu komprimiert.
- **Ausrichtung:** Tesseract erkennt die Lage der Seite (OSD); um 90/180/270° gedrehte Seiten werden in der PDF gedreht (Seitendrehung, nicht das Bild neu berechnet). Leichte Schräglage gleicht nur die Erkennung aus, das Bild bleibt.
- **Vorhandene Textebene** (z. B. PDF aus einer E-Mail): Ist auf jeder Seite schon Text, entfällt die Texterkennung; vorhandener Text wird für Schritt 4 benutzt.
- **E-Rechnungen** (5.2 Nr. 5) werden nie neu geschrieben, damit die eingebettete XML und das PDF/A-3-Format unverändert bleiben: Sie gehen Byte für Byte in den Transferordner. Fehlt auf einer Seite Text, entfällt die Texterkennung; ein Rechteschutz bleibt in diesem Fall bestehen (Ausnahme zu 5.2 Nr. 4).
- **Sprachen:** im Job, Vorgabe `deu+eng`.
- Der erkannte Text wird für Schritt 4 im Job-Ordner zwischengespeichert, bis die Datei abgelegt ist, und dann gelöscht.
- Schlägt die Texterkennung fehl (Tesseract fehlt, Absturz, Zeitlimit je Seite überschritten), bleibt die Datei im Eingang und der Lauf meldet den Fehler; nach drei Fehlversuchen geht sie in den Fehlerordner.
- **Leere Seiten** (kein Text, fast nur Weiß) werden markiert, nicht entfernt; Entfernen ist Teil der späteren Stapelverarbeitung.

### 5.5 Benennung (Schritt 4)

**Schema des Autors** (aus seinem Archiv abgeleitet, Vorgabe):

```
Absender - Worum geht's - JJMMTT
```

Beispiele nach dem Muster des Autors (Namen und Nummern erfunden): `FA Musterstadt - Bescheid Grundsteuerwert Hauptfeststellung 1.1.2022 - 231013`, `Stadtwerke Musterstadt - Vertragsbestätigung Strom (SW0012345678) - 250330`, `Schornsteinfeger Muster - RE 123-4567 - Gartenhaus - 240923`, `Musterversicherung - Beitragsrückerstattung für das Jahr 2025 - 260721`.

**Bausteine** (im Job als Vorlage einstellbar, z. B. `{Absender} - {Betreff} - {Datum:yyMMdd}`):

| Baustein | Inhalt |
|---|---|
| `{Absender}` | Kurzform aus der Absenderliste (5.6) |
| `{Betreff}` | Art des Dokuments plus das Merkmal, das es von gleichartigen Dokumenten unterscheidet: Vertrags-, Rechnungs-, Kunden-, Aktenzeichen; Objekt (z. B. `Wohnhaus`, `Gartenhaus`, `Flurstück 12`); betroffene Person (z. B. Kürzel `MM` oder ausgeschriebener Name); Bezugsjahr oder -zeitraum (`Umsatzsteuer 2019`). Nur was im Dokument steht. |
| `{Datum:…}` | Datum des Schreibens (Briefdatum, Ausstellungsdatum), nicht Scan- oder Eingangsdatum. Format einstellbar, Vorgabe `yyMMdd`. Ist nur das Jahr erkennbar, steht nur das Jahr (`2008`). |
| `{Person}`, `{Objekt}`, `{Nummer}` | einzeln nutzbar, falls der Autor sie an fester Stelle will; in der Vorgabe stecken sie im Betreff |

Zusätzlich hat der Job ein Feld **„Hinweise für die KI“** (Freitext), z. B. „Personenkürzel: MM = Max Mustermann“, „Objekte: Flurstück 12 = Grundstück …, Wohnhaus, Gartenhaus“, „Kreditkartenabrechnungen immer als `Musterbank - MM Kreditkarte Umsatzabrechnung`“. Damit bleibt das Schema flexibel, ohne dass das Programm jede Regel kennen muss.

**Ablauf je Dokument**
1. ai.TRI baut die Anfrage: Hinweise, Schema, Absenderliste, ausgewählte Beispiele (5.7), Text des Dokuments (höchstens N Seiten, Vorgabe 5) bzw. auf Wunsch die Seiten als Bild.
2. Die KI antwortet in festem Format (strukturierte Ausgabe): `absender` (Kurzform oder neuer Absender mit Langform), `betreff`, `datum` (vollständig / nur Jahr / unbekannt), `ordner` (relativer Pfad unter der Archivwurzel, vorhanden oder neu), `sicherheit` je Feld (hoch/mittel/niedrig), `begruendung` (kurz, in der Sprache der Oberfläche).
3. ai.TRI prüft die Antwort: erlaubte Zeichen (Reparatur mit `RepairName`), Länge (die Anfrage nennt der KI die Höchstlängen aus dem Job, 5.1; hält die Antwort sie nicht ein, wird der Vorschlag mit „zu lang“ markiert und nicht gekürzt), Ordner liegt unter der Archivwurzel und nicht in einem ausgeschlossenen Teilbaum, Absender in der Liste oder ausdrücklich als neu markiert. Was die Prüfung nicht besteht, wird markiert, nie still „repariert“ außer bei unerlaubten Zeichen.
4. **Nichts erfinden:** Die Anweisungen an die KI verlangen, Unbekanntes als unbekannt zu melden. Ein fehlendes Datum ergibt einen Namen ohne Datumsteil und die Markierung „Datum fehlt“.

### 5.6 Absenderliste

- Liste **Langform/Varianten → Kurzform**, z. B. `Finanzamt Musterstadt → FA Musterstadt`, `Landeshauptstadt Musterstadt → LH Musterstadt`, `Musterbank AG → Musterbank`, `Musterversicherung a.G. → Musterversicherung`, `Notar Dr. … Beispiel → Notar Beispiel`.
- **Erstbefüllung aus dem Archiv:** Beim Einrichten liest ai.TRI die Dateinamen unter der Archivwurzel, nimmt den Teil vor dem ersten ` - ` als Absender und zeigt die gefundenen Absender mit Häufigkeit. **Ähnliche Schreibweisen** (z. B. `Notar Beispiel` / `Notar Beispiell`, `Fianzamt Musterdorf` / `Finanzamt Musterdorf`) werden als Gruppe vorgeschlagen; der Autor wählt die gültige Kurzform. Umbenannt wird dabei im Archiv nichts (siehe „Später“).
- Die KI muss eine Kurzform aus der Liste verwenden, wenn der Absender darin vorkommt. Einen **neuen Absender** schlägt sie mit Lang- und Kurzform vor; er wird erst mit der Freigabe des Dokuments in die Liste übernommen.
- Pflege in einem eigenen Fenster (wie die Abkürzungsliste des ArchiveManagers): hinzufügen, ändern, zusammenführen, löschen; Import/Export als Textdatei `Langform=Kurzform`.
- Die Liste gilt je Job; ein Job kann die Liste eines anderen mitbenutzen.

### 5.7 Lernen und Ablage (Schritt 5)

**Wissen aus dem Archiv (ohne Inhalte)**
- ai.TRI liest den Archivbaum ein (Ordnerpfade relativ zur Wurzel, Dateinamen) und zerlegt Namen nach dem Schema in Absender, Betreff, Datum. Ergebnis ist ein lokaler **Beispielbestand** „Absender + Betreff → Ordner“. Er wird beim Einrichten und danach bei jedem Lauf schnell aktualisiert (nur geänderte Ordner, Änderungszeit).
- Mitgeschickt werden **nie alle** Beispiele, sondern je Dokument eine lokale Auswahl (Vorgabe höchstens 30): gleicher Absender zuerst, dann Wortähnlichkeit des erkannten Textes mit Betreff und Ordnernamen, neuere vor älteren. Dazu die Liste der Ordnerpfade unter der Wurzel (gekürzt auf die Teilbäume der Treffer plus die oberste Ebene, wenn der Baum groß ist).
- **Gesendet werden dabei nur Namen und relative Ordnerpfade** des Archivs, keine Inhalte alter Dateien.

**Korrekturen**
- Jede Freigabe in der Vorschlagsliste wird gespeichert (`Jobs\<Name>\Gelernt.json`): KI-Vorschlag, endgültiger Name und Ordner, Absender, Zeitpunkt. Geänderte Vorschläge zählen als **Korrektur** und werden bei der Auswahl bevorzugt („Rechnungen von Schornsteinfeger Muster → `Haus\Schornsteinfeger`, nicht `Haus\Rechnungen`“).
- Korrekturen sind im Fenster „Gelernt“ einsehbar und einzeln löschbar.

**Neue Ordner:** Passt kein Ordner, schlägt die KI einen **neuen Ordner** vor (Name nach dem Stil der Geschwisterordner, z. B. mit Nummernpräfix `04 …`, wenn die Geschwister so heißen). Er wird nur nach Freigabe angelegt.

**Sicherheit:** ai.TRI bewertet jeden Vorschlag mit „sicher“ oder „prüfen“. **Sicher** nur, wenn alle Bedingungen erfüllt sind:
- Absender aus der Absenderliste,
- vollständiges Datum gefunden,
- Zielordner existiert,
- die KI meldet für alle Felder hohe Sicherheit,
- unter den Beispielen gibt es mindestens eines mit gleichem Absender im selben Zielordner,
- keine Namenskollision und keine Prüfung aus 5.5 verletzt.

### 5.8 Vorschlagsliste (5b) und automatisches Ablegen (5a)

```
┌ Belegeingang privat ──────────────────────── [Jetzt abarbeiten] [Job …] ┐
│ ☐ Scan                Vorschlag Name                        Ziel                        │
│ ☑ Scan2026-12-10_0812  Stadtwerke Musterstadt - Abrechnung Strom (SW…) - 261204  Haus\Energie\Strom ✔ │
│ ☑ Scan2026-12-10_0813  Musterversicherung - Leistungsabrechnung MM - 261201  Versicherung\Muster ✔ │
│ ☐ Scan2026-12-10_0814  Neue Versicherung AG - Versicherungsschein - … ★ Versicherung\Neue… ⚠ │
│    ⚠ Neuer Absender · ★ neuer Ordner · Datum: nur Jahr erkannt                              │
├─────────────────────────────────────────────────────────────────────────┤
│ Begründung: „Briefkopf Stadtwerke Musterstadt, Abrechnung Zeitraum …“   [PDF ansehen]   │
│ [Freigeben (2)]  [Neu vorschlagen]  [Im Transfer lassen]  [In den Papierkorb]           │
└──────────────────────────────────────────────────────────────────────────┘
```

- Eine Zeile je Dokument im Transferordner: Scan-Name, vorgeschlagener Name (direkt bearbeitbar), Ziel (bearbeitbar mit Ordnerauswahl unter der Archivwurzel und Schnellsuche), Zustand **✔ sicher / ⚠ prüfen**, Markierungen (neuer Absender, neuer Ordner, Datum fehlt/unvollständig, Kollision, Name gekürzt), Begründung der KI.
- **PDF ansehen** öffnet die Datei im eingestellten Betrachter (Hauptkonzept 5.5). Eine eingebaute PDF-Vorschau gehört zu „Später“ im Hauptkonzept; kommt sie, erscheint sie hier.
- **Neu vorschlagen** fragt die KI für die markierten Zeilen erneut, auf Wunsch mit einem Hinweis des Autors („ist eine Mahnung, kein Bescheid“).
- **Freigeben** führt die markierten Zeilen aus: ggf. neuen Ordner anlegen, neuen Absender übernehmen, umbenennen + verschieben über die Warteschlange; als **eine** Aktion rückgängig machbar. Vorbelegt markiert sind die sicheren Zeilen.
- Ganz mit Tastatur bedienbar (Hauptkonzept 5.3); Befehle in der Befehlspalette.
- Der Belegeingang ist ein eigenes Fenster bzw. ein Tab, erreichbar über Befehlspalette und Menü. Ob er später ein eigener Bereich (5.2a) wird, entscheidet der Autor, wenn „Prüfen“ und „Sichern“ dazukommen.

**Automatisches Ablegen (5a, je Job einschaltbar):** Sichere Vorschläge legt der Lauf ohne Rückfrage ab (gleicher Weg wie Freigeben, gleicher Rückgängig-Eintrag je Lauf). Alles mit ⚠ bleibt in der Vorschlagsliste. **Neue Ordner werden nie automatisch angelegt.** Das Protokoll und die Meldung am Infobereich-Symbol nennen, was abgelegt wurde.

> **Vorautorisierung, kein Widerspruch zu den Grundregeln (Entscheidung des Autors 2026-12-10):** Wer den automatischen Modus oder einen Zeitplan in einem Job einschaltet, **genehmigt damit im Voraus** die KI-Änderungen und das Senden dieses Jobs. Das Einschalten ist die Bestätigung im Sinne von 5.7a (Regeln 2 und 7) und des Anti-Ziels „KI ändert Dateien ohne bestätigten Vorschlag“. Damit die Vorautorisierung bewusst erteilt wird: Vorgabe aus; beim Einschalten zeigt das Job-Fenster, was gesendet und was ohne Rückfrage geändert wird (5.9), und verlangt eine ausdrückliche Bestätigung; nur „sichere“ Vorschläge werden automatisch abgelegt; alles ist rückgängig machbar und im Protokoll nachvollziehbar; Ausschalten jederzeit.

### 5.9 Datenschutz und Kosten

- **Was gesendet wird**, zeigt das Job-Fenster dauerhaft und die Nachfrage vor dem ersten Lauf: „An *Anbieter* gehen: Text der gescannten Dokumente (höchstens N Seiten) bzw. Seitenbilder, die Absenderliste, Ihre Hinweise für die KI, Namen und Ordnerpfade aus dem Archiv (relativ zur Wurzel). Darunter können Arztbriefe, Gehalts- und Steuerunterlagen sein.“
- Der Anbieter ist je Job wählbar (KI-Grundlage). Mit einem **lokalen Modell** (als „lokal“ eingerichtet und mit einer Adresse im eigenen Rechner bzw. Netz) bleiben die Daten im eigenen Rechner bzw. Netz; das Job-Fenster sagt das dann so. Eine Zustimmung gilt nur für das Ziel des Anbieters (Art und Adresse), für das sie gegeben wurde.
- Vollständige Pfade der Archivwurzel (Laufwerk, Benutzerordner) gehen nicht mit, nur Pfade relativ zur Wurzel.
- **Kosten:** Verbrauch je Lauf im Protokoll und in der Verbrauchsanzeige der KI-Grundlage. Ist das Monatslimit erreicht, stoppt der Lauf vor Schritt 4; die Dateien bleiben texterkannt im Transferordner, die Meldung am Infobereich-Symbol sagt es.
- Ohne KI (kein Schlüssel, kein Netz, Limit): Schritte 2 und 3 laufen weiter, die Dateien warten im Transferordner; in der Vorschlagsliste lassen sie sich von Hand benennen und ablegen (mit Ordnerauswahl und der Absenderliste als Hilfe).

## 6. Prüfung und Tests

- **Kern (xUnit):** Eingangsprüfung mit Test-PDFs (gültig, beschädigt, kennwortgeschützt, mit JavaScript, eingebettete Datei, noch im Schreiben, Duplikat); Ordnerwege und Kollisionen (`(2)`, inhaltsgleich); Zerlegen von Namen nach Schema; Absender-Erstbefüllung und Ähnlichkeitsgruppen; Beispielauswahl (gleicher Absender zuerst, Höchstzahl); Prüfung der KI-Antwort (Zeichen, Länge, Pfad außerhalb der Wurzel, ausgeschlossene Teilbäume, unbekannter Absender ohne Neu-Markierung, fehlendes Datum); Sicherheitsbewertung (jede Bedingung einzeln); Laufsperre; Protokoll.
- **Texterkennung:** Test-PDFs mit bekanntem Text (gerade, gedreht 90/180°, leicht schräg, mit vorhandener Textebene) – erkannter Text enthält die erwarteten Wörter, Seitenzahl und Seitengröße unverändert, Bilddaten der Seiten unverändert (Vergleich der eingebetteten Bildströme).
- **KI mit nachgebautem Anbieter** (feste Antworten): Vorschlagsliste, Freigabe, Rückgängig, automatisches Ablegen nur bei „sicher“, nie neuer Ordner automatisch, Limit greift, ohne Anbieter läuft Schritt 2–3 weiter.
- **Lauf ohne Fenster:** `--job` mit Testordnern, Ergebnis im Protokoll, Rückgabewert; Übergabe an einen laufenden Infobereich-Prozess; Laufsperre über Prozesse hinweg; Nachholen verpasster Termine (mit nachgestellter Uhr); ohne Vorautorisierung endet der Lauf vor Schritt 4.
- **Echter Anbieter und echte Scans** prüft der Autor anhand einer Prüfliste, die der Umsetzer schreibt (darunter: zehn eigene Scans, Vergleich der Namen mit der eigenen Benennung).

## 7. Dem Umsetzer überlassen

- PDF-Bibliotheken für Darstellen, Prüfen und Zusammensetzen der Textebene (freizügige Lizenz, Windows und Mac), und ob Tesseract per Kommandozeile oder über eine .NET-Anbindung aufgerufen wird.
- Wie Tesseract ohne Installation bereitgestellt wird (z. B. Dateien aus dem Windows-Paket von UB Mannheim entnehmen und als geprüftes zip ablegen, oder selbst bauen), solange es von `get-tools` geladen, per Prüfsumme geprüft und nicht ins Repository aufgenommen wird; Lizenztexte in die Lizenzdatei des Release.
- Format der Anfrage an die KI (Anweisungstext, Schema der strukturierten Antwort), Standardmodell, Zahl der Dokumente je Anfrage.
- Ähnlichkeitsmaß für die Beispielauswahl und für die Absendergruppen.
- Ob Hauptfenster und Infobereich ein Prozess sind (Fenster schließen = in den Infobereich) oder zwei; Darstellung der Meldung am Infobereich-Symbol.
- Aufteilung in Dateien und Klassen innerhalb der drei Schichten; das allgemeine Job-Modell so, dass „Sichern“ es später übernimmt.

## 8. Später

- **Stapel-PDFs zerlegen:** eine PDF mit mehreren Dokumenten an Trennblättern, Leerseiten oder anhand der KI-Erkennung „neuer Brief beginnt“ teilen, mit Vorschau der Schnitte.
- **Einheitliche Namen im Bestand:** das vorhandene Archiv mit der Absenderliste und dem Schema angleichen (Vorschlagsliste alt → neu, rückgängig machbar) – Idee „Benennungs-Konsistenz“.
- Weitere Eingänge: Postfach (Anhänge), Cloud-Ordner.
- Suche nach Bedeutung über den Inhaltsindex (Hauptkonzept 5.7a „Später“), Embeddings für die Beispielauswahl.
- Eingebaute PDF-Vorschau in der Vorschlagsliste (mit der PDF-Vorschau des Hauptkonzepts).
- Erinnerungen aus Dokumenten (Fristen, Fälligkeiten).

## 9. Entscheidungen und Festlegungen

### Entscheidungen des Autors

- Belegeingang als Stand 3 in ai.TRI (Weg C), Texterkennung mit Tesseract (2026-12-10).
- Eine PDF = ein Dokument; Stapel-PDFs später.
- Neue Ordner nur als Vorschlag.
- Namenslänge: Vorgabe 90 Zeichen, je Job anpassbar.
- Alle beim Einrichten abgefragten Einstellungen sind auch später änderbar – Grundsatz für alle Jobs in ai.TRI, bereits ins Hauptkonzept (5.6) übernommen.
- Automatischer Modus und Zeitplan sind eine **Vorautorisierung** durch den Nutzer und damit im Einklang mit den KI-Grundregeln (5.8).

### Ins Hauptkonzept übernommen (2026-12-10)

Stände-Liste (Belegeingang = Stand 3, bisherige 3–6 → 4–7); in 5.7a bei Regeln 2 und 7 der Grundsatz der Vorautorisierung durch einen vom Nutzer eingeschalteten Job; in 2 (Anti-Ziele) die Ausnahme für den Autostart-Eintrag des Infobereichs; Job-Modell und Infobereich ab Stand 3 statt mit „Sichern“; die Anforderungen an Stand 2 (Abschnitt 3).

### Festlegungen des Konzeptautors (zur Prüfung)

- Originale 30 Tage aufheben; Unterordner `Transfer`, `Fehler`, `Originale` im Eingang als Vorgabe.
- An die KI geht als Vorgabe der erkannte Text (höchstens 5 Seiten), nicht die PDF; Seitenbilder nur auf Wunsch.
- Grenzen der Eingangsprüfung (100 MB, 200 Seiten, 10 s Wartezeit).
- Hintergrundbetrieb über ai.TRI im Infobereich mit Autostart und Nachholen, wie für die Sicherung entschieden (nicht über die Windows-Aufgabenplanung).
- Datum = Briefdatum; nur Jahr, wenn nur das Jahr erkennbar ist.
- Bedingungen für „sicher“ (5.7).
- Absenderliste je Job, Erstbefüllung aus dem Teil vor dem ersten ` - `.
- Vorgabe 255 Zeichen je Zielpfad (je Job änderbar); zu lange KI-Vorschläge werden markiert, nicht gekürzt. Aus „Prüfen“ (neu Stand 6) wird nur `RepairName` vorgezogen.
- PDFs mit reinem Rechteschutz werden angenommen und ohne Rechteschutz gespeichert.
- Netzlaufwerke ohne Papierkorb: nie endgültig löschen ohne Rückfrage; Zeitplan-Lauf über UNC-Pfade; Cloud-Platzhalter nicht für Vergleiche herunterladen.
- Der Plan entsteht erst nach dem Plan für Stand 2, und Stand 2 muss die Anforderungen aus Abschnitt 3 erfüllen.
