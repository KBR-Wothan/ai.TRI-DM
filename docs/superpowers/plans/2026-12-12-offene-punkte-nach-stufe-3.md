# Offene Punkte nach Stufe 3 (verschlüsselte Ablage, Version 1.9.0)

Stand: Abschluss von Stufe 3 am 2026-12-13. Alles hier wurde in den Prüfungen der Stufe gefunden und bewusst zurückgestellt oder ist eine Grenze, die bleibt. Nichts davon ist ein Fehler im Normalbetrieb. Die Liste gehört in die Planung der nächsten Stufe (Wiederherstellen in der Oberfläche, Aufbewahrung) und der Gesamtprüfung am Ende von Stufe 3.

Die Liste der Stufe 2 (`2026-12-10-offene-punkte-nach-stufe-2.md`) ist darin fortgeschrieben: erledigte Punkte stehen dort jetzt als erledigt, alles Übrige steht unter c) hier noch einmal zusammengefasst.

## a) Was man als Nutzer merkt (Grenzen, die bleiben, und was noch aussteht)

**Noch nicht geprüft: Das ist Sache des Autors**

- **Echte Cloud-Läufe mit verschlüsselten Zielen** bei Dropbox, OneDrive und Google Drive: erster und zweiter Lauf, Abbrechen und Fortsetzen, Blick in den Zielordner beim Anbieter, Zurückholen nach dem Notfallblatt, Verbinden einer vorhandenen Sicherung, Kennwort ändern. Die Tests prüfen die ganze Kette nur mit einem lokalen rclone-Konto (restic → mitgeliefertes rclone → verschlüsselte Konfiguration). Dafür gibt es `docs\Pruefliste-Verschluesselte-Ziele.md`.
- **Die echte Anmeldung mit dem neuen Weg für das Konfigurationskennwort:** Dass rclone nach dem Umbau (Kennwort über `--password-command` aus einer benannten Pipe, kein `RCLONE_CONFIG_PASS` in der Umgebung) bei einer echten Anmeldung den Browser ohne das Kennwort in der Umgebung startet, ist nur lokal belegt (rclones Kindprozess hat die Variable nicht), nicht am echten Browser. Dafür gibt es `docs\Pruefliste-Anmeldung-Kennwort.md`. Fällt die Prüfung negativ aus, bleibt der Punkt „RCLONE_CONFIG_PASS“ offen; der zweite Weg (Token mit `rclone authorize` holen) ist in der Stufe-2-Liste beschrieben.

**Grenzen, die man bemerkt**

- **Namen mit Punkt oder Leerzeichen am Ende** (`ende.`, `ende `) liest restic 0.20.0 unter Windows nicht. Solche Dateien fehlen im verschlüsselten Stand; der Lauf endet „mit Warnungen“ und nennt sie bei **jedem** Lauf erneut. Das weicht vom Anspruch „nie weniger als Zeitreise“ ab (die kommt mit solchen Namen zurecht). Abhilfe: Datei umbenennen oder ausschließen.
- **Neue Kennwörter nur mit druckbaren ASCII-Zeichen** (keine Umlaute, keine Zeichen außerhalb 0x21–0x7E, Leerzeichen nur innen). Grund: Ob ein Kennwort mit Umlauten am Eingabefenster von restic so ankommt, wie es gespeichert ist, ist nicht geprüft; im Notfall muss es sicher abtippbar sein. Beim Verbinden einer vorhandenen Sicherung gilt jedes Kennwort.
- **Nach hartem Beenden** (Task-Manager, Stromausfall, Absturz) kann ein Ziel bis zu etwa 30 Minuten als „gesperrt“ gemeldet werden: restic räumt die Sperre eines hart beendeten Laufs unter Windows in manchen Fällen erst nach dieser Zeit ab (sofort nur, wenn kein Handle auf den beendeten Prozess mehr offen ist). Ein gewöhnliches Abbrechen im Programm beendet restic geordnet und hinterlässt keine solche Sperre.
- **Die Dateiliste je Stand kann sehr groß werden.** Jeder Stand trägt alle Dateien der Liste als `paths`; bei sehr großen Quellen (Hunderttausende Dateien) wachsen die Metadaten mit Dateien × Ständen. Entschärft ist es: Die Zahl der Stände zählt das Programm lokal fort und fragt das Ziel nur, wenn lokal nichts steht. Offener Punkt: **vollständig enthaltene Ordner zu einem Eintrag zusammenfassen**, statt Datei für Datei zu listen (die Gleichheit mit den anderen Ablagearten geht in Stufe 3 vor).
- **Nur-online-Dateien** (Platzhalter, nur in der Cloud) fehlen im neuen Stand, anders als bei Zeitreise und Spiegel; ältere Stände enthalten sie, soweit sie früher gesichert wurden. Der Lauf warnt dazu.
- **Wiederherstellen** geht nur über die Kommandozeile von restic (Notfallblatt). `restore` legt den vollen ursprünglichen Pfad unter dem Zielordner an, und bei Quellen unter `C:\Users` endet restic mit einer Zeitstempel-Meldung, obwohl die Dateien vollständig sind (steht auf dem Blatt). Das Notfallblatt setzt voraus, dass restic und rclone im `PATH` des Fensters liegen.
- **Zwei Rechner im selben Repository** (Parallelbetrieb) sind nicht vorgesehen; „Vorhandene Sicherung verbinden“ ist ein Rechnerwechsel.
- **Fehlerfall bei „Kennwort ändern“:** Die Meldungen 2300 und 2295 versprechen in einem seltenen Fehlerfall zu viel. 2300 sagt, der alte Schlüssel werde entfernt, obwohl im Fall „das zweite Speichern scheitert“ nichts vermerkt ist (die Kennung des alten Schlüssels steht dann nicht im Auftrag, `SheetConfirmed` bleibt wahr). 2295 sagt „beim nächsten Lauf entfernt“, auch wenn das Aufschreiben der Schlüsselkennungen oder das Speichern gescheitert ist. Folge: Das alte Kennwort kann länger öffnen als angekündigt; die Meldungen sollen den Fall ehrlich nennen.

## b) Zurückgestellte Kleinigkeiten im Code

Aus den Prüfungen der Aufgaben 1 bis 11; keine ist ein Fehler im Normalbetrieb. Eine Gesamtprüfung am Ende der Stufe geht sie durch.

**Test, der gelegentlich scheitert**

- `BeforeStage3Tests.ChildJob_WithoutTree_GrandchildSurvives` ist zeitlich zu knapp (ein Ping mit 700 ms). Im Gesamtlauf scheitert er ab und zu, allein läuft er grün. Zeitlich robuster machen.

**restic-Anbindung (`Restic`, `ResticRepo`, `ResticRun`, `ResticErrors`)**

- Tests „Kennwort wird nicht protokolliert“ sind teils tautologisch (prüfen nur die Argumente des Aufrufers); `WaitAll`-Zeitüberschreitung liest, während die Reader noch schreiben; leere `catch`-Blöcke ohne Kommentar; die Fehlererkennung „does not exist“ greift auch bei Dateinamen mit diesem Text.
- Frühe `return`-Pfade in `Restic.Run` überspringen `AfterRun` und das Maskieren; die Prüfung `DoesNotContain("heim")` in einem Test ist unklar; der Nicht-Windows-Zweig der Prozessbindung ist ungetestet (Mac-Portierung).
- Testname `Unlock_RemovesOnlyStale` ist irreführend; `get-tools` liefert `[bool]`, nicht sauber als Rückgabe.
- `AddKey` erkennt den neuen Schlüssel per Vorher-Nachher-Vergleich; legt gleichzeitig jemand anderes einen Schlüssel an, könnte das verwechselt werden (der Kennwortwechsel verlässt sich auf die Kennung).
- `WriteBinding` kann nach hartem Absturz eine `*.tmp`-Datei hinterlassen; `RepoIdPattern` lässt mit `$` ein abschließendes Zeilenende zu (besser `\z`); doppelter Test `ReadBinding_EmptyFile`; `Unlock_LiveLock_Kept` dauert etwa 20 s; `Classify(-1) = Cancelled` ist für Repository-Aufrufe ungetestet; das `Rclone`-Objekt aus `OpenTarget` bleibt in der Prüfung ungenutzt.

**Lauf (`ResticRunner`)**

- Die Zähler werden vor dem Binden gefüllt: bei „Sicherung am Ziel fehlt“ steht im Protokoll trotzdem „neu: N“.
- Ein Abbruch während `snapshots` wird als Fehlschlag gezählt (Zähler 1 und eine Warnung statt eines Abbruchs).
- Eine veraltete `staende.txt` zählt bei neu angelegtem Repository +1 statt 1.
- Die Warnung bei Rückgabewert 3 nennt kein Detail; der Test mit der lebenden Sperre ist evtl. wackelig.
- `BackupStatus.Of` liest `JobSecret.Lost` bei jeder Aktualisierung (eine DPAPI-Entschlüsselung je Zeile); `ResticRunner.Run` hat einen ungenutzten Parameter `fs`.

**Kennwort und Notfallblatt (`JobSecret`, `EmergencySheet`)**

- `BackupJob.Clone` kopiert die „Pending“-Felder mit: Beim Speichern muss `ApplyPending` auf dem Objekt laufen, das die Werte trägt (aktuell beachtet).
- Befehle auf dem Blatt: `Quote()` bei einer Marke mit Anführungszeichen (Marken sind eigene, daher praktisch nie betroffen); die Reihenfolge der Prüfungen im toleranten Zweig eines Tests; `$name` oder `%X%` in Pfaden ersetzt die Shell; UNC-Quellen kommen im Beispiel nicht vor; die Temporärdatei mit dem Kennwort kann bei hartem Abbruch im gewählten Ordner liegen bleiben.
- `JobSecret.Read`: Gegenprobe vor Stufe 4 (Wiederherstellen), damit ein nicht lesbares Kennwort nicht mit „fehlt“ verwechselt wird.

**Kennwortwechsel (`PasswordChange`)**

- Die Kennung der Schlüssel wird je nach Stelle uneinheitlich verglichen (Groß-/Kleinschreibung).
- Stirbt der Prozess zwischen dem Schreiben des neuen Kennworts und dem Speichern des Auftrags, bleibt `SheetConfirmed` wahr, obwohl das Blatt zum alten Kennwort gehört.
- Die Tests nutzen Schreibschutz, um einen Fehler zu erzwingen (nur unter Windows); `TestHook`-Nummer 33.

**Zielassistent und Auftragsfenster**

- „Vorhandene Sicherung verbinden“: `Open`/`Tags` nutzen die gemeinsame `rclone.conf`; ein Token, das rclone währenddessen erneuert, könnte mit einem laufenden Lauf kollidieren. Zeitreise und Spiegel kosten im Assistenten einen zusätzlichen Auflistungsaufruf (Probe).
- Nach „Zurück“ bleibt ein früher gespeichertes Notfallblatt mit dem alten Kennwort liegen (ein Hinweis wäre sinnvoll); `SaveSheet` fängt nicht alle Ausnahmen; `SheetJob` kopiert die Zielfelder von Hand (`BackupTarget.Clone` wäre robuster); der Schrittzähler kann vor dem ersten Test um 1 danebenliegen; kein Test, dass `Key()` die Ablageart enthält.
- Auftragsfenster: Die Verwerfen-Rückfrage nach einem halb gescheiterten `ApplyPending` fehlt (M1); der Text zu „Kennwort eingeben“ hat bei einem nie gelaufenen Ziel keinen Ausweg (M3); Dateigrößen von `JobForm` und `BackupView` (M6, beide Dateien wachsen weiter, siehe c).
- `HasBoundEncrypted` fängt nur `BindingDamagedException`, keine `IOException` aus `SecretNeeded`.

**rclone-Anmeldung (Aufgaben 10 und 11)**

- `ReadRemotes` fängt nur Win32- und IO-Ausnahmen; die Meldung nennt `Errors[0]` roh; der Test deckt den Zweig des Rückgabewerts nur indirekt.
- **Befund aus Aufgabe 11:** Der Weg für das Konfigurationskennwort bei der Anmeldung (benannte Pipe mit `--password-command`) bedient mehrere Lesevorgänge je Aufruf (`type` öffnet die Pipe zweimal; deshalb vier wartende Instanzen), ist also nicht strikt „einmalig“. Die Pipe ist nur für den aktuellen Windows-Benutzer lesbar und lebt einen rclone-Aufruf lang; ein Prozess desselben Benutzers, der den zufälligen Namen kennt, kann das Kennwort in dieser Zeit lesen (das konnte er vorher auch aus der Umgebung von rclone, schwächer ist es nicht, stärker auch nicht). **Das eigene rclone von restic** bekommt weiterhin `RCLONE_CONFIG_PASS`; es startet im Lauf keinen Browser, der Punkt betrifft nur die Anmeldung. Für die Mac-Portierung braucht der Pipe-Weg ein Gegenstück.

## c) Unveränderte Punkte aus der Stufe-2-Liste

Alles, was in `2026-12-10-offene-punkte-nach-stufe-2.md` nicht als erledigt gekennzeichnet ist, gilt weiter. Kurzfassung:

- **Halbe Dateien (`*.csam-partial`):** eine echte Quelldatei mit dieser Endung wird beim Abgleich übersprungen und kann nach einer gescheiterten Übertragung am Ziel gelöscht werden; ein Spiegel entfernt `*.csam-partial` nie ohne Notiz; jeder Datei-Fehler löst das Aufräumen aus (ein zusätzlicher Durchlauf über den Zielordner).
- **Konten und Anmeldung:** `ConfigStep.Parse` (Option null mit gesetztem Error, reines JSON nach echter Anmeldung ungeprüft); Abbruch-Wettlauf in `CloudLogin.Send`; „Neu anmelden“ nach verlorenem Kennwort verliert die eigene Client-ID für Dropbox und OneDrive; das Geheimnis bleibt in verborgenen Eingabefeldern stehen (Kennwortfelder des Assistenten sind inzwischen geleert), der Fehlertext im Kontenfenster wird überschrieben; Assistentenregeln gelten nur im Formular, nicht im Kern; `IsEncrypted` fängt nur `IOException`, `AccountStore.Save` nutzt einen festen Temp-Namen; statischer Testhaken `RcloneConfig.LastStepCalls` im Produktivcode.
- **Ziele und Läufe:** unerreichbare UNC-Wurzel mitten im Lauf liest sich als „leer“; kein fsync der Ziel-Metadaten (nach Stromausfall könnten Stände oder Journale leer sein; ggf. aus `letzter.tsv.gz` neu schreiben); `Exists` liest bei Cloud jeden Ordner auf dem Weg (teuer bei großen Ordnern, Filter-Weg etwa 4,5 s bei 3.000 Regeln); Duplikaterkennung ignoriert die Schreibweise (Google Drive unterscheidet), `Duplicates` wird bei Ausnahme nicht zurückgesetzt; Mehrwort-Muster („token expired“) können durch Datei- oder Ordnernamen verloren gehen; Spiegel: eigener Spiegel ohne Markierung bleibt gesperrt, `rmdirs` entfernt auch fremde leere Unterordner einer entfernten Quelle, verwaiste Quellordner nach Verlust des lokalen Stands, der Abgleich listet jeden Quellordner zusätzlich rekursiv; Umwandlung älterer Spiegel-Markierungen lässt nicht lesbare Quellen aus der Beanspruchung aus; `Normalize` verändert den Auftrag des Aufrufers im Lauf (auch im Probelauf); `NextStamp` listet `versionen` je Lauf eine Ebene (wächst mit der Geschichte); `lauf.lock` praktisch unerreichbar (kommentieren oder entfernen); Warteschlange: `CancelCurrent` ohne Element, Verlauf wächst unbegrenzt, `LastReal` liest alles, Abonnenten-Ausnahmen ohne Trace; `IsNetworkPath` hält `\\?\C:\…` für Netz, JSON-null wird zur leeren Quelle.
- **Oberfläche:** `IsHeld`-Abfrage (bis etwa 0,3 s) und das Lesen von `jobs.json` und `verlauf.tsv` im UI-Thread (spürbar bei umgeleitetem APPDATA auf ein Netzlaufwerk); `Browse` und `SafeExists` prüfen Ordner im UI-Thread; Probelauf auf einer Auftragszeile öffnet je Ziel ein Fenster; Vergleichsansicht (Neu einlesen während einer Sicherung verwirft die Anzeige, Tastaturfalle Tab, Datei am Ziel unter gleichnamigem Quellordner nicht holbar, Zusammenführen in fremden Ordner „y (2)“, `CheckFetchDir` löst Junctions, `subst`, `\\localhost` und 8.3-Namen nicht auf); große Dateien teilen (TargetWizard.cs, TargetCompare.cs, BackupRun.cs, JobForm.cs, BackupView.cs) – auch im Hinblick auf den Umzug ins gemeinsame Programm.
- **Tests und Texte:** schwache oder fehlende Tests (gemischte Altdateien, Netzlaufwerk-Buchstabe, alter Schlüssel „Format“, `Assert.False(step.Failed)` in RcloneConfigTests, Reconnect ohne Token, Classify mit Groß-/Kleinschreibung, null, Texten für Netz, Google und Englisch, Queue-catch, Dispose-Wartezeit, ungetestete Spiegel-Zweige, Dialoge nicht automatisiert); Prüfliste J (Quellpfad in Fall 1 nicht ausgeschrieben, Formulierung in Fall 2 widersprüchlich); die README-Aussage „Abbrechen ist gefahrlos“ ist stark (durch Tests gedeckt, sorgfältig halten).
- **Mac-Portierbarkeit:** `ChildJob` (Job-Objekt), die benannte Pipe der Anmeldung, DPAPI (`JobSecret`, `RcloneConfig`, `Ai.cs`), der Windows-Pfad des restic-Zwischenspeichers und die Windows-Eigenheiten von restic (Namen mit Punkt am Ende, 30-Minuten-Sperre) brauchen bei der Portierung eigene Wege.

## Hinweis

Ein leerer Ordner `%APPDATA%\rclone` aus Stufe 1 (rclone ohne `--config` aufgerufen) ist harmlos und kann gelöscht werden.
