# Konzept: Sicherung über die Oberfläche, mit Cloud-Zielen (Stufe 2)

Stand: 2026-12-09 · Status: **Entwurf zur Freigabe**
Grundlage: `docs/superpowers/specs/2026-12-08-sicherung-und-synchronisation-design.md` (Anforderungskatalog, im Folgenden „Katalog“, Kennungen AN-xx). Dieses Konzept ändert den Katalog an den in Abschnitt 9 genannten Stellen.
Ergänzung 2026-12-09: Vergleichsansicht Quelle ↔ Ziel (Ziel 11, Abschnitt 5.7).

## 1. Absicht und Anlass

Stufe 1 (Version 1.7.0) hat den Sicherungskern gebracht: Aufträge (Jobs) mit Quellen und Zielen, normales Format (`aktuell` / `versionen` / `_archivemanager`), Zeitreise-Index, Protokoll, Kommandozeile `--cli job`. Bedienbar ist das nur ohne Oberfläche: Aufträge stehen als von Hand geschriebene Datei `%APPDATA%\CSS ArchiveManager\jobs.json`, gestartet wird per Kommandozeile, und das Programm (WinExe) gibt dort nichts aus. Der Autor hat im Programmordner deshalb „keine Version gefunden, die die Funktion enthält“.

Wunsch des Autors: **Alle Funktionen sollen über die Oberfläche nutzbar sein.** Daraus folgt eine neue Arbeitsregel für alle weiteren Stufen: **Jede Funktion wird zusammen mit ihrer Oberfläche geliefert** – nicht erst Kern, später Fenster.

Die erste Sicherung, die der Autor über die Oberfläche einrichten will, geht auf **Dropbox, OneDrive, Netzlaufwerke, lokale Laufwerke und Google Drive**. Deshalb gehören Cloud-Ziele mit Einrichtungsassistent schon in diese Stufe.

**Synchronhalten** (zentrale Quelle → beliebig viele dezentrale Kopien): Eine Sicherung mit Zeitreise erfüllt das nicht, weil das Ziel keine genaue Kopie ist (`aktuell\<Quelle>`, `versionen`, `_archivemanager`) und Gelöschtes aufhebt. Deshalb bekommt jedes Ziel eine **Ablageart**: **mit Zeitreise** (wie bisher) oder **Spiegel** (genaue Kopie). Spiegel sind **reine Lesekopien** – laut Autor ändert am Ziel niemand Dateien.

Verschlüsselung: **für jetzt unverschlüsselt** (normales Format, mit Hinweis bei Cloud-Zielen). **Als nächster Schritt** soll man in jedem Auftrag **je Ziel** wählen können, ob es verschlüsselt wird. Diese Stufe bereitet das im Datenmodell vor, zeigt es aber noch nicht an.

## 2. Ziele, Nicht-Ziele, Anti-Ziele

**Ziele dieser Stufe**
1. Bereich **„Sichern“** im Hauptfenster mit Auftragsliste, Zustand je Ziel, Starten, Probelauf, Abgleichlauf, Fortschritt, Abbrechen und Verlauf/Protokollen (Teil von AN-90).
2. **Auftragsfenster**: Aufträge anlegen, bearbeiten, löschen – Name, Quellen, Ziele, Ausschlüsse, Optionen.
3. **Ziel hinzufügen** für fünf Zielarten: lokales Laufwerk/Ordner, Netzlaufwerk, Dropbox, OneDrive (privat und geschäftlich), Google Drive. Cloud-Ziele über einen Assistenten mit Anmeldung im Browser (Teil von AN-91).
4. Der Sicherungskern erreicht **jedes Ziel über rclone** (Entscheidung, Abschnitt 4) – damit funktionieren Läufe, Probelauf, Abgleichlauf, Fortsetzen und Zielbindung (`job.txt`) auch auf Cloud-Zielen.
5. **Zugangsdaten geschützt**: Die Cloud-Anmeldungen (rclone-Tokens) liegen nie im Klartext auf der Platte (AN-63, jetzt fällig, weil erstmals Tokens entstehen).
6. **Abgelaufene oder entzogene Anmeldung** ist ein eigener, klar benannter Fehler mit Knopf „Neu anmelden“.
7. **Hinweis bei Cloud-Zielen**: „Der Anbieter kann die Dateien lesen.“ (AN-64)
8. Datenmodell: **Ablageart je Ziel** (statt Format je Auftrag) und **feste Quellnamen** je Quelle (siehe 5.4).
9. **Ablageart „Spiegel“** (5.2a): Das Ziel ist eine genaue Lesekopie der Quellen, ohne Versionen.
10. `--cli job` funktioniert weiter, auch mit Cloud-Zielen und Spiegeln.
11. **Vergleichsansicht** (5.7): Quelle und Ziel nebeneinander in zwei Panels, mit den Unterschieden je Datei und Ordner und mit „Kopie holen“ für einzelne Dateien vom Ziel.

**Nicht-Ziele dieser Stufe** (kommen später, jeweils mit ihrer Oberfläche)
- Verschlüsselung (nächste Stufe: je Ziel wählbar, Sicherungsformat restic, Notfallblatt).
- Zeitplan, Infobereich, Nachholen, Erkennen von Wechsellaufwerken bei geändertem Buchstaben (AN-04, AN-30 ff.). Bis dahin werden auch Spiegel nur auf Knopfdruck (oder per `--cli job`) aktualisiert.
- Synchronisation in beide Richtungen (Katalog §8) und Schutz von Änderungen, die jemand am Spiegel macht.
- Wiederherstellen mit Zeitleiste (AN-70: ältere Fassungen, Zurückschreiben an den Originalort; die Vergleichsansicht 5.7 holt nur den aktuellen Stand in einen eigenen Ordner), Ersatzziele (AN-50 ff.), Massenänderungsschutz (AN-60), regelmäßige Prüfung (AN-61), E-Mail (AN-83), Audit-Vorprüfung (AN-07), Bandbreite (AN-37).
- SharePoint-Bibliotheken, S3/B2/Hetzner (WORM), „Erweitert: rclone-Remote“.
- **Keine ausgegrauten Knöpfe oder Platzhalter** für Funktionen, die es noch nicht gibt.

**Anti-Ziele** – gescheitert, auch wenn es technisch läuft, wenn …
- ein Lauf **still** fehlschlägt: Das Ergebnis jedes Laufs muss in der Auftragsliste sichtbar sein, Fehler rot;
- Cloud-Anmeldungen im Klartext auf der Platte liegen;
- der Nutzer rclone kennen, ein Konsolenfenster sehen oder rclone-Fragen beantworten muss;
- ein Auftrag die Sicherung eines anderen Auftrags überschreibt (Zielbindung `job.txt` gilt auch in der Cloud);
- das Löschen eines Auftrags Daten am Ziel löscht;
- das Schließen des Fensters einen Lauf unbemerkt abbricht oder einen kaputten Stand hinterlässt;
- die Oberfläche während eines Laufs oder einer Cloud-Anmeldung einfriert;
- das Ändern eines Auftrags (Quellen umsortieren, umbenennen) dazu führt, dass am Ziel Ordner neu angelegt und alles erneut übertragen wird;
- ein Spiegel unbemerkt für eine Sicherung gehalten wird: Was in der Quelle gelöscht oder beschädigt wird (auch durch Verschlüsselungstrojaner), ist nach dem nächsten Lauf auch im Spiegel so.

## 3. Ausgangslage im Code (Version 1.7.0)

- **Modell** (`src/BackupJob.cs`): `BackupJob` (Id, Name, `List<string> Sources`, `List<BackupTarget> Targets`, `Format`, `Direction`, `Excludes`, `ExcludeJunk`, `DownloadOnline`, `Hash`, `Active`), `BackupTarget` (Id, Name, Path). `JobStore` liest/schreibt `<DataDir>\jobs.json` (System.Text.Json, Felder, Enums als Text). `BackupPaths.DataDir` = `%APPDATA%\CSS ArchiveManager`, `BackupPaths.Rclone` = `tools\rclone.exe` neben der exe.
- **Lauf** (`src/BackupRun.cs`): `BackupRunner.Run(job, target, RunOptions, Progress) → RunReport`. Regulärer Lauf (Vergleich mit lokalem Stand, `rclone copy/move --files-from-raw`) und Abgleichlauf (`rclone sync --backup-dir` je Quelle). Lokaler Zustand je Auftrag und Ziel unter `<DataDir>\stand\<jobId>\<zielId>\` (`letzter.tsv.gz`, `offen.tsv`, `abgleich.txt`, `lauf.lock`).
- **Zugriff aufs Ziel heute direkt über das Dateisystem**: `Native.CanWriteDir`, `Native.GetInfo/Exists/List`, `File.*`, `WriteAtomic`, `ListFiles`, `TargetStands`, `CheckOwner`, `NextStamp`, `SameContent` (byteweiser Vergleich einer Zieldatei mit der Quelle), `Finish`, `BackupLog.WriteTarget`. Das geht nur bei lokalen und UNC-Pfaden.
- **rclone** (`src/Rclone.cs`): eigener Prozess je Aufruf, eigene Konfigurationsdatei `<DataDir>\rclone.conf`, JSON-Log, `--local-encoding None` (der Kommentar dort sagt bereits: Cloud-Ziele brauchen ihre eigene Kodierung).
- **Quellnamen am Ziel** werden bei jedem Lauf aus der Reihenfolge der Quellen neu gebildet (`SourceScan.SourceName`, Kollisionen eindeutig gemacht) – sie sind nicht gespeichert.
- **Protokolle** lokal unter `<DataDir>\protokolle\<jobId>\<Stempel>.txt` (je Auftrag, nicht je Ziel) und als Kopie am Ziel.
- **Hauptfenster** (`src/MainForm.cs`, ~2.700 Zeilen): `CaptionForm` mit eigener Titelleiste (⚙, ⓘ), Bereiche ①②③ als `SectionPanel`, Ergebnisliste, Statuszeile mit Fortschrittsbalken und „Abbrechen“; lange Vorgänge laufen in einem eigenen Thread mit `Progress` (Text, Zähler, `Cancel`).
- **Offene Punkte aus Stufe 1**, die diese Stufe berühren: gleichzeitiger Erststart zweier Aufträge auf leerem Ziel (Wettlauf um `job.txt`); Quellnamen im Auftrag speichern.

## 4. Ansätze und Entscheidung

Frage: Wie erreicht der Sicherungskern Cloud-Ziele, deren Ablage er heute direkt als Ordner anspricht?

| Weg | Beschreibung | Für | Gegen |
|---|---|---|---|
| **1 – Alle Ziele über rclone** | Jeder Zugriff aufs Ziel – auch lokal und Netz – geht über rclone (lokale Pfade über rclones lokales Backend). | Ein einziger Weg für alle fünf Zielarten; die vorhandenen Tests mit lokalen Ordnern prüfen denselben Code wie Cloud-Läufe. | Umbau des geprüften Ordner-Codes; lokale Läufe minimal langsamer (einige rclone-Aufrufe mehr je Lauf, nicht je Datei). |
| 2 – Zwei Wege | Lokal/Netz wie heute, Cloud über einen zweiten Zugriffsweg. | Weniger Umbau. | Zwei Wege, die gleich arbeiten müssen und auseinanderlaufen; Fehler im Cloud-Weg zeigen sich erst bei echten Cloud-Läufen. |
| 3 – rclone als Dauerdienst (`rcd`) | Ein ständig laufender rclone-Prozess, gesteuert über seine Schnittstelle. | Später nützlich bei parallelen Läufen aus dem Infobereich (Token-Erneuerung in einem Prozess). | Jetzt mehr Aufwand ohne spürbaren Nutzen; auf Weg 1 später nachrüstbar. |

**Entschieden (Autor, 2026-12-09): Weg 1.**

## 5. Festlegungen

### 5.1 Zielzugriff über rclone
- Eine **Zielzugriffs-Schicht** kapselt alles, was der Lauf am Ziel tut: Erreichbarkeit prüfen, Einträge auflisten (mit Größe, Änderungszeit, ggf. Prüfsumme), kleine Dateien lesen, kleine Dateien **atomar** schreiben (hochladen unter temporärem Namen, dann umbenennen), Existenz von Ordnern/Dateien, Verschieben/Kopieren/Synchronisieren mit Dateilisten. `BackupRunner` und `BackupLog.WriteTarget` benutzen nur noch diese Schicht; kein `File.*`/`Native.*` mehr auf Zielpfade.
- Zieladresse: lokaler Pfad, UNC-Pfad oder `remote:pfad` (rclone-Remote). Lokal/UNC laufen ebenfalls über rclone.
- **Was für lokale und UNC-Ziele erhalten bleiben muss** (heute über `Native.*` gelöst, künftig über rclone): Pfade über 260 Zeichen; Namen mit Leerzeichen oder Punkt am Ende und mit Vollbreite-Zeichen (Grund für `--local-encoding None`); atomares Schreiben der Verwaltungsdateien; Zeittoleranz 2 s; exakter Inhaltsvergleich. Dafür bekommt die neue Schicht eigene Regressionstests; die Tests aus Stufe 1 allein reichen nicht.
- **Keine rclone-Aufrufe je Datei.** Wo der Code heute je Datei prüft (z. B. `MoveToVersions`, `Matches` nach dem Kopieren, Vergleich in `aktuell` im Abgleichlauf), werden die Angaben gebündelt geholt (eine Auflistung je betroffenem Teilbaum bzw. je Dateiliste). Ein rclone-Aufruf auf ein Cloud-Ziel kostet Sekunden.
- **Inhaltsvergleich** (`SameContent`, heute byteweise mit der Zieldatei): auf Cloud-Zielen ohne Herunterladen, über Prüfsummen des Anbieters (rclone `lsjson --hash`) gegen dieselbe Prüfsummenart der Quelldatei (rclone `hashsum <art>`). Gibt es keine gemeinsame Prüfsummenart, gilt „verschieden“ (sicher: die Fassung wird versioniert statt verworfen). Bei lokalen und UNC-Zielen bleibt der Vergleich exakt (volle Prüfsumme beider Seiten oder byteweise).
- **Groß-/Kleinschreibung und Doppelte am Ziel**: Die Quelle ist ein Windows-Ordner und hat keine Namen, die sich nur in der Schreibweise unterscheiden; Dropbox und OneDrive unterscheiden wie Windows nicht. Google Drive erlaubt doppelte Namen – sie entstehen nur durch Eingriffe von Hand am Ziel. Findet ein Lauf Doppelte, ist das eine **Warnung** mit Dateinamen im Protokoll; der Lauf geht weiter.
- **Probelauf schreibt nichts ans Ziel** – keine `job.txt`, keine Ordner, keine Stände (wie schon in Stufe 1). Ein noch ungebundenes Ziel gilt im Probelauf als frei.
- **Kodierung von Dateinamen**: `--local-encoding None` bleibt für lokale Quellen und Ziele; Cloud-Ziele behalten die Standardkodierung ihres rclone-Backends (Zeichen, die der Anbieter verbietet, werden von rclone umkodiert und beim Zurückholen zurückgewandelt).
- Änderungszeiten: Die vorhandene Toleranz (2 s) gilt weiter.
- **Nur ein Lauf gleichzeitig je Windows-Benutzer** – über Oberfläche und `--cli job` hinweg (eine Sperre, die beide Prozesse sehen, z. B. ein benannter Mutex). Die Oberfläche reiht weitere Läufe in eine Warteschlange; `--cli job` endet mit „Lauf läuft bereits“. Das löst den Wettlauf zweier Erstläufe um `job.txt` und vermeidet, dass zwei rclone-Prozesse gleichzeitig Anmeldungen desselben Kontos erneuern (Hinweis in AN-63). Parallele Läufe kommen frühestens mit dem Infobereich.

### 5.1a Fehlerarten
- Wiederholungen bei Drosselung (z. B. Google 403/429, Dropbox „too_many_requests“) und vorübergehenden Serverfehlern übernimmt rclone selbst (eingebaute Wartezeiten und Wiederholungen bleiben aktiv). Wiederholen eines ganzen Laufs mit Wartezeit (AN-40) kommt später.
- Was danach noch scheitert, bleibt wie in Stufe 1 eingeteilt: Fehler einzelner Dateien = **Warnung** (Lauf geht weiter), Fehler ohne Dateibezug = **Lauf gescheitert**.
- Eigene, klar benannte Fehler mit eigenem Text, eigenem Zustand in der Liste und eigenem Rückgabewert bei `--cli job`: **Anmeldung abgelaufen/entzogen**, **Speicher beim Anbieter voll**, **vom Unternehmen gesperrt**, **Ziel nicht erreichbar**.
- Warnungen erscheinen in der Liste als ⚠, Fehler als ✖.

### 5.2 Zielarten und Einrichtung
**Ziel hinzufügen** öffnet einen Assistenten: Art wählen → Ort wählen → Ablageart wählen (mit Zeitreise / Spiegel, 5.2a) → Verbindungstest → Name.

| Art | Ort wählen | Besonderheiten |
|---|---|---|
| Lokales Laufwerk / Ordner | Ordnerauswahl | – |
| Netzlaufwerk | Ordnerauswahl oder UNC-Pfad eintippen | Ein Laufwerksbuchstabe, der ein Netzlaufwerk ist (z. B. `Z:`), wird automatisch in den UNC-Pfad umgeschrieben (der Buchstabe ist nicht immer verbunden). |
| Dropbox | Anmeldung im Browser, dann Ordner beim Anbieter wählen | – |
| OneDrive | Anmeldung im Browser, dann ggf. Wahl privat/geschäftlich bzw. Laufwerk, dann Ordner | Bei Firmenkonten kann die IT fremde Programme sperren → verständliche Meldung statt rclone-Fehlertext. |
| Google Drive | Anmeldung im Browser, dann Ordner | Eigene Client-ID dringend empfohlen (siehe unten). |

- **Anmeldung**: über rclones Einrichtung im nicht-interaktiven Modus (`rclone config create <name> <typ> --non-interactive`; rclone liefert jede Frage als JSON, das Programm beantwortet sie selbst oder zeigt sie in einem eigenen Fenster und gibt die Antwort mit `--continue --state … --result …` zurück). Die Browser-Anmeldung startet rclone selbst; das Programm zeigt währenddessen „Bitte im Browser anmelden …“ mit „Abbrechen“. Kein Konsolenfenster.
- **Ordner beim Anbieter wählen**: einfacher Ordnerbaum über rclone (nur Ordner), mit „Neuer Ordner“.
- **Ein Konto = ein rclone-Remote.** Weitere Ziele beim selben Konto verwenden das vorhandene Remote („Mit vorhandenem Konto verbinden“). Remote-Namen erzeugt das Programm; sie erscheinen nicht in Pfaden oder Protokollen, die geteilt werden.
- **Verbindungstest**: Zielordner anlegen, falls er fehlt; eine temporäre Testdatei schreiben, lesen und wieder löschen. Keine `job.txt` – die Bindung an den Auftrag entsteht erst beim ersten echten Lauf. Erst nach bestandenem Test lässt sich das Ziel speichern.
- **Anmelde-Kennungen (Client-IDs)**: Dropbox und OneDrive nutzen standardmäßig die eingebauten von rclone. Unter „Erweitert“ lässt sich für alle drei Anbieter eine eigene Client-ID eintragen (für Google mit Anleitung empfohlen, siehe unten).
- **Verbundene Konten**: Entfernt man ein Ziel oder löscht einen Auftrag, bleibt die Anmeldung erhalten und lässt sich für neue Ziele wiederverwenden. Eine Liste „Verbundene Konten“ zeigt jedes Konto mit den Zielen, die es nutzen, und bietet **„Abmelden“** für Konten ohne Ziel (löscht die gespeicherte Anmeldung; Hinweis, dass man den Zugriff zusätzlich beim Anbieter entziehen kann).
- **Anmeldedaten verloren** (Datenordner zurückgesetzt, Kennwort nicht entschlüsselbar): Alle Cloud-Ziele zeigen „Anmeldung fehlt“ mit „Neu anmelden“; Aufträge, Ziele und Sicherungen bleiben unberührt.
- **Google Drive – eigene Client-ID**: Der Assistent bietet eine Schritt-für-Schritt-Anleitung (Google-Cloud-Projekt, Drive-API aktivieren, Zustimmungsbildschirm „Extern“, **Status „In Produktion“** – im Status „Testen“ laufen Anmeldungen nach 7 Tagen still ab –, Client-ID vom Typ Desktop) mit Feldern für Client-ID und -Geheimnis. Weiter mit der gemeinsamen Client-ID von rclone ist möglich, mit Hinweis auf Drosselung.
- **Hinweis Vertraulichkeit** (AN-64) im letzten Schritt des Assistenten und im Auftragsfenster neben jedem Cloud-Ziel: „Der Anbieter kann die Dateien lesen.“
- **Abgelaufene oder entzogene Anmeldung**: rclone-Fehler, die auf ungültige/abgelaufene Tokens hindeuten, werden als eigener Fehler erkannt („Anmeldung bei Dropbox abgelaufen“), stehen im Protokoll und in der Auftragsliste, mit Knopf **„Neu anmelden“** (erneute Browser-Anmeldung für dasselbe Remote; Ziele und Stände bleiben).

### 5.2a Ablageart „Spiegel“
Zweck: eine zentrale Quelle als **genaue Lesekopie** an beliebig viele Orte verteilen (z. B. Projektteams, dezentrale IR-Umgebungen). Am Spiegel ändert niemand Dateien.

- **Aufbau am Ziel**: Jede Quelle liegt als Ordner mit ihrem festen Namen (5.4) direkt im Zielordner – so, als hätte man den Quellordner dorthin kopiert: `<Ziel>\<Quellname>\…`. Kein `aktuell`, kein `versionen`, keine Stände am Ziel. Grund für den Quellordner als Ebene: Kommt später eine zweite Quelle dazu, muss am Ziel nichts umgeräumt werden.
- **Eine einzige Verwaltungsdatei** im Zielordner: `_ArchiveManager-Spiegel.txt` (Name fest, sprachunabhängig). Sie enthält die Bindung an den Auftrag (wie `job.txt`, gleiche Regeln: nie überschreiben, fremder Auftrag → Lauf scheitert), den Stempel des letzten Laufs (damit der Lauf erkennt, ob das Ziel zum lokalen Stand passt) und für Leser einen kurzen Text (Deutsch und Englisch): „Automatisch erstellte Kopie von …, Stand …. Nur lesen – Änderungen hier werden beim nächsten Abgleich überschrieben.“
- **Regulärer Lauf**: wie bei Zeitreise gegen den lokalen Stand verglichen; neue und geänderte Dateien werden übertragen, in der Quelle gelöschte **am Ziel gelöscht** (nicht versioniert). Das Ziel wird dabei nicht vollständig aufgelistet.
- **Abgleichlauf**: `rclone sync` je Quelle ohne Versionsordner. Abweichungen am Ziel (dort geänderte, gelöschte oder hinzugefügte Dateien) werden ohne Rückfrage auf den Stand der Quelle gebracht und im Protokoll als „am Ziel korrigiert“ aufgeführt.
- Ausgeschlossene und übersprungene Dateien (Nur-online-Platzhalter) werden am Ziel nicht gelöscht – gleiche Regel wie bei Zeitreise (AN-06).
- Protokolle nur lokal (keine Kopie am Ziel, damit der Spiegel sauber bleibt).
- **Warnhinweise**: Beim Wählen von „Spiegel“ im Assistenten: „Ein Spiegel ist keine Sicherung: Was in der Quelle gelöscht oder beschädigt wird, ist nach dem nächsten Lauf auch im Spiegel so.“ Im Auftragsfenster ein dauerhafter Hinweis, wenn ein Auftrag **kein** Ziel mit Zeitreise hat.
- Tipp im Assistenten bei Cloud-Spiegeln: Den Zielordner beim Anbieter nur mit **Leserechten** teilen – das Programm kann das Lesen-nur nicht erzwingen.
- Die Ablageart eines gespeicherten Ziels lässt sich nicht ändern (wie der Ort, 5.5): Ein Spiegel ist ein neues Ziel.

### 5.3 Schutz der Zugangsdaten
- `<DataDir>\rclone.conf` wird mit einem **Konfigurationskennwort verschlüsselt**, sobald es das erste Cloud-Remote enthält. Das Kennwort erzeugt das Programm zufällig und speichert es per **DPAPI** (wie heute `KISchluessel`) im Datenordner. Der Nutzer sieht und braucht es nicht.
- Übergabe an jeden rclone-Prozess nur per Umgebungsvariable (`RCLONE_CONFIG_PASS`), nie als Argument; `--ask-password=false`, damit rclone nie auf eine Eingabe wartet.
- DPAPI gilt für den angemeldeten Windows-Benutzer. Läuft `--cli job` unter einem anderen Benutzer, kann es das Kennwort nicht lesen: klarer Fehler „Anmeldung fehlt“ mit eigenem Rückgabewert; lokale und Netz-Ziele funktionieren dort weiter.
- Grenze (bewusst): Schadsoftware, die unter dem Konto des Nutzers läuft, kann DPAPI ebenfalls entschlüsseln. Der Schutz wirkt gegen das Kopieren der Dateien auf einen anderen Rechner und gegen versehentliches Weitergeben. Schutz der Sicherungen vor Schadsoftware ist AN-65 (spätere Stufe).

### 5.4 Datenmodell
- `BackupTarget` erhält: **Art** (Lokal, Netz, Dropbox, OneDrive, GoogleDrive), **Remote** (Name des rclone-Remotes; leer bei lokal/Netz), **Pfad** (Ordner beim Anbieter bzw. lokaler/UNC-Pfad) und **Ablageart** je Ziel: „mit Zeitreise“ (bisheriges normales Format) oder „Spiegel“; „verschlüsselt“ kommt in der nächsten Stufe als dritte Ablageart dazu. `BackupJob.Format` wird beim Lesen auf die Ziele übertragen (alte Ziele = mit Zeitreise).
- **Quellen mit festem Namen**: Jede Quelle speichert ihren Ordnernamen am Ziel. Er wird beim Hinzufügen der Quelle einmal vergeben (Regel wie heute `SourceName`) und ändert sich danach nicht, auch nicht durch Umsortieren oder Entfernen anderer Quellen. Ältere `jobs.json` (Quellen als Textliste) werden beim Lesen umgewandelt, wobei die Namen genau so vergeben werden wie bisher zur Laufzeit – vorhandene Ziele passen danach weiter.
- **Zustand je Ziel für die Liste**: Am Ende jedes Laufs (auch über `--cli job`) wird je Auftrag und Ziel eine kleine Übersicht geschrieben (Zeit, Art des Laufs, Ergebnis, Zähler, Pfad des Protokolls), damit die Auftragsliste und der Verlauf ohne Durchsuchen aller Protokolltexte auskommen.
- Ältere `jobs.json` aus Stufe 1 bleiben lesbar. Die Art eines alten Ziels ergibt sich aus dem Pfad (UNC-Pfad oder Buchstabe eines Netzlaufwerks → Netz, sonst Lokal). Pfad und Kennung des Ziels bleiben dabei **unverändert**, damit der lokale Stand gültig bleibt; das Umschreiben eines Netzlaufwerk-Buchstabens in den UNC-Pfad gilt nur für neu hinzugefügte Ziele.

### 5.5 Oberfläche

**Umschaltung** oben im Hauptfenster, unter der Titelleiste: `[ Prüfen | Sichern ]`. „Prüfen“ zeigt das bisherige Programm unverändert. „Sichern“ zeigt den neuen Bereich. Die Wahl wird gemerkt.

**Bereich „Sichern“**
```
[ Prüfen | Sichern ]
┌ Aufträge ─────────────────────────────────────────────────────────────┐
│ Auftrag / Ziel              Zustand                 Letzter Lauf  Dauer │
│ ▾ Archiv                    ⚠ Warnungen             09.12. 14:05        │
│     NAS  \\nas\backup       ✔ in Ordnung            09.12. 14:02  3 min │
│     Dropbox  /Archiv        ⚠ 2 Warnungen           09.12. 14:05  6 min │
│     Team-Dropbox  /Lesekopie  ⇉ Spiegel  ✔ in Ordnung  09.12. 14:07  1 min │
│ ▾ Projekte                  ✖ Fehler                                     │
│     OneDrive  /Projekte     ✖ Anmeldung abgelaufen  [Neu anmelden]       │
│     USB-Platte  E:\Sich     – noch nie gesichert                          │
└───────────────────────────────────────────────────────────────────────┘
[Neu …] [Bearbeiten …] [Löschen]      [Jetzt sichern] [Probelauf] [Abgleichlauf] [Vergleichen …]
┌ Verlauf: Archiv → Dropbox ──────────────────────────────────────────────┐
│ 09.12. 14:05  ⚠  128 neu, 3 geändert, 1 gelöscht, 2 Warnungen  [Protokoll]│
│ 08.12. 20:11  ✔  12 neu                                       [Protokoll]│
└──────────────────────────────────────────────────────────────────────────┘
Statuszeile: Sichere Archiv → Dropbox: 1.234 von 5.678 Dateien …  [Abbrechen]
```
- Zustand je Ziel: noch nie gesichert / in Ordnung / Warnungen / Fehler / Anmeldung abgelaufen / Ziel nicht erreichbar / läuft / wartet. Die Auftragszeile zeigt den schlechtesten Zustand ihrer Ziele.
- **Jetzt sichern**, **Probelauf**, **Abgleichlauf** wirken auf die Auswahl: Auftragszeile = alle Ziele nacheinander, Zielzeile = nur dieses Ziel. Läufe kommen in die Warteschlange (5.1); wartende Läufe sind sichtbar und lassen sich entfernen.
- **Probelauf** zeigt danach ein Fenster mit den geplanten Änderungen (neu / geändert / gelöscht, Zähler und Liste) – ohne etwas zu ändern (AN-93).
- **Verlauf** zeigt die Läufe des gewählten Ziels; „Protokoll“ öffnet den Protokolltext in einem Lesefenster.
- **„Ziel öffnen“** je Zielzeile: lokal/Netz im Explorer, Cloud-Ziele auf der Webseite des Anbieters (so genau, wie der Anbieter es per Adresse erlaubt, sonst seine Startseite). Bis das Wiederherstellen mit Zeitleiste kommt (AN-70), ist das der Weg zurück: Bei Zielen mit Zeitreise liegen die Dateien unter `aktuell` 1:1 lesbar, ältere Fassungen unter `versionen`; bei Spiegeln direkt im Zielordner.
- **Fortschritt und Abbrechen** in der vorhandenen Statuszeile. Abbrechen ist gefahrlos: Der nächste Lauf setzt fort.
- Läuft eine Sicherung, lassen sich Funktionen in „Prüfen“ nicht starten und umgekehrt (eine Statuszeile, ein Vorgang). Das Programm sagt das klar, statt Knöpfe kommentarlos zu sperren.
- **Fenster schließen während eines Laufs**: Rückfrage „Sicherung läuft – abbrechen und beenden?“.
- Fehlt `tools\rclone.exe`, zeigt der Bereich das deutlich mit Erklärung statt einer leeren Liste.

**Auftragsfenster** (Neu / Bearbeiten)
```
Name:      [Archiv                               ]
Quellen:   D:\Archiv          → am Ziel: Archiv        [Hinzufügen …]
           D:\Fotos           → am Ziel: Fotos         [Entfernen]
Ziele:     NAS       \\nas\backup   mit Zeitreise                     [Ziel hinzufügen …]
           Dropbox   /Archiv        mit Zeitreise  ⓘ Anbieter kann lesen  [Entfernen]
           Team-Dropbox /Lesekopie  Spiegel        ⓘ Anbieter kann lesen  [Umbenennen]
Ausschlüsse: [*.tmp                                  ]  (ein Muster je Zeile, * und ?)
[x] Systemmüll auslassen (Thumbs.db, desktop.ini, ~$-Dateien …)
[ ] Nur-online-Dateien herunterladen und sichern  ⚠ kann viel Platz und Zeit kosten
[x] Prüfsummen berechnen
                                                   [Speichern] [Abbrechen]
```
- Prüfungen beim Speichern: Name vorhanden und eindeutig; mindestens eine Quelle und ein Ziel; Quellen existieren; **kein Ziel liegt in einer Quelle und keine Quelle in einem Ziel**; dasselbe Ziel (gleiche Adresse) nicht schon in einem anderen Auftrag.
- **Quelle entfernen**: Hinweis, dass ihre bisherigen Dateien am Ziel erhalten bleiben.
- **Ziel ändern**: Ein gespeichertes Ziel wird nicht umgebogen; ein anderer Ort ist ein neues Ziel (Entfernen + Hinzufügen). Grund: Der lokale Stand gehört genau zu einem Zielort.
- **Auftrag löschen**: Rückfrage mit Liste der Ziele; gelöscht werden nur die Auftragsdefinition und der lokale Zustand – **die Sicherungen an den Zielen bleiben**, die Meldung sagt wo. Hinweis: Der Zielordner bleibt an den gelöschten Auftrag gebunden (`job.txt`); für einen neuen Auftrag einen eigenen Zielordner wählen.

### 5.6 Sprachen, Bildschirmfotos, Kommandozeile
- Alle neuen Texte über `L.T`/`L.F`, Deutsch und Englisch; `tools\lang.ps1` ausführen, `lang\en.txt` ergänzen (AN-94).
- Testmodi für Bildschirmfotos der neuen Fenster nach vorhandenem Muster (`--shot …`), **nur DrawToBitmap/PrintWindow auf eigene Fenster, nie CopyFromScreen**.
- `--cli job` bleibt mit den bisherigen Rückgabewerten; neue für die eigenen Fehlerarten aus 5.1a, für „Anmeldung fehlt“ (5.3) und für „Lauf läuft bereits“ (5.1).

### 5.7 Vergleichsansicht (Quelle ↔ Ziel)

Zweck: auf einen Blick sehen, ob ein Ziel zur Quelle passt, und einzelne Dateien vom Ziel zurückholen, ohne Explorer oder Webseite des Anbieters. Zwei Panels im Stil eines Dateimanagers mit zwei Fenstern. Die Ansicht **liest nur**; sie ist kein allgemeiner Dateimanager.

```
┌ Vergleich: Archiv → Dropbox  (Stand 09.12. 14:20)  [Neu einlesen] ──────────────┐
│ Quelle  \Archiv\Verträge                │ Ziel  /Archiv/aktuell/Archiv/Verträge  │
│   ..                                    │   ..                                   │
│ ▸ 2025            ⚠ 3 Unterschiede      │ ▸ 2025                                 │
│   Miete.pdf       ≠ verschieden  1,2 MB │   Miete.pdf               1,1 MB       │
│   Neu.docx        → nur Quelle   45 KB  │                                        │
│                                         │   Alt.docx    ← nur Ziel   30 KB       │
│   temp.tmp                              │   temp.tmp    ⊘ ausgeschlossen         │
└─────────────────────────────────────────┴────────────────────────────────────────┘
(•) Nur Unterschiede  ( ) Alle      120 gleich · 1 nur Quelle · 1 nur Ziel · 4 verschieden
[Kopie holen … F5]  [Abgleichlauf einreihen]                               [Schließen]
```

- **Aufruf**: „Vergleichen …“ auf einer Zielzeile im Bereich „Sichern“ (nicht auf der Auftragszeile).
- **Was verglichen wird**: links die Quellen des Auftrags, jede als Ordner mit ihrem festen Namen (5.4); rechts der passende Teil am Ziel – bei Zeitreise `aktuell\<Quellname>`, bei Spiegel `<Ziel>\<Quellname>`. `versionen`, `_archivemanager` und `_ArchiveManager-Spiegel.txt` bleiben außen vor (ältere Fassungen = AN-70).
- **Wie verglichen wird**: nach Größe und Änderungszeit mit der Toleranz des Laufs (2 s); Ausschlüsse und Systemmüll des Auftrags gelten wie beim Lauf. Kein Inhaltsvergleich.
- **Zustände je Datei**: gleich · nur in der Quelle · nur am Ziel · verschieden · ausgeschlossen (nur am Ziel und von einer Regel ausgeschlossen – bleibt nach AN-06 dort, zählt nicht als Unterschied) · nur online (Nur-online-Platzhalter der Quelle, nicht gelesen – zählt nicht als Unterschied). Ordner zeigen die Zahl der Unterschiede darunter.
- **Einlesen**: Quelle wie beim Lauf (`SourceScan`), Ziel mit **einer rekursiven Auflistung je Quelle** über die Zielzugriffs-Schicht (5.1). Fortschritt und Abbrechen im Fenster; die Oberfläche friert nicht ein. Das Ergebnis ist eine Momentaufnahme: Zeit im Titel, „Neu einlesen“.
- **Bedienung**: Beide Panels zeigen denselben Ordner und wechseln gemeinsam. Tastatur: Pfeile, Enter öffnet einen Ordner, Rücktaste geht eine Ebene höher, Tab wechselt das Panel, Leertaste/Einfg markiert, F5 „Kopie holen“, Strg+R neu einlesen. Mit der Maus gleichwertig (Doppelklick, Knöpfe). Filter „Nur Unterschiede“ (Vorgabe) oder „Alle“. Unten die Zähler. Leere Liste bei „Nur Unterschiede“: „Keine Unterschiede – das Ziel passt zur Quelle.“
- **Kopie holen**: markierte Dateien oder Ordner der Zielseite in einen wählbaren lokalen Ordner kopieren (ein rclone-Aufruf mit Dateiliste, Ordnerstruktur ab dem aktuellen Ordner bleibt erhalten). Der gewählte Ordner darf **nicht in einer Quelle des Auftrags und nicht im Ziel** liegen. Vorhandene Dateien dort werden **nie überschrieben** (neuer Name mit „ (2)“). Danach Meldung mit Anzahl und „Im Explorer zeigen“.
- **Nur lesen**: kein Löschen, kein Überschreiben, kein Angleichen in der Ansicht. Wer angleichen will, nutzt den Abgleichlauf; der Knopf „Abgleichlauf einreihen“ reiht ihn für dieses Ziel in die Warteschlange ein.
- **Sperre**: Einlesen und „Kopie holen“ halten die Benutzersperre (5.1), solange rclone läuft – keine gleichzeitige Erneuerung derselben Anmeldung. Während einer Sicherung lässt sich die Ansicht nicht öffnen („Eine Sicherung läuft – bitte warten oder abbrechen.“). Wartende Läufe der Warteschlange warten, bis das Einlesen fertig ist; `--cli job` endet in dieser Zeit mit „Lauf läuft bereits“.
- **Fehler**: dieselben Fehlerarten wie beim Lauf (5.1a), im Fenster angezeigt, bei Anmeldefehlern mit „Neu anmelden“. Nicht lesbare Ordner der Quelle werden genannt; ihre Einträge am Ziel gelten nicht als „nur am Ziel“.
- Große Bestände: Jedes Panel zeigt nur einen Ordner; die Liste wird virtuell gefüllt.

## 6. Prüfung und Tests
- Die vorhandenen xUnit-Tests (Stufe 1) laufen über die neue Zielzugriffs-Schicht weiter.
- Der Weg über `remote:pfad` wird ohne Cloud-Konto getestet: rclone-Remote vom Typ `alias` (oder `local`) auf einen Testordner. Damit sind Pfadbildung, atomares Schreiben, Auflisten und Zielbindung für Remotes abgedeckt.
- Eigene Tests für: Umwandeln alter `jobs.json` (Quellnamen wie bisher, Art aus dem Pfad), Stabilität der Quellnamen beim Umsortieren/Entfernen, lange Pfade und ungewöhnliche Namen über die neue Schicht (5.1), Einteilung der Fehlerarten (5.1a) an aufgezeichneten rclone-Ausgaben, Auswerten der rclone-Einrichtungsfragen an aufgezeichnetem JSON, Prüfungen im Auftragsfenster (Ziel in Quelle usw.), Sperre (nie zwei Läufe gleichzeitig, auch nicht Oberfläche + Kommandozeile), Probelauf schreibt nichts ans Ziel.
- Spiegel: regulärer Lauf (neu, geändert, in der Quelle gelöscht → am Ziel gelöscht, keine Versionen), Abgleichlauf korrigiert am Ziel geänderte/gelöschte/hinzugefügte Dateien und protokolliert sie, Verwaltungsdatei (Bindung an fremden Auftrag → Lauf scheitert; Stempel passt nicht → Abgleichlauf), Hinweis „kein Ziel mit Zeitreise“, zweite Quelle später hinzufügen ohne Umräumen.
- Vergleichsansicht: Einteilung der Zustände (gleich, nur Quelle, nur Ziel, verschieden, Zeittoleranz 2 s, ausgeschlossen, nur online), richtiger Teil am Ziel je Ablageart (Zeitreise `aktuell\<Quellname>`, Spiegel `<Quellname>`; `versionen` und Verwaltungsdateien nie), eine Auflistung je Quelle, nicht lesbarer Quellordner erzeugt kein „nur am Ziel“, „Kopie holen“ überschreibt nichts und lehnt Ordner in Quelle oder Ziel ab, Sperre wird gehalten und während einer Sicherung nicht gestartet.
- Ein nachgebautes rclone zum Erzeugen von Fehlern ist nicht vorgesehen; Fehlerpfade werden über aufgezeichnete Ausgaben getestet, Drosselung und Anbieter-Eigenheiten in den echten Cloud-Läufen.
- **Echte Cloud-Läufe** (Dropbox, OneDrive, Google Drive) prüft der Autor selbst: Die Anmeldung im Browser macht nur er. Vorher schreibt der Umsetzer eine kurze Prüfliste (einrichten, erster Lauf, zweiter Lauf mit Änderungen, Probelauf, Abgleichlauf, Abbrechen und Fortsetzen, Anmeldung entziehen → „Neu anmelden“).

## 7. Dem Umsetzer überlassen
- Klassen- und Dateiaufteilung (MainForm ist schon groß – neue Teile in eigene Dateien), genaues Layout im vorhandenen Stil (`CaptionForm`, `SectionPanel`, `CheckGrid`, Layout-Helfer).
- Welche rclone-Befehle die Zielzugriffs-Schicht nutzt und wie sie Auflistungen bündelt.
- Wie das Konfigurationskennwort beim ersten Verschlüsseln an `rclone config encryption set` übergeben wird (z. B. `--password-command`) – vor der Umsetzung mit rclone 1.76.0 ausprobieren.
- Google Drive: ob ein eingeschränkter Zugriffsbereich (`drive.file`) genügt; vor der Umsetzung prüfen.
- Welche rclone-Fehlertexte als „Anmeldung abgelaufen“ bzw. „vom Unternehmen gesperrt“ gelten.
- Format der Übersicht je Ziel (5.4).

## 8. Nächste Stufe (nach dieser)
Verschlüsselung **je Ziel wählbar** im Auftragsfenster als dritte Ablageart „verschlüsselt“ (Sicherungsformat restic, Kennwort, Notfallblatt – AN-12, AN-62), mit ihrer Oberfläche. Das Datenmodell dieser Stufe (Ablageart je Ziel) ist dafür vorbereitet.

## 9. Änderungen am Katalog
- **AN-01 / 5.2**: Die Ablageart wird **je Ziel** gewählt, nicht je Auftrag: mit Zeitreise (normales Format), Spiegel (neu, 5.2a) und – ab der nächsten Stufe – verschlüsselt (Sicherungsformat). Ein Auftrag kann sie mischen.
- **Neu – Spiegel**: einseitiges Synchronhalten als genaue Lesekopie (5.2a). Die Ausbaustufe „Synchronisation in beide Richtungen“ (§8) bleibt unverändert später.
- **§7 Reihenfolge**: Jede Stufe liefert ihre Funktionen mit Oberfläche. Neue Reihenfolge: 1 Kern (erledigt) → **2 Oberfläche + Cloud-Ziele (dieses Konzept)** → 3 Verschlüsselung je Ziel → danach wie im Katalog (Infobereich/Zeitplan, Wiederherstellen, Prüfung/Schutz/Ersatzziel, E-Mail).
- **AN-70 (Vorstufe)**: Die Vergleichsansicht (5.7) zeigt Unterschiede zwischen Quelle und aktuellem Stand am Ziel und holt Dateien in einen eigenen Ordner. Wiederherstellen mit Zeitleiste, älteren Fassungen und Zurückschreiben an den Originalort bleibt AN-70.
- **AN-35**: In dieser Stufe läuft je Windows-Benutzer nur ein Lauf gleichzeitig (Oberfläche und Kommandozeile zusammen).
