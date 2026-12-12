# CSS ArchiveManager

Windows-Programm, das Datenbestände auf die Archivierung vorbereitet – in der Cloud (OneDrive, SharePoint, Google Drive, Dropbox, iCloud), auf einem NAS oder auf einem anderen Dateisystem.

Es findet vorab, was beim Hochladen oder Kopieren zu Fehlern führt, erklärt es und behebt es auf Wunsch:

- **Audit:** alles, was am Archivziel Probleme macht (Datenmüll, unzulässige Namen, überlange Pfade und Namen, übergroße Dateien, überfüllte und zu tief verschachtelte Ordner, leere Ordner, OneDrive-Platzhalter) – mit einstellbaren Audit-Kriterien (Archivziele, Grenzwerte, Profile), auf Wunsch mit Zugriffsprüfung jeder Datei
- **Prüfen:** Dateien mit Kennwort oder Schäden, Verweise auf Dateien
- **Bereinigen:** Datenmüll, leere Ordner, inhaltlich gleiche Dateien (SHA-256), übergroße Dateien
- **Umbenennen:** Namen reparieren, überlange Pfade und Dateinamen sinnerhaltend kürzen – mit einer im Programm gepflegten Abkürzungsliste, auf Wunsch mit Anpassung der Verweise in Office-Dokumenten und mit KI-Unterstützung (Claude von Anthropic) für Namen, die sich mit den Regeln nur durch Abschneiden kürzen ließen
- **Nachweis:** Prüfsummenliste erstellen und gegen sie prüfen
- **Zurücknehmen:** Jede Änderung wird in einer CSV-Datei protokolliert und lässt sich zurücknehmen (außer endgültig gelöschte Dateien)

Oberfläche in Deutsch und Englisch.

## Voraussetzungen

- Windows 10 oder 11 mit der **.NET 10 Desktop Runtime** (fehlt sie, weist Windows beim Start darauf hin)
- Für die KI-Kürzung: ein eigener API-Schlüssel aus der Claude Console (platform.claude.com), einzutragen im Programm unter dem Zahnrad (der Schlüssel wird dabei bei Anthropic geprüft), oder die Umgebungsvariable `ANTHROPIC_API_KEY`. Vor jedem Senden fragt das Programm nach (abschaltbar unter dem Zahnrad); übertragen werden nur die betroffenen Namen, der jeweilige Ordnername und die eingeschalteten Abkürzungen, keine Dateiinhalte und keine vollständigen Pfade.

## Abkürzungen

Die Abkürzungsliste für das Kürzen überlanger Namen wird im Programm gepflegt (Link „Abkürzungen…“ neben der Funktion, Zahnrad oder Vorschlagsfenster) und in der Einstellungsdatei `CSS ArchiveManager.ini` neben der exe gespeichert. Sie enthält Abkürzungen (Langform → Kurzform) und Wörter, die beim Kürzen ersatzlos wegfallen dürfen (Art „weglassen“) – beides greift nur bei Namen, die zu lang sind. Import und Export nutzen eine Textdatei mit Zeilen `Langform=Kurzform` (leere Kurzform = weglassen, `#` = Kommentar). Eine `abkuerzungen.txt` aus Versionen vor 1.6 übernimmt das Programm beim ersten Start einmalig und benennt sie in `abkuerzungen (übernommen).txt` um.

Der **Ideenspeicher** (Registerkarte „Ideen“) zählt nach jedem Einlesen die langen Wörter aller eingelesenen Ordner und zeigt, welche am häufigsten in zu langen Namen stecken. Daraus lassen sich Abkürzungen von Hand oder mit Vorschlägen von Claude übernehmen (an Claude gehen dabei nur die markierten Wörter und die eingeschalteten Abkürzungen als Vorbild). Die Zählungen liegen je Windows-Benutzer unter `%LOCALAPPDATA%\CSS ArchiveManager\Woerter`, nicht im Programmordner.

## Bauen

Mit dem .NET SDK ab Version 10:

```
build.cmd
```

Ergebnis: `CSS ArchiveManager.exe` (eine Datei) im Projektordner.

## Sichern

Der Bereich **Sichern** (Umschaltung `Prüfen | Sichern` oben im Hauptfenster) kopiert Quellordner mit Hilfe von [rclone](https://rclone.org) in ein oder mehrere Ziele. rclone und [restic](https://restic.net) (für die verschlüsselte Ablage, BSD-2-Lizenz) werden von `build.cmd` (bzw. `tools\get-tools.ps1`) geladen, per Prüfsumme geprüft und als `tools\rclone.exe` und `tools\restic.exe` neben die exe gelegt; sie sind nicht Teil des Repositorys. Alles lässt sich über die Oberfläche bedienen, die Kommandozeile (siehe unten) ist ein zweiter Weg zu denselben Aufträgen.

**Bedienung**

- **Neu …** legt einen Auftrag an: Name, Quellen, Ziele, Ausschlüsse, Optionen. **Ziel hinzufügen** öffnet den Assistenten (Art, Ort, Ablageart, Verbindungstest, Speichern). Das Ziel heißt danach wie das Konto bzw. der Zielordner; **Umbenennen …** im Auftragsfenster ändert den Namen. Ein Ziel lässt sich nach dem Speichern nicht umbiegen; ein anderer Ort ist ein neues Ziel. Ordner wählen, anlegen und den Verbindungstest gibt es auch, während eine Sicherung läuft; nur das Anmelden eines Kontos wartet, bis sie fertig ist.
- Die Auftragsliste zeigt je Ziel den Zustand (in Ordnung, Warnungen, Fehler, Anmeldung abgelaufen, Ziel nicht erreichbar, läuft, wartet, noch nie gesichert). **Jetzt sichern**, **Probelauf** (zeigt die geplanten Änderungen, schreibt nichts) und **Abgleichlauf** (Ziel vollständig mit der Quelle abgleichen) wirken auf die Auswahl; Läufe laufen nacheinander (Warteschlange), je Windows-Benutzer nur einer zugleich, auch zusammen mit `--cli job`. Abbrechen ist gefahrlos, der nächste Lauf setzt fort.
- **Verlauf** und Protokolle je Ziel, **Ziel öffnen** (Explorer bzw. Webseite des Anbieters), **Verbundene Konten …** (Cloud-Konten neu anmelden oder abmelden).
- Löschen eines Auftrags löscht nie Daten an den Zielen.

**Zielarten:** lokaler Ordner, Netzlaufwerk (ein Laufwerksbuchstabe wird in den UNC-Pfad umgeschrieben), Dropbox, OneDrive (privat und geschäftlich) und Google Drive. Cloud-Ziele melden sich im Browser an; für Google Drive führt der Assistent durch das Anlegen einer eigenen Client-ID (empfohlen, weil rclones gemeinsame ID 2026 eingestellt wird). Die Anmeldedaten liegen verschlüsselt im Datenordner (Kennwort zufällig, per Windows-Benutzerschutz abgelegt). Es gibt keine Verschlüsselung der Dateien selbst: Bei Cloud-Zielen kann der Anbieter sie lesen.

**Ablagearten** (je Ziel wählbar)

- **mit Zeitreise:** das Ziel hält den aktuellen Stand und hebt ältere Fassungen geänderter und gelöschter Dateien auf (Aufbau unten).
- **Spiegel:** das Ziel ist eine genaue Lesekopie: `<Ziel>\<Quellname>\…`, dazu nur die Datei `_ArchiveManager-Spiegel.txt`. In der Quelle Gelöschtes wird am Ziel gelöscht, es gibt keine Versionen. **Ein Spiegel ist keine Sicherung:** Was in der Quelle gelöscht oder beschädigt wird, ist nach dem nächsten Lauf auch im Spiegel so. Für Cloud-Spiegel den Ordner beim Anbieter nur mit Leserechten teilen. Ein Auftrag ohne Ziel mit Zeitreise zeigt dazu einen Hinweis.

**Vergleichsansicht:** „Vergleichen …“ auf einer Zielzeile zeigt Quelle und aktuellen Stand am Ziel nebeneinander (gleich, nur Quelle, nur Ziel, verschieden; Größe und Zeit mit 2 s Toleranz, kein Inhaltsvergleich). Die Ansicht liest nur. **Kopie holen** (F5) kopiert markierte Dateien oder Ordner vom Ziel in einen wählbaren lokalen Ordner, der nicht in einer Quelle und nicht im Ziel liegen darf; vorhandene Dateien werden nie überschrieben (neuer Name mit „ (2)“).

**Datenordner:** `%APPDATA%\CSS ArchiveManager` (mit `data=<Ordner>` lässt sich ein anderer nehmen) enthält `jobs.json` (Aufträge), `konten.json` (Cloud-Konten ohne Anmeldedaten), `rclone.conf` und `rclone.pass` (Cloud-Anmeldungen, verschlüsselt), `rclone-lokal.conf`, den lokalen Stand je Ziel (`stand\`) und die Protokolle (`protokolle\<Auftrags-Id>\`). Aufträge lassen sich in der Oberfläche anlegen; die Datei kann auch von Hand geschrieben werden. Beispiel mit Platzhalterpfaden (`Kind`: `Local`, `Network`, `Dropbox`, `OneDrive`, `GoogleDrive`; `Mode`: `TimeTravel` oder `Mirror`; bei Cloud-Zielen ist `Remote` der Name des Kontos in der Konfiguration und `Path` der Ordner beim Anbieter, die Anmeldung selbst gehört in den Assistenten):

```json
[
  {
    "Id": "a1b2c3d4",
    "Name": "Archiv",
    "Sources": [ { "Path": "D:\\Archiv", "Name": "Archiv" } ],
    "Targets": [
      { "Id": "e5f6a7b8", "Name": "USB", "Path": "E:\\Sicherung", "Kind": "Local", "Remote": "", "Mode": "TimeTravel" }
    ],
    "Direction": "OneWay",
    "Excludes": [],
    "ExcludeJunk": true,
    "DownloadOnline": false,
    "Hash": true,
    "Active": true
  }
]
```

Dateien aus Version 1.7 (Quellen als Pfadtexte, Ziele ohne `Kind`) liest das Programm weiter.

**Kommandozeile**

```
"CSS ArchiveManager.exe" --cli job <Name|Id> [ziel=<Name|Id>] [full=1] [dryrun=1] [data=<Ordner>] [lang=de|en]
```

- Ohne `ziel=` werden alle Ziele des Auftrags nacheinander gesichert.
- `dryrun=1`: Probelauf, es wird nichts geschrieben; das Protokoll listet die geplanten Änderungen.
- `full=1`: Abgleichlauf (Ziel wird mit der Quelle abgeglichen). Ein Abgleich läuft auch von selbst, wenn noch kein lokaler Stand existiert oder ein abgebrochener Abgleich fortgesetzt wird.
- Die Pfade der Protokolle werden auf stdout ausgegeben.
- Jeder Auftrag braucht einen eigenen Zielordner: `_archivemanager\job.txt` (Spiegel: `_ArchiveManager-Spiegel.txt`) hält fest, zu welchem Auftrag ein Ziel gehört; ein anderer Auftrag bricht dort ab (Rückgabewert 13), ohne etwas zu verändern.

Rückgabewerte:

| Wert | Bedeutung |
|------|-----------|
| 0 | alle Ziele ohne Beanstandung gesichert |
| 3 | Auftrag (oder Ziel) nicht gefunden |
| 4 | `tools\rclone.exe` fehlt, oder der Auftrag hat ein verschlüsseltes Ziel und `tools\restic.exe` fehlt |
| 5 | `jobs.json` ist nicht lesbar |
| 13 | mindestens ein Ziel mit Warnungen oder Fehlern |
| 14 | mindestens ein Ziel nicht erreichbar |
| 15 | es läuft bereits ein Lauf (Oberfläche oder Kommandozeile) |
| 16 | Anmeldung abgelaufen oder fehlt (z. B. anderer Windows-Benutzer): in der Oberfläche „Neu anmelden“ |
| 17 | Speicher beim Anbieter voll |
| 18 | vom Unternehmen gesperrt (Firmenkonto) |
| 19 | verschlüsseltes Ziel: Notfallblatt nicht bestätigt |
| 20 | verschlüsseltes Ziel: Kennwort fehlt oder passt nicht |
| 21 | verschlüsseltes Ziel: Sicherung am Ziel fehlt oder ist eine andere |

Bei mehreren Zielen gilt der wichtigste Wert in der Reihenfolge 16 > 17 > 18 > 20 > 21 > 19 > 14 > 15 > 13 > 0; ein nicht erreichbares oder gesperrtes Ziel wird nicht verändert.

Aufbau des Ziels mit Zeitreise (die Ordnernamen sind immer deutsch):

```
<Ziel>\aktuell\<Quelle>\…               aktueller Stand
<Ziel>\versionen\<JJJJ-MM-TT_HHMMSS>\<Quelle>\…   ältere Fassungen, nach Lauf geordnet
<Ziel>\_archivemanager\staende\         Stand je Lauf (welche Datei zu welchem Stand gehörte)
<Ziel>\_archivemanager\verschoben\      was ein Lauf nach versionen verschoben hat
<Ziel>\_archivemanager\protokolle\      Protokoll je Lauf
<Ziel>\_archivemanager\job.txt          zu welchem Auftrag das Ziel gehört
<Ziel>\LIESMICH.txt                     Erklärung zum Wiederherstellen ohne Programm
```

Protokolle liegen außerdem lokal unter `<Datenordner>\protokolle\<Auftrags-Id>\`; bei Spiegeln nur dort. Eine Anleitung zum Prüfen mit echten Cloud-Konten steht in `docs\Pruefliste-Cloud-Ziele.md`.

## Sprachdateien

Die Texte stehen in `lang\<Sprache>.txt` (Format `Nummer<TAB>Text`) und werden beim Bauen in die exe eingebettet. Nach Änderungen an deutschen Texten im Quelltext:

```
powershell -ExecutionPolicy Bypass -File tools\lang.ps1
```

Das schreibt `lang\de.txt` fort und meldet fehlende englische Übersetzungen (`lang\en.txt`). Technische Zeichenketten, die nicht übersetzt werden, stehen in `lang\skip.txt`. `lang\legacy.txt` ist keine Sprachdatei: Sie enthält nur die Wörter der bis Version 1.3.1 angebotenen Sprachen, damit „Rückgängig“ ältere Ergebnisdateien weiter lesen kann.

## Autor und Nutzung

cyberknud – Freeware: private und geschäftliche Nutzung und Weitergabe ohne Einschränkung. Nutzung auf eigene Verantwortung; vor jeder Änderung eine geprüfte Datensicherung anlegen. Die vollständigen Bedingungen und der Haftungsausschluss stehen im Programm unter ⓘ.
