# Prüfliste: Verschlüsselte Ziele (Dropbox, OneDrive, Google Drive, lokal)

Diese Liste ist für den Test mit **echten Konten** und echten Laufwerken. Was ohne Cloud prüfbar ist, prüfen die automatischen Tests (restic gegen lokale Repositorys, die Befehle des Notfallblatts wörtlich ausgeführt). Hier geht es um das, was nur ein Mensch mit einem Konto, einem Browser und einem Laufwerk zum Abziehen sehen kann. Jeder Schritt hat ein Kästchen und das erwartete Ergebnis. Bei Abweichung: Protokoll (Verlauf → „Protokoll …“) und Bildschirmfoto der Meldung aufheben.

Hinweise vorab

- Ein **eigenes, leeres Testkonto** oder einen eigenen Testordner nehmen, nie den einzigen Bestand echter Daten. Als Quelle einen Testordner mit etwa 20 kleinen Dateien in zwei Unterordnern anlegen (Texte, ein paar Bilder, eine Datei über 50 MB), darunter eine Datei mit Umlauten und Leerzeichen im Namen (zum Beispiel `Übung Nr 1.txt`) und eine mit einem erkennbaren Wort im Namen (zum Beispiel `GEHEIM-Projektplan.txt`), nach dem im Web beim Anbieter gesucht wird.
- Je Anbieter einen eigenen, leeren Zielordner beim Anbieter verwenden (zum Beispiel `Pruefung-Verschluesselt`), nie die oberste Ebene des Kontos. Der Zielordner muss leer sein, sonst legt das Programm dort kein Repository an.
- In diese Datei **keine** Kontonamen, Adressen, Kennwörter oder echten Ordnernamen eintragen (öffentliches Repository). Eigene Notizen woanders machen. Das Kennwort der Prüfung ist ein Wegwerf-Kennwort; das Notfallblatt danach vernichten.
- Das Programm muss lokal laufen (nicht vom Netzlaufwerk); `tools\rclone.exe` und `tools\restic.exe` liegen neben der exe.
- Die Abschnitte A bis F gelten je Anbieter, G bis I nur einmal (mit einem lokalen Ziel).
- Die Anmeldung und das Prüfen der Browser-Umgebung bei der Anmeldung stehen in `Pruefliste-Anmeldung-Kennwort.md`; diese Liste setzt voraus, dass die Konten angemeldet sind.

Anbieter: ☐ Dropbox   ☐ OneDrive privat   ☐ OneDrive geschäftlich   ☐ Google Drive
Programmversion in der Titelleiste: 1.9 ☐

---

## A. Verschlüsseltes Ziel einrichten (je Anbieter)

1. ☐ Bereich **Sichern** → **Neu …**: Auftrag „Test“ mit dem Testordner als Quelle anlegen, **Ziel hinzufügen**, den Anbieter und das angemeldete Konto wählen, im Ordnerbaum `Pruefung-Verschluesselt` anlegen und wählen.
   Erwartet: Als Ablageart gibt es neben „Mit Zeitreise“ und „Spiegel“ die Wahl **Verschlüsselt**; dazu zwei Sätze: am Ziel ist nichts lesbar, zurück kommt man vorerst nur mit Notfallblatt und restic.
2. ☐ **Verschlüsselt** wählen, weiter.
   Erwartet: Eine Seite zum Kennwort mit der Wahl „erzeugen“ (Vorgabe) oder „selbst eingeben“ und, falls das Ziel schon eine Sicherung enthält, „Vorhandene Sicherung verbinden“ (hier noch nicht wählen). Das erzeugte Kennwort steht in Gruppen mit gut lesbaren Zeichen.
3. ☐ Probe: **selbst eingeben**, nacheinander zwei Kennwörter mit je mindestens 12 Zeichen (so prüft jedes nur eine Regel): eines mit Umlaut (zum Beispiel „Größenordnung-42“) und eines mit Leerzeichen am Ende (zum Beispiel „Wanderweg-2026 “ mit Leerzeichen).
   Erwartet: Beide werden abgelehnt, jedes mit seiner eigenen Begründung (Umlaute lassen sich im Notfall nicht sicher eintippen; Leerzeichen am Anfang oder Ende sind nicht erlaubt). Danach wieder auf **erzeugen** stellen.
4. ☐ Verbindungstest.
   Erwartet: Das Programm prüft den Zielordner und meldet, dass er leer ist und die verschlüsselte Sicherung dort beim ersten Lauf angelegt wird. Noch **nichts** liegt am Ziel: im Web beim Anbieter ist der Ordner weiter leer. (Ein nicht leerer Ordner wird mit „Der Zielordner ist nicht leer“ abgelehnt.)
5. ☐ **Notfallblatt speichern …**, einen Ordner **außerhalb** des Testordners wählen, das Blatt öffnen.
   Erwartet: Eine druckbare Seite in der Sprache der Oberfläche mit Auftragsname, Kennwort in Gruppen, Ziel (Anbieter, Konto-Anzeigename, Ordner), restic-Version und vier Schritten mit wörtlichen Befehlen (restic laden, bei Cloud rclone einrichten und anmelden, Stände auflisten, letzten Stand zurückholen). **Keine** Anmeldedaten des Kontos auf dem Blatt.
6. ☐ Ohne den Haken „Ich habe das Notfallblatt gedruckt oder sicher abgelegt“ **Speichern**.
   Erwartet: Das Ziel lässt sich speichern, das Programm weist aber darauf hin, dass ohne Bestätigung nicht gesichert wird.
7. ☐ Auftrag speichern, dann **Jetzt sichern** auf dem Ziel (noch unbestätigt).
   Erwartet: Es wird **nicht** gesichert; Meldung „Notfallblatt nicht bestätigt“, die Zeile zeigt „Notfallblatt nicht bestätigt“ und führt mit „Notfallblatt bestätigen …“ zur Bestätigung. Beim Anbieter ist weiter nichts angelegt. Dasselbe in der Eingabeaufforderung: `"CSS ArchiveManager.exe" --cli job Test` endet mit Rückgabewert **19** (`echo %errorlevel%`).
8. ☐ **Notfallblatt bestätigen …**, Haken setzen, speichern.
   Erwartet: Die Zeile zeigt das Ziel als „noch nie gesichert“ (nicht mehr „Notfallblatt nicht bestätigt“, auch nicht nach dem gescheiterten Lauf aus Schritt 7); der Auftragsname ist im Ziel nirgends zu sehen.

## B. Erster und zweiter Lauf (je Anbieter)

1. ☐ **Probelauf** auf dem verschlüsselten Ziel.
   Erwartet: „Geplante Änderungen“ mit allen Dateien als neu; beim Anbieter ist **nichts** entstanden (Zielordner weiter leer).
2. ☐ **Jetzt sichern** (erster Lauf).
   Erwartet: Fortschritt in der Statuszeile, am Ende „in Ordnung“ mit der Zahl der neuen Dateien. Das Programm legt das Repository an. Die Übersicht zeigt „Verschlüsselt“, das Datum des letzten Stands und 1 Stand.
3. ☐ Sofort noch einmal **Jetzt sichern**.
   Erwartet: 0 neu, 0 geändert, 0 gelöscht; die Übersicht zeigt 2 Stände; der Lauf dauert deutlich kürzer (nur Prüfen, kaum Übertragung).
4. ☐ In der Quelle eine Datei ändern, eine löschen, eine neue anlegen; **Probelauf**, dann **Jetzt sichern**.
   Erwartet: Probelauf nennt 1 neu, 1 geändert, 1 gelöscht und ändert nichts; der Lauf bringt dasselbe; 3 Stände.
5. ☐ Eine Quelle mit einer Datei anlegen, deren Name auf einen Punkt oder ein Leerzeichen endet (`ende.` ist unter Windows nur mit Werkzeugen anlegbar), und sichern. (Optional.)
   Erwartet: Lauf „mit Warnungen“, die Datei ist mit Namen und Hinweis genannt (restic kann solche Namen unter Windows nicht lesen); alle anderen Dateien sind im Stand. Bei jedem weiteren Lauf kommt die Warnung wieder.
6. ☐ Bei einem Auftrag mit zwei Quellen, die beide `Docs` heißen (zum Beispiel `C:\a\Docs` und `D:\b\Docs`, falls vorhanden), sichern.
   Erwartet: Beide Quellen sind vollständig im Stand.

## C. Abbrechen und Fortsetzen (je Anbieter)

1. ☐ Eine größere Quelle (einige hundert MB oder mehrere tausend kleine Dateien) in einem zweiten Auftrag mit verschlüsseltem Ziel einrichten und **Jetzt sichern**; nach einigen Sekunden in der Statuszeile **Abbrechen**.
   Erwartet: Der Lauf endet als abgebrochen, ohne Fehlermeldung; das Ziel ist danach **nicht** „gesperrt“.
2. ☐ Gleich danach noch einmal **Jetzt sichern**.
   Erwartet: Der Lauf setzt fort und überträgt nur, was fehlt; endet „in Ordnung“. Die Übersicht zählt den vollständigen Stand, der abgebrochene Lauf erscheint nicht als Stand.
3. ☐ Optional: Programm mitten im Lauf im Task-Manager beenden (nicht nur Fenster schließen), neu starten und sofort sichern.
   Erwartet: Es läuft kein `restic.exe` oder `rclone.exe` im Task-Manager mehr (Windows beendet sie mit). Der nächste Lauf klappt oder meldet das Ziel als „gesperrt“; die Sperre eines hart beendeten Laufs löst sich spätestens nach etwa 30 Minuten (bekannte Grenze von restic unter Windows).

## D. Im Web beim Anbieter nachsehen (je Anbieter)

1. ☐ Im Browser den Zielordner `Pruefung-Verschluesselt` beim Anbieter öffnen.
   Erwartet: Nur die Struktur eines restic-Repositorys: Ordner `data`, `index`, `keys`, `locks`, `snapshots` und eine Datei `config`; alle Dateien darin haben nur Kennungen aus Hexziffern als Namen.
4. ☐ Die eine Datei im Ordner `keys` herunterladen und in einem Texteditor öffnen.
   Erwartet: Lesbares JSON (das ist bei restic so), aber bei `username` und `hostname` steht nur `csam` – weder der Windows-Benutzername noch der Rechnername.
2. ☐ In der Suche des Anbieters nach `GEHEIM`, nach `Übung` und nach einem Wort aus dem Inhalt einer Textdatei suchen.
   Erwartet: Keine Treffer. Es liegt **kein** Protokoll, keine Datei `job.txt`, kein `LIESMICH.txt`, kein Auftragsname und kein Klartext im Ordner (Ordner `_archivemanager` gibt es hier nicht).
3. ☐ Eine beliebige Datei aus `data` im Anbieter öffnen oder herunterladen.
   Erwartet: Unlesbarer Inhalt, kein Dateikopf eines bekannten Formats.

## E. Zurückholen nach dem Notfallblatt (je Anbieter)

Die Schritte genau nach dem Blatt ausführen, **ohne** das Programm: im Ordner, den das Blatt als Beispiel nennt (`C:\restic`), die von `build.cmd` geladenen `restic.exe` und `rclone.exe` ablegen (oder das aktuelle restic und rclone von den Herstellerseiten laden, wie es das Blatt sagt).

1. ☐ Eingabeaufforderung öffnen, `set PATH=%PATH%;C:\restic` (wie auf dem Blatt).
2. ☐ Nur bei Cloud-Zielen: rclone einrichten und das Konto anmelden, wie auf dem Blatt beschrieben. Das Blatt nennt als Namen der Verbindung den Platzhalter `NAME`; der Name ist frei wählbar, muss dann aber auch im Befehl stehen (`rclone:NAME:…` entsprechend ersetzen).
   Erwartet: Das Blatt reicht dafür aus; es fehlt kein Schritt.
3. ☐ Den Befehl „snapshots“ vom Blatt eingeben, das Kennwort **vom Papier abtippen**.
   Erwartet: Eine Liste mit den Ständen aus Abschnitt B (Marke `csam-…`, Rechnername).
4. ☐ Den Befehl „restore“ vom Blatt eingeben (leerer Zielordner).
   Erwartet: Die Dateien des letzten Stands liegen unter `<Ordner>\<Laufwerk>\<ursprünglicher Pfad>\…`; die Datei mit Umlauten und die große Datei sind vollständig. Ein Vergleich mit der Quelle (zum Beispiel `fc /b` oder Explorer-Größen) zeigt keine Abweichung. Endet restic mit „failed to restore timestamp“ für einen Ordner unter `C:\Users`, sind die Dateien trotzdem vollständig (Hinweis steht auf dem Blatt).
5. ☐ Dasselbe Kennwort mit einem **falschen** letzten Zeichen eingeben.
   Erwartet: restic lehnt es ab („wrong password“ o. ä.).

## F. Auftrag löschen und „Vorhandene Sicherung verbinden“ (je Anbieter)

1. ☐ Den Auftrag „Test“ in der Oberfläche löschen.
   Erwartet: Die Daten beim Anbieter bleiben (im Web nachsehen).
2. ☐ Neuen Auftrag „Test neu“ mit demselben Testordner anlegen, **Ziel hinzufügen**, dasselbe Konto und denselben Ordner `Pruefung-Verschluesselt`, Ablageart **Verschlüsselt**, **Vorhandene Sicherung verbinden**.
   Erwartet: Der Assistent weist darauf hin, dass Verbinden ein Rechnerwechsel ist und kein Parallelbetrieb, und fragt das Kennwort.
3. ☐ Zuerst ein falsches Kennwort eingeben.
   Erwartet: Abgelehnt mit „Das Kennwort passt nicht zur Sicherung am Ziel.“; nichts wird gespeichert.
4. ☐ Das richtige Kennwort **vom Notfallblatt abtippen**.
   Erwartet: Das Programm findet die Stände und nennt die Marke der vorhandenen Sicherung (bei mehreren Marken: Auswahl). Die Bestätigung lautet hier „Ich habe das Notfallblatt noch“.
5. ☐ Speichern und **Jetzt sichern**.
   Erwartet: Der Lauf legt **kein** neues Repository an, sondern setzt die vorhandene Sicherung fort: der erste Lauf liest alles neu, überträgt aber kaum etwas (nur, was fehlt); die Übersicht zählt die früheren Stände mit.
6. ☐ **Fehlendes Repository:** im Web beim Anbieter den Ordner `Pruefung-Verschluesselt` leeren und sichern.
   Erwartet: Der Lauf endet mit „Sicherung am Ziel fehlt oder ist eine andere“ („Es wird keine neue angelegt.“; Rückgabewert 21 auf der Kommandozeile) und legt **nicht** still ein neues Repository an.

## G. Kennwort ändern (einmal, mit einem lokalen Ziel)

1. ☐ Einen Auftrag mit einem verschlüsselten lokalen Ziel (und ersten Ständen) haben; **Notfallblatt** mit dem alten Kennwort aufheben.
2. ☐ Im Auftragsfenster **Kennwort ändern …**.
   Erwartet: Mit ungespeicherten Änderungen ist die Schaltfläche gesperrt, darunter steht „Bitte zuerst speichern.“; läuft oder wartet ein Lauf dieses Auftrags, steht dort „Ein Lauf des Auftrags „…“ läuft oder wartet noch. Das Kennwort lässt sich ändern, sobald er beendet ist.“ (läuft eine andere Sicherung: „Gerade läuft eine Sicherung. …“). Sonst fragt es das neue Kennwort (erzeugen oder selbst eingeben).
3. ☐ Kennwort ändern.
   Erwartet: Erfolgsmeldung „Das Kennwort ist geändert. Bitte jetzt das neue Notfallblatt speichern und bestätigen – das alte gilt nicht mehr.“; die Ziele gelten wieder als **unbestätigt**, es gibt ein neues Notfallblatt, das bestätigt werden muss. Ein Lauf ist erst nach der Bestätigung möglich (Rückgabewert 19 vorher). (Nennt die Meldung stattdessen ein Ziel, an dem das alte Kennwort noch öffnet, entfernt der nächste Lauf dort den alten Schlüssel; Schritt 5 dann erst nach diesem Lauf.)
4. ☐ Neues Blatt speichern, bestätigen, **Jetzt sichern**.
   Erwartet: Der Lauf klappt mit dem neuen Kennwort.
5. ☐ Mit dem **alten** Notfallblatt (oder dem alten Kennwort) auf der Kommandozeile `restic -r <Zielordner> snapshots` ausführen.
   Erwartet: Das alte Kennwort **öffnet das Repository nicht mehr** („wrong password“); das neue öffnet es.
6. ☐ Mit zwei verschlüsselten Zielen im Auftrag, von denen eines nicht erreichbar ist (Laufwerk abgezogen): **Kennwort ändern …**.
   Erwartet: Abgelehnt, das nicht erreichbare Ziel wird genannt; nichts ist geändert (das alte Kennwort gilt weiter an beiden Zielen).

## H. USB-Laufwerk mitten im Lauf abziehen (lokales Ziel)

1. ☐ Verschlüsseltes Ziel auf einem USB-Laufwerk (leerer Ordner) mit einer größeren Quelle einrichten (einige hundert MB), Blatt bestätigen, **Jetzt sichern**.
2. ☐ Das Laufwerk **mitten im Lauf** abziehen.
   Erwartet: Der Lauf endet nach einer Weile mit „Ziel nicht erreichbar“ oder einem Fehler, ohne dass das Programm hängt oder abstürzt; kein `restic.exe` bleibt im Task-Manager zurück.
3. ☐ Laufwerk wieder einstecken (gleicher Buchstabe), **Jetzt sichern**.
   Erwartet: Der Lauf setzt fort oder meldet das Ziel kurz als „gesperrt“ (bekannte Grenze, bis etwa 30 Minuten); danach endet er „in Ordnung“. Das Repository ist nicht beschädigt: `restic -r <Ordner> check` meldet keine Fehler (Kennwort vom Blatt).
4. ☐ Das Laufwerk abziehen und einen **leeren** Ordner gleichen Namens auf dem Systemlaufwerk anlegen (Laufwerksbuchstabe fehlt, Ordner nicht), dann sichern.
   Erwartet: Es wird **nicht** still ein neues Repository angelegt: Meldung „Sicherung am Ziel fehlt oder ist eine andere“.

## I. Kommandozeile

1. ☐ `"CSS ArchiveManager.exe" --cli job <Auftrag> dryrun=1` gegen das verschlüsselte lokale Ziel.
   Erwartet: Rückgabewert 0, das Protokoll nennt die geplanten Änderungen, am Ziel ändert sich nichts.
2. ☐ Dasselbe nach dem Umbenennen von `tools\restic.exe`.
   Erwartet: Rückgabewert **4** („restic fehlt“). Bei einem Auftrag, dessen **gewähltes** Ziel nicht verschlüsselt ist, bleibt der Rückgabewert dagegen 0.
3. ☐ Das Kennwort des Auftrags verlieren lassen (im Datenordner die Datei `kennwort\<Auftragskennung>.pass` vorübergehend umbenennen) und sichern.
   Erwartet: Rückgabewert **20** („Kennwort fehlt oder passt nicht“); Datei zurückbenennen.

---

Ergebnis: ☐ alles wie erwartet   ☐ Abweichungen (Nummer und Beobachtung auf einem eigenen Blatt festhalten)
