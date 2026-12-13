# Anforderungskatalog: Sichern und Synchronisieren im CSS ArchiveManager

Stand: 2026-12-08 · Status: **Konzept, nicht zur Umsetzung freigegeben** (Umsetzung erst nach gesonderter Freigabe)

## 1. Absicht

Der CSS ArchiveManager prüft heute Archivordner darauf, ob sie sich auf bestimmten Zielen (OneDrive, SharePoint, Dropbox, Google Drive, iCloud, Windows/macOS/Linux/FAT) ablegen lassen – er kopiert aber nichts. Er soll künftig Archive auch **sichern**: einen oder mehrere Quellordner zeitgesteuert, nachvollziehbar und verifiziert auf Cloud-Speicher, Netzwerkspeicher, lokale Laufwerke oder andere Ordner übertragen – mit **Zeitreise** (jeder ältere Stand ansehbar und zurückholbar).

Vorrangig bildet die Erweiterung die Anwendungsfälle des Autors ab; sie soll aber naheliegende, oft gebrauchte Fälle anderer Nutzer mit abdecken, damit das Programm breiter nutzbar wird.

**Leitgedanke Nachhaltigkeit:** Fremde, bewährte Werkzeuge (rclone, restic) übernehmen Transport und Sicherungsformat. Grund: Es soll nur *ein* Werkzeug je Aufgabe gepflegt werden statt jedes Cloud-Anbieters einzeln – das hält den jährlichen Pflegeaufwand klein und das Programm dauerhaft robust.

### Ausgangslage des Autors (Referenzfall)
- Archiv ca. 1 TB, ändert sich selten (z. B. ~100 neue PDFs und ~100 neue Fotos je Zeitraum).
- Ziele: OneDrive, SharePoint, Dropbox, Google Drive; lokal Direct Attached Storage, UniFi-NAS (SMB-Freigabe), interne Festplatten, USB-Sticks.
- Nachweis: Protokoll für den eigenen Gebrauch (kein Prüfnachweis gegenüber Dritten).

## 2. Ziele, Nicht-Ziele, Anti-Ziele

**Ziele (Version 1)**
- Sicherungsjobs mit einer oder mehreren Quellen und einem oder mehreren Zielen, einseitig (Quelle → Ziel).
- Zwei Formate je Job wählbar – beide mit Zeitreise (siehe 4).
- Zeitgesteuert und ereignisgesteuert (Anstecken eines Laufwerks) über ein Programm im Infobereich.
- Ersatzziele mit Nachladen, feste Regeltypen für Störungen.
- Regelmäßige Prüfung der Sicherungen, Schutz vor Massenänderungen.
- Wiederherstellen einzelner Dateien, Ordner oder ganzer Stände.
- Benachrichtigung per Windows-Meldung, Symbolfarbe und **E-Mail**.

**Nicht-Ziele (Version 1)** – vorgesehen für spätere Ausbaustufen
- Synchronisation in beide Richtungen (rclone `bisync`). Die Richtung wird aber schon als Job-Eigenschaft angelegt.
- iCloud (keine offizielle Schnittstelle unter Windows; nur über den iCloud-für-Windows-Ordner möglich, ohne Upload-Nachweis).

**Nicht-Ziele (dauerhaft, bis auf Weiteres)**
- Eigene Programmierung der Cloud-Schnittstellen (verworfen, siehe 3).
- Eigenes Sicherungsformat (verworfen, siehe 3).
- Windows-Dienst / Sicherung ohne angemeldeten Benutzer.
- Frei programmierbare Wenn-dann-Regeln (stattdessen feste Regeltypen, erweiterbar).
- Revisionssichere Nachweise für Dritte; macOS/Linux.

**Anti-Ziele** – das Ergebnis gilt als gescheitert, auch wenn es technisch funktioniert, wenn …
- eine Sicherung **still** fehlschlägt oder tagelang nicht läuft, ohne dass der Nutzer es merkt;
- Schäden an der Quelle (Massenlöschung, Verschlüsselung durch Erpressungstrojaner) ungeprüft ins Backup übertragen werden;
- Schadsoftware auf dem Rechner mit den gespeicherten Zugangsdaten **alle** Sicherungen löschen kann;
- Daten nur mit dem ArchiveManager wiederherstellbar sind (Lock-in);
- der Verlust des Kennworts unbemerkt alle Sicherungen unbrauchbar machen kann;
- eine Sicherung unbemerkt Cloud-Platzhalter der **Quelle** (z. B. OneDrive „nur online“) massenhaft herunterlädt;
- beim Wiederherstellen eine vorhandene Datei ohne Rückfrage überschrieben wird.

## 3. Entschiedene Ansätze

### 3.1 Cloud-Anbindung – entschieden: rclone mitliefern
| Ansatz | Aufwand einmalig | Pflege/Jahr | Bewertung |
|---|---|---|---|
| Sync-Ordner der Anbieter-Clients | gering | gering | verworfen: braucht 1 TB lokalen Platz, kein Upload-Nachweis |
| Anbieter-Schnittstellen selbst programmieren | ca. 25–40 PT, +3.500–5.500 Zeilen | ca. 3–8 PT **je Anbieter** | verworfen: Pflegeaufwand je Anbieter macht das Programm weniger nachhaltig robust; Google verlangt für öffentliche Apps mit vollem Drive-Zugriff Prüfung und jährliches Sicherheitsgutachten |
| **rclone (MIT-Lizenz) mitliefern** | ca. 6–10 PT, +800–1.500 Zeilen | ca. 0,5–1 PT | **gewählt**: ein Werkzeug für alle Anbieter, erprobt seit 2014, über 70 Ziele, Versionsordner eingebaut |

(PT = klassischer Entwickler-Arbeitstag inkl. Tests; Schätzungen ±50 %.)

### 3.2 Sicherungsformat – entschieden: restic mitliefern
| Ansatz | Aufwand | Bewertung |
|---|---|---|
| Eigenes Format | ca. 20–35 PT, +3.000–5.000 Zeilen | verworfen: höchstes Datenverlust-Risiko, Lock-in |
| **restic (BSD-2) mitliefern** | ca. 5–8 PT | **gewählt**: nutzt rclone direkt als Transport (eine Zugangsdaten-Verwaltung), offenes dokumentiertes Format, ohne ArchiveManager wiederherstellbar, Schattenkopie eingebaut |
| Kopia | ca. 6–9 PT | verworfen: eigene Cloud-Anbindungen, für OneDrive/Dropbox trotzdem rclone nötig → zwei Wege |

### 3.3 Hintergrundbetrieb – entschieden: Programm im Infobereich
| Ansatz | Aufwand | Bewertung |
|---|---|---|
| Windows-Aufgabenplanung | ca. 2–3 PT | verworfen: Start beim Anstecken nur umständlich, kein laufender Zustand sichtbar |
| **Programm im Infobereich** | ca. 4–6 PT | **gewählt**: Zeitplan, Nachholen, Anstecken-Erkennung, Zustandssymbol |
| Windows-Dienst | ca. 8–12 PT | verworfen: kein Zugriff auf Cloud-Anmeldungen und Netzlaufwerke des Benutzers, Administratorrechte |

### 3.4 Weitere Entscheidungen
- **Richtung:** Version 1 nur einseitig.
- **Störungsregeln:** feste Regeltypen statt Regel-Editor (Regel-Editor ca. 8–12 PT, schwer bedienbar).
- **Vertraulichkeit normales Format:** unverschlüsselt, mit Warnhinweis bei Cloud-Zielen; für Vertrauliches das Sicherungsformat. rclone-Verschlüsselung (`crypt`) verworfen, weil sie die Lesbarkeit – den Hauptvorteil des normalen Formats – aufhebt.
- **Aufbewahrung:** Vorgabe „immer“, je Job konfigurierbar.

## 4. Begriffe

- **Job:** benannte Sicherungsaufgabe (Quellen, Ziele, Format, Auslöser, Optionen, Regeln).
- **Lauf:** eine Ausführung eines Jobs gegen **ein** Ziel. Ein Job mit drei Zielen erzeugt drei Läufe mit je eigenem Stand.
- **Stand:** Zustand der Quelle zum Zeitpunkt eines erfolgreichen Laufs.
- **Normales Format:** Dateien liegen am Ziel 1:1 lesbar (Explorer); ältere Versionen in einem datierten Versionsbereich. Werkzeug: rclone.
- **Sicherungsformat:** restic-Repository (dedupliziert, komprimiert, vollständig verschlüsselt inkl. Namen). Werkzeug: restic über rclone bzw. direkt auf lokale Pfade.
- **Primärziel / Ersatzziel:** siehe AN-50 ff.

## 5. Anforderungen

Kennung · Anforderung · *Umsetzungshinweis*. Muss = Version 1.

### 5.1 Jobs

**AN-01 Job-Definition.** Ein Job hat: Name; eine oder mehrere Quellordner; ein oder mehrere Ziele (je mit optionalem Ersatzziel); Format; Richtung (V1 fest „Quelle → Ziel“); Auslöser; Ausschlüsse; Optionen; Regeln; Aufbewahrung; Prüfplan; aktiv/inaktiv.
*Hinweis: Jobs in einer eigenen Datei (JSON) neben der ini, nicht in der ini – verschachtelte Struktur. Geheimnisse (restic-Kennwort, rclone-Konfigurationskennwort, SMTP-Kennwort) nie im Klartext, sondern per DPAPI wie heute `KISchluessel`.*

**AN-02 Mehrere Quellen.** Mehrere Quellordner je Job. Im normalen Format erhält jede Quelle am Ziel einen eigenen Unterordner (Name aus dem Quellordnernamen, bei Kollision eindeutig gemacht). Im Sicherungsformat gehen alle Quellen in denselben Stand.

**AN-03 Ziele.** Unterstützt: OneDrive (privat und geschäftlich), SharePoint-Dokumentbibliotheken, Dropbox, Google Drive, lokale Ordner/Laufwerke, Netzwerkfreigaben (UNC-Pfad, SMB), Wechsellaufwerke (USB-Sticks, externe Platten, DAS), unveränderliche Objektspeicher AWS S3, Backblaze B2, Hetzner Object Storage (AN-65). Am Ziel kann ein Unterordner angegeben werden (analog „Ablageordner am Ziel“).
*Hinweis: Cloud-Ziele als rclone-Remotes; lokale/UNC-Ziele direkt als Pfad an rclone bzw. restic. Weitere rclone-Ziele (S3, SFTP, pCloud …) sind technisch ohne Mehraufwand möglich; in V1 nur die genannten im Einrichtungsdialog anbieten, Rest über „Erweitert: rclone-Remote“ (Name eines vorhandenen Remotes).*

**AN-04 Wechsellaufwerke erkennen.** Wechsellaufwerke werden über eine Laufwerkskennung (Volume-GUID bzw. Seriennummer + Bezeichnung) statt über den Laufwerksbuchstaben zugeordnet. Ändert sich der Buchstabe, läuft der Job trotzdem.

**AN-05 Ausschlüsse.** Eigene Muster (Dateien/Ordner, Platzhalter `*`, `?`); optional die vorhandene Systemmüll-Erkennung (Thumbs.db, desktop.ini, ~$-Dateien …) übernehmen; der Quarantäne-Ordner des Programms ist immer ausgeschlossen.
*Hinweis: Muster einmal intern halten und für rclone (`--filter-from`) bzw. restic (`--exclude-file`) übersetzen; Unterschiede der Mustersyntax beachten und testen.*

**AN-06 Cloud-Platzhalter in der Quelle.** Dateien, die nur online vorliegen (OneDrive/Dropbox/Google-Platzhalter), werden standardmäßig **übersprungen und im Protokoll gemeldet**; Option je Job „herunterladen und sichern“.
*Hinweis: Das Programm erkennt Platzhalter bereits (`FileItem.Online`, Attribute 0x1000/0x40000/0x400000). rclone löst beim Lesen den Download aus – deshalb solche Dateien vorab ermitteln und in die Ausschlussliste des Laufs aufnehmen. restic (ab 0.17) bietet unter Windows `--exclude-cloud-files`; vor Umsetzung in der mitgelieferten Version prüfen.*
**Behandlung im Stand (Entscheidung Konzept):**
- Normales Format: Ausgeschlossene Dateien werden am Ziel **nicht gelöscht** (rclone löscht ausgeschlossene Dateien nur mit `--delete-excluded`, das nicht gesetzt wird) und bleiben im Index mit dem letzten bekannten Stand als „unverändert“ geführt.
- Sicherungsformat: Sie fehlen im neuen Stand. Damit das nicht über eine Aufbewahrungsfrist zu stillem Verlust führt, wird `forget` **ausgesetzt**, solange übersprungene Platzhalter existieren, und das Protokoll warnt.
- Übersprungene Platzhalter zählen nie als Löschung für den Massenänderungsschutz (AN-60). Die Wiederherstellungsansicht kennzeichnet sie.

**AN-07 Vorprüfung mit dem Audit.** Vor jedem Lauf prüft das vorhandene Audit die Quelle gegen die Grenzwerte des Zieltyps (Pfadlänge, ungültige Namen, Dateigröße, gesperrte Dateien). Nicht übertragbare Einträge stehen als Warnung im Protokoll; der Lauf überträgt den Rest. Option je Job „bei Befunden nicht sichern“.
*Hinweis: Zieltyp → vorhandene Archivziel-Optionen (`Options.ICloud`, `ByteNames` usw.) abbilden; Neubewertung (`Scanner.Reevaluate`) bzw. MetaIndex wiederverwenden, um nicht doppelt einzulesen.*

### 5.2 Formate und Zeitreise

**AN-10 Normales Format – Ablage.** Am Ziel:
```
<Ziel>/<Unterordner>/
  aktuell/<Quelle>/…              aktueller Stand, 1:1 lesbar
  versionen/<JJJJ-MM-TT_HHMMSS>/<Quelle>/…   beim Lauf ersetzte oder gelöschte Dateien
  _archivemanager/staende/<JJJJ-MM-TT_HHMMSS>.csv.gz   Index je erfolgreichem Lauf
  _archivemanager/protokolle/…    Protokolle (AN-71)
  LIESMICH.txt                    Aufbau und Wiederherstellung ohne Programm
```
*Hinweis: `rclone sync <Quelle> <Ziel>/aktuell/<Quelle> --backup-dir <Ziel>/versionen/<Zeitstempel>/<Quelle>`. backup-dir muss auf demselben Remote liegen und darf sich nicht mit dem Sync-Ziel überschneiden. Ordnernamen (`aktuell`, `versionen`) sprachunabhängig fest halten, damit Ziele zwischen Sprachen austauschbar bleiben – Entscheidung des Umsetzers, ob deutsch oder englisch, aber dann dauerhaft.*

**AN-11 Normales Format – Zeitreise.** Für jeden erfolgreichen Lauf wird ein Index des Stands geschrieben (relativer Pfad, Größe, Änderungszeit, Prüfsumme sofern vorhanden, **Ablageort**). Der Ablageort sagt, wo diese Dateiversion am Ziel liegt: `aktuell` oder ein bestimmter Versionsordner. Wird eine Datei später versioniert, schreibt der Lauf den neuen Ablageort in einen Nachtrag zu den betroffenen älteren Indizes (oder in ein fortlaufendes Verschiebe-Journal). Das Wiederherstellen liest den Ablageort direkt aus dem Index und leitet ihn **nicht** aus der Reihenfolge der Versionsordner ab. Grund: Nach dem Nachladen vom Ersatzziel (AN-52) liegen Versionsordner verschiedener Geschichten nebeneinander; eine Regel „frühester Versionsordner nach T“ würde dann falsche Versionen liefern. Zur Absicherung wird beim Wiederherstellen die Prüfsumme der gefundenen Datei mit dem Index verglichen.
*Hinweis: Prüfsumme aus dem Lauf übernehmen (rclone `lsjson --hash` bzw. aus eigener Berechnung für neue/geänderte Dateien), nicht den ganzen Bestand je Lauf neu hashen (1 TB!). Index komprimiert, wenige MB.*

**AN-12 Sicherungsformat.** restic-Repository am Ziel; Cloud-Ziele über `rclone:<remote>:<pfad>`, lokale/UNC direkt. Kompression an. Ein Repository je Ziel.
*Hinweis: restic mit `--json` aufrufen und Ausgabe auswerten; Kennwort per Umgebungsvariable `RESTIC_PASSWORD` an den Kindprozess (nie als Argument). Nach Abbruch verwaiste Sperren erkennen und mit `restic unlock` lösen (nur eigene, veraltete).*

**AN-13 Erstsicherung und Fortsetzen.** Ein abgebrochener Lauf (Abbruch, Energiesparmodus, Netzausfall) setzt beim nächsten Mal fort, ohne bereits übertragene Dateien erneut zu übertragen. Fortschritt der Erstsicherung (übertragen / gesamt, geschätzte Restzeit) ist im Hauptfenster sichtbar.
*Hinweis: rclone überspringt fertige Dateien; eine halb übertragene Einzeldatei beginnt neu – bei PDFs/Fotos unerheblich. restic setzt über bereits hochgeladene Datenblöcke fort.*

**AN-14 Änderungserkennung.** Abgleich über Größe und Änderungszeit; Prüfsummen nur für neue/geänderte Dateien. Ein Lauf ohne Änderungen beim Referenzfall (1 TB, wenige Änderungen) soll in wenigen Minuten fertig sein.
*Hinweis: Wo ein Anbieter keine Änderungszeit speichert, rclone mit `--checksum` bzw. `--size-only` betreiben – je Anbieter im Einrichtungsdialog festlegen und dokumentieren. **SharePoint** verändert hochgeladene Dateien (vor allem Office-Dateien, eingefügte Metadaten), sodass Größe und Prüfsumme nicht mehr passen; rclone empfiehlt dort `--ignore-size --ignore-checksum`. Für SharePoint-Ziele deshalb nur Änderungszeit vergleichen und die Prüfung (AN-61) auf Vorhandensein und Änderungszeit beschränken; im Protokoll vermerken, dass für dieses Ziel kein Inhaltsvergleich möglich ist.*
*Laufzeit: Ein `rclone sync` listet bei jedem Lauf den ganzen Zielbaum. Bei sehr vielen Dateien (Hunderttausende) auf OneDrive/SharePoint dauert das zu lange. Dann stattdessen gegen den lokalen Index des letzten Laufs vergleichen und nur Änderungen übertragen (`rclone copy --files-from`, Versionieren/Löschen gezielt über `moveto`). Welche Variante, hängt von der Dateianzahl ab.*
**Entscheidung Konzept (nach Angabe des Autors):** Kernordner ca. 104 GB, 46.176 Dateien, 1.918 Ordner – dort finden alle Änderungen statt; der Rest des Archivs hat großes Volumen, aber praktisch keine Änderungen. Das normale Format arbeitet deshalb **zweistufig**:
- **Regulärer Lauf:** Quelle lokal einlesen, gegen den lokalen Index des letzten erfolgreichen Laufs zu diesem Ziel vergleichen und nur Änderungen übertragen bzw. versionieren (`rclone copy --files-from`, gezieltes `moveto`). Das Ziel wird dabei nicht vollständig aufgelistet – Laufzeit unabhängig von Zielgröße und Anbieter.
- **Abgleichlauf** (Vorgabe monatlich, zusammen mit der Prüfung AN-61, und immer nach einem Fehler oder einer Wiederherstellung): vollständiger `rclone sync` mit `--backup-dir`, der auch Abweichungen am Ziel findet (z. B. dort von Hand gelöschte Dateien).
Das Sicherungsformat (restic) braucht diese Unterscheidung nicht; restic erkennt unveränderte Dateien selbst über seinen lokalen Cache.

### 5.3 Aufbewahrung

**AN-20 Aufbewahrung.** Vorgabe: alle Stände und Versionen **unbegrenzt** aufbewahren. Je Job konfigurierbar:
- Sicherungsformat: Anzahl täglicher/wöchentlicher/monatlicher/jährlicher Stände (Vorschlag beim Einschalten: 7/4/12/unbegrenzt).
- Normales Format: Versionen löschen, die älter als n Jahre sind.
*Hinweis: restic `forget` mit `--keep-*` und anschließend `prune`; nur bei gesetzter Frist ausführen. Normales Format: Versionsordner nach Zeitstempel löschen und zugehörige Index-Dateien mit entfernen, soweit sie nicht mehr rekonstruierbar sind.*

**AN-21 Platzwarnung.** Warnung, wenn das Ziel zu 90 % belegt ist (wo der Anbieter/das Laufwerk die Belegung meldet – rclone `about`).

### 5.4 Auslöser und Hintergrundbetrieb

**AN-30 Programm im Infobereich.** `CSS ArchiveManager.exe --tray` startet ohne Hauptfenster mit Symbol im Infobereich; Autostart bei Windows-Anmeldung (abschaltbar); nur eine Instanz je Benutzer.
*Hinweis: Gleiche exe, eigener Modus (gemeinsame Sprachdateien und Einstellungen). Autostart über `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. Achtung: Liegt die exe auf einem Netzlaufwerk, ist es bei der Anmeldung evtl. noch nicht verbunden und Windows warnt beim Start (bekanntes Problem beim Testen) – für den Infobereich-Betrieb eine lokale Installation empfehlen (z. B. `%LOCALAPPDATA%\Programs\CSS ArchiveManager`) und im Programm darauf hinweisen.*
*Installation (Entscheidung Konzept):* kein Installationsprogramm in V1. Stattdessen eine Funktion „Für Hintergrundbetrieb einrichten“, die exe und `tools` in den lokalen Programmordner kopiert, den Autostart einträgt und Einstellungen/Jobs übernimmt. Einstellungen und Jobs liegen dann im Benutzer-Datenordner (`%APPDATA%\CSS ArchiveManager`), nicht mehr neben der exe.

**AN-31 Auslöser.** Je Job kombinierbar: täglich (Uhrzeit), wöchentlich (Wochentage + Uhrzeit), alle n Stunden, beim Anstecken eines bestimmten Laufwerks (AN-04), nur von Hand.

**AN-32 Nachholen.** Verpasste Termine (Rechner aus, abgemeldet, Energiesparmodus) werden bei der nächsten Gelegenheit (Anmeldung, Aufwachen) einmal nachgeholt – nicht für jeden verpassten Termin einzeln.

**AN-33 Gesperrter Bildschirm.** Jobs laufen bei gesperrtem Bildschirm und bei Benutzerwechsel normal weiter, solange der Benutzer angemeldet ist.

**AN-34 Energiesparmodus.** Während eines Laufs verhindert das Programm den Energiesparmodus. Option je Job „Rechner zum Termin aufwecken“.
*Hinweis: `SetThreadExecutionState(ES_CONTINUOUS|ES_SYSTEM_REQUIRED)` während des Laufs; Wecken über Weckzeitgeber (`CreateWaitableTimer`/`SetWaitableTimer` mit Resume). Funktioniert nur, wenn in den Energieoptionen „Zeitgeber zur Aktivierung zulassen“ aktiv ist – im Job-Dialog darauf hinweisen.*

**AN-35 Gleichzeitigkeit.** Läufe auf dasselbe Ziel laufen nie gleichzeitig. Läufe verschiedener Jobs dürfen parallel laufen (Vorgabe: höchstens 2 gleichzeitig, einstellbar).

**AN-36 Geöffnete Dateien.** Option je Job „Schattenkopie verwenden“ (Vorgabe aus). Sie braucht Administratorrechte; ist niemand da, der die Rückfrage bestätigt (z. B. Bildschirm gesperrt), läuft der Job ohne Schattenkopie, gesperrte Dateien werden übersprungen und gemeldet.
*Hinweis: restic `--use-fs-snapshot` (Windows, braucht erhöhte Rechte). Für das normale Format eigene Schattenkopie über VSS anlegen und rclone auf den Schattenkopie-Pfad zeigen lassen – oder in V1 nur für das Sicherungsformat anbieten (Entscheidung des Umsetzers, im Dialog klar kennzeichnen). Sperrzustand über Sitzungsbenachrichtigungen ermitteln.*
*Erhöhte Ausführung (Entscheidung Konzept):* V1 unterstützt die Schattenkopie nur, wenn das angemeldete Konto Administrator ist (UAC-Bestätigung im selben Konto); für Standardkonten ist die Option ausgegraut mit Erklärung. Ein erhöht gestarteter Hilfsprozess erbt **keine** Umgebungsvariablen des Aufrufers und sieht verbundene Netzlaufwerke nicht. Deshalb: Geheimnisse über eine lokale Verbindung (Named Pipe, nur für den eigenen Benutzer zugänglich) an den Hilfsprozess übergeben, der sie dann seinem rclone/restic-Kindprozess per Umgebungsvariable gibt; Ziele immer als UNC-Pfad statt Laufwerksbuchstabe ansprechen.

**AN-37 Bandbreite.** Optionale Bandbreitenbegrenzung je Job (z. B. „max. 5 MB/s“, optional nur zu bestimmten Uhrzeiten).
*Hinweis: rclone `--bwlimit` (unterstützt Zeitpläne); restic `--limit-upload`.*

### 5.5 Störungen und Regeln

**AN-40 Feste Regeltypen.** Je Job/Ziel einstellbar:
1. Ziel nicht erreichbar → Ersatzziel verwenden / später erneut versuchen / nur warnen.
2. Fehler im Lauf → n-mal wiederholen (Vorgabe 3) mit Wartezeit.
3. Massenänderung in der Quelle → anhalten und nachfragen (AN-60).
4. Ziel seit n Tagen nicht erfolgreich gesichert → warnen (Vorgabe 7 Tage; bei Wechsellaufwerken 30).
Weitere Regeltypen werden bei Bedarf ergänzt; die Struktur muss das ohne Umbau erlauben.

**AN-41 „Nicht erreichbar“.** Ein Ziel gilt erst nach n erfolglosen Versuchen über m Minuten als nicht erreichbar (Vorgabe 3 Versuche in 30 Minuten). Ein fehlendes Wechsellaufwerk gilt sofort als nicht erreichbar, ohne Fehler – der Lauf wartet auf das Anstecken.

**AN-50 Ersatzziel.** Jedem Ziel kann ein Ersatzziel zugeordnet werden. Das Ersatzziel ist eine **eigenständige, vollständige** Sicherung im selben Format. Je Ersatzziel wählbar:
- „regelmäßig mitpflegen“ (z. B. wöchentlich; empfohlen), oder
- „nur im Notfall“ – mit Warnung, dass der erste Notfall eine vollständige Erstsicherung auslöst.

**AN-51 Wechsel und Rückkehr.** Der Wechsel aufs Ersatzziel und die Rückkehr stehen im Protokoll und lösen eine Benachrichtigung aus. Ist das Primärziel wieder erreichbar, sichert der nächste reguläre Lauf dorthin; der aktuelle Stand wird damit automatisch vervollständigt (die Quelle hat die Daten noch).

**AN-52 Nachladen der Zwischenstände.** Je Job wählbar „automatisch nachladen“ (Vorgabe) oder „nicht nachladen“. Nachgeladen werden die Stände, die nur auf dem Ersatzziel entstanden sind:
- Sicherungsformat: Stände aus dem Ersatz-Repository ins Primär-Repository kopieren.
- Normales Format: Versionsordner (und Index-Dateien) aus der Ausfallzeit vom Ersatzziel in den Versionsbereich des Primärziels übertragen.
*Hinweis: `restic copy --from-repo …`. Damit Deduplizierung zwischen beiden Repositories greift, das Ersatz-Repository mit `restic init --copy-chunker-params --from-repo <primär>` anlegen – nachträglich nicht änderbar, also schon beim Einrichten richtig machen. `restic copy` überspringt Stände, die im Ziel schon vorhanden sind; eigene Buchführung ist dafür nicht nötig.*
**Welche Stände nachgeladen werden (Entscheidung Konzept):** nur die Stände aus der **Ausfallzeit** des Primärziels (erster Lauf aufs Ersatzziel nach dem Wechsel bis zur Rückkehr). Stände aus dem regelmäßigen Mitpflegen des Ersatzziels werden nicht nachgeladen – das Primärziel hat zu diesen Zeiten eigene Stände. Im normalen Format werden nachgeladene Versionsordner mit Herkunft gekennzeichnet (z. B. `versionen/<Zeitstempel>_ersatz/`) und ihre Indizes mit übernommen; der Ablageort in den Indizes (AN-11) verweist auf diese Ordner.

### 5.6 Schutz und Prüfung

**AN-60 Massenänderungsschutz.** Vor dem Übertragen ermittelt der Lauf, wie viele Dateien seit dem letzten erfolgreichen Lauf geändert oder gelöscht wurden. Übersteigt das eine Schwelle (Vorgabe: mehr als 5 % **oder** mehr als 500 Dateien), hält der Lauf vor jeder Übertragung an: Symbol rot, Meldung „Ungewöhnlich viele Änderungen – Fortsetzen?“ mit Liste der Änderungen; Fortsetzen nur durch den Nutzer.
*Hinweis: Lokal je **Ziel** den Index des letzten erfolgreichen Laufs halten und gegen ein frisches Einlesen der Quelle vergleichen – funktioniert für beide Formate gleich, ohne das Ziel zu lesen. Zusätzlich als zweite Sicherung rclone `--max-delete` setzen.*
**Vergleichsbasis (Entscheidung Konzept):** je Ziel, nicht je Job. Grund: Ein selten angestecktes Laufwerk soll einen Schaden auch dann melden, wenn er an ein anderes Ziel schon übertragen wurde. Bei selten erreichten Zielen kann die Schwelle höher eingestellt werden. „Fortsetzen“ gilt für das eine Ziel; die anderen Ziele des Jobs halten unabhängig davon jeweils selbst an, wenn sie die Schwelle überschreiten. Die Meldung bietet „für alle angehaltenen Ziele dieses Jobs fortsetzen“ an.

**AN-61 Regelmäßige Prüfung.** Je Ziel:
- Sicherungsformat: wöchentlich Strukturprüfung, monatlich ein Zwölftel der Daten tatsächlich lesen (nach 12 Monaten ist alles einmal geprüft).
- Normales Format: monatlich Prüfsummenvergleich `aktuell` ↔ Index des letzten Laufs; bei Cloud-Zielen über die Prüfsummen des Anbieters (kein Download am Ziel). Die Quellseite wird dabei **nicht** jedes Mal komplett neu gelesen (1 TB je Monat), sondern die Prüfsummen kommen aus dem Index; nur neue/geänderte Dateien wurden beim Lauf gehasht. Online-Platzhalter der Quelle werden nie gelesen. SharePoint-Ausnahme siehe AN-14.
Abweichungen → Fehler mit betroffenen Dateien im Protokoll, Symbol rot, Benachrichtigung.
*Hinweis: `restic check` bzw. `restic check --read-data-subset=<n>/12` mit n = Monatszahl; `rclone check --one-way`. Hash-Typen je Anbieter unterscheiden sich (OneDrive QuickXorHash, Dropbox Content-Hash, Google MD5) – rclone gleicht das selbst ab. Bei lokalen Zielen liest die Prüfung die Daten (1 TB dauert) – Prüfung in Teilen über mehrere Läufe verteilen.*

**AN-62 Kennwort und Notfallblatt (Sicherungsformat).** Das restic-Kennwort wird beim Anlegen erzeugt oder eingegeben und per DPAPI gespeichert. Beim Anlegen muss ein **Notfallblatt** (druckbar, z. B. PDF/HTML) erzeugt werden: Kennwort, Ziel(e), Job-Name, Kurzanleitung zur Wiederherstellung mit restic **ohne** ArchiveManager. Der Job wird erst aktiv, wenn der Nutzer bestätigt, das Blatt gesichert/gedruckt zu haben. Mit dem Blatt lässt sich ein Job auf einem neu aufgesetzten Rechner wieder einrichten („Vorhandene Sicherung verbinden“).

**AN-63 Zugangsdaten.** Die rclone-Konfiguration (enthält Cloud-Anmeldetokens) wird mit einem Konfigurationskennwort verschlüsselt; dieses liegt per DPAPI geschützt vor und wird dem Kindprozess per Umgebungsvariable übergeben.
*Hinweis: `RCLONE_CONFIG_PASS`; eigene Konfigurationsdatei im Programmdaten-Ordner (`--config`), nicht die globale rclone-Konfiguration des Benutzers. Achtung: Mehrere rclone-Prozesse (auch die von restic gestarteten), die gleichzeitig Anmeldetokens in derselben Konfigurationsdatei erneuern, können sich gegenseitig Tokens überschreiben. Deshalb Läufe, die **dasselbe Cloud-Konto** nutzen, nie parallel ausführen (AN-35 entsprechend), oder rclone über einen einzigen `rclone rcd`-Prozess steuern.*

**AN-65 Schutz der Sicherungen vor Schadsoftware (Muss).** Die Sicherungen selbst müssen vor Löschung und Veränderung durch Schadsoftware geschützt werden können, die unter dem Konto des Nutzers läuft. Grundsatz: Ein Rechner, der kompromittiert ist, darf keine Zugangsdaten besitzen, mit denen sich bestehende Sicherungen löschen oder überschreiben lassen.
Wichtig: OneDrive, SharePoint, Dropbox und Google Drive bieten **keinen** echten Schutz. Papierkorb und Versionsverlauf lassen sich mit der gespeicherten Anmeldung über die Schnittstelle umgehen; sie gelten nur als „verzögert“.

Unterstützte Schutzwege:
- **a) Offline-Wechsellaufwerke:** Job mit zwei (oder mehr) Wechsellaufwerken im Wechsel; das jeweils andere liegt abgesteckt. Nach dem Lauf wirft das Programm das Laufwerk automatisch aus. Erinnerung „Laufwerk tauschen“ nach einstellbarer Frist (Vorgabe 7 Tage).
- **b) Unveränderlicher Objektspeicher (WORM, S3 Object Lock):** Zielarten **AWS S3**, **Backblaze B2** und **Hetzner Object Storage** im Einrichtungsassistenten; jeder hochgeladene Datenblock ist für eine Frist gesperrt (Vorgabe 90 Tage, einstellbar) und kann in dieser Zeit von niemandem gelöscht werden. **Nur mit dem Sicherungsformat** – das normale Format verschiebt und überschreibt Dateien und verträgt sich nicht mit Sperren.
- **c) Snapshots am NAS:** werden am NAS selbst eingerichtet; das Programm erklärt das und erfasst das Ziel als „geschützt (Snapshot)“, wenn der Nutzer es bestätigt.

Maßnahmen im Programm:
- **Schutzstufe je Ziel** sichtbar in Job-Liste und Job-Dialog: „ungeschützt“, „verzögert“ (Papierkorb/Versionen des Anbieters), „geschützt“ (offline, WORM, Snapshot).
- **Selbsttest:** Bei geschützten Zielen versucht das Programm regelmäßig (Vorgabe monatlich), eine Testdatei bzw. ein gesperrtes Testobjekt zu löschen. Gelingt das, Fehler „Ziel ist nicht geschützt“.
- **Warnung**, wenn ein Job kein einziges geschütztes Ziel hat.
- **Löschen alter Stände** (Aufbewahrungsfrist, AN-20) bei geschützten Zielen nur von Hand, mit einem Kennwort bzw. Zugangsschlüssel, der bei jedem Aufräumen eingegeben und **nicht** gespeichert wird.

*Hinweise:*
- *Anbindung aller drei Objektspeicher über den S3-Typ von rclone (restic: `-r rclone:<remote>:<bucket>/<pfad>` oder restics eigenes S3-Backend – Umsetzer entscheidet einheitlich). Je Anbieter eine Voreinstellung (Endpunkt, Region) im Assistenten, ca. 0,5 PT je Anbieter.*
- *Bucket mit aktivierter Versionierung und **Standard-Sperrfrist** auf Bucket-Ebene anlegen (vom Assistenten oder nach Anleitung). restic legt Datenblöcke nur neu an und überschreibt sie nicht; das Löschen seiner Sperrdateien (`locks/`) erzeugt bei Versionierung nur Löschmarker – das ist unschädlich, muss aber getestet werden. Eine Lebenszyklus-Regel entfernt nicht mehr aktuelle Versionen nach Ablauf der Sperrfrist, damit die Kosten nicht unbegrenzt wachsen.*
- *Sperrmodus „Compliance“ verwenden oder sicherstellen, dass der im Programm gespeicherte Schlüssel **keine** Berechtigung zum Umgehen der Sperre („Governance-Bypass“) und keine Berechtigung zum Ändern der Bucket-Einstellungen hat. Der Assistent erklärt, wie man einen solchen eingeschränkten Schlüssel anlegt (AWS: IAM-Richtlinie; B2: Application Key ohne `deleteFiles`/`writeBucketRetentions`; Hetzner: nach aktueller Doku).*
- *Vor Umsetzung prüfen: aktueller Stand der Object-Lock-Unterstützung bei Hetzner Object Storage und das Verhalten von `restic prune`/`forget` auf gesperrten Buckets (Aufräumen wirkt erst nach Ablauf der Sperre).*
- *Kosten-Hinweis im Assistenten (Stand vor Vertrag prüfen): grob B2 ca. 6 $/TB/Monat, Hetzner ähnlich, AWS S3 Standard deutlich teurer und mit Gebühren für das Herunterladen bei einer Wiederherstellung.*
- *Automatisches Auswerfen: `CM_Request_Device_Eject` bzw. Volume dismount; schlägt es fehl (Datei geöffnet), Warnung statt Fehler.*

**AN-64 Vertraulichkeitshinweis.** Wird ein Cloud-Ziel im normalen Format gewählt: Hinweis „Der Anbieter kann die Dateien lesen. Für vertrauliche Daten das Sicherungsformat wählen.“

### 5.7 Wiederherstellen

**AN-70 Wiederherstellen.** Im Hauptfenster: Job und Ziel wählen → Stand auf einer Zeitleiste wählen → Ordnerbaum dieses Stands (gelöschte/geänderte Dateien markiert) → Dateien/Ordner auswählen → Ziel: Originalort oder anderer Ordner → Wiederherstellen.
```
Job: Archiv → Ziel: NAS        Stand: [◀ 03.12.2026 20:00 ▶]  ▁▂▁▁▃▁▁█▁▂
┌ Ordnerbaum zum gewählten Stand ─────────────────────────┐
│ ☐ Rechnungen\2025\                                        │
│ ☑ Fotos\2026\Urlaub\IMG_0412.jpg   (gelöscht am 05.12.)  │
└──────────────────────────────────────────────────────────┘
Ziel: (•) Originalort  ( ) anderer Ordner …          [Wiederherstellen]
```
Am Originalort wird eine vorhandene Datei nie überschrieben, sondern vorher umbenannt (z. B. `Name (vor Wiederherstellung 2026-12-08).ext`). Suche nach Dateinamen über alle Stände.
*Hinweis: Sicherungsformat über `restic snapshots --json`, `restic ls --json <stand>`, `restic restore <stand> --include …`; Einhängen als Laufwerk (`mount`) geht unter Windows nicht – nicht vorsehen. Normales Format über die Index-Dateien (AN-11). Großen Ordnerbaum (viele Tausend Einträge) virtualisiert anzeigen.*

**AN-71 LIESMICH am Ziel.** Jedes Ziel enthält eine `LIESMICH.txt` (Deutsch und Englisch), die Aufbau und Wiederherstellung ohne ArchiveManager erklärt.

### 5.8 Protokoll und Benachrichtigung

**AN-80 Protokoll je Lauf.** Beginn, Ende, Dauer, Ziel (Primär/Ersatz), Anzahl und Datenmenge übertragen/geändert/versioniert/gelöscht/übersprungen, Warnungen (Audit-Befunde, Platzhalter, gesperrte Dateien), Fehler, Ergebnis. Lokal im Programmdaten-Ordner und als Kopie am Ziel (`_archivemanager/protokolle`). Im Hauptfenster als Verlauf je Job ansehbar.

**AN-81 Zustandssymbol.** Grün = alles in Ordnung; drehend = Lauf aktiv; gelb = Warnung (z. B. lange nicht gesichert, Ziel fast voll, Ersatzziel in Gebrauch); rot = Fehler oder wartet auf Entscheidung (Massenänderung). Tooltip mit Kurzzustand; Kontextmenü: Hauptfenster öffnen, Job jetzt ausführen, alle anhalten, beenden.

**AN-82 Windows-Meldungen.** Bei Fehler, Warnung, Massenänderung, Wechsel aufs Ersatzziel; optional bei Erfolg.

**AN-83 E-Mail-Benachrichtigung (Version 1).** Versand per SMTP (Server, Port, TLS/STARTTLS, Benutzer, Kennwort per DPAPI, Empfänger); je Job wählbar bei Fehler / Warnung / jedem Lauf; zusätzlich optional eine Wochenübersicht aller Jobs. Testknopf „Test-E-Mail senden“.
*Hinweis: Bibliothek MailKit (MIT). Gmail und viele Anbieter verlangen ein App-Kennwort statt des normalen Kennworts – im Dialog erklären. Microsoft schränkt die Kennwort-Anmeldung per SMTP bei Outlook.com und Microsoft 365 ein bzw. stellt sie ab; vor der Umsetzung den aktuellen Stand prüfen. Falls nötig, Microsoft-Konten über OAuth anbinden oder in V1 nur „SMTP mit App-Kennwort“ zusagen und das im Dialog sagen.*
**Entscheidung:** Der Autor versendet über **Gmail**. V1 = SMTP mit App-Kennwort; Voreinstellung „Gmail“ im Dialog (`smtp.gmail.com`, Port 587, STARTTLS) mit kurzer Anleitung: Bestätigung in zwei Schritten im Google-Konto aktivieren, App-Kennwort erzeugen und eintragen. Weitere Voreinstellungen (GMX, web.de, eigener Server) über dieselbe SMTP-Maske. Microsoft-OAuth ist nicht Teil von V1. Vor Umsetzung prüfen, dass Google App-Kennwörter für SMTP weiterhin zulässt.

### 5.9 Bedienung und Einbindung

**AN-90 Umschaltung im Hauptfenster.** Oben im Hauptfenster eine Umschaltung **„Prüfen | Sichern“**. „Prüfen“ = bisheriges Programm unverändert. „Sichern“ = Job-Liste (Name, Zustand, letzter Lauf, nächster Termin, Ziele), Knöpfe Neu / Bearbeiten / Jetzt ausführen / Anhalten, Verlauf/Protokolle, Wiederherstellen.
*Hinweis: An den vorhandenen Aufbau anpassen (`CaptionForm`, `SectionPanel`, `CheckGrid`, Layout-Helfer). Hauptfenster und Infobereich-Prozess tauschen Zustand über eine lokale Verbindung aus (z. B. Named Pipe); das Hauptfenster führt Jobs nicht selbst aus, wenn der Infobereich-Prozess läuft, sondern beauftragt ihn.*

**AN-91 Einrichtungsassistent für Ziele.** Ziel hinzufügen: Typ wählen → bei Cloud Anmeldung im Browser (über rclone) → Ordner wählen → Verbindungstest. Bei Google Drive Anleitung für eine eigene Client-ID anbieten (die gemeinsame von rclone ist oft gedrosselt). Die Anleitung muss sagen, die Google-App auf „In Produktion“ zu stellen – im Status „Testen“ laufen die Anmeldungen nach 7 Tagen ab und Sicherungen brechen still ab. Abgelaufene Anmeldungen (alle Anbieter) als eigener, klar benannter Fehler mit „Neu anmelden“-Knopf.
*Hinweis: `rclone config create <name> <typ> …` mit Browser-Anmeldung; SharePoint über den OneDrive-Typ von rclone (Site/Bibliothek wählen). In Firmenumgebungen kann die IT fremde Apps sperren – verständliche Fehlermeldung.*

**AN-92 Kommandozeile.** Erweiterung der vorhandenen Testmodi, z. B. `--cli job <Name> [ziel=…] [dryrun=1]`, `--cli restore <Name> stand=… pfad=… nach=…`, `--cli check <Name>`. Rückgabewerte wie bei den vorhandenen CLI-Funktionen.

**AN-93 Probelauf.** Je Job „Probelauf“: zeigt, was übertragen, versioniert, gelöscht würde, ohne etwas zu ändern.
*Hinweis: rclone `--dry-run`, restic `backup --dry-run`.*

**AN-94 Sprachen.** Alle neuen Texte über `L.T`/`L.F`, Deutsch und Englisch; nach Textänderungen `tools\lang.ps1` ausführen und `lang\en.txt` ergänzen. Englische Fehlermeldungen von rclone/restic: häufige übersetzen, seltene im Original anzeigen.

### 5.10 Auslieferung

**AN-95 Mitgelieferte Werkzeuge.** rclone.exe und restic.exe (Windows, 64 Bit) liegen in einem Unterordner `tools` neben der exe; ihre Lizenztexte werden mitgeliefert. Versionen fest im Build hinterlegt; der Build lädt sie von den offiziellen Quellen und prüft die SHA-256-Prüfsumme. Die Binärdateien werden **nicht** ins Git-Repository eingecheckt.
*Hinweis: rclone ca. 65 MB, restic ca. 25 MB. Der Aktualisierungsweg ist „neue Version eintragen, Build, testen“ (ca. 0,5–1 PT/Jahr). Virenscanner melden rclone gelegentlich fälschlich – im LIESMICH erwähnen.*

**AN-96 Öffentliches Repository.** Keine Pfade, Kontonamen, Kennwörter oder Testdaten des Nutzers in Code, Tests oder Dokumentation einchecken.

## 6. Aufwand (Schätzung, ±50 %)

| Baustein | PT |
|---|---|
| rclone-Anbindung, Einrichtungsassistent, Zugangsdaten | 6–10 |
| restic-Anbindung, Notfallblatt | 5–8 |
| Infobereich, Zeitplan, Nachholen, Anstecken, Energiesparen | 4–6 |
| Job-Verwaltung und Oberfläche „Sichern“ | 4–6 |
| Wiederherstellen inkl. Zeitleiste | 4–6 |
| Regeln, Ersatzziel, Nachladen | 3–5 |
| Prüfung, Massenänderungsschutz | 3–5 |
| Protokoll, Meldungen, E-Mail | 2–3 |
| Schutz vor Schadsoftware (Schutzstufen, Selbsttest, Wechsellaufwerke, WORM-Ziele) | 5–8 |
| Build/Auslieferung, Sprachen, Tests | 2–4 |
| **Summe Version 1** | **ca. 38–61** |

Zum Vergleich: Das heutige Programm hat ca. 8.900 Zeilen; Version 1 fügt geschätzt 5.000–8.000 Zeilen hinzu.

## 7. Empfohlene Reihenfolge der Umsetzung

Jede Stufe für sich nutzbar und testbar:
1. **Kern:** Job-Modell, rclone normales Format zu lokalem Ziel/NAS, Protokoll, CLI `job`. → erster echter Nutzen.
2. Cloud-Ziele (Einrichtungsassistent), Erstsicherung/Fortsetzen.
3. Sicherungsformat (restic), Notfallblatt.
4. Infobereich, Zeitplan, Nachholen, Anstecken.
5. Wiederherstellen mit Zeitleiste.
6. Prüfung, Massenänderungsschutz, Regeln, Ersatzziel, Nachladen.
7. E-Mail, Feinschliff, Sprachen.

## 8. Ausbaustufen danach
- Synchronisation in beide Richtungen (rclone `bisync`) mit Konfliktanzeige – ca. 4–7 PT.
- iCloud (über den iCloud-für-Windows-Ordner, ohne Upload-Nachweis).
- Weitere Regeltypen nach Bedarf.

## 9. Offene Fragen an den Autor
1. ~~Schutz der Sicherungen vor Schadsoftware?~~ → Ja, Muss (AN-65), WORM über AWS S3, Backblaze B2, Hetzner.
2. ~~Dateianzahl?~~ → Kernordner 46.176 Dateien / 104 GB, Rest unverändert; zweistufiger Abgleich (AN-14).
3. ~~E-Mail-Anbieter?~~ → Gmail, SMTP mit App-Kennwort (AN-83).

Alle Fragen sind beantwortet. Offen sind nur noch die in den Anforderungen markierten Punkte „vor Umsetzung prüfen“.

## 10. Dem Umsetzer überlassen
Interne Klassenaufteilung; genaues Layout der Dialoge im vorhandenen Stil; Format der Job- und Indexdateien; Steuerung von rclone über Kommandozeile mit JSON-Log oder über dessen Fernsteuerungs-Schnittstelle (`rcd`); konkrete Texte von Meldungen.
