# Rückmeldungen aus dem Praxistest 1.8.0

Gesammelt während des Tests der Vorabversion 1.8.0 mit echten Cloud-Konten (Prüfliste `docs/Pruefliste-Cloud-Ziele.md`).
Umsetzung gesammelt als 1.8.1, wenn der Test durch ist. Stand: Test durch (2026-12-10); in 1.8.1 umgesetzt: Punkte 1 bis 5 und 8. Punkt 6 kommt später, Punkt 7 entfällt (Google bleibt unverändert).

## 1. Hinweis, warum „rclone“ Zugriff bekommt (Zielassistent, Schritt „Konto“)

**Beobachtung:** Bei der Anmeldung fragt der Anbieter im Browser, ob „rclone“ zugreifen darf. Das Programm erklärt nirgends, was rclone ist – das kann verunsichern.

**Lösung:** Hinweis neben „Anmelden …“, bevor der Browser aufgeht, sinngemäß:
> Im Browser fragt Dropbox, ob „rclone“ auf deine Dateien zugreifen darf. rclone ist das Übertragungsprogramm, das CSS ArchiveManager für Cloud-Ziele mitbringt; die Freigabe gilt also diesem Programm. Die Anmeldedaten bleiben verschlüsselt auf diesem Rechner. Den Zugriff kannst du jederzeit in den Kontoeinstellungen des Anbieters widerrufen.

Anbietername im Text einsetzen. (Bei Google Drive mit eigener Client-ID zeigt Google den Namen, den der Nutzer der Client-ID gegeben hat – entfällt, solange Google Drive zurückgestellt ist, siehe Punkt 7.)

## 2. „Neuer Ordner …“ prüft den Namen nicht ausreichend (Zielassistent, Schritt „Ordner“)

**Beobachtung:** Ein Ordner mit vorhandenem Namen ließ sich ein zweites Mal „anlegen“. Er stand danach doppelt im Ordnerbaum, beim Anbieter aber nur einmal.

**Ursache:** `TargetWizard.NewFolder` prüft nur über `TargetSetup.FolderNameError` (leer, `.`/`..`, `/` und `\`). `rclone mkdir` auf einen vorhandenen Ordner meldet Erfolg, ohne etwas zu tun; danach hängt das Fenster ungeprüft einen neuen Knoten an.

**Lösung:**
- Vorhandener Name im selben Ordner (ohne Groß-/Kleinschreibung): Meldung „Diesen Ordner gibt es schon“ und den vorhandenen Ordner im Baum markieren. Ist der Ordner noch nicht eingelesen, vorher einlesen.
- Unzulässige Zeichen, reservierte Namen und Längen je Anbieter prüfen (z. B. OneDrive `" * : < > ? |`, Punkt oder Leerzeichen am Ende, reservierte Namen). Dafür die Regeln der Prüf-Funktionen (`Rules.cs`) wiederverwenden, keine zweite Liste.
- Nach dem Anlegen den übergeordneten Ordner neu einlesen statt einen Knoten anzuhängen – der Baum zeigt dann immer den echten Stand beim Anbieter.

## 3. Schritt 6 „Name des Ziels“ entfällt (Entscheidung: Möglichkeit b)

**Beobachtung:** Der Schritt ist verwirrend – es ist nicht klar, wozu das Ziel einen Namen braucht.

**Entscheidung:** Schritt weglassen. Nach bestandenem Verbindungstest wird direkt gespeichert; der Name ist automatisch der Kontoname bzw. Anbietername (eindeutig gemacht wie bisher über `TargetSetup.SuggestName`, z. B. „Dropbox 2“). Umbenennen geht später im Auftragsfenster („Ziel umbenennen“).

**Dabei beachten:**
- Der Assistent hat dann 5 Schritte („Schritt x von 5“); auf dem Verbindungstest wird „Weiter >“ zu „Speichern“.
- Der Hinweis „Der Anbieter kann die Dateien lesen“ aus Schritt 6 darf nicht verloren gehen – in den Schritt Verbindungstest (oder Ablageart) übernehmen.
- Die Prüfung `TargetSetup.TargetNameError` weiter anwenden; bei Kollision greift die automatische Nummer.

## 4. Fortschrittsanzeige: Gesamtmenge wächst während des Laufs („moving target“)

**Beobachtung:** Erster Lauf eines Spiegels nach Dropbox (rund 25 GB): Die Statuszeile zeigt erst „2,0 GB von 22,3 GB übertragen“, später „4,1 GB von 24,7 GB übertragen“ – die Gesamtmenge wird immer größer. Das wirkt unreif.

**Ursache:**
- Die Gesamtmenge ist rclones Statistikwert `totalBytes` (`Rclone.cs`, Auswertung der JSON-Statistik). rclone listet und prüft während der Übertragung weiter und zählt jede neu gefundene Datei dazu. Beim ersten Lauf eines Spiegels läuft ein Abgleich (`rclone sync` über die ganze Quelle) – dort wächst die Summe besonders sichtbar.
- Bei mehreren Quellen startet je Quelle ein eigener rclone-Aufruf; die Zahlen beginnen dann jeweils wieder bei 0.
- Der Balken rechts in der Statusleiste ist eine Laufanimation (`ProgressBarStyle.Marquee`, `MainForm.cs`), er zeigt keinen Fortschritt. `Progress` (`Model.cs`) kennt nur einen Text, keine Zahlen.

**Lösung:**
- Gesamtmenge vor der Übertragung festlegen. Der Lauf kennt nach dem Einlesen der Quelle alle Dateien mit Größe: Bei regulären Läufen ist die Summe der zu übertragenden Dateien bekannt (dieselbe Liste geht als `--files-from-raw` an rclone). Für den Abgleich entweder rclone mit `--check-first` aufrufen (erst alle Prüfungen, dann die Übertragung – die Summe steht danach fest; Speicherbedarf bei sehr vielen Dateien vorher mit rclone 1.76 prüfen) oder die Summe aus Einlesen und Zielliste selbst bilden.
- Fortschritt über alle rclone-Aufrufe eines Laufs zusammenzählen (mehrere Quellen, Teilgruppen).
- `Progress` um Zahlen erweitern (erledigt / gesamt, ggf. Restzeit) – ohne WinForms, wegen des späteren Umzugs.
- Anzeige: „4,1 GB von 24,7 GB übertragen (17 %) – noch etwa 1 h 20 min“; der Balken zeigt dann echte Prozent. Die Laufanimation nur in Abschnitten ohne Mengenangabe (Quelle einlesen, Ziel prüfen) – mit eigenem Text, z. B. „Prüfe Ziel …“.

**Umgesetzt in 1.8.1:** Reguläre Läufe: Gesamtmenge = Summe der Dateien der Übertragungsliste. Abgleich (Spiegel und Zeitreise): rclone mit `--check-first`; vor der Übertragung zählt je Quelle eine Schätzung aus dem letzten Stand, ab Übertragungsbeginn rclones feste Summe – beim ersten Lauf in ein leeres Ziel ändert sich die Gesamtmenge nie, sonst höchstens einmal je weiterer Quelle. Zahlen über alle Aufrufe zusammengezählt; Balken mit echten Prozent; Restzeit aus der reinen Übertragungszeit (Prüfphasen und Pausen zählen nicht).

**Bekannte Nebenwirkungen von `--check-first`** (Review, im rclone-Quelltext bestätigt):
- rclone hält vor der ersten Übertragung alles Zu-Übertragende im Speicher – gemessen mit rclone 1.76.0: 60 000 Dateien ≈ 27 MB mehr (rund 0,45 KB je Datei); ein erster Lauf mit Millionen Dateien braucht einige hundert MB mehr.
- Zeitreise-Abgleich: Alle alten Fassungen wandern von „aktuell“ nach „versionen“, bevor hochgeladen wird (vorher höchstens 10 000 Dateien voraus). Wird ein solcher Lauf abgebrochen, fehlen in „aktuell“ die geänderten Dateien bis zum nächsten Lauf; verloren geht nichts (die alten Fassungen liegen unter „versionen“, der nächste Lauf setzt fort).

## 5. Während einer Sicherung lässt sich kein Cloud-Ziel einrichten

**Beobachtung:** Während der Spiegel nach Dropbox läuft, bricht „Ziel hinzufügen“ beim Ordnerbaum mit „Eine Sicherung läuft – bitte warten oder abbrechen.“ ab. Bei einer ersten großen Sicherung heißt das stundenlang warten.

**Ursache (gewollt, Spec 5.1 / AN-63):** Solange eine Sicherung läuft, greift der Zielassistent nicht auf Cloud-Konten zu – Ordner auflisten, „Neuer Ordner …“, Verbindungstest und „Neu anmelden“ sind gesperrt (`BackupStatus.RequireNoBackup`). Grund: rclone schreibt erneuerte Anmeldungen in die gemeinsame, verschlüsselte `rclone.conf`; zwei rclone-Prozesse gleichzeitig könnten sich dabei gegenseitig Änderungen überschreiben – schlimmstenfalls ist danach eine Anmeldung weg. Lokale Ziele und Netzlaufwerke sind nicht gesperrt (nur der Verbindungstest von Cloud-Zielen prüft die Sperre). Die Meldung erklärt das nicht.

**Entscheidung:** Variante „ohne Sperre“ (erster Punkt) umsetzen. Sie gilt, bis die Bedingungen von „später“ erfüllt sind (parallele Läufe, rclone als Dauerdienst); dann wird neu entschieden.

- Auflisten, „Neuer Ordner …“ und Verbindungstest im Assistenten mit einer **vorübergehenden Kopie** der Konfiguration ausführen: Der Assistent schreibt dann nie in die gemeinsame `rclone.conf` und darf auch während einer Sicherung arbeiten. Erneuert rclone dabei eine abgelaufene Anmeldung, landet sie nur in der Kopie. Im Test je Anbieter prüfen, dass die gespeicherte Anmeldung danach weiter gilt (bei OneDrive besonders, weil Microsoft Erneuerungsschlüssel austauscht).
- Neues Konto anmelden und „Neu anmelden“ schreiben die Konfiguration und bleiben während einer Sicherung gesperrt – die Meldung sagt dann aber, warum, und dass lokale Ziele und Netzlaufwerke weiterhin gehen; die Eingaben im Assistenten bleiben erhalten.
- Später (mit parallelen Läufen aus dem Infobereich): rclone als Dauerdienst (`rcd`, Spec Weg 3) – ein Prozess erneuert alle Anmeldungen, dann entfällt die Sperre ganz.

## 6. Mehrere Ziele auf einmal wählen – zurückgestellt (nicht in 1.8.1)

**Entscheidung (User, 2026-12-10):** Weg (B), Mehrfachauswahl am Anfang. **Zurückgestellt für eine spätere Version.** In 1.8.1 bleibt es bei einem Ziel je Durchgang des Assistenten.

**Beobachtung:** „Man kann aktuell nur ein Ziel pro Job konfigurieren – es sollten aber mehrere sein.“ Auf Rückfrage: Gemeint ist, **mehrere Ziele auf einmal zu wählen**. Der Assistent legt je Durchgang genau ein Ziel an; für jedes weitere muss man im Auftragsfenster erneut „Ziel hinzufügen …“ klicken und alle Schritte noch einmal durchgehen.

**Stand im Code:** Mehrere Ziele sind vorgesehen: Im Auftragsfenster ist „Ziel hinzufügen …“ immer aktiv, ohne Höchstzahl (`JobForm.AddTarget`); ein Lauf sichert alle Ziele nacheinander. Abgelehnt werden nur dieselbe Adresse im selben Auftrag, ineinanderliegende Ziele, ein Ziel eines anderen Auftrags und Ziele in einer Quelle (`JobCheck`, `TargetWizard`). Während einer Sicherung scheitert außerdem jedes weitere Cloud-Ziel an der Sperre (Punkt 5).

**Lösungsmöglichkeiten** (gewählt: B, später):
- (A) **„Speichern und weiteres Ziel“:** Im letzten Schritt (nach Punkt 3 der Verbindungstest) neben „Speichern“ ein zweiter Knopf. Er speichert das Ziel und beginnt sofort das nächste. Art und Konto des vorigen Ziels sind vorbelegt, sodass für ein zweites Ziel im selben Konto nur Ordner und Ablageart zu wählen sind. Jedes Ziel behält seinen eigenen Verbindungstest. Das ist wenig Umbau, weil `JobForm.AddTarget` die Ergebnisse nur sammeln muss.
- (B) **Mehrfachauswahl am Anfang:** Im ersten Schritt mehrere Arten bzw. Konten ankreuzen (z. B. Dropbox und OneDrive). Danach geht der Assistent für jedes ein Ziel nacheinander durch: Ordner, Ablageart, Test. Das braucht mehr Umbau: Fortschritt „Ziel 2 von 3“, Abbruch mitten drin, Doppelprüfung untereinander.
- (C) **Mehrere Ordner im selben Konto ankreuzen:** Im Ordnerbaum Kästchen statt Einfachauswahl. Jeder angekreuzte Ordner wird ein Ziel mit derselben Ablageart. Dabei gilt die Prüfung ineinanderliegender Ziele auch untereinander.

(A) lässt sich mit (C) verbinden; (B) ersetzt beide.

## 7. Anleitung zur eigenen Google-Client-ID hilft nicht – zurückgestellt

**Zurückgestellt (Entscheidung des Users, 2026-12-10):** Google Drive als Sicherungsziel wird vorerst nicht weiterverfolgt und nicht getestet. Grund: Eine eigene Client-ID (Google Auth Platform mit Branding, Startseite, Datenschutzerklärung) ist für normale Nutzer zu aufwendig, und die gemeinsame Client-ID von rclone wird 2026 eingestellt bzw. stark gedrosselt. Dropbox, OneDrive, Lokal und Netz sind nicht betroffen. Die Beobachtungen unten bleiben als Notiz für später.

**Entscheidung für 1.8.1 (User, 2026-12-10, nach dem Test): Punkt 7 entfällt.** An Google Drive wird nichts geändert – kein Hinweis, keine neue Anleitung, Prüfliste und README bleiben, wie sie sind. (Die zuvor erwogene Lösung „sichtbar mit Hinweis“ ist damit hinfällig.)

**Falls es wieder aufkommt, besprochene Wege:**
- A) Den Ordner von „Google Drive für den Desktop“ als lokales Ziel nutzen (keine API nötig).
- B) Eine zentrale ai.TRI-App mit dem Bereich `drive.file` (einmalig Webseite, Datenschutzerklärung und Logo nötig).

**Beobachtung:** Mit der Anleitung im Assistenten landet man in der Google Cloud Console im Assistenten „Anmeldedaten erstellen“ („Welche API verwenden Sie?“, „Nutzerdaten / Anwendungsdaten“) und weiß nicht weiter.

**Ursache:** `TargetSetup.GoogleGuide` sind fünf knappe Zeilen ohne Links, nach dem alten Aufbau der Konsole („OAuth-Zustimmungsbildschirm“, „Anmeldedaten“). Heute heißt der Bereich „Google Auth Platform“ (Branding, Zielgruppe, Clients, Datenzugriff). Es fehlen:
- die Warnung, **nicht** „Anmeldedaten erstellen“ zu nehmen (öffnet genau diesen Assistenten – rclone rät ausdrücklich davon ab);
- die Bereiche (Scopes) unter „Datenzugriff“ (Drive, Docs, optional Drive-Metadaten lesen);
- dass der **Clientschlüssel nur einmal beim Erstellen** vollständig zu sehen ist (danach nur die letzten vier Zeichen; verloren → neuen Schlüssel anlegen);
- was zu tun ist, wenn „App veröffentlichen“ ausgegraut ist (Startseite und Datenschutzerklärung unter „Branding“ eintragen) – sonst läuft die Anmeldung im Status „Testen“ nach 7 Tagen ab;
- dass beim Anmelden die Warnung „App nicht überprüft“ kommt und man sie bei der eigenen App bestätigen darf.

**Lösung (nur falls Google Drive wieder aufgenommen wird):**
- Anleitung neu schreiben, Schritt für Schritt nach dem heutigen Aufbau, mit deutschen Bezeichnungen und je Schritt einem Link „öffnen“ direkt auf die richtige Seite (Projekt anlegen, Drive-API aktivieren, Google Auth Platform: Branding → Zielgruppe „Extern“ → Datenzugriff → Clients „Desktop-App“ → Zielgruppe „App veröffentlichen“). Links und Bezeichnungen vor dem Umsetzen einmal in der echten Konsole nachgehen.
- Statt eines Textblocks im Assistenten eine eigene, gut lesbare Anleitungsansicht (Fenster oder aufklappbarer Bereich), die offen bleiben kann, während man in der Konsole arbeitet.
- **Knopf „JSON-Datei laden …“:** Die Datei, die Google beim Erstellen des Clients zum Herunterladen anbietet, füllt Client-ID und Clientschlüssel selbst aus – kein Abtippen, und der nur einmal sichtbare Schlüssel ist gesichert.
- Prüfen, ob Googles neuer „persönlicher Modus“ (`console.cloud.google.com/auth/overview/personal`, legt Projekt und Client in einem Schritt ohne App-Prüfung an) den Weg deutlich verkürzt – dann diesen Weg anbieten.
- Prüfliste Abschnitt D und README entsprechend anpassen.

## 8. „Unerwarteter Fehler: Die SplitterDistance muss zwischen Panel1MinSize und Width - Panel2MinSize liegen.“

**Beobachtung:** Während eines laufenden Spiegels („Eigene Dateien“ → Dropbox, 24,2 von 52,3 GB übertragen) erschien im Bereich „Sichern“ diese Fehlermeldung. Die Übertragung lief weiter; die Meldung kam vom allgemeinen Fehlerfenster des Programms.

**Ursache:** Der Bereich „Sichern“ ist mit einer verschiebbaren Trennlinie geteilt (oben Aufträge, unten Verlauf); beide Teile haben eine Mindesthöhe (160 und 120 Punkte). Wird der Bereich kleiner als beide zusammen – etwa beim Verkleinern oder Minimieren des Fensters oder nach einem DPI-Wechsel –, wirft das Windows-Steuerelement (`SplitContainer`) die Ausnahme selbst beim Anpassen der Größe. Die Absicherung im Programm griff nur beim ersten Einrichten der Trennlinie. Im Test nachgestellt (`SplitTests`).

**Lösung (umgesetzt):** Eigenes Steuerelement `SafeSplit` (`Ui.cs`) mit „weichen“ Mindestgrößen: Reicht der Platz nicht, gelten sie vorübergehend nicht, sobald er wieder reicht, wieder. Es wirft beim Verkleinern nie. Verwendet im Bereich „Sichern“, im Vergleichsfenster und im Bereich „Prüfen“.
