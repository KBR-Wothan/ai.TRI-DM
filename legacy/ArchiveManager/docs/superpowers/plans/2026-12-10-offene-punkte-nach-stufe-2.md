# Offene Punkte nach Stufe 2 (Sicherung über die Oberfläche, Cloud-Ziele, Spiegel)

Stand: Abschluss von Stufe 2 am 2026-12-10. Alles hier wurde in den Prüfungen gefunden, bewusst
zurückgestellt und ist kein Fehler im Normalbetrieb. Diese Liste gehört in die Planung von Stufe 3
(Verschlüsselung je Ziel) und wird dort abgearbeitet oder ausdrücklich verworfen.

## Vor Stufe 3 erledigen

- **Job Object für rclone-Kindprozesse:** Bei „Sofort beenden“ kann rclone das Programm kurz
  überleben (wirkt wie ein Absturz; der nächste Lauf setzt fort).
- **Remote-Namen in Protokollen:** prüfen, ob interne Remote-Namen in Protokolle und Meldungen
  gelangen, und sie durch den Kontonamen ersetzen.
- **Abgleich-Test gegen ein kodiertes Remote:** Abgleichlauf mit Namen, die rclone kodiert
  (Leerzeichen/Punkt am Ende), automatisch testen.
- **Schutztest für BackupJob.Clone per Reflection:** Clone kopiert Felder einzeln; ein neues Feld
  ginge beim Bearbeiten verloren.
- **TargetCompare:** Scan-Schleife und Anmeldeprüfung doppeln den Runner – zusammenführen.
- **RCLONE_CONFIG_PASS:** prüfen, ob die Variable in die Umgebung des Browser-Kindprozesses bei
  der Anmeldung gelangt; wenn ja, dort entfernen.
- **teildateien.txt:** Zeilen vor dem `rclone delete` gegen die erwartete Regelform prüfen
  (`+ /<Ordner>/*.csam-partial` bzw. `/**.csam-partial`); eine von Hand verfälschte Zeile könnte
  sonst echte Dateien treffen. Die Notiz wird atomar geschrieben, im Normalbetrieb besteht kein Risiko.
- **Alter Zeitreise-Ordner ohne job.txt:** Ein Spiegel-Auftrag mit gleichem Ziel kann ihn
  beanspruchen (nichts wird gelöscht, der ursprüngliche Auftrag scheitert danach). Stufe-1-Ziele
  ohne job.txt an `aktuell/`/`versionen/` erkennen.
- **Quellordner mit Leerzeichen oder Punkt am Ende:** wird abgelehnt; der Hinweis „entfernen und
  neu hinzufügen“ hilft nicht. Eigene Lösung oder ehrlicher Hinweis nötig.

## Halbe Dateien (*.csam-partial)

- Eine echte Quelldatei mit Endung `.csam-partial` wird beim Abgleich übersprungen, im Vergleich
  ausgeblendet und kann nach einer gescheiterten Übertragung am Ziel gelöscht werden (bewusst
  hingenommen, dokumentiert).
- Ein Spiegel entfernt `*.csam-partial` ohne Notiz nie (z. B. nach Verlust des lokalen Datenordners).
- Jeder Datei-Fehler löst das Aufräumen aus; bei Abgleichläufen oder großen Kopien kostet das einen
  zusätzlichen Durchlauf über den Zielordner der Quelle.

## Konten und Anmeldung

- `Remotes()` liefert bei einem rclone-Fehler eine leere Liste; ein vorübergehender Fehler erscheint
  dann als „Anmeldung fehlt“.
- `ConfigStep.Parse`: Option null mit gesetztem Error gilt als Erfolg; reines JSON auf stdout nach
  echter Anmeldung ungeprüft (letzten `{…}`-Block auswerten).
- Abbruch-Wettlauf in `CloudLogin.Send` (Abbruch vor der Phase prüfen).
- „Neu anmelden“ nach verlorenem Kennwort verliert die eigene Client-ID für Dropbox/OneDrive.
- Geheimnis bleibt in verborgenen Eingabefeldern des Assistenten stehen; Fehlertext im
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
  Oberfläche nicht erlauben.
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
- X-Knopf im Auftragsfenster verwirft Änderungen ohne Rückfrage.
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
- en.txt: uneinheitlicher Gedankenstrich („-“ statt „–“).
- Prüfliste J: Quellpfad in Fall 1 nicht ausgeschrieben, Formulierung in Fall 2 widersprüchlich.
- README: „Abbrechen ist gefahrlos“ ist eine starke Aussage (durch Tests gedeckt, sorgfältig halten).

## Hinweis

Ein leerer Ordner `%APPDATA%\rclone` aus Stufe 1 (rclone ohne `--config` aufgerufen) ist harmlos
und kann gelöscht werden.
