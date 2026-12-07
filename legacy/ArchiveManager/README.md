# CSS ArchiveManager

Windows-Programm, das Datenbestände auf die Archivierung vorbereitet – in der Cloud (OneDrive, SharePoint, Google Drive, Dropbox, iCloud), auf einem NAS oder auf einem anderen Dateisystem.

Es findet vorab, was beim Hochladen oder Kopieren zu Fehlern führt, erklärt es und behebt es auf Wunsch:

- **Prüfen:** Archivprobleme (Datenmüll, unzulässige Namen, überlange Pfade und Namen, übergroße Dateien, überfüllte und zu tief verschachtelte Ordner, leere Ordner, OneDrive-Platzhalter), Dateien mit Kennwort oder Schäden, Verweise auf Dateien
- **Bereinigen:** Datenmüll, leere Ordner, inhaltlich gleiche Dateien (SHA-256), übergroße Dateien
- **Umbenennen:** Namen reparieren, überlange Pfade und Dateinamen sinnerhaltend kürzen – auf Wunsch mit Anpassung der Verweise in Office-Dokumenten
- **Nachweis:** Prüfsummenliste erstellen und gegen sie prüfen
- **Zurücknehmen:** Jede Änderung wird in einer CSV-Datei protokolliert und lässt sich zurücknehmen (außer endgültig gelöschte Dateien)

Oberfläche in Deutsch, Englisch, Französisch, Ukrainisch, Polnisch, Serbisch, Spanisch und Italienisch.

## Bauen

Keine Installation nötig – der C#-Compiler des .NET Framework 4.x ist in Windows enthalten:

```
build.cmd
```

Ergebnis: `CSS ArchiveManager.exe` im Projektordner.

## Sprachdateien

Die Texte stehen in `lang\<Sprache>.txt` (Format `Nummer<TAB>Text`) und werden beim Bauen in die exe eingebettet. Nach Änderungen an deutschen Texten im Quelltext:

```
powershell -ExecutionPolicy Bypass -File tools\lang.ps1
```

Das schreibt `lang\de.txt` fort und meldet fehlende Übersetzungen. Technische Zeichenketten, die nicht übersetzt werden, stehen in `lang\skip.txt`.

## Autor und Nutzung

cyberknud – Freeware: private und geschäftliche Nutzung und Weitergabe ohne Einschränkung. Nutzung auf eigene Verantwortung; vor jeder Änderung eine geprüfte Datensicherung anlegen. Die vollständigen Bedingungen und der Haftungsausschluss stehen im Programm unter ⓘ.
