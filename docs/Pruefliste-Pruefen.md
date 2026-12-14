# Prüfliste „Resilienz › Prüfen“ (U3, Teil 1: Audit lesen) – Test von Hand

Nur unter Windows. Teil 1 liest nur und ändert nichts; Bereinigen, Umbenennen/Kürzen, Nachweis und Zurücknehmen folgen.

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `CheckRunTests`, `ArchiveTargetsTests`, `CheckCommandsTests`,
`ContextMenuTests`, `TitleBarTests`). Einen Testordner anlegen mit: einer Datei mit sehr langem Namen (> 50 Zeichen ohne Endung), einem
tief verschachtelten Pfad (> 260 Zeichen), `Thumbs.db`, einer Datei mit `~$` am Anfang und einem Unterordner mit vielen Dateien.

## A. Auslösen

- [ ] Rechtsklick auf **einen Ordner**: Menü enthält „Prüfen (Archivtauglichkeit) …“; das Prüffenster prüft genau diesen Ordner.
- [ ] **Mehrere markierte Ordner und Dateien** (Einfg bzw. Strg+Klick), Rechtsklick auf einen markierten: „Prüfen …“ prüft alle markierten.
      Kopfzeile „Geprüft werden N Einträge: …“, Tooltip zeigt alle Pfade.
- [ ] Rechtsklick auf **eine einzelne Datei**: nur deren Befunde (keine Befunde der Nachbardateien).
- [ ] Rechtsklick auf freie Fläche: „Ordner prüfen (Archivtauglichkeit) …“ prüft den Ordner des Tabs.
- [ ] Bereichsleiste „Resilienz ▾“: beide Einträge vorhanden, „Bereinigen, Umbenennen, Kürzen“ und „Daten sichern“ ausgegraut (kommt noch).
- [ ] Befehlspalette: „Prüfen“ bzw. „archiv“ findet beide Befehle.
- [ ] Prüffenster offen lassen, im Dateimanager etwas anderes wählen und erneut „Prüfen …“: dasselbe Fenster übernimmt die neue Auswahl.

## B. Ziele und Grenzwerte

- [ ] Vorgabe beim ersten Öffnen: OneDrive/SharePoint, Pfad 400, Name 50, Datei 250 GB, Ebenen 100, Elemente 9999.
- [ ] Tooltip je Archivziel zeigt die Hinweise (wie im ArchiveManager).
- [ ] „Windows“ dazu: Pfad springt auf 259; „FAT32“: Datei 4 GB; „Google Drive“: Ebenen 20. Zeile „Aus den Archivzielen: …“ nennt die Quelle.
- [ ] „macOS“ oder „Linux“: Zeile nennt „Namen über 255 Bytes“; „iCloud“: „Namen mit Punkt am Anfang“.
- [ ] „Ablage unter“ mit `Firma/Archiv/2026/`: überlange Pfade werden entsprechend früher gemeldet.
- [ ] Fenster schließen, ai.TRI neu starten: Ziele, Grenzwerte und „Ablage unter“ sind wie zuletzt (resilienz.ini im Einstellungsordner).

## C. Ergebnis

- [ ] Kopfzeile „Geprüft: … Dateien, … Ordner, … · … Befunde“ plausibel (mit Explorer-Eigenschaften vergleichen).
- [ ] Großer Ordner (Netzlaufwerk/NAS): Fortschritt läuft, „Abbrechen“ bzw. Esc bricht ab, Meldung „Abgebrochen – … unvollständig“.
- [ ] Kategorie-Filter zeigt die Anzahl je Kategorie; Auswahl filtert die Liste.
- [ ] „In Dateien zeigen“ / Doppelklick / Enter: Hauptfenster kommt nach vorn, Cursor steht auf dem Eintrag.
- [ ] „Als CSV …“: Datei öffnet sich in Excel mit Umlauten richtig (UTF-8 mit BOM), Spalten wie im ArchiveManager.
- [ ] Nicht mehr vorhandener Eintrag (zwischen Markieren und Prüfen gelöscht): Kopfzeile nennt „… nicht gefunden“, Rest wird geprüft.
- [ ] Englisch (Einstellungen → Sprache): Fenster vollständig englisch, auch Archivziele und Tooltips.
