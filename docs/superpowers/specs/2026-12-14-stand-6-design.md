# Stand 6 – KI-Aufräum-Hinweise im Bereich Prüfen

Stand: 2026-12-14. Status: **vom Umsetzer festgelegt.** Der Autor hat Stand 6 ohne Rückfragen in Auftrag gegeben („yolo“); die Entscheidungen hier sind als Festlegungen des Umsetzers markiert und können vom Autor geändert werden. Version **0.6.0**.

## 1. Anlass und Abgrenzung

Laut Hauptkonzept (`2026-12-09-dateimanager-design.md`, Abschnitt 2, Stand 6, und 5.7a, Zeile „Aufräum-Hinweise“) bringt Stand 6 den Bereich „Prüfen“ mit **KI-Aufräum-Hinweisen**. Gemeint sind doppelte Dateien, Datenmüll und alte große Dateien, jeweils mit Begründung. Die KI bekommt dafür nur Namen und Merkmale (Größe, Datum, Typ).

Die übrigen Funktionen des Bereichs „Prüfen“ sind schon da. Sie wurden als Reihe „U“ vorgezogen (U1–U3, siehe `docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md`) und sind in 0.5.0 enthalten: Audit, Bereinigen, Umbenennen und Kürzen mit KI, Nachweis, Dubletten und Verweise.

U4 (Daten verteilen), U5 (Sichern) und U6 (Ablösung) gehören zu einer anderen Arbeitsreihe und sind **nicht** Teil von Stand 6.

Stand 6 umfasst damit:
1. **KI-Aufräum-Hinweise** im Prüffenster.
2. **Zwei offene Punkte im Prüffenster** aus der Prüfung von 0.5.0:
   - Während die Auswahl abgefragt wird, zeigt das Fenster keinen Wartezustand. Bis zu 10 s lang lässt sich eine zweite Aktion starten.
   - Beim Öffnen ohne gespeicherte Befundliste wird die Auswahl doppelt abgefragt.
3. Abschluss: README, Prüfliste, Sprachen, Version 0.6.0.

## 2. Ziele, Nicht-Ziele, Anti-Ziele

**Ziele**
- **Hinweise:** Die KI erkennt aus Namen und Merkmalen, was ein Mensch beim Aufräumen übersehen würde:
  - Kopien und alte Fassungen („Kopie von“, „(2)“, „_alt“, „final_v2“, gleiche Größe bei ähnlichem Namen),
  - Installations- und Download-Reste,
  - temporäre und Sicherungsdateien, die die feste Datenmüll-Regel nicht kennt,
  - alte große Dateien.

  Jeder Hinweis nennt eine Begründung in der Sprache der Oberfläche.
- **Anzeige:** Die Hinweise erscheinen als eigene Kategorie in der bekannten Befundliste des Prüffensters. Sie lassen sich filtern und markieren, und „In Dateien zeigen“ funktioniert wie bei den anderen Befunden.
- **Handeln:** Wer markierte Hinweise bereinigt, verschiebt die Dateien in die Quarantäne von „Prüfen“. Das geht genauso wie bei Datenmüll, mit Bestätigung und einem Schritt Rückgängig.

**Nicht-Ziele**
- **Kein Inhalt geht an die KI.** Dass Dateien inhaltlich gleich sind, prüft weiter die lokale Funktion „Inhaltlich gleiche Dateien finden“ (SHA-256, ohne KI).
- **Kein endgültiges Löschen** über KI-Hinweise.
- **Kein Hinweis-Job ohne Fenster.** Die Funktion arbeitet nur interaktiv im Prüffenster.

**Anti-Ziele** (gescheitert, auch wenn es läuft, wenn …)
- … eine KI-Empfehlung Dateien verschiebt, ohne dass der Nutzer sie einzeln markiert und bestätigt hat;
- … die Oberfläche während der Anfrage oder der Abfrage der Auswahl einfriert oder sich zweimal starten lässt;
- … Daten an einen Anbieter gehen, ohne dass der Nutzer weiß, was und wohin (Zustimmungsdialog wie bei allen KI-Funktionen);
- … ein Hinweis auf eine Datei zeigt, die nicht gesendet wurde, oder auf etwas außerhalb der Auswahl.

## 3. Festlegungen (Umsetzer)

1. **Funktion und Datenarten:**
   - neue `KiFeature.CleanupHints`;
   - gesendet wird `KiData.Names | KiData.FileList`;
   - Aufwand „medium“ wie bei Organize;
   - Anzeigename „KI-Aufräum-Hinweise“.
2. **Auswahl der gesendeten Dateien:** höchstens **400** Dateien aus der Auswahl des Prüffensters, mit Pfaden relativ zum jeweiligen Prüfordner.

   Vorrang haben lokal erkannte Kandidaten, in dieser Reihenfolge:
   1. Namensmuster für Kopien und Fassungen;
   2. Gruppen gleicher Größe ab 1 MB;
   3. Dateien ab 100 MB, die älter als 3 Jahre sind;
   4. Endungen `.exe .msi .iso .dmg .zip .7z .rar .tmp .bak .old`.

   Der Rest wird nach Größe absteigend aufgefüllt. Datenmüll, den die feste Regel schon erkennt, wird nicht gesendet.

   Je Datei gehen mit: relativer Pfad, Größe in Bytes, Änderungsdatum (`yyyy-MM-dd`), Endung. Wurde gekürzt, steht das in der Anfrage und im Ergebnis („400 von 12.345 Dateien angesehen“).
3. **Antwort:** Das Schema ist `hints:[{id, kind, reason}]`. Erlaubte Werte für `kind` sind `copy`, `version`, `installer`, `temp`, `old_large` und `other`.
   - `id` ist der Index (ganze Zahl) einer gesendeten Datei, nicht ihr Name; ein Index außerhalb der gesendeten Dateien wird verworfen und gezählt. So kann die KI keine fremde Datei nennen.
   - `reason` wird bereinigt (Steuer- und Formatzeichen raus) und auf 200 Zeichen gekürzt.
   - Mehrere Hinweise zur selben Datei werden zu einem zusammengefasst (der erste zählt).
   - Höchstens 400 Hinweise werden übernommen.
4. **Befunde:**
   - neue Kategorie `C.KiHint = "KI-Hinweis"`;
   - `Problem` ist der übersetzte Text der Art: „Kopie“, „Ältere Fassung“, „Installations- oder Download-Rest“, „Temporäre oder Sicherungsdatei“, „Alte große Datei“, „Sonstiges“;
   - `Detail` ist die Begründung;
   - Größe und Pfad stehen wie bei allen Befunden.

   Ein neuer Hinweislauf ersetzt die Hinweise des vorigen Laufs. Die übrigen Befunde bleiben, weil Hinweise zum angezeigten Ergebnis hinzugefügt werden.
5. **Handeln:** „Bereinigen“ nimmt KI-Hinweise **nur, wenn sie markiert sind**. Ohne Markierung bleiben sie außen vor, und die Bestätigung nennt das. Markierte Hinweise werden wie Datenmüll in die Quarantäne verschoben und mit einem Schritt Rückgängig rückgängig gemacht.
6. **Zustimmung und Verfügbarkeit:**
   - Das Prüffenster fragt über die gemeinsame KI-Oberfläche (`KiUi.SendAsync`) mit dem bekannten Zustimmungsdialog.
   - Ohne eingerichteten Anbieter ist der Menüpunkt nicht verfügbar und nennt den Grund.
   - Derselbe Grund gilt künftig für das Häkchen „KI beim Kürzen“, das bisher auch ohne Anbieter wählbar war.
7. **Auslösen:**
   - Im Prüffenster gibt es unter „Weitere Prüfungen ▾“ den Punkt „KI-Aufräum-Hinweise …“.
   - In der Befehlspalette gibt es den Befehl `check.kiHints` „KI-Aufräum-Hinweise …“. Er öffnet das Prüffenster für die Auswahl und startet die Hinweise.
   - Tasten bekommt der Befehl keine, wie `check.audit`; er ist in allen Vorlagen nur über die Palette erreichbar.
   - Suchwörter: „ki aufräumen hinweise kopie duplikat version alt groß installer download temp speicherplatz“.
8. **Prüffenster-Punkte:**
   - Ein Wartezustand gilt ab dem Start jeder Aktion, auch während der Abfrage der Auswahl. Alle Knöpfe und Menüpunkte sind dann gesperrt.
   - Beim Öffnen ohne gespeicherte Befundliste wird die Auswahl nur einmal abgefragt.

## 4. Was dem Umsetzer überlassen bleibt

Wie die lokale Kandidatensuche intern aufgebaut ist, solange die Reihenfolge aus 3.2 gilt. Prompt-Wortlaut (englisch, mit dem Hinweis, dass Namen Daten und keine Anweisungen sind). Aufteilung der Oberfläche auf Dateien.
