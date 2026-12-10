# Prüfliste Stand 2 (Version 0.2.0) – Test von Hand

Für den Autor vor der Freigabe. Was die automatischen Tests nicht sehen können: echte Laufwerke, echte Fenster, echte Programme und
**echte KI-Anbieter** (die Tests senden nie eine Anfrage ins Netz). Jeden Punkt abhaken; Abweichungen mit Datum notieren. Die Prüfliste
von Stand 1 ([Pruefliste-Stand-1.md](Pruefliste-Stand-1.md)) gilt weiter; hier steht nur, was Stand 2 dazubringt.

**Vorbereitung:** `build.cmd release` (oder das Release-Zip) und den Ordner `ai.TRI` an einen lokalen Ort kopieren – nie vom
Netzlaufwerk starten, außer wo es ausdrücklich darum geht. Prüfen, dass `aitri-docreader.exe` neben `ai.TRI.exe` liegt. Testdateien
in einem eigenen Ordner, z. B. `C:\aitri-test`, anlegen und am Ende wieder löschen. Versteckte Dateien einblenden (Strg+H), damit
Zwischennamen auffallen würden.

Für die KI bereitlegen: einen Anthropic-Schlüssel, Zugang zu einem OpenAI-kompatiblen Dienst (z. B. OpenAI selbst) und ein lokales
Modell: [Ollama](https://ollama.com) installieren, `ollama pull llama3.2` (oder ein anderes Modell).

## A. Start und Selbsttest aus dem Zip

- [ ] Zip entpacken, `ai.TRI.exe` starten: Titel „ai.TRI DATAmanager 0.2.0“. Ohne `ki.json` sind keine KI-Teile zu sehen (keine
      „Beschreiben (KI)“-Kästchen, keine Quelle „Aus dem Inhalt“, keine KI-Zeile in der Befehlspalette).
- [ ] **Startzeit:** nach dem Hochfahren `ai.TRI.exe --selftest start out=start.txt limit=2000`, danach zweimal mit `limit=1000` –
      jeweils `ok`, Exit 0. Die Einstellungsdateien haben danach dieselbe Änderungszeit wie vorher.
- [ ] **Leistung:** `ai.TRI.exe --selftest perf dir=<leerer lokaler Ordner> out=perf.txt` – alle Zeilen `ok`, Exit 0, Ordner danach
      leer. (Bekannt: gab es neben `ai.TRI.exe` noch keinen Ordner `Einstellungen`, liegt danach ein leerer da – harmlos.)
- [ ] Mit einer Einstellung aus Stand 1 (Ordner `Einstellungen` von 0.1.0 daneben) starten: alles wie vorher, neue Dateien
      (`undo.jsonl`, `ki.json` …) entstehen erst bei Gebrauch.

## B. Rückgängig

Jede Operationsart einmal ausführen, dann **Strg+Z** (Rückfrage, Eingabe), danach das Ergebnis im Explorer ansehen:

- [ ] Kopieren (F5) mehrerer Dateien und eines Ordners → die Kopien liegen danach im Papierkorb, die Quellen unberührt.
- [ ] Kopieren mit **Überschreiben** einer vorhandenen Datei → Titel im Verlauf endet auf „Überschreiben lässt sich nicht rückgängig
      machen“; Strg+Z nimmt nur die neu entstandenen Dateien zurück, die überschriebene bleibt in der neuen Fassung.
- [ ] Verschieben (F6) auf demselben Laufwerk und **auf ein anderes Laufwerk** (USB-Stick) → alles wieder am alten Ort; kein
      verwaister Hilfsordner `.aitri-undo-…` auf dem Stick oder im Ursprungsordner.
- [ ] Löschen in den Papierkorb (F8) → kommt aus dem Papierkorb an den alten Ort zurück.
- [ ] Umbenennen (F2), Neuer Ordner (F7), Neue Datei (Umschalt+F4) → zurück bzw. der neue Eintrag im Papierkorb.
- [ ] Ziehen und Ablegen zwischen den Panels (Kopieren und Verschieben) → ebenso zurücknehmbar.
- [ ] Endgültig löschen (Umschalt+F8) → erscheint **nicht** im Verlauf.
- [ ] **Verlauf** (Befehlspalette → „Rückgängig-Verlauf …“): neueste oben, Zeit, Titel, Schritte, Herkunft „Benutzer“;
      zurückgenommene grau und nicht wählbar; Pfeiltasten, Bild↑/↓, Pos1/Ende, Eingabe, Esc.
- [ ] **Nach Neustart:** eine Datei kopieren, ai.TRI beenden, neu starten, Strg+Z → die Kopie wird zurückgenommen.
- [ ] **Nach fremder Änderung** – jeweils danach Strg+Z: Rückfrage „Lässt sich nicht rückgängig machen“ mit Grund, **nichts** wird
      zurückgenommen:
  - [ ] die Kopie im Editor geändert und gespeichert („Seither verändert“),
  - [ ] einen **Ordner** kopiert, darin in einem Unterordner eine Datei im Editor geändert (bzw. eine neue Datei angelegt) – „Seither
        verändert“ beim Ordner, nichts landet im Papierkorb; ebenso nach Verschieben eines Ordners (F6) und Arbeiten darin,
  - [ ] die umbenannte Datei im Explorer nochmals umbenannt oder gelöscht („Nicht mehr vorhanden“),
  - [ ] am alten Ort inzwischen eine Datei gleichen Namens angelegt („Ursprungsort ist belegt“),
  - [ ] nach F8 den Papierkorb geleert („Nicht mehr im Papierkorb“).
- [ ] **Teilrücknahme:** drei Dateien verschieben, eine davon im Zielordner in Word/Excel öffnen (gesperrt), Strg+Z → Fehler für die
      gesperrte Datei, die anderen sind zurück. Verlauf: „teilweise zurückgenommen – 1 von 3 Schritten offen“. Word schließen, Strg+Z
      → auch die letzte ist zurück; der Eintrag ist grau.
- [ ] Auf ein **Netzlaufwerk ohne Papierkorb** kopieren, Strg+Z → „Kein Papierkorb – würde endgültig gelöscht“, nichts gelöscht.
- [ ] **Zwei Programme gleichzeitig** (zweimal `ai.TRI.exe` aus demselben Ordner): in beiden etwas kopieren/umbenennen; der Verlauf
      zeigt in beiden alle Aktionen, kein Eintrag fehlt oder ist kaputt; `undo.jsonl.lock` liegt danach harmlos im Einstellungsordner.
- [ ] Strg+Z zweimal schnell hintereinander: höchstens eine Rücknahme läuft, eine zweite meldet sich sauber.

## C. Mehrfach-Umbenennen

- [ ] Strg+M auf markierten Dateien: Bausteine per Alt+Buchstabe (`[N]`, `[N1-3]`, `[E]`, `[C]`, `[D]`, `[T]`), Zähler mit Start,
      Schritt und Stellen, Suchen/Ersetzen mit und ohne regulären Ausdruck, `.jpeg` → `.jpg`, Schreibweisen; die Vorschau folgt
      jeder Eingabe sofort.
- [ ] Konflikte rot und „erst beheben“: zwei gleiche Zielnamen, ein Name, den es im Ordner schon gibt, `CON`/`NUL`, `:` oder `?` im
      Namen, ein Name über 255 Zeichen, leerer Name. Eingabe führt dann nichts aus.
- [ ] F2 ändert eine Zeile von Hand („von Hand geändert“), leer = zurück zur Vorlage. Vorlage speichern, laden, löschen; nach Neustart
      noch da (`rename-templates.json`).
- [ ] **Tausch:** zwei Dateien `a.txt` und `b.txt` per F2 über Kreuz benennen → umbenannt, Inhalte vertauscht (vorher Inhalte
      unterscheidbar machen); keine `.aitri-ren`-Dateien übrig. **Ring** `a → b → c → a` ebenso. Nur Groß-/Kleinschreibung
      (`rechnung.PDF` → `Rechnung.pdf`).
- [ ] Danach jeweils **Strg+Z**: alle Namen wieder wie vorher, eine Aktion im Verlauf.
- [ ] Viele Dateien (z. B. 2.000) umbenennen und in der Auftragsanzeige (Strg+J) mittendrin abbrechen: alle Namen wie vorher, keine
      Zwischennamen übrig.
- [ ] Eine Datei der Liste ist gesperrt (in Word geöffnet): der Lauf setzt alle schon geänderten Namen zurück und fragt nach;
      „Wiederholen“ nach dem Schließen von Word benennt alle um.
- [ ] Der Dialog im kleinen Fenster (Fenster auf etwa 1.000 × 600 und noch niedriger verkleinern): zuerst wird die Vorschau kürzer,
      dann lässt sich der Regelteil oben blättern (Mausrad; Tab springt auch zu verdeckten Feldern und blättert sie herein); Knöpfe und
      Hilfe bleiben sichtbar – auch mit „Beschreiben (KI)“ und mit der Quelle „Aus dem Inhalt (KI)“. Alles per Tastatur bedienbar
      (Tab-Reihenfolge, Esc, Alt+Buchstaben).

## D. Ansehen, Bearbeiten, Schnellansicht

Testdateien (PowerShell):

```
md C:\aitri-test | Out-Null; cd C:\aitri-test
# 2 GB Text mit Zeilen
$b = [Text.Encoding]::ASCII.GetBytes((('x' * 98) + "`r`n") * 10000); $f = [IO.File]::OpenWrite("$PWD\gross.txt")
1..2000 | % { $f.Write($b, 0, $b.Length) }; $f.Close()
# 200 MB ohne Zeilenumbruch
$b = [Text.Encoding]::ASCII.GetBytes('y' * 1MB); $f = [IO.File]::OpenWrite("$PWD\einezeile.txt"); 1..200 | % { $f.Write($b, 0, $b.Length) }; $f.Close()
# ANSI (Windows-1252) und UTF-16 mit und ohne BOM
[IO.File]::WriteAllText("$PWD\ansi.txt", "Grüße – äöü ß €`r`n", [Text.Encoding]::GetEncoding(1252))
[IO.File]::WriteAllText("$PWD\utf16.txt", "Grüße – äöü ß €`r`n", [Text.Encoding]::Unicode)
[IO.File]::WriteAllText("$PWD\utf16-ohne-bom.txt", "Grüße – äöü ß €`r`n", (New-Object Text.UnicodeEncoding($false, $false)))
# große Bilder (8000 × 6000) als PNG und JPEG
Add-Type -AssemblyName System.Drawing; $bmp = New-Object Drawing.Bitmap 8000, 6000; $g = [Drawing.Graphics]::FromImage($bmp)
$g.Clear([Drawing.Color]::SteelBlue); $g.FillEllipse([Drawing.Brushes]::Gold, 1000, 1000, 3000, 3000)
$bmp.Save("$PWD\gross.png"); $bmp.Save("$PWD\gross.jpg", [Drawing.Imaging.ImageFormat]::Jpeg); $g.Dispose(); $bmp.Dispose()
```

- [ ] F3 auf `gross.txt`: das Fenster zeigt sofort den Anfang; die Statuszeile zählt „Index: n Zeilen …“ hoch, bis „20.000.000 Zeilen“.
      Währenddessen blättern, Strg+Ende, F7 suchen – ai.TRI bleibt flüssig, der Speicher im Task-Manager bleibt klein.
- [ ] F3 auf `einezeile.txt`: öffnet sofort, W schaltet den Umbruch, kein Einfrieren.
- [ ] `ansi.txt` zeigt „Windows-1252“, `utf16.txt` und `utf16-ohne-bom.txt` „UTF-16“ – Umlaute, ß und € jeweils richtig.
- [ ] 1 / 2 / 3 (Text / Hex / Bild), N / P (nächste/vorige Datei, „Letzte Datei“ am Ende), Esc schließt; Lage und Größe des Fensters
      gelten beim nächsten Mal wieder.
- [ ] `gross.png` und `gross.jpg`: werden **echt dekodiert** und eingepasst gezeigt, + / − / 0 und Strg+Mausrad zoomen; die Statuszeile
      nennt 8000 × 6000. Ein Bild über 150 Mio. Bildpunkte (z. B. eine riesige Panoramaaufnahme) meldet „Bild zu groß zum Anzeigen“.
- [ ] Eine in Word geöffnete (gesperrte) Datei mit F3: Meldung im Betrachter, kein Hängen.
- [ ] **Fehlende Datei:** Betrachter auf einer Datei öffnen, die nächste Datei im Explorer löschen, N drücken → Meldung, dass sie
      fehlt; P geht zurück.
- [ ] F3 auf einem Ordner: Hinweis statt Betrachter.
- [ ] **Externer Betrachter:** Einstellungen → Programme → „Betrachter hinzufügen“: Endung `pdf`, Programm über **„…“ im Dateidialog**
      wählen (z. B. `SumatraPDF.exe`), Argumente `-reuse-instance %1`. F3 auf einer PDF (auch mit Leerzeichen im Pfad) öffnet sie
      dort, Umschalt+F3 im eingebauten. Programmpfad falsch eintragen → Fehlermeldung, ai.TRI bleibt bedienbar.
- [ ] **Bearbeiten:** F4 auf `.txt` ohne Regel öffnet das Bearbeiten-Programm des Systems (Editor); mit Editorregel (z. B.
      Notepad++) dieses. F4 auf einer **`.pdf`** (Dateityp ohne „Bearbeiten“) öffnet sie mit dem Standardprogramm statt einer
      Fehlermeldung.
- [ ] **F4 auf einer `.exe`** (z. B. eine Kopie von `notepad.exe` im Testordner) und auf einer `.lnk`-Verknüpfung zu einem Programm:
      **nichts startet**, nur die Meldung „Für diesen Dateityp ist kein Bearbeiten-Programm eingerichtet.“. F4 auf einer `.bat` bzw.
      `.ps1` öffnet sie im Editor (wo der Typ „Bearbeiten“ kennt) oder meldet dasselbe – ausgeführt wird sie nie.
- [ ] **Schnellansicht** Strg+Q: das andere Panel zeigt die Datei unter dem Cursor (Text, Bild) bzw. für einen Ordner eine Übersicht;
      Cursor schnell bewegen – keine veraltete Anzeige, kein Ruckeln. Großer Ordner auf dem NAS: Übersicht „unvollständig“, nichts
      hängt. Strg+Q beendet sie. Notieren, was Strg+U (Seiten tauschen) während der Schnellansicht tut.

## E. KI einrichten – echte Anbieter

- [ ] Ohne Anbieter: alle KI-Teile ausgeblendet, das Programm ist voll nutzbar (Abschnitte B–D gehen ohne KI).
- [ ] **Claude:** Einstellungen → KI → „Anbieter hinzufügen …“, Art Anthropic, Schlüssel eingeben, **Verbindung testen** → „Verbindung
      in Ordnung.“ Übernehmen. Der Schlüssel wird nie wieder angezeigt; die Liste sagt „Schlüssel gespeichert“.
- [ ] `ki.json` im Editor öffnen: kein Schlüssel darin. `secrets.dat` ist nicht lesbar (verschlüsselt). Tastenbelegung exportieren:
      kein Schlüssel in der Datei.
- [ ] Falscher Schlüssel: Verbindungstest scheitert mit verständlicher Meldung, ohne den Schlüssel zu zeigen.
- [ ] **OpenAI-kompatibler Dienst** (z. B. `https://api.openai.com/v1`, ein Modell, Schlüssel): Verbindungstest in Ordnung.
- [ ] **Ollama lokal:** Art OpenAI-kompatibel, Adresse `http://localhost:11434/v1`, Modell `llama3.2`, Häkchen **„Lokal“**, kein
      Schlüssel: Verbindungstest in Ordnung; die Liste sagt „lokal – bleibt im eigenen Rechner bzw. Netz“.
- [ ] **„Lokal“ nur bei lokaler Adresse:** bei einer entfernten Adresse (z. B. `https://api.openai.com/v1`) ist das Häkchen „Lokal“
      gesperrt, mit Hinweis warum; mit `http://localhost:…` oder `http://192.168.…` lässt es sich setzen. Zusätzlich in `ki.json` bei
      einem entfernten Anbieter von Hand `"IsLocal": true` eintragen und neu starten: die Rückfrage sagt trotzdem **nicht** „bleibt im
      eigenen Rechner bzw. Netz“, das Monatslimit gilt für ihn.
- [ ] **Unverschlüsselt:** im Anbieterdialog `http://api.openai.com/v1` (ohne s) eintippen → roter Hinweis „Unverschlüsselt (http://) an
      eine Adresse außerhalb des eigenen Netzes …“; bei `https://…`, `http://localhost:…` und `http://192.168.…` kein Hinweis.
- [ ] **Schlüssel fehlt:** einen Anthropic-Anbieter einrichten, einer Funktion zuweisen (z. B. Palette), dann im Anbieterdialog
      „Schlüssel entfernen“ und übernehmen → die Liste sagt „Schlüssel fehlt“, die Funktion ist nicht mehr benutzbar (keine Zeile „Mit
      KI: …“ in der Palette, statt still nichts zu tun); „Verbindung testen“ meldet „Für … ist kein Schlüssel gespeichert.“ – gesendet
      wird nichts.
- [ ] Je Funktion einen Anbieter wählen (Palette → Claude, Muster → Ollama, Beispiel → OpenAI-kompatibel, Namen aus dem Inhalt →
      Claude), Modell leer lassen (Vorgabe) bzw. eins eintragen.
- [ ] **Umgebungsvariable:** in einer Konsole `$env:ANTHROPIC_BASE_URL = 'http://127.0.0.1:9'`, ai.TRI von dort starten, eine
      Claude-Funktion benutzen → funktioniert wie sonst (das Ziel bleibt die eingestellte bzw. die offizielle Adresse).
- [ ] **Ohne Netz** (WLAN aus): Claude-Funktion → klare Meldung, nichts hängt, der Rest bleibt bedienbar; Ollama geht weiter.
- [ ] Mit Einstellungen in einem schreibgeschützten Ordner (`portable.txt`, siehe Prüfliste Stand 1): die KI-Gruppe ist nur zum
      Ansehen, mit Hinweis; kein Schlüssel wird gespeichert.
- [ ] Den Programmordner samt `Einstellungen` auf einen anderen Rechner/Benutzer kopieren: dort heißt es „Schlüssel fehlt“ (die
      Schlüssel lassen sich nur hier entschlüsseln); neu eingeben geht.

## F. Zustimmung und Datenschutz

- [ ] **Erstes Senden** jeder Funktion: Rückfrage mit Funktion, Anbieter und Datenarten; **Eingabe = Abbrechen** (nichts gesendet,
      Verbrauch unverändert). „Senden“ ohne Häkchen: beim nächsten Mal wird wieder gefragt. Mit „Für diese Funktion nicht mehr fragen“:
      danach ohne Rückfrage.
- [ ] Bei Ollama sagt die Rückfrage „– bleibt im eigenen Rechner bzw. Netz“.
- [ ] Bei „Namen aus dem Inhalt“ nennt die Rückfrage „Hinweise und Absenderliste“ unter den Datenarten.
- [ ] „Zustimmung zurücknehmen“ in den Einstellungen → beim nächsten Senden wird wieder gefragt. Anbieter einer Funktion wechseln →
      ebenso.
- [ ] „Jedes Mal fragen“: Rückfrage vor jedem Senden, ohne Häkchen „nicht mehr fragen“.
- [ ] **Was gesendet wird:** mit einem lokalen Dienst, der jede Anfrage protokolliert (z. B. LM Studio mit Entwickleransicht), je
      Funktion nachsehen: nur Dateinamen, **keine Pfade** (weder Laufwerk noch Ordnernamen darüber), nur die in der Rückfrage
      genannten Datenarten.

## G. Die vier KI-Funktionen

- [ ] **Palette in Alltagssprache** (Strg+P): „zeige nur PDFs, die größten zuerst“, „markiere alle Bilder von 2024“, „öffne den Ordner
      Rechnungen“, „lösche alle tmp-Dateien“. Jeweils Vorschau („Vorschau: …“), erst die zweite Eingabe führt aus; Öffnen und Löschen
      fragen vorher nach (Standard Abbrechen). `?` am Anfang fragt immer die KI. Esc während „Warte auf die KI …“ bricht ab, es
      passiert nichts. Weitertippen verwirft eine wartende Anfrage.
- [ ] **Muster aus Sprache:** Num + → „Beschreiben (KI)“ (Alt+B) → „alle Rechnungen von 2024“ → Muster mit Erklärung und Trefferzahl,
      im Feld änderbar; Eingabe markiert. Im Mehrfach-Umbenennen im Suchfeld ebenso (regulärer Ausdruck, Trefferzahl der Vorschau).
- [ ] **Umbenennen nach Beispiel:** im Mehrfach-Umbenennen zwei Zeilen von Hand ändern (F2), „Regel ableiten (KI)“ (Alt+L) → die Felder
      der Regel sind gefüllt, die Vorschau passt. Widersprüchliche Beispiele → Meldung, die Regel wird nicht übernommen.
- [ ] **Namen aus dem Inhalt** (Strg+M → „Aus dem Inhalt (KI)“, Alt+K → „Vorschläge holen“, Alt+H) mit:
  - [ ] einer **PDF mit Text** (z. B. eine Rechnung),
  - [ ] einer **gescannten PDF** ohne Textebene (die Rückfrage nennt dann zusätzlich „Seitenbilder“),
  - [ ] einer **docx** und einer xlsx,
  - [ ] einem großen Foto bzw. Scan als **JPEG und PNG über 4096 Bildpunkte** (z. B. `gross.jpg` oben): wird verkleinert gesendet,
        keine Meldung „zu groß“ vom Anbieter.
- [ ] Die Rückfrage kommt **einmal je Lauf** und nennt die Zahl der Dateien („Gilt für diesen Durchgang: n Dateien …“) – auch mit
      „Jedes Mal fragen“ nicht je Datei.
- [ ] Fortschritt während des Holens; **Esc hält an**, erhaltene Vorschläge bleiben. **Während des Holens eine noch nicht gelesene Zeile
      abwählen** (Leertaste): sie wird weder gelesen noch gesendet (Verbrauch: eine Anfrage weniger).
- [ ] **Netz weg beim Holen:** mehrere Dateien, WLAN aus, „Vorschläge holen“ → nach der ersten Datei „Angehalten nach 1 von n: Keine
      Verbindung …“, **eine** Meldung statt einer je Datei.
- [ ] Absenderliste (Alt+S): hinzufügen, ändern, löschen, Import und Export; ein Absender aus der Liste erscheint als Kurzform. Unsichere
      Vorschläge gelb, Begründung unter der Liste; F2 und Leertaste je Zeile. „Umbenennen“ → eine Rückgängig-Aktion; neue Absender
      stehen danach in der Liste (`naming.json`).
- [ ] **Präparierte und kaputte Dokumente** – das Programm bleibt bedienbar, die Zeile zeigt eine Meldung, die übrigen laufen weiter:
  - [ ] eine kaputte PDF (`[IO.File]::WriteAllBytes("C:\aitri-test\kaputt.pdf", [byte[]](1..2000 | % { $_ % 256 }))`),
  - [ ] eine kennwortgeschützte PDF,
  - [ ] eine leere `.docx` (0 Byte) und eine umbenannte `.txt` als `.pdf`,
  - [ ] eine PDF bzw. docx über 256 MB („Datei zu groß zum Lesen“; z. B. eine große PDF mit vielen Scans – eine große Textdatei
        dagegen wird gelesen, nur ihr Anfang).
  Im Task-Manager erscheint je Datei kurz `aitri-docreader.exe`; der Speicher von `ai.TRI.exe` bleibt klein.
- [ ] In einer Kopie des Programmordners `pdfium.dll` löschen: PDF mit Text wird weiter gelesen; die gescannte PDF meldet „Seitenbilder
      sind nicht möglich: die PDF-Bibliothek PDFium fehlt.“
- [ ] **Unbrauchbare Antwort / Ablehnung:** in Ollama ein Modell anlegen, das nie JSON liefert (Modelfile: `FROM llama3.2` und
      `SYSTEM "Antworte immer nur mit dem Satz: Das lehne ich ab."`, dann `ollama create ablehner -f Modelfile`) und einer Funktion
      zuweisen → Meldung, nichts wird ausgeführt. Kommt bei Claude einmal eine echte Ablehnung, erscheint sie als eigene Meldung mit
      Kategorie – notieren.

## H. Verbrauch, Kosten, Monatslimit

- [ ] Nach einigen Anfragen: Einstellungen → KI → „Verbrauch in diesem Monat“ zeigt je Anbieter und Modell Anfragen, Tokens und
      geschätzte Kosten; Summe. Mit der Anthropic-Konsole vergleichen (Tokens etwa gleich). Ollama: Tokens ohne Kosten, Hinweis
      darunter. Der Verbindungstest zählt mit.
- [ ] Monatslimit auf `0,01` setzen, eine Claude-Funktion benutzen: die Rückfrage nennt das erreichte Limit (zusätzlich zu den
      Datenarten); Abbrechen sendet nichts. Ollama fragt deswegen nicht.
- [ ] Monatslimit leeren → keine Limit-Rückfrage mehr. Ungültige Eingabe (`abc`) → Hinweis, das alte Limit gilt.
- [ ] Zwei Programme gleichzeitig senden lassen: die Zahlen addieren sich richtig (`ki-usage-<jjjj-MM>.json`).

## I. Thema, Sprache, Tastatur

- [ ] Hell und dunkel: Betrachterfenster, Rückfrage vor dem Senden, Anbieterdialog, Absenderliste, Rückgängig-Rückfrage und -Verlauf,
      Mehrfach-Umbenennen (rote und gelbe Zeilen gut lesbar) – Fokus immer sichtbar.
- [ ] Englisch: alle neuen Dialoge ohne deutsche Texte (bekannt: die Bausteine der Benennung wie `{Absender}` bleiben deutsch).
- [ ] Alle neuen Tasten aus dem README (F3, Umschalt+F3, F4, Strg+Q, Strg+M, Strg+Z) und die Vorlage „Mac-tauglich“ (Cmd+Y,
      Cmd+Umschalt+Y, Cmd+E, Cmd+Alt+Y, Cmd+Umschalt+R, Cmd+Z – in der Tastenbelegung ansehen); die F-Tasten-Leiste zeigt F3/F4.
- [ ] Jeder neue Dialog ganz ohne Maus: Tab-Reihenfolge, Alt+Buchstaben, Eingabe, Esc.

## J. Bekannte Grenzen von Stand 2

Zur Kenntnis, kein Fehler dieses Stands:

- Wird beim Verschieben ein neuer Zielordner angelegt, bleibt er nach dem Rückgängigmachen leer stehen.
- Rückgängig erkennt Änderungen in einem kopierten, angelegten oder verschobenen Ordner an Zahl der Dateien und Unterordner,
  Gesamtgröße und jüngster Änderungszeit (auf 2 s genau). Eine Änderung, die all das gleich lässt (z. B. eine Datei durch eine gleich
  große mit alter Änderungszeit ersetzt), bleibt unbemerkt. Bei sehr großen Ordnern dauern Aufzeichnen und Vorprüfung entsprechend
  länger (der ganze Baum wird gelesen). Aktionen, die vor dieser Prüfung aufgezeichnet wurden, prüfen nur den Ordner selbst; die
  Rückfrage nennt dann die Zahl der Einträge, die mit in den Papierkorb wandern.
- Im Mehrfach-Umbenennen gelten Namen, die nur aus Punkt und Endung bestehen (z. B. `.env`), als leer – außer der Eintrag hieß schon so.
- Stürzt ai.TRI (oder der Rechner) mitten im Mehrfach-Umbenennen ab, können Zwischennamen `.<Name>.<8 Zeichen>.aitri-ren` liegen
  bleiben. Verloren ist nichts; von Hand zurückbenennen (der alte Name steht zwischen dem ersten Punkt und dem Kennzeichen).
- Der Leistungs-Selbsttest (`--selftest perf`) legt neben `ai.TRI.exe` einen leeren Ordner `Einstellungen` an, wenn es noch keinen gibt.
- Palette in Alltagssprache: „größer als“ wird als „mindestens“ umgesetzt (die Vorschau zeigt ≥). Filter und Markierungen eines Plans
  werden vor der Rückfrage zu einem Befehl gesetzt und bleiben bei „Nein“ stehen (Esc bzw. Strg+Umschalt+A heben sie auf).
- Namen aus dem Inhalt: eine präparierte Datei kann den Leseprozess bis zu 60 Sekunden beschäftigen; jede Datei startet einen kurzen
  Leseprozess (etwa 0,2–0,5 s). Text, den Word nur als Ersatzdarstellung speichert (z. B. manche Emojis), fehlt; Text aus Textfeldern
  hängt an der umgebenden Zeile. Die Bausteine der Benennung heißen auch in der englischen Oberfläche `{Absender}`, `{Betreff}` usw.
- Ein nicht lesbarer Papierkorb meldet beim Rückgängigmachen „Nicht mehr im Papierkorb“.
- „Jedes Mal fragen“ heißt: Läufe ohne Fenster (Jobs, ab Stand 3) senden für diese Funktion nichts.
- Nicht enthalten (spätere Stände): Belegeingang und Jobs (Stand 3), Suche, flache Ansicht, Ordnervergleich (Stand 4), zip,
  Ordnergrößen, Prüfsummen, Terminal-hier-Befehl, Explorer-Kontextmenü, Eigenschaften und Verknüpfungen (Stand 5).
- Das Programm ist nicht signiert („unbekannter Herausgeber“).
