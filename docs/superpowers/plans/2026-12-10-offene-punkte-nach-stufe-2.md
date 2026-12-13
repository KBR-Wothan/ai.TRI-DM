# Offene Punkte nach Stufe 2 (Sicherung über die Oberfläche, Cloud-Ziele, Spiegel)

Stand: Abschluss von Stufe 2 am 2026-12-10. Alles hier wurde in den Prüfungen gefunden, bewusst
zurückgestellt und ist kein Fehler im Normalbetrieb. Diese Liste gehörte in die Planung von Stufe 3
(Verschlüsselung je Ziel). **Fortgeschrieben am Ende von Stufe 3 (1.9.0):** Was dort erledigt wurde, ist mit „erledigt in 1.9.0“ gekennzeichnet; alles Übrige steht unverändert in `2026-12-12-offene-punkte-nach-stufe-3.md` (Abschnitt c).

## Vor Stufe 3 erledigen – acht von neun erledigt in 1.8.2, der neunte in 1.9.0

Acht Punkte sind in 1.8.2 umgesetzt (Tests: `BeforeStage3Tests.cs`, dazu Tests in `MirrorTests.cs` und
`RemoteRunTests.cs`); der neunte, RCLONE_CONFIG_PASS, ist in 1.9.0 umgesetzt, die Prüfung mit echter Anmeldung steht aus, siehe dort.

- **Job Object für rclone-Kindprozesse:** `ChildJob` (Windows-Job-Objekt, KILL_ON_JOB_CLOSE);
  `Rclone` bindet jeden gestarteten Prozess daran. Endet das Programm hart, beendet Windows rclone
  mit. Prozesse, die rclone selbst startet, gehören nicht dazu (SILENT_BREAKAWAY_OK). Außerhalb
  von Windows tut die Klasse nichts – bei der Portierung ist dort ein eigener Weg nötig.
- **Remote-Namen in Protokollen:** Anzeigen nutzten schon `TargetFs.Display` (ohne Remote-Namen);
  offen waren rclones eigene Fehlermeldungen („name:pfad“). `Rclone.MaskRemotes` ersetzt dort die
  Remote-Namen des Aufrufs durch den Kontonamen (unbekannt: „Cloud-Konto“).
- **Abgleich-Test gegen ein kodiertes Remote:** `Full_EncodingRemote_NamesWithTrailingSpaceOrDot`
  (Zeitreise und Spiegel) gegen rclones lokales Backend mit der OneDrive-Kodierung.
- **Schutztest für BackupJob.Clone per Reflection:** `Clone_CopiesEveryField_Deeply` belegt jedes
  Feld von Auftrag, Quelle und Ziel und vergleicht die Kopie; ein neuer Feldtyp lässt den Test
  scheitern, bis er ergänzt ist.
- **TargetCompare:** nutzt `BackupRunner.ScanSources` und `BackupRunner.OpenTarget` gemeinsam mit
  dem Lauf.
- **RCLONE_CONFIG_PASS – umgesetzt in 1.9.0 (Weg b), Prüfung mit echter Anmeldung offen:** Die Anmeldung gibt das Kennwort über `--password-command` aus einer benannten Pipe, nicht mehr über die Umgebung (rclone 1.76.0 schreibt es nicht selbst dorthin; Abweichung 18 im Plan, `docs\Pruefliste-Anmeldung-Kennwort.md`). Ursprünglicher Befund: rclone startet den Browser als Kindprozess; der
  erbt rclones Umgebung (mit dem Kennwort der Konfiguration), wenn noch kein Browser läuft. Die
  Vererbung selbst ließ sich im Test nicht abfangen; sie folgt aus dem Verhalten von Windows.
  Geprüft mit rclone 1.76.0, was nicht geht: `--auth-no-open-browser` kennt nur `rclone authorize`,
  nicht `config create/update` („unknown flag“); der Konfigurationswert `config_auth_no_browser`
  wird bei `config create` weder gespeichert noch beachtet, auch nicht als Umgebungsvariable
  `RCLONE_CONFIG_<REMOTE>_CONFIG_AUTH_NO_BROWSER`. Bleibende Wege, beide mit Umbau der Anmeldung
  und deshalb nur mit einer echten Anmeldung bei einem Anbieter zu prüfen:
  (a) `config_is_local=false` beantworten, den Token mit `rclone authorize … --auth-no-open-browser`
  in einem Aufruf ohne Konfigurationskennwort holen (das Programm öffnet die gemeldete Adresse
  selbst) und ihn über `Continue` als Antwort auf `config_token` übergeben;
  (b) das Kennwort nicht über die Umgebung geben, sondern über `--password-command`, das es aus
  einer einmaligen benannten Pipe liest – vorher prüfen, ob rclone es danach selbst in seine
  Umgebung schreibt.
- **teildateien.txt:** `BackupRunner.IsPartialRule`; andere Zeilen werden beim Lesen übergangen.
- **Alter Zeitreise-Ordner ohne job.txt:** Ein Spiegel ohne eigene Verwaltungsdatei lehnt einen
  Zielordner mit `_archivemanager` oder mit `aktuell` und `versionen` ab.
- **Quellordner mit Leerzeichen oder Punkt am Ende:** ehrlicher Hinweis (Ordner umbenennen oder
  den Ordner darüber als Quelle wählen). Geprüft wird der ganze Pfad der Quelle, nicht nur ihr
  Name: rclone kürzt einen solchen Pfad als Wurzel und läse sonst einen anderen Ordner.

## Halbe Dateien (*.csam-partial)

- Eine echte Quelldatei mit Endung `.csam-partial` wird beim Abgleich übersprungen, im Vergleich
  ausgeblendet und kann nach einer gescheiterten Übertragung am Ziel gelöscht werden (bewusst
  hingenommen, dokumentiert).
- Ein Spiegel entfernt `*.csam-partial` ohne Notiz nie (z. B. nach Verlust des lokalen Datenordners).
- Jeder Datei-Fehler löst das Aufräumen aus; bei Abgleichläufen oder großen Kopien kostet das einen
  zusätzlichen Durchlauf über den Zielordner der Quelle.

## Konten und Anmeldung

- **Erledigt in 1.9.0.** `Remotes()` liefert bei einem rclone-Fehler eine leere Liste; ein vorübergehender Fehler erscheint
  dann als „Anmeldung fehlt“.
- `ConfigStep.Parse`: Option null mit gesetztem Error gilt als Erfolg; reines JSON auf stdout nach
  echter Anmeldung ungeprüft (letzten `{…}`-Block auswerten).
- Abbruch-Wettlauf in `CloudLogin.Send` (Abbruch vor der Phase prüfen).
- „Neu anmelden“ nach verlorenem Kennwort verliert die eigene Client-ID für Dropbox/OneDrive.
- Geheimnis bleibt in verborgenen Eingabefeldern des Assistenten stehen (1.9.0: die Kennwortfelder des Kennwort-Schritts werden geleert); Fehlertext im
  Kontenfenster wird überschrieben.
- Assistent-Regeln (Test-Pflicht, Client-ID-Pflicht) gelten nur im Formular, nicht im Kern.
- `IsEncrypted` fängt nur IOException; `AccountStore.Save` mit festem Temp-Namen.
- Statischer Testhaken `RcloneConfig.LastStepCalls` im Produktivcode.

## Ziele und Läufe

- Unerreichbare UNC-Wurzel mitten im Lauf liest sich als „leer“ (Stat/Read/Delete).
- Kein fsync der Ziel-Metadaten (Stände/Journale könnten nach Stromausfall leer sein); ggf. aus
  `letzter.tsv.gz` neu schreiben.
- `Exists` liest bei Cloud jeden Ordner auf dem Weg bzw. den ganzen Elternordner bei ungewöhnlichen
  Namen (teuer bei großen Ordnern); Filter-Weg ca. 4,5 s bei 3.000 Regeln.
- Duplikaterkennung ignoriert die Schreibweise (Google Drive unterscheidet Groß-/Kleinschreibung);
  `Duplicates` wird bei Ausnahme nicht zurückgesetzt.
- Mehrwort-Muster („token expired“) können durch Datei-/Ordnernamen „token“/„expired“ verloren
  gehen (nur diese Dateien; der Lauf endet dann als Warnung).
- Spiegel: eigener Spiegel ohne Markierung bleibt gesperrt; `rmdirs` entfernt auch fremde leere
  Unterordner einer entfernten Quelle; verwaiste Quellordner nach Verlust des lokalen Stands;
  Abgleich listet jeden Quellordner zusätzlich rekursiv; Wechsel der Ablageart eines Ziels darf die
  Oberfläche nicht erlauben (Wechsel der Ablageart: erledigt in 1.9.0, gesperrt).
- Umwandlung älterer Spiegel-Markierung lässt nicht lesbare Quellen aus der Beanspruchung aus.
- `Normalize` verändert den Auftrag des Aufrufers im Lauf (auch im Probelauf); `NextStamp` listet
  `versionen` je Lauf eine Ebene (wächst mit der Geschichte).
- `lauf.lock` praktisch unerreichbar (kommentieren oder entfernen).
- Warteschlange: `CancelCurrent` ohne Element (Klick im Übergang trifft den falschen Lauf);
  Verlauf wächst unbegrenzt, `LastReal` liest alles; Abonnenten-Ausnahmen ohne Trace.
- `IsNetworkPath` hält `\\?\C:\…` für Netz; JSON-null wird zu einer leeren Quelle.

## Oberfläche

- IsHeld-Abfrage (bis ca. 0,3 s) und Lesen von jobs.json/verlauf.tsv im UI-Thread (spürbar bei
  umgeleitetem APPDATA auf ein Netzlaufwerk); `Browse`/`SafeExists` prüfen Ordner im UI-Thread
  (tote Netzquelle blockiert).
- **Erledigt in 1.9.0.** X-Knopf im Auftragsfenster verwirft Änderungen ohne Rückfrage.
- Probelauf auf einer Auftragszeile öffnet je Ziel ein Fenster.
- Vergleichsansicht: „Neu einlesen“ während einer Sicherung verwirft die Anzeige; Tastaturfalle
  Tab; Datei am Ziel unter gleichnamigem Quellordner nicht holbar; Zusammenführen in fremden Ordner
  „y (2)“; `CheckFetchDir` löst Junctions/subst/`\\localhost`/8.3-Namen nicht auf.
- Große Dateien: TargetWizard.cs (~900 Zeilen), TargetCompare.cs (~750), BackupRun.cs (>1.200) –
  bei Gelegenheit teilen (auch im Hinblick auf den Umzug ins gemeinsame Programm).

## Tests und Texte

- Schwache oder fehlende Tests: gemischte Altdateien, Netzlaufwerk-Buchstabe, alter Schlüssel
  „Format“; `Assert.False(step.Failed)` in RcloneConfigTests; Reconnect ohne Token; Classify mit
  Groß-/Kleinschreibung, null, Texte für Netz/Google/Englisch; Queue-catch; Dispose-Wartezeit;
  ungetestete Spiegel-Zweige (Löschfehler, „Löschung steht aus“); Dialoge nicht automatisiert.
- **Erledigt in 1.9.0.** en.txt: uneinheitlicher Gedankenstrich („-“ statt „–“).
- Prüfliste J: Quellpfad in Fall 1 nicht ausgeschrieben, Formulierung in Fall 2 widersprüchlich.
- README: „Abbrechen ist gefahrlos“ ist eine starke Aussage (durch Tests gedeckt, sorgfältig halten).

## Hinweis

Ein leerer Ordner `%APPDATA%\rclone` aus Stufe 1 (rclone ohne `--config` aufgerufen) ist harmlos
und kann gelöscht werden.
