# Prüfliste „Updates aus dem Programm“ – Test von Hand

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `UpdateTests`, `JobChannelTests`, `UpdateDialogTests`,
`PaletteTests.CheckUpdates_InPaletteAndInfo_OpensUpdateWindow`, `DialogButtonTests`).

## A. Einmalig: Signaturschlüssel

Ohne Schlüssel im Programm gibt es keine Updates aus dem Programm. Der öffentliche Schlüssel muss in der **ersten** Version mit Updater
stecken – also vor deren Release.

- [ ] `powershell -NoProfile -ExecutionPolicy Bypass -File tools\release-key.ps1`: Windows fragt nach einem Kennwort für den neuen
      Schlüssel (Sicherheitsstufe „Hoch“). Ausgabe: „Schlüssel 'ai.TRI Release 1' angelegt“ und der öffentliche Schlüssel.
- [ ] `src\Aitri.Core\Updates\release-keys.txt` enthält jetzt eine Zeile mit dem Schlüssel → einchecken (Commit auf main oder PR).
- [ ] `tools\release-key.ps1 -Show` zeigt denselben Schlüssel; ein zweiter Lauf ohne `-Show` legt nichts Neues an.
- [ ] `certmgr`/Schlüsselspeicher: der private Schlüssel ist nicht exportierbar (kein Export möglich).

## B. Release mit Manifest

- [ ] `build.cmd release`: Windows fragt nach dem Kennwort des Schlüssels; danach liegen in `publish\` das Zip, `.sha256`,
      `.manifest.json` und `.manifest.json.sig`.
- [ ] Gegenprobe: Ohne eingetragenen Schlüssel (Zeile in `release-keys.txt` auskommentieren, nicht einchecken) bricht `build.cmd release`
      mit „steht nicht in … release-keys.txt“ ab. Zurücksetzen.
- [ ] Alle vier Dateien zum GitHub-Release hochladen (Tag `v<Version>`, kein Entwurf, keine Vorabversion).

## C. Erste Version mit Updater (von Hand)

- [ ] Version X (mit Schlüssel) von Hand installieren wie bisher; `aitri-updater.exe` liegt neben `ai.TRI.exe`.
- [ ] Infofenster → „Nach Updates suchen“: Infofenster schließt, Updatefenster zeigt „ai.TRI X ist aktuell.“
- [ ] „Beim Start täglich prüfen“ aus- und wieder einschalten: bleibt nach Neustart so.

## D. Update aus dem Programm (sobald Version X+1 veröffentlicht ist)

- [ ] Start von X: in der Meldungszeile „ai.TRI X+1 ist verfügbar …“ (höchstens einmal am Tag; zum erneuten Test
      `<Einstellungen>\update-check.txt` löschen).
- [ ] Updatefenster: Version, „Signatur des Herausgebers ist geprüft“, Versionshinweise des Release.
- [ ] Infobereich läuft mit einem Job: „Installieren und neu starten“ → Download mit Fortschritt, ai.TRI und Infobereich enden, nach
      einigen Sekunden startet X+1 (Info: neue Version). Der Infobereich startet nach den üblichen Regeln (Autostart/Fenster) wieder.
- [ ] `Einstellungen\` und `portable.txt` unverändert (Favoriten, Jobs, KI-Einstellungen da).
- [ ] Nach dem nächsten Start ist `<Programmordner>\.update-alt` weg.
- [ ] `%LOCALAPPDATA%\ai.TRI\Update\<X+1>\updater.log`: „Geprüft und entpackt“, „Ausgetauscht“, „Fertig“.
- [ ] Mit Claude Desktop und angebundenem MCP-Server: Update geht trotzdem durch; danach funktionieren die MCP-Werkzeuge wieder.
- [ ] Zweites ai.TRI-Fenster offen lassen: Meldung „nicht möglich, solange ai.TRI noch läuft …“, danach startet X wieder, nichts geändert.
- [ ] Laufender Kopierauftrag im Fenster: „Es laufen noch Aufträge …“, nichts beendet.
- [ ] Programm unter `C:\Program Files\…` (schreibgeschützt): Meldung „Programmordner ist schreibgeschützt …“, Knopf „Release-Seite“.

## E. Manipulation (Sicherheit)

Für diese Punkte ein Test-Repository oder einen lokalen Nachbau nehmen – nie das echte Release verändern.

- [ ] Zip nach dem Download in `%LOCALAPPDATA%\ai.TRI\Update\<X+1>\` verändern, dann `aitri-updater.exe` mit den Argumenten aus dem
      Protokoll von Hand starten: „Das Update wurde nicht installiert: Die Prüfsumme …“, Programmordner unverändert.
- [ ] Manifest dort ändern (z. B. Größe): „Die Signatur des Updates ist ungültig“, Programmordner unverändert.
- [ ] Netz aus: Updatefenster meldet „GitHub ist nicht erreichbar …“ und bietet die Release-Seite.
