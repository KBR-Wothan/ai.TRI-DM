# Prüfliste „Resilienz › Prüfen“ (U3, Teil 1–4: Audit, Bereinigen, Umbenennen, Kürzen, Nachweis, Dubletten, Verweise) – Test von Hand

Nur unter Windows. Teil 1 liest nur; Teil 2 (Abschnitt D) ändert Dateien – nur im Testordner prüfen. Verweise reparieren und übergroße Dateien verschieben folgen bei Bedarf (bis dahin: über den Dateimanager).

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `CheckRunTests`, `CheckActionsTests`, `CheckProofTests`, `ArchiveTargetsTests`, `CheckCommandsTests`,
`ContextMenuTests`, `TitleBarTests`). Einen Testordner anlegen mit: einer Datei mit sehr langem Namen (> 50 Zeichen ohne Endung), einem
tief verschachtelten Pfad (> 260 Zeichen), `Thumbs.db`, einer Datei mit `~$` am Anfang und einem Unterordner mit vielen Dateien.

## A. Auslösen

- [ ] Rechtsklick auf **einen Ordner**: Menü enthält „Prüfen (Archivtauglichkeit) …“; das Prüffenster prüft genau diesen Ordner.
- [ ] **Mehrere markierte Ordner und Dateien** (Einfg bzw. Strg+Klick), Rechtsklick auf einen markierten: „Prüfen …“ prüft alle markierten.
      Kopfzeile „Geprüft werden N Einträge: …“, Tooltip zeigt alle Pfade.
- [ ] Rechtsklick auf **eine einzelne Datei**: nur deren Befunde (keine Befunde der Nachbardateien).
- [ ] Rechtsklick auf freie Fläche: „Ordner prüfen (Archivtauglichkeit) …“ prüft den Ordner des Tabs.
- [ ] Menüleiste, Menü „Resilienz“ (Strg+6 oder Alt+R): beide Prüfen-Einträge vorhanden, „Daten sichern“ ausgegraut (kommt noch).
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
- [ ] **Kontrollkästchen (0.5.2):** Klick aufs Kästchen einer Zeile kreuzt sie an und markiert sie, ohne andere Markierungen aufzuheben;
      nochmals klicken hebt sie auf. Strg/Umschalt+Klick und Strg+A kreuzen mit an, Leertaste schaltet die Zeile mit dem Fokus um.
      Kopfkästchen: teilweise markiert = unbestimmt, Klick markiert alle, nochmals keinen; per Tab erreichbar, Leertaste schaltet. Die Zahl
      auf „Bereinigen (N)“ / „Endgültig löschen (N)“ und in der Rückfrage stimmt. Kategorie wechseln: alle Kästchen leer. Sprachausgabe nennt
      „Befund markieren: <Name>“ bzw. „Alle Befunde markieren“. Mit Tausenden Befunden bleibt das Ankreuzen flüssig.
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

## E. Gespeicherte Befundliste, Neubewertung, Nachweis (Teil 3)

- [ ] Großen Ordner prüfen, Fenster schließen, erneut „Prüfen …“ auf denselben Ordner (auch nach Neustart): Befunde erscheinen sofort,
      darüber „Stand vom … (gespeicherte Befundliste) …“. F5 bzw. „Prüfen“ liest neu ein, die Zeile verschwindet.
- [ ] Im Dateimanager in diesem Ordner etwas umbenennen oder verschieben, dann „Prüfen …“: es wird neu eingelesen (Liste verworfen).
      Änderungen durch andere Programme (Explorer) erkennt ai.TRI nicht – dann zeigt nur die Stand-Zeile, wie alt die Liste ist.
- [ ] Auswahl mit einzelnen Dateien: immer neu eingelesen (keine gespeicherte Liste).
- [ ] Nach dem Prüfen „Name“ von 50 auf 20 stellen bzw. ein Archivziel dazu nehmen: nach etwa einer halben Sekunde ändern sich die Befunde
      ohne erneutes Einlesen, Statuszeile „Mit den geänderten Grenzwerten neu bewertet …“.
- [ ] „Weitere Prüfungen ▾ → Geschützte oder beschädigte Dateien finden“: Word-Datei mit Kennwort, PDF mit Kennwort und eine in `.pdf`
      umbenannte Textdatei werden gemeldet; OneDrive-Datei „nur online“ wird nicht heruntergeladen (Hinweis in der Kopfzeile).
- [ ] „Prüfsummenliste erstellen …“: Speichern-Dialog schlägt `<Einstellungsordner>\Pruefen\Nachweise\Pruefsummen-<Ordner>-<Datum>.sha256` vor;
      Datei lässt sich mit 7-Zip (CRC SHA → Prüfen) bzw. `sha256sum -c` prüfen; Pfade zählen ab dem geprüften Ordner.
- [ ] Ordner kopieren (z. B. auf USB-Stick), dort „Mit Prüfsummenliste vergleichen …“ mit der gespeicherten Liste: 0 Abweichungen.
      Eine Datei ändern, eine löschen, eine hinzufügen: je ein Befund „verändert“, „fehlt“, „nicht in der Liste“.
- [ ] Danach F5: wieder das Audit.

## F. Leere Ordner, Dubletten, Verweise, Knopfleiste (Teil 4)

- [ ] Testordner mit `leer\auch leer`: Audit meldet „auch leer“; „Bereinigen“ nennt „1 leere Ordner …“ und verschiebt beide (der darüber
      wird dadurch leer) in die Quarantäne, nie den geprüften Ordner selbst. Rückgängig holt beide zurück.
- [ ] „Weitere Prüfungen ▾ → Inhaltlich gleiche Dateien finden“: drei gleiche Dateien unter verschiedenen Namen bilden eine Gruppe
      (Detail „Gruppe 1 · 3 gleiche Dateien …“), Kopfzeile nennt überzählige Kopien und Platz.
- [ ] Ohne Auswahl „Bereinigen“: verschiebt je Gruppe alle bis auf die mit dem kürzesten Pfad. Mit Auswahl (Strg+Klick auf zwei Kopien):
      genau diese. Alle drei gewählt: eine bleibt trotzdem. Rückgängig holt sie zurück.
- [ ] „Verweise auf Dateien auflisten“: Excel-Datei mit Verknüpfung auf eine gelöschte Mappe → „Verweis ins Leere“; Verknüpfung (.lnk) auf
      eine Datei außerhalb → „Verweis außerhalb des Ordners“. Ändert nichts.
- [ ] Fenster auf 1180 px Breite (und schmaler): untere Knopfleiste bricht in eine zweite Zeile um, nichts wird abgeschnitten.
