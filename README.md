# ai.TRI DATAmanager

**ai.TRI DM** – ein Dateimanager mit zwei Panels im Stil der Commander-Programme, mit KI-gestützten Komfortfunktionen. Er vereint die beliebtesten Funktionen bekannter Commander-Programme mit Befehlspalette, Schnellsprung und Filter durch Lostippen, ist vollständig mit der Tastatur bedienbar und läuft ohne Installation aus einem Ordner.

Der Name geht auf Eitri zurück, den Zwergenschmied der nordischen Sage – ein Werkzeug, das Dateien bearbeitet und sicher verwahrt.

## Stand

**Stand 1 (Version 0.1.0) liegt vor:** der Commander mit Panels, Tastatur, Befehlspalette und Dateioperationen (Einzelheiten unten). Jeder weitere Stand ist für sich nutzbar und wird hier veröffentlicht. Geplant sind:

2. Rückgängig, Mehrfach-Umbenennen, Betrachter, Schnellansicht, externe Betrachter und Editor. **KI-Grundlage** (Anbieter, Nachfrage, Verbrauch) mit Befehlspalette in Alltagssprache, Muster aus Sprache, Umbenennen nach Beispiel und Namen aus dem Inhalt.
3. **Belegeingang:** Scans aus einem Eingangsordner prüfen, durchsuchbar machen, von der KI benennen und dem Archiv zuordnen lassen; dazu Jobs mit Zeitplan und Infobereich-Betrieb.
4. Suche, flache Ansicht, Ordnervergleich und Angleichen. **KI:** Zusammenfassen, Ordner aufräumen, Fehler erklären.
5. zip-Archive, Ordnergrößen, Prüfsummen, Terminal, Kontextmenü, Eigenschaften, Feinschliff. **KI:** MCP-Server. *Ende Version 1.*
6. Bereich **„Prüfen“**: alle Funktionen des heutigen ArchiveManagers.
7. Bereich **„Sichern“**: Sicherung mit Aufträgen, Cloud-Zielen, Spiegeln und Vergleichsansicht.

Im Repository liegen in `docs/superpowers/`:

- [Konzept ai.TRI DATAmanager](docs/superpowers/specs/2026-12-09-dateimanager-design.md) – Gesamtkonzept mit den geplanten Zwischenständen
- [Konzept Belegeingang](docs/superpowers/specs/2026-12-10-belegeingang-design.md) – vom Scanner ins Archiv: Prüfung, Texterkennung, Benennung und Ablage mit KI
- [Bauplan Stand 1](docs/superpowers/plans/2026-12-09-aitri-stand-1.md)

Geplant sind drei Bereiche: **Dateien** (der Commander), **Prüfen** und **Sichern**. Prüfen und Sichern übernehmen die Funktionen des bisherigen [CSS ArchiveManager](https://github.com/KBR-Wothan/CSS-ArchiveManager), der danach in ai.TRI aufgeht.

## Technik

Windows 10/11 zuerst, so gebaut, dass eine spätere macOS-Fassung einfach möglich ist: .NET 10, Avalonia, portabler Ordner ohne Installation, Deutsch und Englisch.

## Stand 1 (Version 0.1.0)

Der Commander: zwei Panels mit Tabs, Filter durch Lostippen, Schnellsprung zu besuchten Ordnern, Favoriten, Befehlspalette,
Befehlszeile, Kopieren/Verschieben/Löschen als Aufträge mit Warteschlange, Ziehen und Ablegen, Einstellungen und frei belegbare
Tasten. Oberfläche hell oder dunkel, Deutsch oder Englisch.

Noch **nicht** enthalten – das bringen die oben genannten Stände: unter anderem Rückgängig, Mehrfach-Umbenennen, Betrachter und
KI (Stand 2), Belegeingang (Stand 3), Suche, flache Ansicht und Ordnervergleich (Stand 4), zip, Terminal-hier-Befehl,
Verknüpfungen und Eigenschaften (Stand 5). Eingabe auf einem Archiv öffnet es mit dem Standardprogramm.

## Voraussetzung

- Windows 10 oder 11, 64 Bit
- **.NET 10 Runtime (x64)** – die „.NET Runtime“ genügt, die „.NET Desktop Runtime“ enthält sie ebenfalls:
  <https://dotnet.microsoft.com/download/dotnet/10.0>
- Zum Bauen: .NET 10 SDK

## Start

1. `ai.TRI-<Version>-win-x64.zip` herunterladen. Wer mag, vergleicht die Prüfsumme mit der auf der Release-Seite
   (PowerShell: `Get-FileHash ai.TRI-0.1.0-win-x64.zip -Algorithm SHA256`).
2. Entpacken – an einen beliebigen Ort, auch auf einen USB-Stick. Es gibt keinen Installer und keine Einträge in der Registry.
3. `ai.TRI.exe` im Ordner `ai.TRI` starten.

**Hinweis „unbekannter Herausgeber“:** Das Programm ist nicht signiert. Windows SmartScreen meldet deshalb beim ersten Start
„Der Computer wurde durch Windows geschützt“. Mit **Weitere Informationen → Trotzdem ausführen** startet es. Wer der Datei nicht
traut, baut das Programm aus dem Quelltext selbst (siehe *Bauen*).

Entfernen: den Ordner löschen (und, falls benutzt, `%APPDATA%\ai.TRI`).

## Einstellungen (portabel)

Die Einstellungen liegen dort, wo das Programm schreiben darf:

| Fall | Ort |
|---|---|
| Programmordner beschreibbar (z. B. USB-Stick, eigener Ordner) | `<Programmordner>\Einstellungen` |
| Programmordner schreibgeschützt (z. B. unter `C:\Program Files`) | `%APPDATA%\ai.TRI` |
| Datei `portable.txt` neben `ai.TRI.exe` | immer `<Programmordner>\Einstellungen`; ist er nicht beschreibbar, werden die Einstellungen nicht gespeichert (Hinweis beim Start) |

Dateien: `settings.json` (Einstellungen), `session.json` (Fenster und Tabs), `keys.json` (eigene Tastenbelegung),
`favorites.json` und `visits.json` (besuchte Ordner für den Schnellsprung). Den Ort zeigt auch das Einstellungsfenster (Strg+,).

## Bedienung

- **Zwei Panels**; das aktive hat einen farbigen Rahmen, **Tab** wechselt. Jedes Panel hat eigene Tabs (Strg+T, Strg+W, Strg+Tab).
- **Eingabe** öffnet einen Ordner (eine Datei mit dem Standardprogramm), **Rücktaste** geht eine Ebene nach oben.
- **Lostippen filtert** die Liste: einfach Buchstaben tippen; Rücktaste löscht ein Zeichen, **Esc** leert den Filter.
  Alt+Buchstabe springt zum nächsten Eintrag mit diesem Anfangsbuchstaben, ohne zu filtern.
- **Markieren** mit Einfg oder Leertaste (der Cursor rückt weiter), nach Muster mit Num + / Num -, umkehren mit Num *.
  Befehle wirken auf die markierten Einträge, sonst auf den unter dem Cursor.
- **Befehlspalette Strg+P**: jeden Befehl per Name finden und ausführen; daneben steht seine Taste.
- **Schnellsprung Strg+G** zu häufig und zuletzt besuchten Ordnern; **Favoriten** bearbeiten mit Strg+D, aufrufen mit
  Alt+1 … Alt+9.
- **Kopieren F5 / Verschieben F6** in das andere Panel: Ziel und Optionen im Dialog, dann mit Eingabe in die Warteschlange oder mit
  Alt+S sofort parallel. Fortschritt, Anhalten und Abbrechen in der Auftragsanzeige (Strg+J). Bei Konflikten fragt der Auftrag nach:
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
- **Einstellungen Strg+,**: Thema (hell, dunkel, wie das System), Sprache, Schrift und Größe, kompakte Zeilen, versteckte Dateien,
  Rückfrage beim Papierkorb, Vorgaben für Kopieren und Verschieben. Spalten wählt der Befehl „Spalten wählen“.
- **Tastenbelegung** (Befehlspalette → „Tastenbelegung“): jede Taste änderbar, Vorlagen „Commander“ und „Mac-tauglich“, Export und
  Import als JSON.

## Tastenübersicht (Vorlage „Commander“)

Befehle ohne Taste erreicht man über die Befehlspalette (Strg+P). Strg+1, Strg+2 und Strg+3 sind für die späteren Bereiche
reserviert.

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
| Besuchsverlauf löschen | – |
| Panel wechseln | Tab |
| Seiten tauschen | Strg+U |
| Neuer Tab / Tab schließen | Strg+T / Strg+W |
| Nächster / voriger Tab | Strg+Tab / Strg+Umschalt+Tab |
| Versteckte Dateien ein/aus | Strg+H |
| Nach Name / Endung / Datum / Größe sortieren (nochmals: umgekehrt) | Strg+F3 / Strg+F4 / Strg+F5 / Strg+F6 |
| Spalten wählen | – |
| Markieren | Einfg, Leertaste |
| Nach Muster markieren / Markierung aufheben | Num + / Num - |
| Markierung umkehren | Num * |
| Alles / nichts markieren | Strg+A / Strg+Umschalt+A |
| Befehlszeile | Strg+K |
| Namen / Pfad in Befehlszeile | Strg+Eingabe / Strg+Umschalt+Eingabe |
| Kopieren | F5 |
| Verschieben | F6 |
| Neuer Ordner | F7 |
| Neue Datei | Umschalt+F4 |
| Umbenennen | F2, Umschalt+F6 |
| In den Papierkorb | F8, Entf |
| Endgültig löschen | Umschalt+F8, Umschalt+Entf |
| Mit Standardprogramm öffnen | – (Eingabe auf einer Datei tut dasselbe) |
| Aufträge anzeigen | Strg+J |
| Alle Aufträge anhalten / fortsetzen / abbrechen | – |
| Befehlspalette | Strg+P |
| Einstellungen | Strg+, |
| Tastenbelegung | – |
| Beenden | Alt+F4 |

## Bauen

Voraussetzung: .NET 10 SDK.

```
build.cmd
```

erzeugt den portablen Ordner `publish\ai.TRI` (framework-abhängig, ReadyToRun, ohne Installer).

```
build.cmd release
```

baut das Release-Paket – nur aus dem eingecheckten Stand (sonst Abbruch): ohne Debug-Dateien, deterministisch, mit neutralen
Quellpfaden und mit Lizenzen und dieser Anleitung im Ordner (Links auf Dateien, die nur im Repository liegen, zeigen dort auf
GitHub). Jede ausgelieferte Datei muss eine eigene sein oder in `THIRD-PARTY-NOTICES.md` stehen, und jede Datei wird auf den
Windows-Benutzernamen, den Rechnernamen, Build-Pfade und UNC-Pfade durchsucht; sonst bricht der Bau ab. Ergebnis:
`publish\ai.TRI-<Version>-win-x64.zip` mit SHA-256-Prüfsumme (auch als `.sha256`-Datei).

Weitere Werkzeuge (jeweils `powershell -NoProfile -ExecutionPolicy Bypass -File …`):

- `tools\test.ps1` – alle Tests; spiegelt den Quelltext dazu in einen lokalen Ordner (nie direkt vom Netzlaufwerk).
- `tools\shots.ps1` – Bildschirmfotos des Hauptfensters (hell/dunkel, Deutsch/Englisch) über das kopflose Rendern, nach
  `%TEMP%\aitri-shots`.
- `tools\lang.ps1` – sammelt die Texte. Sie stehen im Quelltext deutsch, Englisch liegt in `src\Aitri.Core\lang\en.txt`;
  nach Textänderungen ausführen.

### Selbsttest

`ai.TRI.exe` misst sich selbst; jede Messung ist eine Zeile `name=<ms>ms <Grenze>ms ok|ZU LANGSAM`:

- `ai.TRI.exe --selftest start out=<Datei> [limit=1000]` – Zeit vom Start bis zum ersten gezeichneten Bild, danach beendet sich
  das Programm. Exit 0, sonst 1 (Grenze überschritten). Die Einstellungen werden dabei gelesen, aber nie geschrieben.
- `ai.TRI.exe --selftest perf dir=<leerer Ordner> out=<Datei>` – legt dort 100.000 leere Dateien an, misst die ersten Einträge
  (< 100 ms), das vollständige Lesen (< 2 s), Sortieren nach jedem Schlüssel und Filtern (je < 200 ms) und räumt wieder auf.
  Exit = Zahl der überschrittenen Grenzen. Einen lokalen Ordner nehmen.

Fehler (ungültige Angaben, Ordner nicht leer, Ausgabe nicht schreibbar): Exit 100. Die Prüfliste für den Test von Hand:
[docs/Pruefliste-Stand-1.md](docs/Pruefliste-Stand-1.md).

## Lizenz

MIT – siehe [LICENSE](LICENSE).

Fremdbibliotheken und ihre Lizenzen: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
