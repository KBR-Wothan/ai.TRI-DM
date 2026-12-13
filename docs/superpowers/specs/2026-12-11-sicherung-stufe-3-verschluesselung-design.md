# Sicherung Stufe 3: Verschlüsselung je Ziel – Konzept

Stand: 2026-12-11. Baut auf `2026-12-08-sicherung-und-synchronisation-design.md` (Katalog, AN-12, AN-62)
und `2026-12-09-sicherung-oberflaeche-cloud-design.md` (Stufe 2, Abschnitt 8) auf. Ausgangsstand ist
Version 1.8.2; Zielversion 1.9.0.

## 1. Absicht

Wer Vertrauliches in die Cloud oder auf ein fremdes Netzlaufwerk sichert, soll je Ziel wählen können,
dass dort nichts Lesbares liegt: weder Inhalte noch Dateinamen, Ordnerstruktur oder Dateigrößen. Bisher
gibt es dafür nur den Warnhinweis „Der Anbieter kann die Dateien lesen“.

Stufe 3 liefert die dritte Ablageart **„verschlüsselt“** neben „mit Zeitreise“ und „Spiegel“, mit ihrer
Oberfläche. Sie ist die Grundlage für spätere Stufen, die im Katalog auf dem Sicherungsformat aufbauen
(Schutz vor Schadsoftware mit gesperrtem Objektspeicher, Prüfung in Teilen, Ersatzziel).

## 2. Ziele, Nicht-Ziele, Fehlschläge

**Ziele**
- Im Auftragsfenster je Ziel die Ablageart „verschlüsselt“ wählen; ein Auftrag kann die Ablagearten mischen.
- Sichern in ein verschlüsseltes Ziel: lokal, Netz, Dropbox, OneDrive, Google Drive – über Oberfläche,
  Warteschlange und `--cli job`, mit Probelauf, Abbrechen, Fortschritt und Protokoll wie bei den anderen
  Ablagearten.
- Kennwort je Auftrag, Notfallblatt, Bestätigung vor dem ersten Lauf (AN-62).
- „Vorhandene Sicherung verbinden“ auf einem neu aufgesetzten Rechner.
- Kennwort später ändern (Grundsatz: jede Einstellung eines Auftrags ist später änderbar).
- restic wird mitgeliefert wie rclone (AN-95).

**Nicht-Ziele (spätere Stufen)**
- Wiederherstellen in der Oberfläche (Stände ansehen, Dateien holen, Zeitleiste) – Entscheidung des Autors
  vom 2026-12-11: Stufe 3 ist nur Sichern. Bis dahin führt der Weg zurück über die restic-Kommandozeile
  vom Notfallblatt.
- Aufbewahrungsfristen und Aufräumen (`forget`/`prune`), Schattenkopie, regelmäßige Prüfung (`check`),
  Ersatzziel, gesperrter Objektspeicher, Bandbreitengrenze.
- Vergleichsansicht für verschlüsselte Ziele.
- Umwandeln eines vorhandenen Ziels in eine andere Ablageart.

**Fehlschläge – das darf nicht passieren, auch wenn es technisch läuft**
- Das Kennwort geht unbemerkt verloren und die Sicherung ist wertlos. Deshalb: kein Lauf ohne bestätigtes
  Notfallblatt.
- Am verschlüsselten Ziel liegt doch etwas Lesbares (Protokoll, Auftragsname, Verwaltungsdatei, Dateiliste).
- Das Kennwort steht im Klartext in `jobs.json`, in einem Protokoll, in einer Befehlszeile oder in einer
  liegen gebliebenen Zwischendatei.
- Ein verschlüsselter Lauf schreibt in einen Ordner, der einem anderen Auftrag, einer anderen Ablageart
  oder fremden Daten gehört.
- Die Anleitung auf dem Notfallblatt stimmt nicht, und man merkt es erst im Notfall.

## 3. Rahmenbedingungen

- Windows, .NET 10, WinForms, vorhandener Stil der Oberfläche (`CaptionForm`, `SectionPanel`, Layout-Helfer).
- Logik ohne Bezug zur Oberfläche, damit sie später ins gemeinsame Programm umziehen und auf macOS laufen
  kann. Windows-Eigenes (DPAPI, Job-Objekt) hinter einer schmalen Stelle halten.
- Alle Texte über `L.T`/`L.F`, Deutsch und Englisch; nach Textänderungen `tools\lang.ps1`.
- Ein Lauf je Windows-Benutzer gleichzeitig (`RunLock`) gilt unverändert.
- Öffentliches Repository: keine persönlichen Namen, Pfade oder Beispiele; Werkzeuge nicht einchecken.
- Tests laufen nur von einer lokalen Kopie (nicht vom Netzlaufwerk), siehe bisherige Stufen.

## 4. Wege

| Weg | Bewertung |
|---|---|
| **restic neben rclone** | **gewählt** (Autor, 2026-12-11, bestätigt die Entscheidung im Katalog 3.2). Der Anbieter sieht nur gleichförmige Datenblöcke; dedupliziert und komprimiert; Cloud über das vorhandene rclone und die vorhandenen Konten; ohne das Programm wiederherstellbar; die späteren Stufen setzen es voraus. Preis: eigener Laufweg, Vergleich und „Kopie holen“ gehen dort nicht. |
| rclone-Verschlüsselung (`crypt`) über Zeitreise/Spiegel | nicht gewählt. Weniger Arbeit, Vergleich und „Kopie holen“ liefen weiter. Aber der Anbieter sieht Anzahl, Größe und Änderungszeit jeder Datei und die Ordnerstruktur; verschlüsselte Namen werden etwa 1,6-mal so lang (Grenzen bei langen Namen und tiefen Pfaden); der gesperrte Objektspeicher (Muss im Katalog) geht damit nicht, sodass restic ohnehin käme und zwei verschlüsselte Ablagearten zu pflegen wären. |
| restic mit eigenen Cloud-Zugängen | scheidet aus: restic kennt Dropbox, OneDrive und Google Drive nicht. |
| eigenes Format | im Katalog verworfen. |

## 5. Was gebaut wird

### 5.1 Datenmodell
- `StoreMode` bekommt `Encrypted`. Viele Stellen unterscheiden heute nur „Spiegel, sonst Zeitreise“
  (`ModeText`, `BackupLog`, `BackupStatus`, `JobCheck`, `JobForm`, `TargetCompare`, `TargetWizard`). Jede
  dieser Stellen behandelt `Encrypted` ausdrücklich; kein Fall darf still in den Zeitreise-Zweig laufen.
- Je Ziel ein Merker „Notfallblatt bestätigt“ (in `jobs.json`). `BackupJob.Clone` kopiert neue Felder mit;
  der vorhandene Schutztest erzwingt das.
- **Ein Kennwort je Auftrag** (Vorschlag des Entwurfs, vom Autor nicht beanstandet). Es liegt nie in
  `jobs.json`, sondern mit DPAPI für den Benutzer geschützt in einer eigenen Datei im Datenordner, nach
  dem Muster von `rclone.pass`. Lässt sich die Datei gerade nicht lesen, ist das kein Verlust (wie dort).
- Das Auftragsfenster arbeitet auf einer Kopie. Ein neu erzeugtes oder eingegebenes Kennwort lebt bis zum
  Speichern des Auftrags nur im Speicher und wird erst mit dem Speichern abgelegt. Wird das Fenster
  verworfen, bleibt nichts zurück – auch am Ziel nicht (siehe 5.3).
- Die Datei mit dem Kennwort bleibt, bis der Auftrag gelöscht wird, auch wenn das letzte verschlüsselte
  Ziel entfernt wurde. Beim Löschen von Ziel oder Auftrag ein Satz: Die Sicherung am Ziel bleibt liegen
  und ist nur noch mit dem Notfallblatt lesbar.

### 5.2 Werkzeug
- `restic.exe` (Windows, 64 Bit) kommt über `tools\get-tools.ps1` wie rclone: feste Version, SHA-256
  geprüft, Lizenztext nach `tools\licenses`. `BackupPaths.Restic` mit Übersteuerung für Tests.
- Version: die beim Bau aktuelle stabile. Vorher prüfen, dass sie kann, worauf sich dieses Konzept stützt:
  JSON-Ausgabe von `backup`, eigene Rückgabewerte für „Kennwort falsch“, „gesperrt“, „Repository fehlt“,
  Dateiliste aus einer Datei, `--dry-run`.
- restic bekommt das Kennwort über die Umgebung des Kindprozesses (`RESTIC_PASSWORD`), nie als Argument.
- Cloud: `rclone:<remote>:<pfad>`. restic startet dafür das mitgelieferte rclone mit der eigenen
  Konfigurationsdatei des Programms und deren Kennwort; nie ein rclone aus dem Suchpfad und nie die
  globale rclone-Konfiguration des Benutzers.
- Lokal und Netz: restic direkt auf den Pfad.
- **Kindprozesse:** Das heutige `ChildJob` lässt Enkelprozesse bewusst frei (Browser bei der Anmeldung).
  Bei restic muss das von ihm gestartete rclone mit enden – beim harten Ende des Programms und beim
  Abbrechen. Dafür ist ein zweiter Weg nötig (z. B. eigenes Job-Objekt ohne Freigabe der Enkel).
- Der Zwischenspeicher von restic liegt im lokalen, nicht im wandernden Benutzerprofil.

### 5.3 Ziel anlegen und binden
- Im Zielassistenten dritte Wahl „verschlüsselt“, mit zwei Sätzen: Am Ziel ist nichts lesbar; zurück
  kommt man vorerst nur mit dem Notfallblatt und restic.
- Der Zielordner muss **leer** sein oder ein **vorhandenes restic-Repository** enthalten. Ein Ordner mit
  Zeitreise- oder Spiegel-Sicherung oder mit fremden Dateien wird abgelehnt, mit dem Hinweis, einen neuen
  Ordner zu wählen.
- **Leerer Ordner:** Der Assistent prüft nur Erreichbarkeit. Das Repository wird erst beim **ersten Lauf**
  angelegt. So hinterlässt ein verworfenes Auftragsfenster nichts am Ziel.
- **Vorhandenes Repository („Vorhandene Sicherung verbinden“):** Der Assistent fragt das Kennwort ab und
  prüft es lesend gegen das Repository. Hat der Auftrag noch kein Kennwort, wird das eingegebene das
  Kennwort des Auftrags. Hat er schon eines und es öffnet das Repository nicht, lehnt der Assistent ab und
  nennt die Auswege (eigenen Auftrag für diese Sicherung anlegen). Die Bestätigung lautet hier „Ich habe
  das Notfallblatt noch“; das Blatt lässt sich trotzdem neu erzeugen.
- **Bindung:** Nach dem Anlegen bzw. Verbinden merkt sich das Programm lokal die Kennung des Repositorys.
  Vor jedem Lauf prüft es, dass am Ziel dasselbe Repository liegt. Fehlt es (Ordner geleert, anderes
  Laufwerk unter demselben Buchstaben), wird **nicht** still neu angelegt, sondern der Lauf endet mit
  einer klaren Meldung. Stände dieses Auftrags tragen eine Marke mit der Auftragskennung, damit spätere
  Stufen sie von fremden Ständen im selben Repository unterscheiden können.
- **Verbinden heißt Rechnerwechsel, nicht Parallelbetrieb.** Zwei Rechner, die nebeneinander in dasselbe
  Repository sichern, sind in Stufe 3 nicht vorgesehen; der Assistent sagt das beim Verbinden. Deshalb
  bekommen Stände den echten Rechnernamen (kein fester Name: restic hielte sonst die lebende Sperre eines
  zweiten Rechners für eine eigene, verwaiste). Der erste Lauf nach einem Rechnerwechsel liest einmal
  alles neu, überträgt aber nur, was fehlt.
- **Marke beim Verbinden:** Der neu angelegte Auftrag übernimmt die Marke, die die Stände im Repository
  schon tragen, und merkt sie sich am Ziel; neue Stände bekommen dieselbe. Tragen die Stände mehrere
  verschiedene Marken, wählt der Nutzer im Assistenten, welche Sicherung er fortsetzt. Die Übersicht
  zählt nur Stände mit der Marke des Ziels.
- **Ordner oder Konto eines verschlüsselten Ziels später ändern:** erlaubt, wenn am neuen Ort **dasselbe**
  Repository liegt (umgezogen; geprüft über Kennung und Kennwort). Sonst abgelehnt mit dem Hinweis, ein
  neues Ziel anzulegen. Nach der Änderung gilt das Ziel als unbestätigt, bis das Notfallblatt neu erzeugt
  und bestätigt ist – die Befehle auf dem alten Blatt stimmen nicht mehr.
- Die Prüfungen aus `JobCheck` (Ziel in Quelle, Quelle im Ziel, Ziele ineinander, auch gegen andere
  Aufträge) gelten unverändert.
- **Ablageart später ändern:** bleibt gesperrt (offener Punkt aus Stufe 2: „Wechsel der Ablageart darf
  die Oberfläche nicht erlauben“). Der angebotene Weg: neues Ziel mit der gewünschten Ablageart anlegen,
  das alte entfernen; das sagt die Oberfläche an der Stelle, an der man es ändern wollte.

### 5.4 Kennwort und Notfallblatt
- Beim ersten verschlüsselten Ziel eines Auftrags: Kennwort **erzeugen** (Vorgabe) oder **eingeben**.
  Erzeugte Kennwörter sind zum Abtippen vom Papier gemacht: Gruppen, keine verwechselbaren Zeichen,
  mindestens 128 Bit. Eingegebene: zweimal eingeben, Mindestlänge, ehrlicher Hinweis bei schwachen.
- **Notfallblatt:** eine druckbare HTML-Datei, in der Sprache der Oberfläche. Inhalt: Auftragsname, Datum,
  Kennwort (in Gruppen, Festbreitenschrift), je verschlüsseltem Ziel Art, Konto-Anzeigename und Ordner,
  die Version von restic, und eine Kurzanleitung zum Zurückholen **ohne** ArchiveManager: restic laden,
  für Cloud-Ziele rclone einrichten und anmelden, Stände auflisten, letzten Stand in einen leeren Ordner
  zurückholen – mit den wörtlichen Befehlen. Es enthält keine Anmeldedaten der Cloud-Konten.
- Der Nutzer wählt den Speicherort; das Programm behält keine Kopie und legt keine Zwischendatei mit dem
  Kennwort ab. Knopf zum Öffnen (zum Drucken aus dem Browser). Hinweis, das Blatt nicht nur in einem
  Ordner abzulegen, der allein in dieses verschlüsselte Ziel gesichert wird.
- **Bestätigung:** Erst nach dem Haken „Ich habe das Notfallblatt gedruckt oder sicher abgelegt“ gilt
  das Ziel als bestätigt. Ein unbestätigtes Ziel lässt sich speichern, aber nicht sichern: Oberfläche,
  Warteschlange und `--cli job` lehnen den Lauf mit derselben Meldung ab; die Zeile in der Übersicht
  zeigt „Notfallblatt fehlt“ und führt zur Bestätigung.
- **Weiteres verschlüsseltes Ziel im selben Auftrag:** kein neues Kennwort; das Blatt wird mit allen
  Zielen neu erzeugt und für das neue Ziel bestätigt.
- **Blatt später neu erzeugen:** jederzeit aus dem Auftragsfenster (ändert nichts an der Bestätigung).
- **Kennwort ändern:** aus dem Auftragsfenster. Ablauf, damit nie ein Ziel mit einem unbekannten Kennwort
  zurückbleibt: Alle verschlüsselten Ziele des Auftrags müssen erreichbar sein, sonst wird abgelehnt und
  das Ziel genannt. Dann 1. an jedem Ziel das neue Kennwort zusätzlich eintragen, 2. das gespeicherte
  Kennwort umstellen, 3. das alte an jedem Ziel entfernen. Scheitert Schritt 1 an einem Ziel, wird das
  neue Kennwort an den anderen wieder entfernt und nichts geändert. Scheitert Schritt 3, gilt das neue
  Kennwort überall; das Entfernen wird beim nächsten Lauf nachgeholt und bis dahin als Warnung gezeigt.
  Danach neues Notfallblatt und neue Bestätigung für alle verschlüsselten Ziele.
- **Der Kennwortwechsel ist ein eigener Vorgang, nicht Teil von Speichern/Abbrechen.** Er ist nur möglich,
  wenn das Auftragsfenster keine ungespeicherten Änderungen hat (sonst zuerst speichern) und kein Lauf
  dieses Auftrags läuft oder wartet. Er schreibt sein Ergebnis – neues Kennwort, Ziele unbestätigt, ggf.
  „altes Kennwort noch entfernen“ – sofort in den gespeicherten Auftrag; ein anschließendes Abbrechen des
  Fensters nimmt nichts davon zurück.
- **Umbenennen des Auftrags** hebt die Bestätigung nicht auf (der Name ist auf dem Blatt nur eine
  Beschriftung); die Oberfläche bietet an, das Blatt neu zu erzeugen.
- **Kennwort auf diesem Rechner nicht lesbar** (anderer Benutzer, neuer Rechner, Datei fehlt): Ziel zeigt
  „Kennwort fehlt“; der Weg ist die Eingabe vom Notfallblatt, geprüft gegen das Repository.
- Eingabefelder für Kennwörter werden geleert, sobald sie nicht mehr gebraucht werden (auch die
  vorhandenen im Zielassistenten – offener Punkt aus Stufe 2).

### 5.5 Der Lauf
Eigener Laufweg neben `MirrorRunner` und `RunTimeTravel`, in eigener Datei. Gemeinsam bleiben:
Benutzersperre, Prüfungen vor dem Lauf, Ermitteln der Quellen, Fortschritt, Bericht, lokales Protokoll,
Verlauf, Warteschlange.

- **Was gesichert wird:** Alle Quellen des Auftrags gehen in **einen** Stand (AN-02). Maßgeblich ist das
  Ergebnis derselben Quellenermittlung wie bei den anderen Ablagearten (`ScanSources`: Ausschlüsse,
  Datenmüll, „nur online“-Dateien, nicht lesbare Ordner). Ein verschlüsseltes Ziel darf nie eine Datei
  enthalten, die Zeitreise oder Spiegel beim selben Auftrag ausgelassen hätten, und umgekehrt. Vorschlag:
  dem restic die fertige Dateiliste übergeben statt die Muster zu übersetzen; der Umsetzer darf anders
  entscheiden, wenn ein Test die Gleichheit belegt.
- **Ganze Quelle nicht erreichbar** (Ordner fehlt, Netzlaufwerk aus): Der Lauf wird abgelehnt, es
  entsteht kein Stand, die Meldung nennt die Quelle und den Ausweg (Quelle wieder erreichbar machen,
  oder sie in einen eigenen Auftrag legen). Grund: Ein verschlüsselter Stand kann den bisherigen Stand
  einer Quelle nicht fortschreiben wie Zeitreise und Spiegel; der letzte Stand muss vollständig sein,
  weil das Notfallblatt „letzten Stand zurückholen“ sagt und spätere Aufbewahrungsfristen ältere Stände
  entfernen. Einzelne nicht lesbare Unterordner oder Dateien: Stand wird angelegt, Lauf mit Warnungen.
  Das gilt auch für den Probelauf (er meldet die Ablehnung).
- **„Nur online“-Dateien:** wie bisher nach der Option des Auftrags – auslassen und im Protokoll nennen,
  oder herunterladen. Sie dürfen nie unbemerkt einen Download auslösen.
- **Erster Lauf:** Repository anlegen (Kompression an), Kennung merken, dann sichern. Bricht der erste
  Lauf nach dem Anlegen ab, verbindet der nächste mit dem angelegten Repository statt zu scheitern.
- **Optionen des Auftrags:** „Abgleichlauf“ liest alle Dateien neu, statt unveränderte zu überspringen.
  „Prüfsummen“ hat hier keine Wirkung (restic vergleicht Inhalte ohnehin); die Oberfläche sagt das.
- **Probelauf:** zeigt, was neu oder geändert gesichert würde, ohne etwas zu schreiben. Gibt es das
  Repository noch nicht, legt der Probelauf es nicht an und meldet „alles neu“.
- **Abbrechen:** beendet restic und sein rclone. Schon übertragene Datenblöcke nutzt der nächste Lauf
  weiter. Verwaiste eigene Sperren im Repository löst der nächste Lauf selbst (nur veraltete).
- **Fortschritt und Ergebnis:** aus der JSON-Ausgabe von restic – Dateien und Bytes gesamt/erledigt,
  am Ende neu/geändert/unverändert, hinzugekommene Datenmenge, Kennung des Stands.
- **Ergebnisse:** einzelne nicht lesbare Quelldateien → Lauf mit Warnungen, Stand ist angelegt.
  Kennwort passt nicht, Repository fehlt oder ist ein anderes, Repository von anderem Rechner gesperrt,
  Anmeldung beim Anbieter fehlt oder ist abgelaufen → jeweils eigene, verständliche Meldung; für die
  Anmeldung dieselben Wege wie bisher („Neu anmelden“). Häufige englische Meldungen von restic werden
  übersetzt, seltene im Original gezeigt. Remote-Namen erscheinen nie in Meldungen (wie `MaskRemotes`).
- **Nichts Lesbares ans Ziel:** kein Protokoll, keine Verwaltungsdatei, keine Auftragsdatei im Zielordner.
  Protokolle liegen nur lokal.

### 5.6 Oberfläche sonst
- Übersicht je Ziel: Ablageart „verschlüsselt“, Datum des letzten Stands und Anzahl der Stände – aus dem
  lokal gemerkten Ergebnis des letzten Laufs, ohne das Ziel zu fragen.
- „Ziel öffnen“ führt bei lokalen und Netz-Zielen in den Ordner (dort liegen nur verschlüsselte Blöcke),
  mit einem Satz dazu.
- Vergleichsansicht: für verschlüsselte Ziele nicht angeboten, mit einem Satz, warum, und dem Verweis
  auf das Notfallblatt.
- Der Hinweis bei Cloud-Zielen im normalen Format (AN-64) nennt jetzt die Ablageart „verschlüsselt“.
- Das Auftragsfenster fragt beim Schließen über das X nach, wenn es ungespeicherte Änderungen gibt
  (offener Punkt aus Stufe 2; hier nötig, weil sonst ein frisch erzeugtes Kennwort samt bestätigtem
  Blatt kommentarlos verfiele).

### 5.7 Offene Punkte nach Stufe 2
Aus `docs/superpowers/plans/2026-12-10-offene-punkte-nach-stufe-2.md`:

**In Stufe 3 erledigen**
- Wechsel der Ablageart eines Ziels in der Oberfläche sperren (5.3).
- Kennwörter in Eingabefeldern des Assistenten leeren (5.4).
- X-Knopf im Auftragsfenster mit Rückfrage (5.6).
- `Remotes()` unterscheidet „rclone-Fehler“ von „Konto fehlt“ – ein vorübergehender Fehler darf nicht als
  „Anmeldung fehlt“ erscheinen (der neue Laufweg nutzt dieselbe Prüfung).
- Neuer Schritt des Zielassistenten in einer eigenen Datei, statt `TargetWizard.cs` weiter wachsen zu lassen.
- en.txt: einheitlicher Gedankenstrich.

**Eigener, abtrennbarer Abschnitt: RCLONE_CONFIG_PASS**
Das Kennwort der rclone-Konfiguration kann an einen Browser vererbt werden, den rclone bei der Anmeldung
startet. Betroffen ist nur die Anmeldung, nicht der Lauf (restic und rclone starten im Lauf keinen
Browser). Zuerst Weg (b) prüfen (Kennwort über `--password-command` aus einer einmaligen benannten Pipe;
dabei feststellen, ob rclone es danach selbst in seine Umgebung schreibt); wenn das nicht trägt, Weg (a)
(Token mit `rclone authorize` ohne Konfigurationskennwort holen, das Programm öffnet die Adresse selbst).
Beides ist nur mit einer echten Anmeldung zu prüfen, die der Autor selbst macht; dafür gibt es eine
kurze Prüfliste. Dieser Abschnitt hält die Stufe nicht auf: Lässt er sich nicht belegen, bleibt der Punkt
offen und dokumentiert.

**Bleibt in der Liste (später)**
Alle übrigen Punkte, unverändert. Die Liste wird am Ende der Stufe fortgeschrieben und um das ergänzt,
was die Prüfungen von Stufe 3 zurückstellen.

## 6. Prüfen

- Tests mit dem echten restic gegen lokale Repositorys. Der Cloud-Weg wird ohne Cloud geprüft: ein
  rclone-Konto vom lokalen Typ, angesprochen als `rclone:<remote>:<pfad>`, damit die ganze Kette
  (restic → mitgeliefertes rclone → verschlüsselte Konfiguration) läuft.
- Pflichtfälle: erster Lauf, zweiter Lauf mit Änderungen und Löschungen, mehrere Quellen, Ausschlüsse
  und „nur online“ gleich wie bei Zeitreise, Probelauf schreibt nichts, Abbrechen und Fortsetzen,
  falsches Kennwort, fehlendes und vertauschtes Repository, unbestätigtes Ziel (Oberfläche und
  Kommandozeile), Verbinden einer vorhandenen Sicherung, Kennwortwechsel einschließlich Scheitern in
  jedem Schritt, verworfenes Auftragsfenster hinterlässt nichts, Kindprozesse enden mit.
- **Kein Klartext:** Ein Test sucht nach dem Lauf im Zielordner nach Auftragsnamen, Quellpfaden und
  Dateinamen und in `jobs.json`, Protokollen und Befehlszeilen nach dem Kennwort.
- **Das Notfallblatt hält, was es verspricht:** Ein Test führt die Befehle des Blatts wörtlich aus
  (lokales Ziel) und vergleicht die zurückgeholten Dateien mit der Quelle. Das ist zugleich der Beleg,
  dass die Sicherung brauchbar ist, solange es kein Wiederherstellen in der Oberfläche gibt.
- **Echte Cloud-Läufe** prüft der Autor nach einer Prüfliste: verschlüsseltes Ziel bei Dropbox, OneDrive
  und Google Drive einrichten, erster und zweiter Lauf, Abbrechen und Fortsetzen, Blick in den Zielordner
  beim Anbieter (nichts lesbar), Zurückholen nach dem Notfallblatt auf der Kommandozeile, Verbinden einer
  vorhandenen Sicherung, Kennwort ändern.

## 7. Dem Umsetzer überlassen

- Klassen- und Dateiaufteilung, genaues Layout im vorhandenen Stil.
- Welche restic-Befehle und Schalter im Einzelnen; wie die Dateiliste übergeben wird; wie restic das
  mitgelieferte rclone und dessen Konfiguration bekommt.
- Form des erzeugten Kennworts, Mindestlänge für eingegebene.
- Aussehen des Notfallblatts.
- Ort und Name der Kennwortdatei und des Zwischenspeichers.
- Welche restic-Meldungen übersetzt werden.

## 8. Festlegungen des Entwurfs (nicht vom Autor entschieden, bitte prüfen)

- Ein Kennwort je Auftrag statt je Ziel.
- Repository entsteht beim ersten Lauf, nicht im Assistenten.
- Notfallblatt als HTML, ohne Kopie im Programm.
- Kennwortwechsel gehört zu Stufe 3; sein Ablauf wie in 5.4.
- Ein vorhandenes Repository mit anderem Kennwort als dem des Auftrags wird abgelehnt.
- Auswahl der offenen Punkte in 5.7.
- Ist eine ganze Quelle nicht erreichbar, wird der verschlüsselte Lauf abgelehnt (kein unvollständiger
  Stand).
- Verbinden ist für den Rechnerwechsel gedacht; zwei Rechner nebeneinander in dasselbe Repository gibt
  es nicht. Der neue Auftrag übernimmt die Marke der vorhandenen Stände.
- Kennwortwechsel ist ein eigener, sofort wirksamer Vorgang (nur ohne ungespeicherte Änderungen und ohne
  laufenden oder wartenden Lauf).
- Ordner oder Konto eines verschlüsselten Ziels lassen sich ändern, wenn dort dasselbe Repository liegt;
  danach ist das Notfallblatt neu zu bestätigen. Umbenennen des Auftrags verlangt das nicht.
