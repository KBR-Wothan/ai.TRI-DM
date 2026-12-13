# Prüfliste: Konfigurationskennwort bei der Anmeldung

Diese Liste ist für den Test mit **echten Konten**. Gefragt ist, ob der Browser, den rclone bei der Anmeldung startet, das Kennwort der rclone-Konfiguration (`RCLONE_CONFIG_PASS`) in seiner Umgebung hat. Er soll es nicht haben. Die Anmeldung im Browser kann kein automatischer Test ersetzen; der Test `Login_Calls_HaveNoConfigPassInEnvironment` prüft nur, dass ein von rclone gestarteter Kindprozess das Kennwort nicht erbt.

Hintergrund: Bei der Anmeldung (neues Konto, neu anmelden) übergibt das Programm das Kennwort nicht mehr als Umgebungsvariable `RCLONE_CONFIG_PASS`, sondern lässt rclone es mit `--password-command` aus einer Pipe lesen, die nur der aktuelle Benutzer öffnen kann und die nur für die Dauer eines rclone-Aufrufs besteht. rclone setzt die Variable danach nicht selbst (mit rclone 1.76.0 geprüft). Gestartet wird `cmd.exe /d /c type \\.\pipe\cssam-<Zufall>`; ein Kennwort steht nicht auf der Kommandozeile. Während eines Anmeldeschritts könnte ein Prozess desselben Benutzers, der den zufälligen Pipe-Namen von der Kommandozeile erfährt, das Kennwort lesen – nicht schwächer als zuvor die Umgebungsvariable.

Hinweise vorab

- Ein **eigenes, leeres Testkonto** nehmen, nie das einzige echte Konto. In diese Datei **keine** Kontonamen, Adressen oder Pfade eintragen (öffentliches Repository).
- Werkzeug: **Process Explorer** (Sysinternals) oder **System Informer**. Die Umgebung eines Prozesses zeigt in Process Explorer: Prozess doppelklicken → Reiter **Environment**. `Get-CimInstance Win32_Process` zeigt nur die Kommandozeile, nicht die Umgebung; damit lässt sich nur Schritt 2 (Kommandozeile) prüfen.
- Das Programm läuft lokal (nicht vom Netzlaufwerk); `tools\rclone.exe` liegt neben der exe.
- Der Browser startet über eine Zwischenstufe (Windows-Shell). Gesucht wird der **Browser-Prozess**, der gerade die Anmeldeseite geöffnet hat (bei einem schon laufenden Browser ist es dessen vorhandener Hauptprozess, der die Umgebung des Starters nicht ändert; dann den Browser vor dem Test ganz schließen, damit er neu gestartet wird).

Anbieter: ☐ Dropbox   ☐ OneDrive   ☐ Google Drive

---

## A. Neues Konto anmelden (je Anbieter)

1. ☐ Browser vollständig schließen. Process Explorer starten.
2. ☐ Bereich **Sichern** → Ziel hinzufügen → Anbieter wählen → **Anmelden …**. Solange „Bitte im Browser anmelden …“ steht (nicht anmelden), in Process Explorer den neuen Browser-Prozess und den Prozess `rclone.exe` suchen.
   Erwartet: Bei `rclone.exe` die Kommandozeile mit `--password-command` und `\\.\pipe\cssam-…`, kein Kennwort darin. Im Reiter **Environment** von `rclone.exe` **kein** `RCLONE_CONFIG_PASS`, aber `RCLONE_CONFIG` mit dem Pfad der Konfiguration.
3. ☐ Dasselbe beim Browser-Prozess (Reiter **Environment**).
   Erwartet: **Kein** `RCLONE_CONFIG_PASS` (und keine andere Variable mit dem Kennwort) – **aber nur aussagekräftig, wenn die Umgebung des Browsers `RCLONE_CONFIG` enthält** (das hat `rclone.exe`, siehe Schritt 2). Fehlt auch `RCLONE_CONFIG`, ist der Browser nicht als Kind von rclone gestartet worden (schon laufender Browser, Übergabe an einen vorhandenen Prozess): Ergebnis **nicht aussagekräftig**, nicht „bestanden“. Dann alle Browserfenster und -prozesse schließen und Schritt 2 und 3 wiederholen.
   Gegenprobe (optional): Schritt 3 einmal mit der alten Fassung 1.8.2 wiederholen; dort muss `RCLONE_CONFIG_PASS` im Browser sichtbar sein. Sieht man es auch dort nicht, taugt der Versuchsaufbau nicht.
4. ☐ Im Browser anmelden und freigeben.
   Erwartet: Das Programm geht von selbst weiter und legt das Konto an (Anmeldung wie vor der Änderung, keine Meldung über ein fehlendes oder falsches Kennwort).

## B. Neu anmelden (vorhandenes Konto)

5. ☐ Browser schließen, **Neu anmelden** für ein vorhandenes Konto, Schritte 2 und 3 wiederholen.
   Erwartet: wie in A.
6. ☐ Anmeldung im Browser abschließen.
   Erwartet: Das Konto bleibt, die Sicherungsaufträge auf diesem Konto laufen weiter (ein Probelauf genügt).

## C. Abbrechen

7. ☐ Neues Konto anmelden, bei „Bitte im Browser anmelden …“ **Abbrechen** wählen.
   Erwartet: Das Programm kehrt zurück, das halb angelegte Konto ist weg (bei neuer Anmeldung), bei „Neu anmelden“ bleibt das Konto mit dem alten Zugang. Danach in Process Explorer: kein `rclone.exe` mehr, keine Pipe `cssam-…` offen (Prozess-Handles von Process Explorer: Menü **Find → Find Handle**, Suche `cssam-`: keine Treffer).
8. ☐ Browserfenster schließen, ohne anzumelden, und im Programm abbrechen.
   Erwartet: Wie Schritt 7.

## D. Andere Aufrufe (zur Gegenprobe)

9. ☐ Eine Sicherung auf dasselbe Konto starten.
   Erwartet: Sie läuft wie bisher; der Sicherungsaufruf von rclone hat weiter `RCLONE_CONFIG_PASS` (nur die Anmeldung geht über die Pipe).

---

Bei Abweichung: Anbieter, Schritt, Ausschnitt der Umgebung (ohne den Wert des Kennworts) festhalten. Hat der Browser `RCLONE_CONFIG_PASS`, ist der Punkt nicht erledigt: Er bleibt in der Liste der offenen Punkte.
