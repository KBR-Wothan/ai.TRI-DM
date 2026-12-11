# Prüfliste Stand 3 (Version 0.3.0) – Test von Hand

Für den Autor vor der Freigabe. Was die automatischen Tests nicht sehen können: der eigene Scanner, echte Post, das eigene Archiv,
Netzlaufwerke, OneDrive, der Infobereich von Windows, Anmelden und Ruhezustand – und **echte KI-Anbieter** (die Tests senden nie eine
Anfrage ins Netz). Jeden Punkt abhaken; Abweichungen mit Datum notieren. Die Prüflisten von Stand 1, 2 und 2.1
([Pruefliste-Stand-1.md](Pruefliste-Stand-1.md), [Pruefliste-Stand-2.md](Pruefliste-Stand-2.md),
[Pruefliste-Stand-2-1.md](Pruefliste-Stand-2-1.md)) gelten weiter; hier steht nur, was Stand 3 dazubringt.

**Vorbereitung:**

- `build.cmd release` (oder das Release-Zip) und den Ordner `ai.TRI` an einen **lokalen** Ort kopieren – nie vom Netzlaufwerk starten,
  außer wo es ausdrücklich darum geht. Prüfen, dass `aitri-docreader.exe`, `aitri-pdftool.exe` und `tools\tesseract\tesseract.exe`
  (mit `tessdata\deu.traineddata`, `eng.traineddata`, `osd.traineddata`) im Programmordner liegen.
- **Archiv:** für die ersten Durchgänge eine **Kopie** des eigenen Archivs (oder eines Teils davon) an einem lokalen Ort; erst wenn
  alles passt, das echte Archiv. Vorher eine Sicherung des Archivs.
- **Eingang:** einen leeren Ordner, in den der eigene Scanner schreibt (oder in den Scans von Hand kopiert werden).
- KI: ein Anthropic-Schlüssel und ein lokales Modell ([Ollama](https://ollama.com), z. B. `ollama pull llama3.2`).
- Zum Nachsehen: einen PDF-Betrachter mit Textsuche, PowerShell für `Get-FileHash`, den Task-Manager (oder Process Explorer).

## A. Paket und Start

- [ ] Titel „ai.TRI DATAmanager 0.3.0“. `THIRD-PARTY-NOTICES.md` nennt Tesseract mit allen Dateien unter `tools/tesseract`;
      `tools\tesseract\VERSION.txt` beginnt mit „Tag: tools-tesseract-5.5.5-r2“.
- [ ] `ai.TRI.exe --selftest start out=start.txt` (nach dem ersten Start, mit `limit=1000`) – `ok`, Exit 0; danach liegt kein neuer
      Job und keine neue Datei unter `Einstellungen\Jobs`.
- [ ] `ai.TRI.exe --selftest perf dir=<leerer lokaler Ordner> out=perf.txt` – alle Zeilen `ok`.
- [ ] Mit den Einstellungen von 0.2.1 starten: alles wie vorher. Die erste KI-Anfrage jeder Funktion fragt einmal neu (die alten
      Zustimmungen kennen das Ziel des Anbieters noch nicht).
- [ ] Befehlspalette: „Belegeingang öffnen“ ohne Job → Meldung „Noch kein Belegeingang eingerichtet – mit „Belegeingang: neuer Job …“
      anlegen.“; auch „scans“ oder „ocr“ finden die Befehle.

## B. Job mit eigenem Scanner und Archiv einrichten

- [ ] „Belegeingang: neuer Job …“: Vorgaben wie in der Anleitung (Transfer/Fehler/Originale unter dem Eingang, 30 Tage, Zeitplan aus,
      `deu+eng`, 300 dpi, Vorlage `{Absender} - {Betreff} - {Datum:yyMMdd}`, 90/255 Zeichen, 5 Seiten, Vorschlagsliste, 100 MB/200 Seiten,
      30 Beispiele). Alles per Tastatur erreichbar (Tab, Alt+Buchstabe), Esc fragt bei Ungespeichertem nach.
- [ ] Ohne Name, Eingang oder Archivordner: Speichern nennt den Grund. Zwei Rollen auf einem Ordner (z. B. Eingang = Archivordner) oder
      Ordner ineinander (z. B. das Archiv im Eingang): abgelehnt mit Grund – nur die Vorgabe-Unterordner `Transfer`, `Fehler`,
      `Originale` im Eingang sind erlaubt.
- [ ] Eingang über einen **Laufwerksbuchstaben eines Netzlaufwerks** gewählt: gespeichert wird der UNC-Pfad (`\\Server\Freigabe\…`).
- [ ] Speichern zeigt die Folgen; danach liest der Job das Archiv ein (Fortschritt, „Einlesen abbrechen“ geht).
- [ ] **Absender-Erstbefüllung:** Gruppen ähnlicher Schreibweisen mit Häufigkeit, die häufigste als Kurzform vorbelegt; Leertaste wählt
      ab, Kurzform änderbar. Übernehmen → „Absenderliste …“ zeigt die Einträge. Im Archiv wurde nichts umbenannt (Explorer).
- [ ] Vorlage: das Live-Beispiel zeigt einen Namen aus dem eigenen Archiv; eine fehlerhafte Vorlage (z. B. `{Absender`) wird rot
      gemeldet und nicht gespeichert.
- [ ] **Hinweise für die KI** eintragen (eigene Personenkürzel, Objekte, feste Benennungen) und speichern.
- [ ] „Was gesendet wird“ nennt den Anbieter und „höchstens 5 Seiten“; mit „Seitenbilder zusätzlich senden“ „bzw. Seitenbilder“.
- [ ] Job wieder öffnen und **jede** Einstellung einmal ändern und speichern (Grundsatz „Jobs immer änderbar“): Eingang mit Dateien
      darin ändern → Frage „verschieben oder liegen lassen“; beide Wege prüfen (liegen gelassene Belege bearbeitet der Job weiter).
- [ ] **Ordner mit Dateien als neuer Ordner:** einen neuen Job mit dem Desktop (oder einem anderen Ordner mit Dateien) als Eingang
      speichern → vorher kommt die Frage mit der Zahl der Dateien und der Folge (Nicht-PDFs in den Fehlerordner, Originale später in den
      Papierkorb), Standard „Zurück“ (Eingabe speichert nicht). Ebenso beim Ändern auf einen Transfer- oder Originale-Ordner mit Dateien.
- [ ] Eine eigene Datei in den Ordner „Originale“ legen: sie bleibt auch nach Ablauf der Liegezeit (nur vom Belegeingang dorthin
      gebrachte Originale kommen in den Papierkorb). Ordner der Originale ändern und „Verschieben“: die verschobenen Originale laufen am
      neuen Ort weiter ab (die Liegezeit beginnt dort neu), die eigene Datei nicht.
- [ ] Eine Job-Datei (`Einstellungen\Jobs\<Name>.json`) mit einem Editor beschädigen (Kopie vorher!): Infobereich-Symbol „Fehler“,
      Tooltip und Meldung nennen die Datei (die Meldung kommt einmal, nicht bei jedem Neulesen), ebenso der Kopf des Belegeingangs; ohne
      anderen Job sagt die Befehlspalette „Kein Job des Belegeingangs geladen: …“. Einen neuen Job mit diesem Namen anlegen → die Meldung
      nennt die Datei, die den Namen belegt. Kopie zurücklegen → alles wieder wie vorher.

## C. Zehn eigene Scans

Zehn echte Briefe der eigenen Post scannen (verschiedene Absender, darunter einer, der noch nicht in der Absenderliste steht, und einer,
für den es noch keinen passenden Ordner gibt). „Jetzt abarbeiten“ (F9) – beim ersten Mal kommt „Daten dieses Jobs an die KI senden?“.

- [ ] Alle zehn erscheinen in der Vorschlagsliste; jede Datei im Transferordner ist im PDF-Betrachter durchsuchbar (Text markierbar,
      Suche findet Wörter), das Scanbild sieht aus wie vorher; die Originale liegen in `Originale`.
- [ ] Für jeden Scan den Vorschlag mit der **eigenen Benennung** vergleichen und die Tabelle ausfüllen:

| Nr. | Vorschlag Name | eigene Benennung | Name passt? | Vorschlag Ordner | eigener Ordner | Ordner passt? | ✔/⚠ |
|---|---|---|---|---|---|---|---|
| 1 | | | | | | | |
| 2 | | | | | | | |
| 3 | | | | | | | |
| 4 | | | | | | | |
| 5 | | | | | | | |
| 6 | | | | | | | |
| 7 | | | | | | | |
| 8 | | | | | | | |
| 9 | | | | | | | |
| 10 | | | | | | | |

- [ ] Treffer zählen: Namen ___ von 10, Ordner ___ von 10. Kein ✔ (sicher) bei einem falschen Ordner.
- [ ] Nichts erfunden: wo das Datum fehlt, steht „Datum fehlt“ bzw. „Datum: nur Jahr erkannt“, kein ausgedachtes Datum.
- [ ] Neuer Absender: markiert „Neuer Absender“, nie ✔; neuer Ordner: „★ neuer Ordner“, nie ✔.
- [ ] Die Begründung unter der Liste ist verständlich und in der Sprache der Oberfläche.
- [ ] Protokoll `Einstellungen\Jobs\<Name>\Protokolle\….csv` in Excel öffnen: je Datei Prüfung, Texterkennung, Benennung; am Ende die
      Zeile „Lauf“ mit Tokens und Kosten. Die Verbrauchsanzeige in den KI-Einstellungen zählt sie mit.

## D. Texterkennung: gedrehte und schiefe Seiten

- [ ] Ein Blatt **auf dem Kopf** und eines **quer** (90°) scannen: im Transfer stehen die Seiten richtig herum (gedreht, nicht neu
      berechnet), der Text ist durchsuchbar.
- [ ] Ein **leicht schief** eingelegtes Blatt: Text wird erkannt, das Bild bleibt schief (nicht neu berechnet).
- [ ] Mehrseitiger Scan mit einer **leeren** Seite: Markierung „leere Seiten“, die Seite ist nicht entfernt.
- [ ] Größe der Datei im Transfer nur wenig größer als das Original (Scanbild nicht neu komprimiert).

## E. PDF aus E-Mails

Jeweils in den Eingang legen und „Jetzt abarbeiten“:

- [ ] **PDF mit Text** (z. B. eine Rechnung aus einer E-Mail): keine Texterkennung nötig, Vorschlag aus dem vorhandenen Text.
- [ ] **Mit Rechteschutz** (öffnet ohne Kennwort, Drucken/Kopieren gesperrt): angenommen, Markierung „Rechteschutz entfernt“; die Datei im
      Transfer hat keinen Rechteschutz mehr (Eigenschaften im PDF-Betrachter).
- [ ] **Digital signiert:** angenommen, Markierung „digital signiert“; die Datei im Transfer ist byte-gleich mit dem Original
      (`Get-FileHash` beider), die Signatur gilt im PDF-Betrachter weiter.
- [ ] **ZUGFeRD-/Factur-X-Rechnung:** angenommen, als „E-Rechnung“ markiert; freigeben; die Datei im Archiv ist **byte-gleich** mit dem
      Original (`Get-FileHash`), die eingebettete XML (`factur-x.xml` bzw. `zugferd-invoice.xml`) lässt sich im PDF-Betrachter als Anhang
      öffnen und ist unverändert.
- [ ] **Mit Kennwort zum Öffnen:** im Fehlerordner, daneben `<Name>.txt` mit „kennwortgeschützt“, Zeitpunkt und Job.
- [ ] Ein PDF mit einem anderen Anhang (z. B. eine eingebettete Word-Datei) oder mit JavaScript: Fehlerordner „enthält aktive Inhalte:
      …“.
- [ ] Dieselbe Datei ein zweites Mal in den Eingang: Fehlerordner „bereits verarbeitet am … als …“.
- [ ] Eine Nicht-PDF (z. B. ein Foto) im Eingang: Fehlerordner „kein PDF“.
- [ ] Bereich **Fehler** (Strg+E): Gründe stimmen; „Erneut versuchen“ legt eine Datei zurück in den Eingang; F3 öffnet sie; Entf legt sie
      in den Papierkorb.

## F. Scanner schreibt gerade

- [ ] Eine **große** Datei (viele Seiten, hohe Auflösung) scannen und „Jetzt abarbeiten“ drücken, **während** der Scanner noch schreibt:
      die Datei bleibt im Eingang, kein Fehler, kein halber Beleg im Transfer. Der nächste Lauf übernimmt sie vollständig.
- [ ] Ebenso beim Kopieren einer großen PDF über das Netz in den Eingang während eines Laufs.

## G. Freigabe, Korrektur, Rückgängig

- [ ] Vorbelegt sind nur die ✔-Zeilen. **Freigeben** (Strg+Eingabe): Belege liegen umbenannt im richtigen Ordner, Transfer und Liste
      sind leer davon, die Warteschlange zeigt den Auftrag. Neuer Absender steht danach in der Absenderliste.
- [ ] **Korrektur:** einen Namen mit F2 ändern (Kurzformen erscheinen beim Tippen) und ein Ziel mit Strg+O wählen (Schnellsuche); einen
      neuen Ordner tippen → „★ neuer Ordner“, angelegt erst beim Freigeben. Nach der Freigabe zeigt „Gelernt …“ den Eintrag als Korrektur;
      der nächste ähnliche Beleg (gleicher Absender) wird dorthin vorgeschlagen.
- [ ] **Neu vorschlagen** (Strg+R) mit Hinweis („ist eine Mahnung, kein Bescheid“): der neue Vorschlag berücksichtigt ihn.
- [ ] **Im Transfer lassen** (Strg+L): nicht mehr vorbelegt; ein automatischer Lauf legt ihn nicht ab.
- [ ] **Kollision:** einen Beleg so benennen, dass es den Namen im Ziel schon gibt → ` (2)`; dieselbe Datei noch einmal ablegen →
      „schon im Archiv“, nichts verschoben.
- [ ] **Rückgängig einer Freigabe:** im Hauptfenster Strg+Z → Rückfrage nennt die Ablage; danach liegen die Belege wieder im
      Transferordner, ein neu angelegter Ordner ist im Papierkorb. Nach dem nächsten Lauf stehen sie in der Liste mit „zurückgeholt – bitte
      prüfen“ und sind nicht vorbelegt.
- [ ] **Rückgängig eines automatischen Laufs** (nach H): eine Aktion je Lauf im Verlauf; Strg+Z holt alle Belege dieses Laufs zurück.
- [ ] Scheitert die Vorprüfung einer Ablage (z. B. ein abgelegter Beleg wurde im Archiv inzwischen umbenannt) und gibt es eine ältere
      offene Aktion: Strg+Z überspringt die Ablage, nennt sie in der Rückfrage und bietet die ältere an (Standard „Abbrechen“).

## H. Automatischer Modus mit Vorautorisierung

- [ ] Im Job „sicher erkannte automatisch ablegen“ wählen → „Erlaubnis für diesen Job“ zeigt, was gesendet wird und was ohne Rückfrage
      geändert wird; „Bestätigen“ erst mit dem Häkchen; Abbrechen lässt den Schalter aus.
- [ ] Bestätigen, speichern, Scans einlegen, „Jetzt abarbeiten“: nur ✔-Belege werden abgelegt, nie in einen **neuen** Ordner, nie mit
      neuem Absender; alles andere bleibt in der Liste. Meldung und Protokoll nennen „… automatisch abgelegt“.
- [ ] Danach den Anbieter oder das Modell im Job ändern (oder „Seitenbilder zusätzlich senden“ einschalten) → die Erlaubnis wird erneut
      verlangt.
- [ ] „Erlaubnis entziehen“: Zeitplan, „Beim Öffnen prüfen“ und Automatik sind aus; ein `--job`-Lauf sendet danach nichts (Rückgabewert
      4, „Zustimmung fehlt“).
- [ ] „Jedes Mal fragen“ beim Anbieter des Jobs: Hinweis im Job-Fenster („… sendet der Belegeingang nie an die KI – auch nicht aus dem
      Fenster …“), Zeitplan und Automatik aus; ein Lauf sendet nichts und nennt „Jedes Mal fragen“ als Grund (nicht „Zustimmung fehlt“);
      Strg+R im Belegeingang sagt dasselbe, ohne nach einem Hinweis zu fragen.

## I. Infobereich, Autostart, Meldung

- [ ] Zeitplan „alle 15 Minuten“ (Erlaubnis bestätigen), Einstellungen → Jobs → „Infobereich bei jeder Anmeldung starten“ (Alt+J,
      englisch Alt+Y; „Rückfrage vor dem Löschen in den Papierkorb“ bleibt Alt+R bzw. englisch Alt+S). Im
      Task-Manager unter Autostart (bzw. in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`) steht „ai.TRI (…)“ mit
      `"…\ai.TRI.exe" --tray --autostart`.
- [ ] **Abmelden und neu anmelden:** das Symbol erscheint im Infobereich; Tooltip mit der letzten Zusammenfassung; Menü „Jetzt
      abarbeiten“, „Belegeingang öffnen“, „Beenden“. Ein zweites `ai.TRI.exe --tray` startet kein zweites Symbol.
- [ ] Scans einlegen und warten: der Lauf kommt nach Zeitplan; das Symbol zeigt „läuft“, danach „Belege warten“ bzw. „Fehler“.
- [ ] **Meldung:** unten rechts „<Job>: 3 Belege warten auf Freigabe, 1 Fehler“ (o. ä.), sie nimmt keinen Fokus (Tippen in einem anderen
      Programm geht weiter), bleibt stehen, solange der Mauszeiger darauf ist, und verschwindet nach 15 Sekunden. **Klick** öffnet ai.TRI
      mit dem Belegeingang dieses Jobs. Derselbe Stand wird beim nächsten Lauf nicht erneut gemeldet.
- [ ] **Nachholen nach Ruhezustand:** Zeitplan „täglich um“ eine Uhrzeit, Rechner vorher in den Ruhezustand, danach aufwecken: der Lauf
      kommt **einmal** nach, nicht je verpasstem Termin.
- [ ] **NAS beim Anmelden noch nicht verbunden:** Eingang auf dem NAS, Zeitplan „täglich um“ bzw. „beim Anmelden“, mit getrenntem WLAN
      anmelden: der Lauf meldet „Eingang nicht verarbeitet“, zählt aber nicht als Termin – nach dem Verbinden kommt der Lauf von selbst
      (nach 1, 2, 4 … Minuten, höchstens stündlich).
- [ ] Einen Job mit „täglich um 07:00“ nach 07:00 neu speichern: er läuft gleich einmal (Anleitung, „Erster Lauf“).
- [ ] Leerer Eingang, Zeitplan alle 15 Minuten, Archiv auf dem NAS: der Lauf ist gleich fertig und liest das Archiv nicht; erst nach dem
      Ablegen bzw. höchstens stündlich nach dem Benennen liest ein Lauf das Archiv neu ein.
- [ ] Im Hauptfenster „Jetzt abarbeiten“, während der Infobereich läuft: „an ai.TRI im Infobereich übergeben“; ein gleichzeitiger zweiter
      Lauf desselben Jobs startet nicht.
- [ ] Zeitplan im letzten Job ausschalten → der Autostart-Eintrag ist weg. Einstellung ausschalten → ebenso.
- [ ] ai.TRI auf einem USB-Stick bzw. Netzlaufwerk: beim Einschalten des Autostarts kommt der Hinweis auf einen lokalen Programmordner.

## J. Kommandozeile

- [ ] In `cmd`: `start "" /wait ai.TRI.exe --job "<Name>"` und `echo %errorlevel%` – Ausgabe mit Zusammenfassung und Protokollpfad;
      0 bei Erfolg, 4 ohne Erlaubnis bzw. ohne Anbieter, 2 bei unbekanntem Job, 3 während ein anderer Lauf desselben Jobs läuft.
- [ ] Das PowerShell-Beispiel aus der Anleitung (`Start-Process … -Wait -PassThru -RedirectStandardOutput job.txt`): `job.txt` enthält
      Zusammenfassung und Protokollpfad, `$p.ExitCode` den Rückgabewert.
- [ ] Ein Job **ohne Zeitplan** mit Erlaubnis fürs Senden (erstes „Jetzt abarbeiten“): `--job` sendet und benennt.
- [ ] Läuft der Infobereich: Ausgabe „Ausgeführt vom Infobereich-Prozess.“

## K. Netzlaufwerk, NAS, OneDrive

- [ ] **Eingang auf dem eigenen NAS** (UNC): Scans werden geprüft, erkannt und in den Transfer gebracht; ein Lauf nach Zeitplan geht
      auch, wenn kein Laufwerksbuchstabe verbunden ist.
- [ ] **Archiv auf dem eigenen NAS**, Transfer lokal: Ablegen kopiert, prüft und löscht erst dann die Quelle; keine Teildatei bleibt
      liegen; Abbruch mitten im Kopieren (Netzkabel ziehen) lässt den Beleg im Transfer.
- [ ] Originale auf einem Laufwerk **ohne Papierkorb**, Liegezeit 1 Tag: nach Ablauf löscht kein Lauf; beim nächsten Öffnen von ai.TRI
      kommt „… Originale älter als 1 Tag endgültig löschen?“ (bei einem einzigen „1 Original älter als 1 Tag …“; Standard Nein). Die
      Liegezeit zählt ab dem Eingang in „Originale“ (`Originale.json`), nicht nach der Änderungszeit der Datei. Mit Papierkorb nennt das
      Protokoll beim Original „älter als 1 Tag“.
- [ ] **OneDrive-Platzhalter am Ziel:** im Archiv (OneDrive) eine Datei „nur online“ mit demselben Namen wie ein Vorschlag → abgelegt
      als ` (2)`, die Platzhalterdatei wurde **nicht** heruntergeladen (Symbol bleibt „nur online“).

## L. Monatslimit, Verbrauchsdatei

- [ ] Monatslimit knapp über dem bisherigen Verbrauch setzen, mehrere Scans: der Lauf stoppt vor der Benennung, sobald das Limit
      erreicht ist; Meldung „Monatslimit erreicht – Belege warten im Transferordner“; die Belege liegen texterkannt im Transfer.
- [ ] Mit gesetztem Monatslimit die Verbrauchsdatei des Monats (`ki-usage-<jjjj-MM>.json`) mit einem Editor kaputt machen (Kopie vorher
      sichern), einen Lauf starten: der Belegeingang meldet „Verbrauchsdatei beschädigt – Läufe ohne Fenster senden nichts, bis sie
      geprüft ist“ und sendet nichts. Danach eine andere KI-Funktion im Fenster benutzen (z. B. die Befehlspalette mit KI): daneben
      entsteht `ki-usage-<jjjj-MM>.json.defekt-<Zeit>`, gezählt wird in einer neuen Datei – der Belegeingang sendet weiter nichts. Die
      `.defekt-…`-Datei ansehen und löschen → der nächste Lauf sendet wieder.

## M. Lokales Modell

- [ ] Ollama als lokalen Anbieter einrichten und im Job wählen: „Was gesendet wird“ und die Erlaubnis sagen „… ist als lokal
      eingerichtet – die Daten bleiben im eigenen Rechner bzw. Netz.“
- [ ] Lauf mit Ollama: Vorschläge kommen (Qualität notieren); kein Monatslimit greift.
- [ ] Die Adresse des Anbieters ändern (z. B. anderer Port): die Erlaubnis des Jobs gilt nicht mehr, ein Lauf sendet nichts, bis sie im
      Job-Fenster neu bestätigt ist.

## N. Ohne Netz und ohne Schlüssel

- [ ] Netz trennen, Scans einlegen, „Jetzt abarbeiten“: Prüfung und Texterkennung laufen, die Belege warten im Transfer; Meldung mit
      Grund, kein Absturz.
- [ ] Ohne Schlüssel bzw. Anbieter „Aus“: ebenso; in der Liste „noch kein Vorschlag“; von Hand benennen (F2) und ablegen (Strg+O,
      Strg+Eingabe) geht.

## O. Rückgängig einer Ablage auf das NAS in einen neuen Ordner

- [ ] Einen Beleg in einen **neuen** Ordner auf dem NAS freigeben (der Ordner hat viele Dateien bzw. das NAS antwortet langsam, sodass
      die Prüfung länger als 2 Sekunden dauert). Strg+Z: nach kurzer Zeit erscheint der Wartehinweis mit „Abbrechen“; Esc bricht ab,
      nichts verändert.
- [ ] Erneut Strg+Z, warten: der Beleg ist zurück im Transfer; der neue Ordner bleibt stehen (kein Papierkorb) und steht als eigene
      Aktion „… Ordner angelegt“ im Verlauf. Ein weiteres Strg+Z überspringt sie und bietet die nächstältere Aktion an.

## P. Abgeschottete Hilfsprozesse

- [ ] Während eines Laufs mit einer mehrseitigen Datei im Task-Manager (Details, Spalte „Integritätsstufe“ einblenden – oder Process
      Explorer) nachsehen: `aitri-pdftool.exe`, `aitri-docreader.exe` (bei „Namen aus dem Inhalt“ mit einer Office-Datei) und
      `tesseract.exe` laufen auf **„Niedrig“**, `ai.TRI.exe` auf „Mittel“.
- [ ] Nach dem Lauf liegen im Temp-Ordner keine neuen `aitri-<Kennung>`-Ordner mehr.
- [ ] ai.TRI in einen Ordner mit einem Zeichen außerhalb der Codepage (z. B. `C:\Test-Ł\ai.TRI`) legen: der Lauf meldet „Die
      Texterkennung kann den Programmordner nicht lesen …“, die Scans bleiben im Eingang.
