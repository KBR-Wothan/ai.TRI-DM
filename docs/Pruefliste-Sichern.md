# Prüfliste „Resilienz › Daten sichern“ (Stand 8, U5/U6) – Test von Hand

Nur unter Windows. Mit Testordnern und eigenen, leeren Zielordnern prüfen; nie in einen Ordner sichern, in dem schon etwas Wichtiges liegt.

**Vorbereitung:** `tools\get-tools.ps1` (rclone und restic in `tools\`), dann `tools\test.ps1` – alle Tests grün (insbesondere
`TargetJobRunnerTests`, `EncryptedRunTests`, `ResticRepoTests`, `ResticRestoreTests`, `PasswordChangeTests`, `EmergencySheetTests`,
`DriveArrivalTests`, `LegacyImportTests`, `BackupUiTests`, `RestoreUiTests`, `CommandLineCliTests`). Programm mit `build.cmd` bauen.
Testordner `C:\Test\Quelle` mit einigen Dateien und Unterordnern (auch ein Name mit Umlaut und ein langer Pfad), leere Zielordner, wenn
möglich ein Netzordner (UNC-Pfad, z. B. `\\Server\Freigabe\Test`), je ein Test-Konto bei Dropbox, OneDrive und Google Drive, zwei
USB-Sticks (einer davon klein, z. B. 1 GB) und ein zweiter Windows-Benutzer auf demselben Rechner.

## A. Zeitreise

- [ ] Menü „Resilienz“ › „Daten sichern …“ öffnet das Fenster „Daten sichern (Resilienz)“; „Daten sichern: neuer Job …“ öffnet gleich
      den Job-Dialog. Beides auch über die Befehlspalette. Zugriffstasten in Fenster und Dialog: jede genau einmal.
- [ ] **Lokal:** Job mit Quelle `C:\Test\Quelle` und Zeitreise-Ziel `D:\Test\Zeitreise` → „Jetzt ausführen“ ohne Bestätigung; am Ziel
      `aktuell\…` als Kopie der Quelle und das Protokoll des Laufs.
- [ ] Eine Datei ändern, eine löschen, erneut ausführen → `aktuell` entspricht der Quelle, die alte Fassung bzw. die gelöschte Datei
      liegt unter `versionen\<Zeitpunkt>\…`.
- [ ] **Netz:** Zeitreise-Ziel auf dem Netzordner (UNC-Pfad und verbundener Laufwerksbuchstabe) → wie lokal.
- [ ] **Dropbox, OneDrive, Google Drive:** je ein Zeitreise-Ziel über ein Cloud-Konto → wie lokal; im Browser des Anbieters liegen
      `aktuell` und nach einer Änderung `versionen`.
- [ ] Probelauf ändert am Ziel nichts; Abgleichlauf holt eine am Ziel von Hand gelöschte Datei nach.
- [ ] Großen Lauf in der Warteschlange abbrechen → Verlauf „abgebrochen“; der nächste Lauf setzt fort, am Ziel keine halben Dateien.

## B. Verschlüsselt

- [ ] Neuer Job, Ziel hinzufügen mit Ablageart „verschlüsselt“, lokaler leerer Ordner → Kennwort erzeugen (Vorgabe) oder zweimal
      eingeben; danach führt der Dialog zum Notfallblatt.
- [ ] Ohne bestätigtes Notfallblatt: „Jetzt ausführen“, Zeitplan, Infobereich und `--cli job` lassen das Ziel aus und sagen
      „Notfallblatt bestätigen“; restic läuft dabei nicht (Task-Manager).
- [ ] Notfallblatt erzeugen, speichern, bestätigen → „Jetzt ausführen“ läuft; die Zielzeile zeigt die Zahl der Stände und den letzten Stand.
- [ ] **Blick in den Zielordner (lokal):** nur `config`, `data`, `index`, `keys`, `locks`, `snapshots` – weder Job-Name noch Quellpfade
      noch Dateinamen lesbar; auch in keiner Datei des Zielordners als Text (Suche im Explorer bzw. `findstr /s /m "Quelle" *`).
- [ ] **Cloud:** verschlüsseltes Ziel bei einem Cloud-Konto → Lauf gelingt; im Browser des Anbieters ist nichts lesbar (wie lokal).
- [ ] In Job-Datei, Protokoll und Verlauf steht nirgends das Kennwort.
- [ ] Ein Zeitreise- und ein verschlüsseltes Ziel im selben Job laufen nacheinander; beide Zeilen zeigen ihr Ergebnis.
- [ ] Vorhandene Sicherung verbinden: zweiter Job, Ziel auf denselben Ordner → „Vorhandene Sicherung verbinden“, Kennwort vom
      Notfallblatt; ein falsches Kennwort wird abgelehnt.
- [ ] (0.8.1) Verbinden mit dem Kennwort des Jobs, während das Ziel **nicht erreichbar** ist (Stick ab, Netz aus) → der Grund steht da,
      kein Rat „eigener Job“; Ziel wieder erreichbar, „Verbinden“ → verbunden.
- [ ] (0.8.1) **Marke später ändern:** beim zweiten Job (Sicherung mit Ständen beider Jobs) im Job-Dialog das verschlüsselte Ziel wählen,
      „Marke der Stände …“ → die Marken der Sicherung, die gemerkte vorgewählt; eine andere wählen, „Übernehmen“ → das Notfallblatt ist
      unbestätigt und wird gleich angeboten, es nennt die neue Marke; der nächste Lauf setzt deren Stände fort.

## C. Notfallblatt von Hand

- [ ] Notfallblatt **drucken** (A4, alles auf dem Blatt, Kennwort in Gruppen und Festbreitenschrift).
- [ ] Die Befehle des Blatts **von Hand** in einer Eingabeaufforderung ausführen (restic von der restic-Seite oder `tools\restic.exe`,
      Kennwort abtippen) → Stände werden gelistet, eine Datei lässt sich in einen leeren Ordner zurückholen. Bei einem Cloud-Ziel den
      Platzhalter `NAME` wie beschrieben durch ein eigenes rclone-Konto ersetzen.
- [ ] Job mit einer Quelle auf einem Laufwerk und einer auf einer **Netzfreigabe** (`\\server\freigabe\…`): Das Blatt zeigt je Laufwerk
      und Freigabe einen eigenen Befehl `restore "latest:/…"` mit Hinweis; alle von Hand ausführen → beide Quellen liegen vollständig im
      Zielordner (`…\C\…` bzw. `…\server\freigabe\…`).
- [ ] (0.8.1) Ein bestätigtes Blatt eines Jobs mit Quellen nur auf Laufwerken: eine Quelle auf einer **Netzfreigabe** dazunehmen und
      speichern → das Notfallblatt ist wieder unbestätigt (die Befehle ändern sich), kein Lauf bis zur Bestätigung. Nur ein weiteres Laufwerk
      dazunehmen → das Blatt bleibt bestätigt. Ein unter 0.8.0 bestätigtes Blatt (Quellen nur auf Laufwerken) bleibt nach dem Update bestätigt.
      Ein unter 0.8.0 bestätigtes Blatt eines Jobs, der schon damals eine Quelle auf einer Netzfreigabe hatte → nach dem Update einmal
      unbestätigt. Beim Speichern mit neuer Freigabe-Quelle sagt der Job-Dialog, dass das Blatt neu zu bestätigen ist, und bietet es an.
- [ ] (0.8.1) `repo.txt` im Zustandsordner eines Ziels durch Text ersetzen (beschädigte Verbindung), Notfallblatt erzeugen → beim Ziel ein
      Hinweis, dass die Marke abweichen kann, mit dem Weg über „snapshots“ ohne „--tag“.

## D. Kennwort

- [ ] „Kennwort ändern …“ im Job-Dialog → neues Kennwort, danach sind alle verschlüsselten Ziele unbestätigt; neues Notfallblatt,
      bestätigen, Lauf gelingt. Die Befehle des **alten** Blatts öffnen die Sicherung nicht mehr.
- [ ] Kennwort ändern, während ein Ziel **abgezogen** ist (USB-Stick ab) → abgelehnt mit dem Namen des Ziels, nichts geändert.
- [ ] Kennwort ändern, während der Job läuft → abgelehnt.
- [ ] (0.8.1) Kennwort ändern, während an einem verschlüsselten Ziel **ohne gemerkte Verbindung** schon eine Sicherung liegt (`repo.txt` im
      Zustandsordner gelöscht) → abgelehnt mit dem Namen des Ziels und dem Weg (erst ein Lauf von Hand), nichts geändert.
- [ ] **Zweiter Windows-Benutzer:** ai.TRI mit demselben (portablen) Einstellungsort starten → Zielzeile „Kennwort fehlt“ (jeder
      Windows-Benutzer hat seine eigene Kennwortdatei `<JobId>.<Benutzerschlüssel>.pass` in `Sicherung\kennwort`), kein Lauf, restic
      startet nicht; „Kennwort eingeben …“ mit dem Kennwort vom Notfallblatt → danach läuft es für diesen Benutzer, im Ordner liegt eine
      zweite Datei. Beim ersten Benutzer bleibt das Kennwort unverändert lesbar (seine Datei wird nicht angefasst), seine Läufe gehen weiter.
- [ ] **Falsches abgelegtes Kennwort:** Kennwort auf einem anderen Rechner (gleiches Ziel) ändern und dort das neue Blatt bestätigen und
      einmal laufen lassen → hier endet der Lauf mit „Kennwort fehlt“; „Kennwort eingeben …“ (auch ohne rote Zeile bereit) mit dem
      Kennwort vom neuen Blatt → Lauf gelingt.

## E. Wiederherstellen

- [ ] „Wiederherstellen …“ (Fenster und Menü „Resilienz“): Job und verschlüsseltes Ziel wählen → Stände (neueste zuerst), „alles“ oder
      eine Quelle, leerer Zielordner → Auftrag in der Warteschlange, danach die Dateien im Zielordner (Laufwerk als erster Ordner).
- [ ] Nicht leerer Zielordner → abgelehnt mit Grund, nichts überschrieben. Ordner nach der Prüfung, vor dem Start füllen → abgelehnt.
- [ ] Abbruch während des Wiederherstellens → Meldung „unvollständig“, Geholtes bleibt.
- [ ] (0.8.1) USB-Stick mit dem Ziel **während** des Wiederherstellens abziehen → „gescheitert“ (nicht „bis auf einige Einträge fertig“).
- [ ] (0.8.1) Die Zahl „Wiederhergestellt: N Dateien“ zählt nur die geholten Quellen, nicht, was sonst im Zielordner liegt.
- [ ] Wiederherstellen von einem Ziel auf einem **Netzordner (UNC)** mit echtem restic.
- [ ] Wiederherstellen von **Cloud-Zielen** (Dropbox, OneDrive, Google Drive).
- [ ] Bei einem Zeitreise-Ziel: Hinweis auf „Vergleichen“ und „Kopie holen“.

## F. Vergleich und Kopie holen

- [ ] Zeitreise-Ziel wählen, „Vergleichen“ → Vergleichsansicht über den Dateilisten (kein neuer Tab), Titel „Vergleich … ↔ … (nur
      lesen)“, mit gleichen, nur hier, nur dort und anderen Dateien; Ausgeschlossenes „bleibt am Ziel“.
- [ ] Auf der Zielseite eine Zeile (Datei oder Ordner) wählen, F5 → „Kopie holen“ dieser Zeile in einen Ordner; vorhandene Dateien
      werden nicht überschrieben („a (2).txt“). Markierte weitere Zeilen zählen nicht – geholt wird nur die Zeile unter dem Cursor.
- [ ] Ziel im Job-Dialog entfernen, während der Vergleich offen ist → „Kopie holen“ wird abgelehnt.
- [ ] Verschlüsseltes Ziel: „Vergleichen“ gesperrt mit Hinweis auf „Wiederherstellen …“.
- [ ] (0.8.1) Job mit einem verschlüsselten und einem Zeitreise-Ziel: „Vergleichen“ öffnet die Auswahl, das verschlüsselte Ziel gesperrt mit
      Grund. Cloud-Ziel mit zwei Dateien, deren Namen sich nur in der Groß-/Kleinschreibung unterscheiden → nach dem Laden die Meldung
      „Am Ziel gibt es diesen Namen mehrfach …“.

## G. Beim Anstecken sichern

- [ ] Job mit Zeitreise-Ziel auf einem USB-Stick, „Beim Anstecken des Laufwerks sichern“ an, einmal von Hand gelaufen; Infobereich läuft.
      Stick abziehen, wieder **echt anstecken** → der Lauf startet von selbst (nur so prüfbar: das Anstecken erkennt ein unsichtbares
      Fenster des Infobereichs) und meldet sich danach.
- [ ] Derselbe Stick unter einem **anderen Buchstaben** → Meldung, dass der Pfad im Fenster „Daten sichern“ zu ändern ist; kein Lauf.
- [ ] Ein **fremdes Laufwerk** (ohne Kennzeichen des Ziels) anstecken → nichts geschieht.
- [ ] Anstecken, **während ein anderer Lauf** die Sperre hält (z. B. großer Lauf über `--cli job`) → der Lauf geht nicht verloren:
      er startet, sobald der andere fertig ist (Wiederholung jede Minute, nach 30 Minuten eine Meldung); Stick vorher abziehen →
      still beendet. Zweimal kurz hintereinander anstecken → ein Lauf.
- [ ] Dasselbe mit einem verschlüsselten Ziel auf einem Stick (Notfallblatt bestätigt).
- [ ] (0.8.1) Infobereich starten und beenden: kein Hängen, auch wenn das Fenster der Laufwerksmeldungen langsam startet (Start und Stopp
      laufen im Hintergrund).

## H. Ziel voll

- [ ] Zeitreise-Ziel auf dem **kleinen USB-Stick**, Quelle größer als der freie Platz → „Ziel voll“ mit Hinweis auf `versionen`, am
      Ziel nichts geändert. Mit knappem Platz so, dass der Lauf mitten im Kopieren voll läuft → „Ziel voll“; Platz schaffen, nächster
      Lauf setzt fort, keine halben Dateien.
- [ ] (0.8.1) Verschlüsseltes Ziel auf einem Laufwerk mit genug Platz, aber das **Systemlaufwerk** (Zwischenspeicher von restic,
      `%LOCALAPPDATA%\ai.TRI\restic-cache`) läuft voll → „gescheitert“ mit dem Rat, auf dem Systemlaufwerk Platz zu schaffen – nicht „Ziel voll“.

## I. Kommandozeile

`ai.TRI.exe --cli job "Name"`, danach `echo %errorlevel%`:

- [ ] **0:** Zeitreise-Job läuft, je Ziel „in Ordnung“ und Protokollpfad.
- [ ] **3:** unbekannter Name oder `ziel=Gibtsnicht`; ein Belegeingangs-Job → Hinweis auf `--job`. Eine alte `jobs.json` des
      ArchiveManagers wird nicht gelesen (nur ein Hinweis), nicht geändert und nicht gelöscht.
- [ ] **4:** `tools\restic.exe` im Programmordner umbenennen, Job mit verschlüsseltem, bestätigtem Ziel → 4 („restic fehlt“); ein reiner
      Zeitreise-Job läuft dabei weiter. Danach zurückbenennen.
- [ ] **17:** Ziel voll (Abschnitt H) über die Kommandozeile.
- [ ] **19:** verschlüsseltes Ziel mit nicht bestätigtem Notfallblatt.
- [ ] **20:** Kennwortdatei des Jobs fehlt (zweiter Benutzer, Abschnitt D) – und: ein **falsches gespeichertes Kennwort** (z. B. nach
      einem Kennwortwechsel auf einem anderen Rechner mit demselben Ziel) endet ebenfalls mit 20.
- [ ] **21:** im Zielordner liegt eine andere Sicherung als die gebundene (Ordner durch eine andere restic-Sicherung ersetzen) → 21, nichts angelegt.
- [ ] `dryrun=1` ändert nichts; `data=…` gibt nur eine Warnzeile aus.

## J. Übernahme aus dem CSS ArchiveManager

- [ ] Befehlspalette: „Aus dem CSS ArchiveManager übernehmen …“ (nicht im Menü) → Dateiwahl der `CSS ArchiveManager.ini`.
- [ ] Meldung „{n} Abkürzungen übernommen, {m} schon vorhanden; {k} Dateien des Ideenspeichers übernommen, {l} schon vorhanden.“; unter
      Einstellungen → Benennung stehen die eigenen Abkürzungen als Begriffe (nicht die ab Werk, nicht die ausgeschalteten); eine schon
      vorhandene Langform behält ihre Kurzform.
- [ ] Liegt `%LOCALAPPDATA%\CSS ArchiveManager\Woerter`, stehen seine Dateien danach unter `Pruefen\Woerter` im Einstellungsort; „Prüfen“
      zeigt die Ideen.
- [ ] Zweites Mal übernehmen → „0 Abkürzungen übernommen …“, nichts doppelt. ini und Ideenspeicher des ArchiveManagers sind unverändert
      (Änderungsdatum).
- [ ] Dateiwahl abbrechen → nichts geschieht; eine nicht lesbare Datei → Meldung mit Pfad.
- [ ] Eine Abkürzung, die die Benennung nicht zulässt (z. B. Langform mit `*` am Anfang oder Kurzform ohne Buchstabe und Ziffer), wird
      ausgelassen und zählt in keiner der beiden Zahlen – nur das Protokoll nennt sie. (0.8.1) Zweiter Aufruf, solange die Dateiwahl der
      ersten offen ist → „läuft schon“. Scheitert das Kopieren des Ideenspeichers mittendrin, nennt die Meldung, was bis dahin übernommen war.
