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

## Sichern (Vorschau, Kommandozeile)

Vorschau auf die Sicherung: Noch ohne Oberfläche, nur über die Kommandozeile. Sie kopiert Quellordner mit Hilfe von [rclone](https://rclone.org) in ein Ziel und hebt dabei ältere Fassungen geänderter und gelöschter Dateien auf. rclone wird von `build.cmd` (bzw. `tools\get-tools.ps1`) geladen, per Prüfsumme geprüft und als `tools\rclone.exe` neben die exe gelegt; es ist nicht Teil des Repositorys.

Die Aufträge stehen in `jobs.json` im Datenordner `%APPDATA%\CSS ArchiveManager` (mit `data=<Ordner>` lässt sich ein anderer Ordner nehmen). Beispiel mit Platzhalterpfaden:

```json
[
  {
    "Id": "a1b2c3d4",
    "Name": "Archiv",
    "Sources": [ "D:\\Archiv" ],
    "Targets": [ { "Id": "e5f6a7b8", "Name": "USB", "Path": "E:\\Sicherung" } ],
    "Format": "Files",
    "Direction": "OneWay",
    "Excludes": [],
    "ExcludeJunk": true,
    "DownloadOnline": false,
    "Hash": true,
    "Active": true
  }
]
```

Aufruf:

```
"CSS ArchiveManager.exe" --cli job <Name|Id> [ziel=<Name|Id>] [full=1] [dryrun=1] [data=<Ordner>] [lang=de|en]
```

- Ohne `ziel=` werden alle Ziele des Auftrags nacheinander gesichert.
- `dryrun=1`: Probelauf, es wird nichts geschrieben; das Protokoll listet die geplanten Änderungen.
- `full=1`: Abgleichlauf (Ziel wird mit der Quelle abgeglichen). Ein Abgleich läuft auch von selbst, wenn noch kein lokaler Stand existiert oder ein abgebrochener Abgleich fortgesetzt wird.
- Die Pfade der Protokolle werden auf stdout ausgegeben.
- Jeder Auftrag braucht einen eigenen Zielordner: `_archivemanager\job.txt` hält fest, zu welchem Auftrag ein Ziel gehört; ein anderer Auftrag bricht dort ab (Rückgabewert 13), ohne etwas zu verändern.

Rückgabewerte:

| Wert | Bedeutung |
|------|-----------|
| 0 | alle Ziele ohne Beanstandung gesichert |
| 3 | Auftrag (oder Ziel) nicht gefunden |
| 4 | `tools\rclone.exe` fehlt |
| 5 | `jobs.json` ist nicht lesbar |
| 13 | mindestens ein Ziel mit Warnungen oder Fehlern |
| 14 | mindestens ein Ziel nicht erreichbar (hat Vorrang vor 13); dann wird nichts verändert |

Aufbau des Ziels (die Ordnernamen sind immer deutsch):

```
<Ziel>\aktuell\<Quelle>\…               aktueller Stand
<Ziel>\versionen\<JJJJ-MM-TT_HHMMSS>\<Quelle>\…   ältere Fassungen, nach Lauf geordnet
<Ziel>\_archivemanager\staende\         Stand je Lauf (welche Datei zu welchem Stand gehörte)
<Ziel>\_archivemanager\verschoben\      was ein Lauf nach versionen verschoben hat
<Ziel>\_archivemanager\protokolle\      Protokoll je Lauf
<Ziel>\_archivemanager\job.txt          zu welchem Auftrag das Ziel gehört
<Ziel>\LIESMICH.txt                     Erklärung zum Wiederherstellen ohne Programm
```

Protokolle liegen außerdem lokal unter `<Datenordner>\protokolle\<Auftrags-Id>\`.

## Sprachdateien

Die Texte stehen in `lang\<Sprache>.txt` (Format `Nummer<TAB>Text`) und werden beim Bauen in die exe eingebettet. Nach Änderungen an deutschen Texten im Quelltext:

```
powershell -ExecutionPolicy Bypass -File tools\lang.ps1
```

Das schreibt `lang\de.txt` fort und meldet fehlende englische Übersetzungen (`lang\en.txt`). Technische Zeichenketten, die nicht übersetzt werden, stehen in `lang\skip.txt`. `lang\legacy.txt` ist keine Sprachdatei: Sie enthält nur die Wörter der bis Version 1.3.1 angebotenen Sprachen, damit „Rückgängig“ ältere Ergebnisdateien weiter lesen kann.

## Autor und Nutzung

cyberknud – Freeware: private und geschäftliche Nutzung und Weitergabe ohne Einschränkung. Nutzung auf eigene Verantwortung; vor jeder Änderung eine geprüfte Datensicherung anlegen. Die vollständigen Bedingungen und der Haftungsausschluss stehen im Programm unter ⓘ.
