# Prüfliste Stand 1 (Version 0.1.0) – Test von Hand

Für den Autor vor der Freigabe. Was die automatischen Tests nicht sehen können: echte Laufwerke, echte Fenster, echte Tastatur.
Jeden Punkt abhaken; Abweichungen mit Datum notieren.

**Vorbereitung:** `build.cmd release` (oder das Release-Zip) und den Ordner `ai.TRI` auf die Ziele kopieren, die unten vorkommen.
Nie vom Netzlaufwerk starten, außer wo es ausdrücklich darum geht. Zum Messen und Vergleichen dient der Selbsttest (README,
Abschnitt *Selbsttest*).

## A. Start und Einstellungsort

- [ ] **Erster Start auf einem frischen Rechner/Benutzer:** SmartScreen meldet „unbekannter Herausgeber“; über *Weitere
      Informationen → Trotzdem ausführen* startet das Programm. Fenster mittig, beide Panels im Benutzerordner.
- [ ] **Vom USB-Stick:** Ordner `ai.TRI` auf den Stick, dort starten, etwas ändern (Thema, Tab, Favorit), beenden. Neben
      `ai.TRI.exe` liegt jetzt `Einstellungen\` mit `settings.json`, `session.json` …; in `%APPDATA%\ai.TRI` ist nichts
      Neues. Erneut starten: alles wie verlassen. Einstellungsfenster (Strg+,) zeigt den Ort auf dem Stick als portabel.
- [ ] **Aus einem schreibgeschützten Ordner:** Ordner nach `C:\Program Files\ai.TRI` kopieren (mit Administratorrechten), als
      normaler Benutzer starten, etwas ändern, beenden. Kein `Einstellungen\` im Programmordner; die Dateien liegen in
      `%APPDATA%\ai.TRI`. Einstellungsfenster zeigt diesen Ort.
- [ ] **`portable.txt` im schreibgeschützten Ordner:** leere Datei `portable.txt` neben `ai.TRI.exe` legen, starten: Hinweis,
      dass der Programmordner nicht beschreibbar ist und nicht gespeichert wird; das Programm läuft trotzdem; nach dem
      Beenden ist nichts gespeichert. Danach `portable.txt` wieder entfernen.
- [ ] **Startzeit:** nach dem Hochfahren `ai.TRI.exe --selftest start out=start.txt limit=2000`, danach zweimal mit
      `limit=1000` – jeweils `ok`, Exit 0. Die Einstellungsdateien haben danach dieselbe Änderungszeit wie vorher (der
      Selbsttest schreibt nichts).
- [ ] **Leistung:** `ai.TRI.exe --selftest perf dir=<leerer lokaler Ordner> out=perf.txt` – alle Zeilen `ok`, Exit 0,
      Ordner danach leer.

## B. Tastaturrundgang ohne Maus

Maus beiseitelegen. Jede Zeile der Tastenübersicht im README einmal auslösen; Fokus muss immer sichtbar sein, Esc schließt jeden
Dialog, Eingabe löst den Standardknopf aus, Alt+unterstrichener Buchstabe die anderen Knöpfe.

- [ ] Navigation: Eingabe (Ordner hinein, Datei öffnet das Standardprogramm, Archiv ebenso), Rücktaste und Strg+Bild↑ (hinauf,
      Cursor auf dem verlassenen Ordner), Strg+\ (Wurzel – auf der deutschen Tastatur prüfen, welche Taste das ist, und
      notieren), Alt+← / Alt+→, Strg+R.
- [ ] Alt+F1 / Alt+F2 (Laufwerksmenü links/rechts, auch mit Netzlaufwerken), Strg+G (Schnellsprung, Entf entfernt aus dem
      Verlauf), Strg+D (Favoriten bearbeiten, Taste 1–9 vergeben), Alt+1 … Alt+9, Strg+← / Strg+→, Strg+L (Pfad tippen,
      Vorschläge mit ↓).
- [ ] Panels und Tabs: Tab, Strg+U, Strg+T, Strg+W, Strg+Tab, Strg+Umschalt+Tab.
- [ ] Ansicht: Strg+H, Strg+F3 … Strg+F6 (zweimal: umgekehrt), Befehlspalette → „Spalten wählen“.
- [ ] Lostippen: Buchstaben filtern, Rücktaste, Esc; Alt+Buchstabe springt; AltGr-Zeichen (z. B. @) landen im Filter.
- [ ] Markieren: Einfg, Leertaste, Num + (Muster, z. B. `*.pdf`), Num -, Num *, Strg+A, Strg+Umschalt+A; Statuszeile zählt mit.
- [ ] Befehlszeile: Strg+K, Strg+Eingabe, Strg+Umschalt+Eingabe, Eingabe öffnet ein Terminal im Ordner, ↑/↓ blättert, Esc zurück
      in die Liste.
- [ ] Dateien: F7, Umschalt+F4, F2 und Umschalt+F6 (Umbenennen in der Zeile, Esc bricht ab), F5, F6, F8, Entf, Umschalt+F8,
      Umschalt+Entf.
- [ ] Programm: Strg+P (Befehlspalette, unscharfe Suche), Strg+, (Einstellungen), Strg+J (Aufträge), Befehlspalette →
      „Tastenbelegung“, Alt+F4 (mit laufendem Auftrag: Rückfrage).
- [ ] F-Tasten-Leiste wechselt beim Halten von Umschalt/Strg/Alt die Beschriftung.

## C. Großer Ordner

- [ ] Lokalen Ordner mit 100.000 Dateien anlegen (PowerShell, danach wieder löschen):
      `md C:\Test100k; 1..100000 | % { [IO.File]::Create("C:\Test100k\Datei $_.txt").Dispose() }`
- [ ] Öffnen: erste Einträge sofort, „wird gelesen“ verschwindet nach kurzer Zeit; währenddessen bleibt alles bedienbar.
- [ ] Bild↓ gedrückt halten und Ende/Pos1: flüssig, kein Ruckeln. Sortieren (Strg+F3 … F6) und Lostippen ohne spürbare
      Verzögerung. Strg+A markiert alles, Statuszeile stimmt.
- [ ] In einem anderen Programm Dateien in diesem Ordner anlegen/löschen: die Liste folgt.

## D. Netzlaufwerk getrennt

- [ ] Netzlaufwerk verbinden, in einem Panel öffnen. Netzwerk trennen (WLAN aus/Kabel ziehen), im Panel Strg+R: nach etwa
      3 Sekunden „Antwortet nicht“ mit **Weiter warten** und **Abbrechen**. Das andere Panel, Menüs und Tastatur bleiben bedienbar.
- [ ] Abbrechen: das Panel zeigt den vorigen Inhalt. Weiter warten: der Hinweis verschwindet für dieses Laden (er kommt erst beim
      nächsten Laden wieder, auch wenn weiter nichts antwortet); die Statuszeile zeigt weiter „Wird gelesen …“, Esc in der Liste
      bricht ab.
- [ ] Großen Ordner auf dem Netzlaufwerk/NAS öffnen (einige Tausend Dateien) und abbrechen (Esc), sobald die ersten Einträge zu
      sehen sind – oder dann das Netzwerk trennen: die gelesenen Einträge bleiben stehen, die Statuszeile zeigt
      „Unvollständig – Strg+R lädt neu“. Strg+A, dann F5 (ebenso F6, F8): zuerst die Rückfrage „Die Liste ist unvollständig …“,
      Eingabe heißt Abbrechen (kein Dialog, kein Auftrag). Nach dem Wiederverbinden Strg+R: alle Einträge da, Hinweis weg.
- [ ] Eingabe (oder Doppelklick) auf eine Datei des getrennten Laufwerks: die Oberfläche bleibt bedienbar (anderes Panel, Menüs,
      Tastatur; kein „Keine Rückmeldung“ im Fenstertitel). Nach dem Zeitlimit des Netzwerks kommt eine Meldung oder es öffnet sich
      nichts.
- [ ] Alt+F1 mit getrenntem Laufwerk: das Menü erscheint ohne Hängen.
- [ ] Programm beenden und mit dem getrennten Laufwerk in der Sitzung neu starten: das Fenster erscheint sofort, nur dieses Panel
      wartet.
- [ ] Netzwerk wieder verbinden: Strg+R liest den Ordner.

## E. Kopieren mit Konflikten

- [ ] Ordner mit Unterordnern nach F5 in einen Zielordner kopieren, in dem ein Teil schon liegt (gleiche Namen, teils älter, teils
      neuer): Konfliktfrage mit Quelle/Ziel, Größe und Datum. Je einmal Überspringen, Überschreiben, Nur wenn neuer, Umbenennen
      („Name (2)“) und „für alle weiteren“ benutzen; das Ergebnis am Ziel stimmt.
- [ ] Quelle und Ziel dieselbe Datei (beide Panels zeigen denselben Ordner, F5): nur Überspringen oder neuer Name möglich.
- [ ] Mit Prüfsumme kopieren; Zeiten und Attribute übernehmen (Einstellung) – am Ziel stimmen Datum und Schreibschutz.
- [ ] Zwei Aufträge: einer in der Warteschlange, einer sofort parallel (Alt+S). Anhalten, Fortsetzen, Abbrechen in der
      Auftragsanzeige; nach dem Abbrechen liegt am Ziel keine halbe Datei (auch keine versteckte `.…aitri-part`).
- [ ] Zu wenig Platz am Ziel (kleiner USB-Stick): Rückfrage vor dem Beginn.
- [ ] Im Kopierdialog als Ziel `X:Ordner` eintippen – ohne `\` nach dem Doppelpunkt, X = ein vorhandenes Laufwerk: kopiert wird
      nach `X:\Ordner` (nicht nach `X:\rdner`). In der Pfadleiste (Strg+L) führt `X:` allein zur Wurzel von X.

## F. Verschieben über Laufwerke (USB-Stick abziehen, NAS)

- [ ] Große Datei (mehrere GB) und einen Ordner mit F6 auf den Stick verschieben; mitten im Schreiben den Stick abziehen.
- [ ] Der Auftrag meldet einen Fehler; **die Quelle ist vollständig da** (keine Datei verloren). Stick wieder einstecken: höchstens
      eine versteckte Teildatei `.<Name>.<Kennung>.aitri-part`, keine Datei unter dem richtigen Namen, die unvollständig ist.
      Dieselbe Datei danach erneut auf den Stick kopieren: die alte Teildatei bleibt liegen (eine fremde Teildatei wird nie
      gelöscht – sie könnte das einzige Exemplar sein); von Hand prüfen und entfernen.
- [ ] Ohne Abziehen wiederholen: Quelle erst weg, wenn das Ziel vollständig ist; Inhalte stimmen.
- [ ] Ordner mit vielen Dateien vom NAS (SMB/Samba) auf ein lokales Laufwerk verschieben (F6): der Auftrag endet ohne Hinweise,
      insbesondere ohne „Die Quelle hat sich während des Verschiebens geändert – sie bleibt erhalten“; Quelle danach leer, Ziel
      vollständig. Kommt der Hinweis doch: betroffene Dateien und NAS-Modell notieren.

## G. Papierkorb

- [ ] F8 / Entf: Rückfrage („… in den Papierkorb verschieben?“), danach im Windows-Papierkorb und von dort wiederherstellbar.
      Rückfrage in den Einstellungen abschalten – dann ohne Frage.
- [ ] Umschalt+F8 / Umschalt+Entf: ausdrückliche Bestätigung „endgültig löschen“; Eingabe allein löscht nie endgültig.
- [ ] Auf einem Netzlaufwerk F8: Frage, ob endgültig gelöscht werden soll; „Nein“ bricht das ganze Löschen ab – nichts ist weg,
      auch nichts im Papierkorb.
- [ ] Gesperrte Datei (z. B. in Word geöffnet) löschen: Meldung nennt das sperrende Programm; Wiederholen nach dem Schließen geht.
- [ ] Ordner mit Pfaden knapp unter 260 Zeichen anlegen (PowerShell):
      `$p='C:\aitri-test-260'; 1..4 | % { $p += '\' + ('x' * 58) }; md $p | Out-Null; Set-Content "$p\d.txt" 'x'`
      – dann `C:\aitri-test-260` mit F8 löschen: er liegt danach vollständig im Papierkorb und lässt sich wiederherstellen, oder
      es kommt eine Meldung bzw. die Frage „endgültig löschen?“. **Nie** ist er ohne Rückfrage endgültig weg (im Papierkorb
      nachsehen). Danach aufräumen.

## H. Thema und Sprache

- [ ] Einstellungen: Thema hell, dunkel, „wie das System“ (dann Windows-Farbmodus umschalten – das Programm folgt). Alle Fenster
      und Dialoge gut lesbar, Fokus sichtbar.
- [ ] Sprache Deutsch/Englisch: alle Texte wechseln sofort (Panels, F-Tasten-Leiste, Dialoge, Befehlspalette, Tastennamen); im
      Englischen kein deutscher Text, Datum und Zahlen im englischen Format.
- [ ] Schrift, Größe, kompakte Zeilen, Spalten: wirken sofort in beiden Panels und bleiben nach Neustart.

## I. Tastenbelegung

- [ ] Befehlspalette → „Tastenbelegung“: eine Taste ändern (z. B. „Neuer Tab“ auf Strg+Umschalt+N); Befehlspalette und
      F-Tasten-Leiste zeigen die neue Taste; sie wirkt sofort und nach Neustart.
- [ ] Eine Taste vergeben, die schon ein anderer Befehl hat: die Liste zeigt es („auch: …“). Prüfen und notieren, welcher Befehl
      beim Drücken ausgelöst wird.
- [ ] Strg+P entfernen versuchen: abgelehnt (Befehlspalette und Tastenbelegung blieben sonst unerreichbar). Buchstabe ohne
      Strg/Alt aufnehmen: Hinweis, dass er dem Lostippen gehört. Strg+1: reserviert für die Bereichsumschaltung.
- [ ] Exportieren in eine JSON-Datei, danach Vorlage „Commander“ laden (eigene Änderung weg), wieder importieren: Änderung zurück.
      Eine fremde JSON-Datei (z. B. `settings.json`) importieren: abgelehnt, die eigene Belegung bleibt.
- [ ] Vorlage „Mac-tauglich“ laden und wieder „Commander“.

## J. Bekannte Grenzen von Stand 1

Zur Kenntnis, kein Fehler dieses Stands:

- **Ziehen aus anderen Programmen** (z. B. Explorer) in ein Panel: Avalonia prüft die Pfade der abgelegten Dateien auf dem
  UI-Thread. Bei vielen Dateien von einem langsamen oder getrennten Netzlaufwerk kann das Fenster kurz stehen.
- **Herausziehen in den Explorer** bietet Kopieren *und* Verschieben an (Standard von Windows). Mit Umschalt oder auf demselben
  Laufwerk verschiebt der Explorer – die Datei ist dann aus dem Panel-Ordner weg (nicht verloren).
- Nicht enthalten (spätere Stände): Rückgängig, Mehrfach-Umbenennen, Betrachter (F3), Schnellansicht, Bearbeiten (F4) und
  KI-Funktionen (Stand 2), Belegeingang (Stand 3), Suche, flache Ansicht, Ordnervergleich (Stand 4), zip, Ordnergrößen,
  Prüfsummen, Terminal-hier-Befehl, Explorer-Kontextmenü, Eigenschaften und Verknüpfungen (Stand 5).
- Das Programm ist nicht signiert („unbekannter Herausgeber“).
