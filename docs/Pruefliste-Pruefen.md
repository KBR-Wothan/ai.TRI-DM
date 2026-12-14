# Prüfliste „Resilienz › Prüfen“ (U3, Teil 1+2: Audit, Bereinigen, Umbenennen, Kürzen) – Test von Hand

Nur unter Windows. Teil 1 liest nur; Teil 2 (Abschnitt D) ändert Dateien – nur im Testordner prüfen. Nachweis (Prüfsummen) folgt.

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `CheckRunTests`, `CheckActionsTests`, `ArchiveTargetsTests`, `CheckCommandsTests`,
`ContextMenuTests`, `TitleBarTests`). Einen Testordner anlegen mit: einer Datei mit sehr langem Namen (> 50 Zeichen ohne Endung), einem
tief verschachtelten Pfad (> 260 Zeichen), `Thumbs.db`, einer Datei mit `~$` am Anfang und einem Unterordner mit vielen Dateien.

## A. Auslösen

- [ ] Rechtsklick auf **einen Ordner**: Menü enthält „Prüfen (Archivtauglichkeit) …“; das Prüffenster prüft genau diesen Ordner.
- [ ] **Mehrere markierte Ordner und Dateien** (Einfg bzw. Strg+Klick), Rechtsklick auf einen markierten: „Prüfen …“ prüft alle markierten.
      Kopfzeile „Geprüft werden N Einträge: …“, Tooltip zeigt alle Pfade.
- [ ] Rechtsklick auf **eine einzelne Datei**: nur deren Befunde (keine Befunde der Nachbardateien).
- [ ] Rechtsklick auf freie Fläche: „Ordner prüfen (Archivtauglichkeit) …“ prüft den Ordner des Tabs.
- [ ] Bereichsleiste „Resilienz ▾“: beide Prüfen-Einträge vorhanden, „Daten sichern“ ausgegraut (kommt noch).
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

## D. Bereinigen, Umbenennen, Kürzen (Teil 2)

Zusätzlich im Testordner: eine Datei `Angebot .pdf` (Leerzeichen vor dem Punkt) bzw. ein Name mit Punkt am Ende, `~$Test.docx`.

- [ ] **Abkürzungen (einmalig):** Beim ersten „Namen kürzen …“ stehen danach in Einstellungen → Benennung die 35 Werks-Abkürzungen
      des ArchiveManagers als Begriffe (z. B. `Rechnung → Rg`); eigene Einträge unverändert. Erneutes Kürzen fügt nichts doppelt hinzu,
      auch nicht nach dem Löschen eines Werksbegriffs.
- [ ] **Bereinigen …:** Rückfrage nennt die Anzahl; „Verschieben“ legt die Datenmüll-Dateien in
      `<Einstellungsordner>\Pruefen\Quarantaene\<Datum_Uhrzeit>\…` ab, die Liste wird neu geprüft.
- [ ] **Namen reparieren …:** Vorschlagsfenster zeigt `Angebot .pdf → Angebot.pdf` mit Grund; „Umbenennen“ führt aus.
- [ ] **Namen kürzen … / Pfade kürzen …:** Vorschläge nutzen zuerst die Begriffe aus Benennung, dann Füllwörter (der, und …).
      Nicht kürzbare stehen ohne Haken mit „bitte manuell“.
- [ ] Vorschlagsfenster: „Neu“ von Hand ändern – unzulässige Zeichen werden ersetzt; Haken an/aus, „Alle“/„Keine“, Zähler „N von M gewählt“.
- [ ] „KI beim Kürzen“ (nur mit eingerichteter KI aktiv): Zustimmungsabfrage wie beim Kürzen in Jobs; Vorschläge mit Herkunft „KI“.
- [ ] Nach jeder Aktion: Statuszeile „…: N erledigt, N übersprungen, N Fehler“, Dateimanager zeigt die neuen Namen ohne F5.
- [ ] **Rückgängig** im Hauptfenster (Strg+Z bzw. Menü) nimmt die ganze Aktion als einen Schritt zurück – auch das Bereinigen
      (Dateien kommen aus der Quarantäne zurück).
- [ ] Gesperrte Datei (in Word geöffnet) beim Umbenennen: zählt als Fehler, Rest läuft durch.
- [ ] Englisch: Vorschlagsfenster und Rückfragen vollständig englisch.
