# Prüfliste „Daten verteilen › Spiegeln“ (U4, Teil 1–3) – Test von Hand

Nur unter Windows. Spiegeln **löscht am Ziel**, was in der Quelle fehlt: nur mit Testordnern und leeren Zielordnern prüfen.

**Vorbereitung:** `tools\get-rclone.ps1` (rclone in `tools\`), dann `tools\test.ps1` – alle Tests grün (insbesondere `TargetJobRunnerTests`,
`TargetJobRunnerRequestTests`, `MirrorJobTests`, `MirrorUiTests`, `CommandLineCliTests`, `DialogButtonTests`). Testordner `C:\Test\Quelle`
mit einigen Dateien und Unterordnern, leerer Ordner `C:\Test\Ziel`, wenn möglich ein Netzordner und ein Test-Konto bei Dropbox,
OneDrive oder Google Drive.

## A. Job anlegen

- [ ] Menü „Daten verteilen“ › „Spiegeln …“ öffnet das Fenster; „Spiegeln: neuer Job …“ öffnet gleich den Job-Dialog. Beides auch über die Palette.
- [ ] Neu: Name, Quelle `C:\Test\Quelle`, „Ordner als Ziel …“ `C:\Test\Ziel`, Speichern → Job steht in der Liste, „noch nie gelaufen“.
- [ ] Ziel in der Quelle (z. B. `C:\Test\Quelle\x`) → Speichern verweigert mit verständlicher Meldung.
- [ ] Zweiter Job mit demselben Zielordner → Speichern verweigert.
- [ ] Zugriffstasten (Alt+Buchstabe) im Job-Dialog und im Spiegelfenster: jede genau einmal.

## B. Laufen

- [ ] „Probelauf“: Liste der geplanten Änderungen („+ “ neu …), am Ziel ändert sich nichts. „Abbrechen“ während des Probelaufs geht.
- [ ] „Jetzt ausführen“: Ziel enthält `Quelle\…` als genaue Kopie; Zeile zeigt „zuletzt …: in Ordnung“; Detail je Ziel mit Zeitpunkt.
- [ ] In der Quelle eine Datei löschen, erneut ausführen → am Ziel ebenfalls gelöscht.
- [ ] „Protokoll öffnen“ und „Ziel öffnen“ funktionieren (Ziel öffnet im Dateimanager).
- [ ] Zeitplan „alle 5 Minuten“: läuft ohne Zutun (auch bei geschlossenem Fenster, Infobereich aktiv).

## C. Abgleichlauf

- [ ] Am Ziel eine Datei **von Hand** löschen, „Jetzt ausführen“ → sie bleibt weg (regulärer Lauf vertraut dem lokalen Stand).
- [ ] „Abgleichlauf“ → in der Warteschlange „Name: Abgleichlauf“ mit Ziel x/y, Datei und Bytes; danach ist die Datei am Ziel wieder da.
- [ ] Großen Abgleichlauf starten, in der Warteschlange (oder mit „Abbrechen“ im Fenster) abbrechen → Verlauf „abgebrochen“, Detail
      „Der nächste Lauf ist ein Abgleichlauf“; der nächste „Jetzt ausführen“ gleicht ab, danach ist der Hinweis weg.
- [ ] Während `… --cli job "Anderer"` (ein **anderer** Spiegel-Job) läuft, im Fenster „Jetzt ausführen“ für „Name“ → Warteschlange zeigt
      „wartet auf anderen Lauf“, danach läuft er. Läuft dagegen **derselbe** Job über die Kommandozeile, entfällt der Lauf sofort
      („Der Job … läuft gerade – dieser Lauf entfällt.“).

## D. Cloud-Konten

- [ ] „Konten …“ (Spiegelfenster oder Job-Dialog) öffnet „Cloud-Konten“; ohne Konto: „Noch kein Konto eingerichtet.“
- [ ] „Neu …“ › Dropbox: Name-Vorschlag „Dropbox“ (zweites Konto: „Dropbox 2“), Hinweis zu „rclone“ sichtbar. „Anmelden“ → Browser
      öffnet sich, Fenster zeigt „Bitte im Browser anmelden …“. Nach der Freigabe schließt das Fenster, das Konto steht in der Liste.
- [ ] Im Job-Dialog ist das neue Konto vorgewählt; „Cloud-Ziel hinzufügen“ mit Ordner `Test/Spiegel` → Lauf legt die Dateien dort an.
- [ ] Neues Konto, im Browser **nicht** anmelden, im Fenster „Abbrechen“ → Fenster schließt, kein Konto in der Liste, kein Rest in
      `rclone.conf` (Neustart von „Konten …“ zeigt nichts Neues).
- [ ] OneDrive: rclone fragt ggf. nach dem Laufwerk → Auswahl im Fenster, „Weiter“ → fertig.
- [ ] Google Drive ohne eigene Client-ID: rclone fragt nach der gemeinsamen Client-ID (Erklärung im Fenster). Mit eigener Client-ID
      (Anleitung im Hinweis): Client-ID ohne Geheimnis → Meldung; mit beidem → Anmeldung ohne diese Frage.
- [ ] „Neu anmelden“ bei einem vorhandenen Konto: Browser öffnet sich, danach „… ist neu angemeldet“.
- [ ] „Abmelden …“ eines Kontos, das ein Ziel nutzt → Meldung „… wird von N Ziel(en) genutzt“, nichts entfernt. Ziel entfernen, erneut
      abmelden → Konto weg.

## E. Kommandozeile

In einer Eingabeaufforderung im Programmordner:

- [ ] `ai.TRI.exe --cli job "Name"` → je Ziel „Name -> Ziel: in Ordnung“ und Protokollpfad; `echo %errorlevel%` = 0.
- [ ] `… --cli job "Name" dryrun=1` → nichts geändert, „zuletzt“ in der Liste unverändert.
- [ ] `… --cli job "Name" full=1` → Abgleichlauf (Verlauf „Abgleich“).
- [ ] Am Ziel eine Datei von Hand anlegen, `… --cli job "Name" full=1 dryrun=1` → Probelauf des Abgleichs, Rückgabe 0; nichts geändert
      (die Datei bleibt). Im Fenster zeigt die Bestätigung vor „Abgleichlauf“ eines unbestätigten Ziels sie als Löschung.
- [ ] `… --cli job "Name" ziel=Gibtsnicht` → Meldung, Rückgabe 3. `… --cli job Gibtsnicht` → Rückgabe 3.
- [ ] Belegeingangs-Job: `… --cli job "Belege"` → Hinweis auf `--job`, Rückgabe 3.
- [ ] Zielordner gesperrt/Netz getrennt → Rückgabe 14; Cloud-Anmeldung abgelaufen → 16.
- [ ] Ohne `tools\rclone.exe` → Rückgabe 4.

## F. Paket

- [ ] `build.cmd` bzw. `tools\release.ps1`: `tools\rclone.exe` liegt im Paket; `THIRD-PARTY-NOTICES.md` und `licenses\rclone-COPYING.txt`
      dabei. Copyright-Zeile von rclone gegen das aktuelle COPYING prüfen.
