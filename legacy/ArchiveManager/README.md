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

## Sprachdateien

Die Texte stehen in `lang\<Sprache>.txt` (Format `Nummer<TAB>Text`) und werden beim Bauen in die exe eingebettet. Nach Änderungen an deutschen Texten im Quelltext:

```
powershell -ExecutionPolicy Bypass -File tools\lang.ps1
```

Das schreibt `lang\de.txt` fort und meldet fehlende englische Übersetzungen (`lang\en.txt`). Technische Zeichenketten, die nicht übersetzt werden, stehen in `lang\skip.txt`. `lang\legacy.txt` ist keine Sprachdatei: Sie enthält nur die Wörter der bis Version 1.3.1 angebotenen Sprachen, damit „Rückgängig“ ältere Ergebnisdateien weiter lesen kann.

## Autor und Nutzung

cyberknud – Freeware: private und geschäftliche Nutzung und Weitergabe ohne Einschränkung. Nutzung auf eigene Verantwortung; vor jeder Änderung eine geprüfte Datensicherung anlegen. Die vollständigen Bedingungen und der Haftungsausschluss stehen im Programm unter ⓘ.
