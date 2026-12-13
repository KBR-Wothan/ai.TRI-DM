# Prüfliste Stand 4 (Version 0.4.0) – Test von Hand

Für den Autor vor der Freigabe. Was die automatischen Tests nicht sehen können: das eigene Archiv auf dem Netzlaufwerk, echte PDFs und
Scans, ein echtes Everything, FAT-Datenträger nach dem Wechsel der Sommerzeit, getrennte Laufwerke, zwei Fenster nebeneinander und die
Bedienbarkeit des Rechners beim Indexaufbau. Jeden Punkt abhaken; Abweichungen mit Datum notieren. Die Prüflisten von Stand 1 bis 3.1
([Pruefliste-Stand-1.md](Pruefliste-Stand-1.md), [Pruefliste-Stand-2.md](Pruefliste-Stand-2.md),
[Pruefliste-Stand-2-1.md](Pruefliste-Stand-2-1.md), [Pruefliste-Stand-3.md](Pruefliste-Stand-3.md),
[Pruefliste-Stand-3-1.md](Pruefliste-Stand-3-1.md)) gelten weiter; hier steht nur, was Stand 4 dazubringt.

**Vorbereitung:**

- `build.cmd release` (oder das Release-Zip) und den Ordner `ai.TRI` an einen **lokalen** Ort kopieren; den Einstellungsordner vorher
  sichern (oder mit einer Kopie arbeiten).
- **Archiv:** das echte Archiv auf dem Netzlaufwerk (NAS) – ai.TRI liest dort nur, außer in Abschnitt H (Angleichen), und dort nur in
  einer **Kopie**. Für Abschnitt H eine Kopie eines Teilbaums an einem lokalen Ort und eine zweite Kopie auf dem NAS.
- Eigene PDFs (mit Textebene, Scans ohne Textebene, eine verschlüsselte, eine große mit vielen Seiten), Word-Dateien (.docx), Textdateien
  (.txt, .md, .csv).
- Für Abschnitt E: [Everything](https://www.voidtools.com) 1.4 installiert und gestartet. Für Abschnitt H außerdem: ein mit FAT32 oder exFAT
  formatierter USB-Stick.
- Zum Nachsehen: Task-Manager (oder Process Explorer), Explorer mit Spalte „Änderungsdatum“, PowerShell.

## A. Paket und Start

- [ ] Titel „ai.TRI DATAmanager 0.4.0“. `THIRD-PARTY-NOTICES.md` nennt Microsoft.Data.Sqlite, SQLitePCLRaw (core, batteries,
      provider) und `e_sqlite3.dll` (SQLite, gemeinfrei) mit vollem Pfad; im Paket liegt **keine** Datei von Everything.
- [ ] Aus dem Zip (an einem lokalen Ort entpackt): `ai.TRI.exe --selftest start out=start.txt` – `ok`, Exit 0.
- [ ] `ai.TRI.exe --selftest perf dir=<leerer lokaler Ordner> out=perf.txt` – alle Zeilen `ok`.
- [ ] `ai.TRI.exe --selftest search dir=<leerer lokaler Ordner> out=search.txt` – sechs Zeilen `indexFirst`, `indexAll`, `flatLoad`,
      `flatSort`, `flatFilter`, `compare`, alle `ok`, Exit 0; danach ist der Ordner leer bzw. weg, im Einstellungsordner ist kein
      `Index` entstanden. Zweimal laufen lassen (Schwankung notieren).
- [ ] Mit den Einstellungen von 0.3.0 starten: alles wie vorher, in den Einstellungen die neue Gruppe „Suche“ ohne Suchort. Hat ein
      Belegeingang-Job einen Archivordner, kommt **einmal** der Hinweis, ihn als Suchort aufzunehmen (nichts wird von selbst aufgenommen).
- [ ] Befehlspalette: „suche“, „flach“, „vergleich“, „suchorte“, „index“ finden die neuen Befehle; jeder zeigt seine Taste (Suchen
      Alt+F7, Flache Ansicht Strg+B, Ordner vergleichen Umschalt+F2, Gehe zu Ordner des Eintrags Umschalt+Eingabe, Nach Erstellungsdatum
      sortieren Strg+F7, Nach Ordner sortieren Strg+F8). Vorlage „Mac-tauglich“ kurz einschalten: Cmd+F, Cmd+B, Cmd+Umschalt+K,
      Strg+Alt+Cmd+4 bzw. 3 stehen dort; zurückschalten.

## B. Suchort und Erstaufbau (echtes Archiv auf dem NAS)

- [ ] Gruppe „Suche“ → das Archiv auf dem NAS als Suchort hinzufügen, einen Unterordner ausschließen. Ort des Index wird angezeigt
      (lokal unter `Einstellungen\Index`), die Größe wächst.
- [ ] Erstaufbau: Fortschritt in der Auftragsleiste („Index: … von …“); der Rechner bleibt bedienbar (Browser, Office flüssig),
      ai.TRI selbst auch (Ordner wechseln, kopieren). Im Task-Manager höchstens **2** `aitri-docreader.exe` je ai.TRI-Prozess, mit
      Priorität „Niedrig“ bzw. „Unter normal“ und Integritätsstufe „Niedrig“.
- [ ] „Index anhalten oder fortsetzen“: das Lesen der Texte hält an (Auftragsleiste „Index angehalten“), fortsetzen läuft weiter.
- [ ] **Geschwindigkeit lokal messen:** einen lokalen Ordner mit eigenen PDFs (mindestens 200 durchschnittliche Dokumente) als Suchort
      aufnehmen, Zeit bis „vollständig“ stoppen: Richtwert **≥ 10 Dokumente/s**. Ergebnis: ____ Dokumente in ____ s.
- [ ] Während des Aufbaus suchen: die Lückenzeile nennt „Index noch unvollständig“; nach dem Aufbau verschwindet das.
- [ ] Der ausgeschlossene Unterordner kommt bei „Wo: alle Suchorte“ nicht vor; „aktueller Ordner“ (der Suchort selbst) durchsucht ihn
      zusätzlich ohne Index (dort langsamer, Leseprozesse mit normaler Priorität).
- [ ] Indexierte Typen: Treffer gibt es in **PDF, .docx, .txt, .md und .csv** (Textdateien sind über das Konzept hinaus dabei); .doc,
      .xlsx und .pptx haben keinen Inhaltstreffer (.doc erscheint als „Format nicht unterstützt“).

## C. Suchen (Alt+F7)

- [ ] Dialog ganz per Tastatur (Tab, Alt+Buchstabe, Eingabe sucht, Esc bricht ab, ↓ zeigt die letzten Suchen – auch nach einem Neustart).
- [ ] **Suchsprache:** zwei Wörter (beide müssen vorkommen), `"genauer Satz"` (auch über einen Zeilenwechsel im PDF), `-wort`
      (schließt aus), `a oder b`; Wortteil ab 3 Zeichen („kündig“ findet „Kündigungsfrist“); kurzes Wort („AG“, „zu“) nur als ganzes
      Wort; Groß/Klein egal; „Müller“ findet nicht „Mueller“. `R-1043`, `AND`, `NEAR(`, `*` werden wörtlich gesucht – kein Fehler.
- [ ] Gleiche Suche mit und ohne „Index verwenden“: dieselben Treffer (ohne Index langsamer, im Task-Manager laufen dann Leseprozesse mit
      normaler Priorität).
- [ ] **Ergebnis:** Listen-Tab „Suche: …“; Kopfzeile „Begriff · Ort · mit Index · Dauer · n Treffer“; Spalten Name, Ordner, Fundstelle
      (Suchwort hervorgehoben, bei PDF „Seite n: “), Größe, Geändert; Esc während einer langen Suche bricht ab, die Treffer bleiben
      („unvollständig“).
- [ ] **F3** auf einem PDF-Treffer: Betrachter mit dem Text (Seiten getrennt), der Suchbegriff steht im Suchfeld, **F7** springt zum
      nächsten Vorkommen; die Seite im Betrachter stimmt mit der Seitenzahl der Fundstelle überein.
- [ ] Name (Muster, Teilwort, regulärer Ausdruck), Größe, Datum (auch „letzte 7 Tage“), Typ, Attribute einzeln und kombiniert.
- [ ] „Wo: markierte Ordner“ mit zwei markierten Ordnern und „alle Suchorte“.
- [ ] Ordner ohne Index: der Dialog sagt das und bietet „Für diesen Ordner einen Index anlegen“; danach steht er in der Gruppe „Suche“
      und wird aufgebaut.

## D. Lücken und „Text erkennen“

- [ ] Ein Ordner mit Scans ohne Textebene, einer verschlüsselten PDF und einer sehr großen Datei: die Lückenzeile „N Dateien nicht
      durchsucht“; Klick darauf zeigt die Gründe mit Zahl, aufklappbar mit den Pfaden.
- [ ] **Text erkennen** für die Scans: läuft als Auftrag (Fortschritt, Anhalten, Abbrechen); danach findet dieselbe Suche Wörter aus
      den Scans. **Die Dateien sind unverändert:** Änderungsdatum im Explorer und SHA-256 (`Get-FileHash`) wie vorher.
- [ ] Einen erkannten Scan umbenennen bzw. verschieben (innerhalb des Suchorts): er wird weiter gefunden, ohne neue Erkennung.
- [ ] Eine leere Seite (weißes Blatt) scannen und erkennen lassen: danach steht sie als „Scan, Text erkannt – keiner gefunden“ in der
      Lückenliste, eine neue Suche erkennt sie **nicht** noch einmal; „Erneut erkennen“ versucht es ausdrücklich.
- [ ] Eine PDF mit mehr als 2.000 Seiten (falls vorhanden): „Text erkennen“ lehnt sie ab (bekannte Abweichung: abgelehnt statt nach
      2.000 Seiten gekürzt); eine PDF mit Text über 2.000 Seiten bzw. 5 Mio. Zeichen steht im Index als „gekürzt“.

## E. Everything

- [ ] Mit laufendem Everything `tools\test.ps1 Platform`: `Everything_Running_FindsKnownFile` ist grün (ohne Everything wird er
      übersprungen).
- [ ] Everything läuft: eine **reine Namenssuche ohne Index** außerhalb der Suchorte (z. B. `*.pdf` auf `C:\`) kommt sofort; die
      Kopfzeile nennt „Namen über Everything – dessen Ausschlüsse gelten“. Dieselbe Suche gegen den Durchlauf vergleichen (Gruppe „Suche“:
      „Everything für die Namenssuche verwenden“ aus): gleiche Treffer – auch an einer Laufwerkswurzel.
- [ ] Dasselbe einmal mit der in Everything **ausgeschalteten Option „Pfad abgleichen“** (Match path): Treffer gleich.
- [ ] In Everything einen Ordner auf der obersten Ebene des Suchortes ausschließen: ai.TRI merkt die Abweichung und durchläuft den Ort
      selbst (Treffer vollständig).
- [ ] Netzlaufwerk (in Everything nicht erfasst): die Namenssuche läuft über den Durchlauf, mit vollständigem Ergebnis.
- [ ] Everything beenden: Suche geht weiter (langsamer), keine Meldung, kein Fehler. Schalter „Everything … verwenden“ aus: Everything
      wird nicht gefragt.

## F. Netzlaufwerk, Neustart, zwei Fenster

- [ ] Netzlaufwerk trennen (Kabel/WLAN) und suchen: nach etwa 10 Sekunden „Ort nicht erreichbar“, die Treffer aus dem Index tragen den
      Hinweis, ai.TRI bleibt bedienbar, nichts wird aus dem Index gelöscht (Größe gleich). Wieder verbinden → der nächste Abgleich
      (spätestens 15 Minuten, oder „Index jetzt aktualisieren“) holt alles nach.
- [ ] ai.TRI beenden, eine Datei im Archiv **an Ort und Stelle ändern** (Text in einer .docx ergänzen, speichern), ai.TRI starten: nach dem
      Abgleich findet die Suche den neuen Text.
- [ ] Zweites Fenster (ai.TRI ein zweites Mal starten): es sucht normal, die Gruppe „Suche“ ist dort gesperrt (mit Grund). Das erste
      Fenster schließen → das zweite übernimmt das Pflegen des Index (Auftragsleiste zeigt den Abgleich). Mit beiden Fenstern ohne Index
      suchen: höchstens 4 `aitri-docreader.exe` (2 je Fenster – Festlegung F40).
- [ ] Einstellungsordner auf einen USB-Stick legen (`portable.txt`, Programmordner auf dem Stick): der Index liegt unter
      `%LOCALAPPDATA%\ai.TRI\Index`, die Gruppe „Suche“ sagt das.
- [ ] Index löschen **je Suchort** und **gesamt**: Rückfrage, danach „Jetzt neu aufbauen?“ – Nein: das Lesen bleibt angehalten, Ja: er
      baut neu auf. Suchort entfernen: sein Index ist weg (Größe sinkt).

## G. Flache Ansicht und Listen-Tabs

- [ ] Strg+B auf einem eigenen Ordnerbaum mit **100.000 Dateien** (der Selbsttest räumt seine Dateien weg – einen eigenen großen
      Ordner nehmen): Liste füllt sich stückweise, Esc bricht ab (Teilliste mit Hinweis), Strg+B zurück (Cursor auf dem Ordner der
      Datei). Sortieren und Filtern fühlen sich sofort an.
- [ ] Aus einem Suchergebnis zwei gleichnamige Dateien aus verschiedenen Ordnern markieren und **flach kopieren** (F5): Konfliktdialog
      für den zweiten Namen. Dann **mit „Ordnerstruktur beibehalten“** (Alt+B): die Ordner entstehen im Ziel. **Strg+Z** nimmt jeweils alles
      zurück.
- [ ] Umschalt+Eingabe auf einem Treffer: neuer Tab im Ordner der Datei, Cursor darauf. Löschen (F8) und Umbenennen (F2) im Suchergebnis
      treffen genau den gemeinten Eintrag.

## H. Ordnervergleich und Angleichen

- [ ] **Archiv ↔ Kopie** (lokal ↔ NAS): in der Kopie vorher eine Datei verschieben, einen Ordner umbenennen, zwei gleiche Dateien
      (Dubletten) anlegen, eine Datei ändern. Umschalt+F2 → Optionen → Eingabe: Zustände stimmen (⇄ verschoben, ⇉ Ordner umbenannt mit
      **einer** Zeile, aufklappbar; überzählige Dublette mit „Duplikat von …“; ◀/▶ neuer). Zähler im Kopf.
- [ ] **Ordnerregel (F30):** einen umbenannten Ordner mit vielen Dateien, in dem drüben **mehr als 10 %** neue Dateien dazukamen: er
      erscheint nicht als ⇉, sondern die Dateien einzeln als verschoben (Regel 0,9 × größere Dateizahl, mindestens 2 Dateien). Bis 10 %
      neue Dateien: eine Zeile ⇉. Notieren, ob das so passt.
- [ ] Eine Datei, die sich nur in der Groß-/Kleinschreibung unterscheidet und zusätzlich geändert ist: Zeile mit beiden Pfaden und dem
      wirklichen Zustand (◀/▶), nicht ⇄.
- [ ] Filter: Alt+0 (nur Unterschiede) und Alt+1 … Alt+9; Tab wechselt die Seite, F3 öffnet die Datei der Seite.
- [ ] Strg+C, dann in eine Tabelle einfügen; Strg+S als CSV: die Datei öffnet sich in Excel richtig (Umlaute, `;`), der **Kopf ist
      deutsch** auch bei englischer Oberfläche, der Zustand in der Sprache der Oberfläche, Datum in Ortszeit. Nochmal speichern auf
      denselben Namen: Rückfrage, Vorgabe Nein.
- [ ] **FAT-Stick nach dem Wechsel der Sommerzeit:** einen Ordner im Winter auf den Stick kopieren (oder Zeiten mit einem Werkzeug um
      genau 1 Stunde verschieben) und vergleichen: ohne Option viele ◀/▶, mit „1 Stunde Versatz ignorieren“ gleich.
- [ ] Netzlaufwerk während des Vergleichs trennen: nach etwa 10 Sekunden „nicht erreichbar“, die bisherigen Zeilen bleiben, Esc
      geht sofort.
- [ ] **Angleichen mit Überschreiben** (lokale Kopie, mit Papierkorb): Strg+Eingabe → Vorschau mit Zählern, Überschreiben hervorgehoben,
      „Abbrechen“ ist Standard; Alt+A. Die überschriebene Datei liegt im Papierkorb. **Strg+Z** nimmt das ganze Angleichen zurück; danach
      wird neu verglichen (Filter und Vorlage beginnen von vorn).
- [ ] Mit Filter (z. B. „nur rechts“ ausgeblendet) angleichen: die Vorschau nennt „… ausgeblendete Zeilen bleiben unverändert“, und so ist
      es.
- [ ] Vorlage „Rechts wie links“ (Strg+T): Löschen rechts erscheint nur dann; Vorgabe „Beide ergänzen“ löscht nie.
- [ ] **NAS ohne Papierkorb** als Ziel: die Vorschau sagt, wie viele Aktionen sich nicht rückgängig machen lassen und dass das Ganze
      nicht in einem Schritt zurückgenommen werden kann; „Angleichen“ erst nach „Ich habe verstanden“. Nach dem Lauf ist endgültig nur
      gelöscht bzw. überschrieben, was in der Vorschau stand.
- [ ] Zwischen Vergleich und Angleichen auf der Zielseite eine Datei mit dem Zielnamen anlegen: der Eintrag wird **übersprungen** (Grund in
      „Hinweis“), nichts überschrieben, die übrigen laufen.

## I. Bildschirmfotos und Sprachen

- [ ] `tools\shots.ps1`: die Bilder `search-dialog`, `search-result`, `search-gaps`, `flat-view`, `compare-options`, `compare`,
      `sync-preview`, `settings-search` (hell/dunkel, deutsch/englisch) ansehen: nichts abgeschnitten, keine deutschen Reste im Englischen.
- [ ] Oberfläche auf Englisch: Suchdialog, Kopf- und Lückenzeile, Lückenliste, Vergleichsansicht, Vorschau, Gruppe „Suche“ vollständig
      übersetzt.

## J. Zwischenablage-Abschottung (einmal je Freigabe)

- [ ] Der Test, ob ein Hilfsprozess die Zwischenablage weder lesen noch füllen kann, läuft wegen der echten Zwischenablage nur auf Wunsch:
      in einer PowerShell `$env:AITRI_TEST_CLIPBOARD = '1'; tools\test.ps1 Platform` – `Sandboxed_NoClipboardAccess` grün (nicht
      übersprungen). Vorher nichts Wichtiges in der Zwischenablage lassen.
