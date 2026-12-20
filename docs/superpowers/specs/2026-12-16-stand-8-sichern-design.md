# Stand 8 – Sichern (U5, Verschlüsselung, U6)

Stand: 2026-12-16, Grundlage `main` ca0d998 (Version 0.7.2, „Daten verteilen › Spiegeln“ mit Bestätigung, Fortschritt und Abbruch). Zielversion **0.8.0 „Sichern“**. Status: **Umfang vom Steuernden festgelegt**; Einzelheiten, die mit „vom Umsetzer“ markiert sind, hat der Umsetzer beim Planen entschieden – der Autor kann sie ändern. Umsetzungsplan: `docs/superpowers/plans/2026-12-16-aitri-stand-8-sichern.md`.

Hintergrund:
- `docs/superpowers/plans/2026-12-13-zusammenfuehrung-archivemanager.md` (U5, U6, Abschnitt 5);
- `docs/superpowers/specs/2026-12-09-dateimanager-design.md` (5.2a, 5.9, 6);
- der Entwurf „Stand 7“ vom 2026-12-15 (Abschnitte 3, 5 und 6; sein Zweig wurde nicht übernommen, Teil 1 entstand auf `main` anders – wo Code auf `main` existiert, gilt der Code);
- das Konzept der Verschlüsselung im ArchiveManager v1.9.0 (Tag `archivemanager-v1.9.0`, `docs/superpowers/specs/2026-12-11-sicherung-stufe-3-verschluesselung-design.md`).

Wo dieses Dokument von diesen Quellen abweicht, gilt es.

## 1. Anlass und Abgrenzung

Seit 0.7.x gibt es Spiegel-Jobs (`MirrorJob`, `MirrorJobRunner`) mit Fenster, Job-Dialog, Konten, Erstlauf-Bestätigung, Probelauf, Abgleichlauf, Fortschritt, Abbruch und `--cli job`. Der übernommene Sicherungskern in `Aitri.Resilienz` kann außerdem **mit Zeitreise** sichern (`BackupRunner`, Ablage `aktuell` / `versionen` / `_archivemanager`), Ziel und Quelle vergleichen (`TargetCompare`) und Dateien vom Ziel zurückholen (`TargetCompare.Fetch`). Diese Teile sind in ai.TRI nicht erreichbar, außer über den alten Weg `--cli job` mit `Sicherung\jobs.json`. Im Menü „Resilienz“ steht „Daten sichern (kommt noch)“.

Stand 8 macht daraus den Bereich **Resilienz › Daten sichern** und löst den ArchiveManager ab:
1. Job-Art **„sichern“** (aktueller Stand und ältere Fassungen) neben „spiegeln“, auf derselben Grundlage.
2. **Verschlüsselte Ziele** mit restic, aus ArchiveManager v1.9.0 übernommen, mit Kennwort je Job, Notfallblatt, Kennwortwechsel und einem kleinen **Wiederherstellen**.
3. **Zielvergleich** in der vorhandenen Vergleichsansicht, mit „Kopie holen“ (F5).
4. **Sichern beim Anstecken** eines Laufwerks.
5. **U6:** Übernahme von Abkürzungen und Ideenspeicher, Löschen von `legacy/ArchiveManager/`, Ende von `jobs.json`, Dokumentation.

**Nicht** Teil von Stand 8: Abgleichen in beide Richtungen, Archivieren (WORM), Aufbewahrungsfristen und Aufräumen alter Fassungen oder Stände (`forget`/`prune`), regelmäßige Prüfung der Sicherung, Resilienz-Übersicht (Vorschläge 2–5 aus Abschnitt 5 des Zusammenführungsplans), Wiederherstellen ganzer Stände aus unverschlüsselten Zielen (deren Dateien liegen lesbar am Ziel).

## 2. Ziele, Nicht-Ziele, Anti-Ziele

**Ziele**
- Sicherungs-Jobs vollständig in der Oberfläche einrichten, ändern, ausführen, beobachten, abbrechen – mit denselben Fenstern und Abläufen wie Spiegel-Jobs.
- Je Ziel wählen: **mit Zeitreise** (lesbar am Ziel) oder **verschlüsselt** (am Ziel nichts lesbar).
- Ohne ai.TRI wiederherstellbar: Das Notfallblatt enthält Kennwort und wörtliche Befehle.
- Aus der Oberfläche wiederherstellen: verschlüsselt über „Wiederherstellen …“, unverschlüsselt über Vergleich und „Kopie holen“.
- Ein angestecktes Sicherungslaufwerk wird ohne Zutun gesichert, wenn der Job das will.
- `--cli job` deckt beide Job-Arten ab; der ArchiveManager-Code ist aus dem Repository verschwunden.

**Nicht-Ziele**
- Keine Verschlüsselung beim Spiegeln (Spiegel bleiben dateiweise lesbare Kopien).
- Keine Übernahme von Aufträgen, Ständen oder Verläufen des ArchiveManagers (er war nie produktiv).
- Keine KI: Sicherungs-Jobs senden nichts an einen KI-Anbieter.
- Kein Herunterladen von Werkzeugen zur Laufzeit.

**Anti-Ziele** (gescheitert, auch wenn es läuft, wenn …)
- … ein verschlüsseltes Ziel läuft, dessen Notfallblatt nicht bestätigt ist, oder das Kennwort unbemerkt verloren gehen kann;
- … am verschlüsselten Ziel etwas Lesbares liegt (Protokoll, Job-Name, Quellpfad, Dateiname) oder das Kennwort in einer Job-Datei, einem Protokoll, einer Befehlszeile, auf dem Notfallblatt-Befehl oder in einer liegen gebliebenen Zwischendatei steht;
- … ein Lauf ohne Fenster (Zeitplan, Infobereich, Anstecken, `--job`, `--cli`) in ein fremdes oder unbestätigtes Ziel schreibt – auch nicht, weil ein anderes Laufwerk denselben Buchstaben bekommen hat;
- … Wiederherstellen oder „Kopie holen“ eine vorhandene Datei überschreibt;
- … eine beim Einrichten gewählte Einstellung später nicht mehr änderbar ist (Regel „Jobs immer änderbar“);
- … die Oberfläche während Ziel-Prüfung, Vergleich, Wiederherstellen, Kennwortwechsel oder Lauf einfriert.

## 3. Entscheidungen

„S“ = vom Steuernden festgelegt, „U“ = vom Umsetzer beim Planen entschieden.

| Nr. | Entscheidung | Grund |
|---|---|---|
| S1 | Job-Art **„sichern“** (`BackupJobDefinition`, `"art": "sichern"`) neben „spiegeln“ auf der gemeinsamen Basis **`TargetJob`** (Quellen, Ziele, Ausschlüsse, Ballast, Prüfsumme, Online-Dateien). | Ein Modell, ein Lauf, eine Oberfläche für beide Arten. |
| S2 | Lauf, Optionen, Bestätigung, Fortschritt, Abbruch, Fenster, Job-Dialog, Konten werden **nach Art parametrisiert, nicht kopiert**; `Mirror…`-Typen bekommen neutrale Namen. Job-Dateien mit `"art": "spiegeln"` bleiben unverändert lesbar. | Keine zweite Wahrheit; Umbenennen erlaubt, Dateiformat nicht. |
| S3 | Verschlüsselung = **restic 0.20.0** wie in v1.9.0, **nur für Ziele von „sichern“**. | restic zeigt dem Anbieter keine Metadaten; dort gebaut und getestet. |
| S4 | restic kommt über `tools\get-restic.ps1` (von `get-tools.ps1` aufgerufen) mit fester SHA-256, liegt im Paket (`build.cmd`, `release.ps1`) und in `THIRD-PARTY-NOTICES.md` mit Lizenzdatei; **nie zur Laufzeit geladen**. | Wie rclone; prüfbare Lieferkette. |
| S5 | **Ein Kennwort je Job**, DPAPI für den Benutzer, mit **eigener Entropie für ai.TRI**; Notfallblatt je verschlüsseltem Ziel bestätigt, sonst `NotConfirmed` und `--cli` 19. | Wie v1.9.0; Kennwortverlust ist das größte Risiko. |
| S6 | Zielvergleich über einen **Adapter** zur vorhandenen Überlagerung `CompareView` (nur lesen); „Kopie holen“ = F5 als Auftrag der Warteschlange. Nicht für verschlüsselte Ziele. | Gleiche Bedienung wie Ordner vergleichen; kein neuer Tab. |
| S7 | Sichern beim Anstecken über ein Ereignis der Plattform, Job-Schalter „beim Anstecken sichern“, Infobereich hört zu, Ziel wird an seiner **Kennzeichendatei** erkannt, nicht am Buchstaben; unbestätigte Ziele werden abgelehnt. | Lauf ohne Fenster; ein fremdes Laufwerk mit gleichem Buchstaben darf nichts bekommen. |
| S8 | Menü „Resilienz › Daten sichern“ ersetzt den Platzhalter; Fenster wie „Spiegeln“. | Ort mit Überblick; gleiche Bedienung. |
| S9 | U6 wie im Zusammenführungsplan; `legacy/ArchiveManager/` wird gelöscht. | Ablösung abschließen. |
| U10 | Unverschlüsselte Sicherungsziele (Zeitreise) brauchen **keine Erstlauf-Bestätigung**; sie gelten immer als bestätigt. | Zeitreise löscht am Ziel nie: Ersetztes und Gelöschtes wandert nach `versionen`; die Zielbindung (`_archivemanager\job.txt`) verhindert das Schreiben in den Ordner eines anderen Jobs, ein Spiegel-Ordner wird abgelehnt. Eine Bestätigung brächte nur Reibung, keinen Schutz. |
| U11 | Bestätigung eines verschlüsselten Ziels = Fingerabdruck über **Art, Konto, Ort und Kennwortstand** (`SecretStamp`), über die Quellen nur, soweit sie die Befehle des Blatts ändern (0.8.1: eine Quelle auf einer Netzfreigabe). Ein Kennwortwechsel setzt einen neuen `SecretStamp` und macht damit alle verschlüsselten Ziele unbestätigt. | Ein Mechanismus (`JobTarget.Confirmed`) für Spiegel und Notfallblatt; das Blatt hängt am Kennwort und am Ort, nicht an den Quellen. |
| U12 | Ablageart eines vorhandenen Ziels ist **nicht** umschaltbar; der Dialog bietet stattdessen „neues Ziel mit dieser Ablageart“ an. Ort eines verschlüsselten Ziels nur ändern, wenn dort dasselbe Repository liegt. | Regel „Jobs immer änderbar“ über den sicheren Weg (Hauptkonzept 5.6). |
| U13 | `Sicherung\jobs.json` wird **nicht übernommen und nicht mehr gelesen**: kein Rückfall von `--cli job` auf `BackupCli`. Liegt die Datei vor, sagt `--cli job` bei unbekanntem Namen in einer Zeile, dass solche Aufträge neu als Job „Daten sichern“ anzulegen sind (Rückgabe 3). Die Datei bleibt unberührt. | Der ArchiveManager war nie produktiv und ai.TRI hat nie eine Oberfläche für `jobs.json` gehabt; eine Übernahme bräuchte eine dauerhafte Zuordnung alter Kennungen zu Zielbindungen und lokalen Ständen – Aufwand für wahrscheinlich null Nutzer. |
| U14 | Neue Ergebnisse je Ziel `PasswordMissing` (Kennwort fehlt, nicht lesbar oder falsch) und `RepoMismatch` (am Ziel liegt nicht die gebundene Sicherung), `--cli job` **20** und **21** wie v1.9.0; Vorrang 16 > 17 > 18 > 20 > 21 > 19 > 14 > 15 > 13 > 0. `RunReason.DriveArrived` neu („beim Anstecken“). Neue Werte immer am Ende der Aufzählungen. | Gleiche Bedeutung wie im ArchiveManager; ein Skript erkennt Kennwortfragen getrennt. |
| U15 | Wiederherstellen (verschlüsselt) **minimal**: Stand wählen → ganz oder eine Quelle → in einen **neuen oder leeren** Ordner außerhalb von Quellen und Ziel. Kein Zurückschreiben an den Originalort, keine Auswahl einzelner Dateien. | Deckt den Notfall ab, ohne Überschreiben; mehr kommt mit „Wiederherstellen“ aus Vorschlag 5 des Plans. |
| U16 | Zielvergleich und „Kopie holen“ gibt es für **Spiegel- und Zeitreise-Ziele**. | Der Kern kann beides; Spiegel profitieren ohne Mehraufwand. |
| U17 | Ziel voll: Ein lokales oder Netzziel ohne Platz (Windows-Fehler 0x70 bzw. 0x27) endet als `QuotaFull` (`--cli` 17) mit Hinweis auf `versionen`; vor dem ersten Schreiben prüft der Lauf den freien Platz gegen die zu kopierenden Bytes. Kein automatisches Ausdünnen alter Fassungen. | Ehrliche Meldung statt „Fehler“; Ausdünnen ist ein eigenes Thema (Aufbewahrungsfristen). |
| U18 | Anstecken: Läuft gerade ein anderer Lauf (Sperre je Benutzer belegt → `Busy`), versucht der Infobereich es alle 60 s erneut, solange das Laufwerk da ist, höchstens 30 min; dann eine Meldung. Dasselbe Laufwerk löst innerhalb von 2 min nur einmal aus. | Sonst ginge das Anstecken während eines Zeitplan-Laufs still verloren. |
| U19 | Anstecken läuft nur für Ziele, deren Kennzeichen **schon am Laufwerk liegt** (also nach dem ersten echten Lauf); ein Ziel, das unter einem **anderen Buchstaben** erkannt wird, wird nicht gesichert, sondern gemeldet („Ziel jetzt unter F:\… – im Fenster ändern“). | Ein anderer Ort ändert, was bestätigt ist (Fingerabdruck); stilles Umbiegen wäre ein Lauf an einen ungesehenen Ort. |
| U20 | Geheimnisse hinter `IJobSecrets` (`Aitri.Core`; Windows-Fassung `WinJobSecrets` in `Aitri.Platform.Windows`), Laufwerksereignisse hinter `IVolumeWatcher` (`IPlatform.Volumes`; Windows `WinVolumeWatcher`, sonst ohne Ereignis), Prozessbaum von restic über das vorhandene `ChildJob` (zweites Job-Objekt `ChildJob.Tree`, außerhalb Windows wirkungslos). | Regel „Mac-Portierbarkeit“: macOS braucht später nur Schlüsselbund, DiskArbitration und Prozessgruppen. |
| U21 | `--cli job … data=` wird angenommen, aber **nicht mehr ausgewertet** (Warnzeile); es gilt der Einstellungsort. | `data=` gehörte zu `jobs.json`; alte Aufrufe brechen nicht ab. |
| U22 | Übernahme aus dem ArchiveManager als Befehl `resilienz.importLegacy` „Aus dem CSS ArchiveManager übernehmen …“ (Palette, Bereich Resilienz): fragt den Pfad der `CSS ArchiveManager.ini`, übernimmt eigene Abkürzungen nach Einstellungen → Benennung und kopiert den Ideenspeicher; Originale bleiben unverändert, Wiederholen schadet nicht. | „Einmalig“ ohne Automatik beim Start, die bei jedem Nutzer ohne ArchiveManager ins Leere ginge. |

## 4. Festlegungen

### 4.1 Gemeinsame Basis und neutrale Namen (S1, S2)

- `Aitri.Core`: abstrakte Klasse `TargetJob : JobDefinition` mit `Sources` (`JobSource`), `Targets` (`JobTarget`), `Excludes`, `ExcludeJunk` (Vorgabe an), `Hash` (Vorgabe an), `DownloadOnline`, `Problem()`, `DisplayName`, `Fingerprint`, `IsConfirmed`, `Unconfirmed()`, `Confirm(targetId, fingerprint)`, `Normalize`. `MirrorJob : TargetJob` behält nur, was Spiegeln eigen ist.
- Umbenennungen (ohne Verhaltensänderung): `MirrorSource` → `JobSource`, `MirrorTarget` → `JobTarget`, `MirrorTargetKind` → `JobTargetKind`, `MirrorJobRunner` → `TargetJobRunner`, `IMirrorHost` → `ITargetJobHost`, `MirrorWindow` → `TargetJobWindow`, `MirrorJobDialog` → `TargetJobDialog`, `MirrorConfirmDialog` → `TargetConfirmDialog`, `MirrorAccountDialog` → `AccountDialog`, `MirrorAccountsWindow` → `AccountsWindow`, `MirrorPreview` → `TargetPreview`, `MirrorTargetState` → `TargetRunState`, `MirrorAccount` → `CloudAccount`, `IMirrorLogin`/`MirrorLoginPhase` → `IAccountLogin`/`AccountLoginPhase`. Ordner `src/ai.TRI/Distribute/` → `src/ai.TRI/TargetJobs/`, `UiHost.Mirror.cs` → `UiHost.TargetJobs.cs`.
- **Bleibt:** die Feldnamen in der Job-Datei, `"art": "spiegeln"`, die Befehls-Ids `mirror.open`/`mirror.new` (sie stehen in Tastenbelegungen), alle Texte.
- `JobTarget` bekommt `Store` (`TargetStore { TimeTravel, Encrypted }`, Vorgabe `TimeTravel`), in der Datei nur geschrieben, wenn nicht Vorgabe. Bei Spiegel-Jobs ist `Encrypted` ungültig („Spiegel-Ziele lassen sich nicht verschlüsseln.“).

### 4.2 Job-Art „sichern“ (S1, U10, U11)

- `BackupJobDefinition : TargetJob`, `"art": "sichern"`. Zusätzlich:
  - `RunOnDriveArrival` (Vorgabe aus) – „Beim Anstecken des Laufwerks sichern“;
  - `SecretStamp` (Text, leer bis zum ersten verschlüsselten Ziel; neue 16 Hex-Zeichen bei jedem Kennwortwechsel; kein Geheimnis).
- Zeitreise-Ziel: gilt immer als bestätigt (U10). Verschlüsseltes Ziel: bestätigt, wenn `Confirmed` gleich dem Fingerabdruck ist – erste 16 Hex-Zeichen von SHA-256 über UTF-8 von `Encrypted|Art|Konto|Ort|SecretStamp`, Ort und Konto vereinheitlicht wie beim Spiegel (U11). Ab 0.8.1: liegt eine Quelle auf einer Netzfreigabe, kommt `|` und die Menge der Laufwerke und Freigaben der Quellen dazu (oberster Eintrag wie bei restic, z. B. `/C;/\\SERVER\SHARE`, in Großbuchstaben, sortiert) – dann druckt das Blatt je Laufwerk und Freigabe einen eigenen Befehl, eine neue Freigabe macht das Blatt unbestätigt. Nur Laufwerke: kein Zusatz, der Wert ist derselbe wie in 0.8.0. Die Marke eines verbundenen Ziels lässt sich später ändern („Marke der Stände …“, Jobs immer änderbar); das macht das Blatt des Ziels unbestätigt.
- `Needs`: keine KI; `Scheduled` = Zeitplan an, „Beim Öffnen prüfen“ oder `RunOnDriveArrival`. `SwitchUnattendedOff` schaltet auch `RunOnDriveArrival` aus. `AutostartPolicy` zählt `RunOnDriveArrival` wie einen Zeitplan (der Infobereich muss laufen).
- `Problem()` zusätzlich: `RunOnDriveArrival` ohne lokales Ziel → „Beim Anstecken sichern geht nur mit einem Ziel auf einem Laufwerk dieses Rechners.“; verschlüsseltes Ziel ohne `SecretStamp` → „Für die verschlüsselten Ziele fehlt das Kennwort des Jobs.“
- Zeitreise- und verschlüsselte Ziele dürfen in einem Job gemischt sein.

**Was eine spätere Änderung mit Vorhandenem macht** (wird beim Speichern gesagt):

| Änderung | Wirkung |
|---|---|
| Name | nichts am Ziel; Notfallblatt bleibt bestätigt, das Fenster bietet „Notfallblatt neu erzeugen“ an |
| Quelle hinzu/entfernt | ab dem nächsten Lauf; eine entfernte Quelle bleibt am Ziel in `aktuell` bzw. in den alten Ständen. Ab 0.8.1: ändert sich dabei die Menge der Laufwerke und Freigaben eines Jobs mit einer Quelle auf einer Netzfreigabe (eine Freigabe kommt dazu oder geht, ein Laufwerk neben einer Freigabe), ist das Notfallblatt der verschlüsselten Ziele unbestätigt – der Dialog sagt es und bietet nach dem Speichern das Blatt an; bis zur Bestätigung läuft das Ziel nicht |
| Ausschlüsse, Ballast, Online-Dateien | ab dem nächsten Lauf; schon Gesichertes bleibt |
| Ort eines Zeitreise-Ziels | neuer Ordner, neue Bindung; die bisherige Sicherung bleibt am alten Ort |
| Ort/Konto eines verschlüsselten Ziels | nur, wenn dort dasselbe Repository liegt; danach Notfallblatt neu bestätigen |
| Ablageart | nicht umschaltbar; „neues Ziel mit dieser Ablageart“ (U12) |
| Kennwort | nur über „Kennwort ändern …“ (4.7) |
| Zeitplan, Anstecken, Prüfsumme | ab dem nächsten Lauf |

### 4.3 Lauf (S2, U14, U17)

- `TargetJobRunner(JobStore store, string kind, IJobSecrets? secrets, …)`; `Kind` ist `"spiegeln"` oder `"sichern"`, er nimmt nur Jobs seiner Art an. Beide Fassungen werden in `Headless` registriert; `Register` macht die Ziele **aller** `TargetJob`s für die Zielprüfung sichtbar.
- `ToBackupJob`: Spiegel → `StoreMode.Mirror`, Zeitreise → `StoreMode.TimeTravel`, verschlüsselt → `StoreMode.Encrypted` (neu im Kern).
- Zeitreise-Ziele schreiben nach dem Lauf zusätzlich das Protokoll ans Ziel (`BackupLog.WriteTarget`, wie früher `BackupCli`); Spiegel- und verschlüsselte Ziele nie.
- Bestätigung: unverändert für Spiegel; verschlüsselt mit eigenem Text „Das Notfallblatt für das Ziel „{0}“ ist noch nicht bestätigt. Im Fenster „Daten sichern“ das Notfallblatt erzeugen und bestätigen.“
- Verschlüsselt: Der Runner liest das Kennwort über `IJobSecrets` vor dem Ziel; `Missing`/`Unreadable` → `PasswordMissing` ohne Aufruf von restic; ein Lesefehler (Datei gesperrt) → `Failed`. restic fehlt → `Failed` „restic fehlt: {0}“.
- Ziel voll (U17): `IOException` mit HResult `0x80070070` oder `0x80070027` → `BackupResult.QuotaFull`, Text „Am Ziel ist kein Platz mehr frei. Ältere Fassungen liegen in „versionen“ und lassen sich dort von Hand löschen.“ Vorabprüfung bei lokalen und Netzzielen vor dem ersten Verschieben oder Kopieren: freier Platz < zu kopierende Bytes + 64 MB → `QuotaFull` ohne Änderung am Ziel.
- Sperren, Warten, `Busy` ohne Spuren, Probelauf, Abgleichlauf, einzelnes Ziel, Fortschritt, Abbruch: wie bei Spiegeln. `RunReason.DriveArrived` zählt als Lauf ohne Fenster (wartet nicht auf die Sperre).

### 4.4 restic als Werkzeug (S3, S4)

- `tools\get-restic.ps1` (aufgerufen von `get-tools.ps1` nach rclone): restic **0.20.0**, `restic_0.20.0_windows_amd64.zip`, Zip-SHA-256 `bba9061c3dce081701ab353ec8cb73a78be73b71a538aad560f2d1067602b7fe`, Lizenz-SHA-256 `6f08a01a9fab5b24e139a09f15cc24a73087c7bc09e3bacf099fdf2d767bf897` (Werte aus v1.9.0); Ergebnis `tools\restic.exe` und `licenses\restic-LICENSE.txt`. Vorhanden und richtige Version → nichts geladen.
- `build.cmd` und `release.ps1` kopieren `tools\restic.exe` nach `<Programmordner>\tools\restic.exe`; `THIRD-PARTY-NOTICES.md` bekommt einen Abschnitt wie rclone (BSD-2-Clause).
- `BackupPaths.Restic` (Programmordner `tools\restic.exe`) mit `ResticOverride` für Tests. Zur Laufzeit wird nie etwas geladen.
- Übernahme aus v1.9.0 (Namensraum `Aitri.Resilienz`, Verhalten unverändert, außer wo hier anders): `Restic`, `ResticErrors`, `ResticRepo`, `ResticRun` (→ `ResticRunner`), `EmergencySheet`, `PasswordChange`, `ChildJob.Tree`.
  - Umgebung des Kindprozesses: alle geerbten `RESTIC_*` und `RCLONE_*` entfernt, dann `RESTIC_PASSWORD`, `RESTIC_PROGRESS_FPS`, bei Cloud-Zielen `RCLONE_CONFIG` und das Konfigurationskennwort. Kennwort nie als Argument; neues Kennwort bei `key add` über die Standardeingabe.
  - Cloud: `rclone:<Konto>:<Ordner>` über das mitgelieferte rclone.
  - Zwischenspeicher: `%LOCALAPPDATA%\ai.TRI\restic-cache` (`--cache-dir`).
  - Marke der Stände neuer Repositorys: `aitri-` und die ersten 16 Hex-Zeichen der Job-Id; beim Verbinden wird die vorhandene Marke übernommen.
  - Bindung je Ziel (Kennung und Marke): `repo.txt` im lokalen Stand des Ziels (`BackupPaths.TargetState`). Fehlt am Ziel die gebundene Sicherung → `RepoMismatch`, nie still neu anlegen.
  - Repository erst beim ersten echten Lauf, nur in einem leeren Ordner ohne gemerkte Bindung; ein Probelauf legt nichts an.
  - Ganze Quelle nicht erreichbar → kein Stand, Lauf abgelehnt (wie v1.9.0).
  - Abbruch beendet restic und sein rclone (`ChildJob.Tree`).

### 4.5 Kennwort je Job (S5, U20)

- `IJobSecrets` in `Aitri.Core`: `Read(Guid jobId)` → `JobSecret(SecretState State, string? Value)` mit `SecretState { Ok, Missing, Unreadable }`; `Write(Guid, string)`; `Delete(Guid)`. Lesefehler (gesperrt, Zugriff) → `IOException` (kein Verlust).
- `WinJobSecrets` in `Aitri.Platform.Windows`: Datei `<Einstellungsort>\Sicherung\kennwort\<JobId ohne Bindestriche>.<Benutzerschlüssel>.pass` (Benutzerschlüssel: 16 Hexzeichen aus SHA-256 der SID – je Windows-Benutzer eine eigene Datei, damit bei einem gemeinsamen Einstellungsort kein Benutzer das Kennwort des anderen ersetzt; Schlussprüfung B-I2), DPAPI `CurrentUser`, Entropie UTF-8 von `ai.TRI job password:<JobId>`; atomar geschrieben. `Unreadable` = Datei da, aber nicht entschlüsselbar (anderer Rechner, beschädigt).
- `JobPasswords` in `Aitri.Core`: `Generate()` – 6 Gruppen zu 5 Zeichen aus `ABCDEFGHJKLMNPQRSTUVWXYZ23456789`, mit „-“ verbunden (150 Bit); `EntryError(string)` – mindestens 12 Zeichen, kein Leerraum am Rand, nur druckbares ASCII.
- Ein neues Kennwort lebt bis zum Speichern des Jobs nur im Dialog; verworfen → nichts bleibt. Gelöscht wird die Kennwortdatei nur mit dem Job (mit dem Satz: „Die Sicherung am Ziel bleibt und ist nur noch mit dem Notfallblatt lesbar.“).
- Kennwort auf diesem Rechner nicht da oder nicht lesbar: Zielzeile „Kennwort fehlt“, Knopf „Kennwort _eingeben …“ – Eingabe vom Notfallblatt, geprüft lesend gegen eine gebundene Sicherung, dann gespeichert.

### 4.6 Notfallblatt (S5)

- Wie v1.9.0: eigenständige HTML-Seite (A4) in der Sprache der Oberfläche mit Job-Name, Datum, Kennwort (Gruppen, Festbreitenschrift), je verschlüsseltem Ziel Art, Kontoname und Ordner, restic-Version und vier Schritten zum Zurückholen ohne ai.TRI – wörtliche Befehle **ohne Kennwort**, bei Cloud-Zielen der Platzhalter `NAME` statt des internen Kontonamens.
- Der Nutzer wählt den Speicherort; ai.TRI behält keine Kopie. Hinweis, das Blatt nicht nur in einem Ordner abzulegen, der allein in dieses verschlüsselte Ziel gesichert wird.
- Bestätigung je Ziel mit „Ich habe das Notfallblatt gedruckt oder sicher abgelegt.“ → `Confirm(targetId, fingerprint)` und `JobStore.Update`. Blatt jederzeit neu erzeugbar (ändert keine Bestätigung).

### 4.7 Kennwort ändern (S5, U11)

- Wie v1.9.0: erst an jedem gebundenen Ziel neuen Schlüssel ergänzen, dann Kennwort ablegen und neuen `SecretStamp` speichern, dann alte Schlüssel entfernen. Scheitert Schritt 1 an einem Ziel: neue Schlüssel wieder entfernen, nichts geändert. Scheitert Schritt 3: neues Kennwort gilt überall, der übrig gebliebene alte Schlüssel steht in `alter-schluessel.txt` im lokalen Stand des Ziels, der nächste Lauf entfernt ihn, bis dahin eine Warnung.
- Nur ohne ungespeicherte Änderungen im Dialog, wenn der Job weder hier noch im Infobereich läuft oder wartet und die Sperre je Benutzer frei ist; alle gebundenen verschlüsselten Ziele müssen erreichbar sein (sonst Ablehnung mit Zielnamen). Wirkt sofort, ein späteres „Abbrechen“ des Dialogs nimmt nichts zurück.
- Danach sind alle verschlüsselten Ziele unbestätigt; der Dialog führt zum neuen Notfallblatt.

### 4.8 Verschlüsseltes Ziel anlegen und ändern (U12)

- Ziel hinzufügen (nur bei „sichern“): Ablageart „mit Zeitreise“ oder „verschlüsselt“, mit je einem Satz zur Wirkung. Ordner- und Cloud-Ziele wie beim Spiegel (Konten aus `AccountsWindow`).
- Verschlüsselt: `ResticRepo.Probe` im Hintergrund. Leer → nur Erreichbarkeit geprüft. Repository → „Vorhandene Sicherung verbinden“: Kennwort eingeben und lesend prüfen; hat der Job schon ein Kennwort und es öffnet das Repository nicht → abgelehnt mit Ausweg (eigener Job). Mehrere Marken → Auswahl. Alles andere (auch eine Zeitreise- oder Spiegel-Sicherung) → abgelehnt: „Bitte einen neuen, leeren Ordner wählen.“
- Beim ersten verschlüsselten Ziel eines Jobs: Kennwort erzeugen (Vorgabe) oder zweimal eingeben; danach Notfallblatt (4.6).

### 4.9 Wiederherstellen (U15)

- `RestoreDialog` aus dem Fenster „Daten sichern“ (verschlüsseltes Ziel gewählt) und über den Befehl `backup.restore`.
- Schritte: Job und verschlüsseltes Ziel → Stände mit der Marke des Ziels (neueste zuerst: Datum, Rechner, kurze Kennung; im Hintergrund) → „alles“ oder eine Quelle → Zielordner.
- Zielordner: vollständiger Pfad, nicht vorhanden oder leer, nicht in einer Quelle oder im Ziel (Regeln von `TargetCompare.CheckFetchDir`). Direkt vor dem Start erneut geprüft.
- Läuft als Auftrag der Warteschlange (Fortschritt, Abbruch). Die Ordnerstruktur ist die der Sicherung (Laufwerk als erster Ordner, wie restic sie anlegt); das sagt der Dialog. Abbruch: Geholtes bleibt, Meldung „unvollständig“.
- Für Spiegel- und Zeitreise-Ziele: Hinweis auf „Vergleichen“ und „Kopie holen“ (4.10).

### 4.10 Zielvergleich (S6, U16)

- `ITargetCompareSource` in `Aitri.Core` (Titel beider Seiten, Laden der Zeilen als `CompareRow`, Prüfung und Ausführung von „Kopie holen“). Fassung `TargetCompareSource` in `Aitri.Resilienz` um `TargetCompare.Run`, `CheckFetchDir`, `Fetch`; sie liest Job und Ziel vor jedem Laden und Holen neu aus dem `JobStore` (statt aus `jobs.json`).
- Abbildung: `Same` → `Equal`, `OnlySource` → `LeftOnly`, `OnlyTarget` → `RightOnly`, `Different` → `Different`, `Unread` → `Unreadable`, `Excluded` → `RightOnly` mit Hinweis „ausgeschlossen – bleibt am Ziel“, `OnlineOnly` → `LeftOnly` mit Hinweis „nur online – nicht gelesen“.
- `CompareView.OpenTarget(ITargetCompareSource)`: Überlagerung wie beim Ordnervergleich, **nur lesen** (kein Angleichen), Titel „Vergleich {Quelle} ↔ {Ziel} (nur lesen)“.
- F5 auf der Zielseite mit Auswahl = „Kopie holen“: kleiner Dialog mit Zielordner (Vorgabe: Ordner des aktiven Panels, änderbar), Fehler aus `CheckFetchDir` sichtbar, dann ein Auftrag der Warteschlange; vorhandene Dateien werden nie überschrieben (Kern: „a (2).txt“).
- Verschlüsselte Ziele: „_Vergleichen“ gesperrt, Grund „Verschlüsselte Ziele lassen sich nicht vergleichen – Wiederherstellen …“.

### 4.11 Sichern beim Anstecken (S7, U18, U19, U20)

- `IVolumeWatcher` in `Aitri.Core` (`IPlatform.Volumes`): `event Action<string>? Arrived` (Wurzel wie `E:\`), `Start()`, `Stop()`. Windows: `WinVolumeWatcher` – unsichtbares Nachrichtenfenster auf eigenem Thread, `WM_DEVICECHANGE`/`DBT_DEVICEARRIVAL`/`DBT_DEVTYP_VOLUME`, Netzlaufwerke (`DBTF_NET`) nicht. Andere Systeme: `NullVolumeWatcher`.
- `DriveArrival.Due(jobs, root, …)` in `Aitri.Resilienz`: je Job mit `RunOnDriveArrival` die lokalen Ziele, deren Pfad auf `root` liegt und deren Kennzeichen passt – Zeitreise: `_archivemanager\job.txt` mit der Job-Id; verschlüsselt: lokale Bindung vorhanden und `config` sowie `keys` am Ziel (die Kennung prüft der Lauf). Ohne Kennzeichen: kein Lauf (U19). Liegt das Kennzeichen des Ziels auf `root`, aber der gespeicherte Pfad auf einem anderen Buchstaben: Meldung, kein Lauf.
- Der Infobereich startet je gefundenem Ziel einen Lauf `RunReason.DriveArrived` mit `JobRunOptions(TargetId: …)`; `Busy` → `ArrivalRetry` nach U18; danach Meldung über `JobNotices`.
- Das Hauptfenster hört nicht zu. Der Job-Dialog sagt beim Einschalten, dass dafür der Infobereich laufen muss.

### 4.12 Fenster, Befehle, Menü (S8)

- `TargetJobWindow` mit Art: „Spiegeln (Daten verteilen)“ bzw. „Daten sichern (Resilienz)“ – eines je Art, öffnen oder aktivieren in `UiHost`. Liste, Verlauf, Knöpfe wie bei Spiegeln, dazu bei „sichern“: „_Vergleichen“, „_Notfallblatt …“, „_Wiederherstellen …“, „Kennwort _eingeben …“ (nur bei fehlendem Kennwort). Zeile eines verschlüsselten Ziels: Zahl der Stände und letzter Stand (aus `staende.txt`, ohne restic-Aufruf).
- `TargetJobDialog` mit Art: bei „sichern“ zusätzlich Ablageart je Ziel (nur beim Hinzufügen), „Beim Anstecken des Laufwerks _sichern“, „_Kennwort ändern …“, „Notfallblatt _neu erzeugen …“, Hinweis „Prüfsumme wirkt bei verschlüsselten Zielen nicht (restic vergleicht Inhalte ohnehin).“
- Befehle in der Kategorie „Resilienz“: `backup.open` „Daten sichern …“, `backup.new` „Daten sichern: neuer Job …“, `backup.restore` „Wiederherstellen …“, `resilienz.importLegacy` „Aus dem CSS ArchiveManager übernehmen …“ (nur Palette). Ohne Windows oder ohne Jobs: nicht verfügbar, mit Grund („Sichern gibt es bisher nur unter Windows.“). Ausnahme (0.8.1 vermerkt): `resilienz.importLegacy` hat mit Jobs nichts zu tun und ist auch ohne Jobs verfügbar; ohne Windows oder ohne beschreibbaren Einstellungsort lehnt der Befehl selbst mit Grund ab.
- Menü „Resilienz“: `check.audit`, `check.auditFolder`, Trennlinie, `backup.open`, `backup.new`, `backup.restore`. Der Platzhalter entfällt.

### 4.13 Kommandozeile (U13, U14, U21)

`ai.TRI.exe --cli job <Name|Id> [ziel=] [full=1] [dryrun=1] [lang=]` für Spiegel- und Sicherungs-Jobs. Rückgabewerte wie bisher, dazu:

| Wert | Bedeutung |
|---|---|
| 4 | rclone fehlt, oder restic fehlt und der Lauf hat ein verschlüsseltes Ziel |
| 19 | Ziel nicht bestätigt (Spiegel) bzw. Notfallblatt nicht bestätigt |
| 20 | Kennwort fehlt, ist nicht lesbar oder falsch |
| 21 | am Ziel liegt nicht die gebundene Sicherung |

Vorrang: 16 > 17 > 18 > 20 > 21 > 19 > 14 > 15 > 13 > 0. Unbekannter Name → 3, ohne Rückfall auf `jobs.json` (U13). `data=` → Warnzeile, sonst ohne Wirkung (U21).

### 4.14 U6 – Übernahme und Ablösung (S9, U13, U22)

- `resilienz.importLegacy`: Dateiwahl für `CSS ArchiveManager.ini`; eigene Abkürzungen (nicht ab Werk, mit Kurzform) kommen als Begriffe nach Einstellungen → Benennung, wenn die Langform dort noch fehlt; Ideenspeicher aus `%LOCALAPPDATA%\CSS ArchiveManager\Woerter` (falls vorhanden) nach `<Einstellungsort>\Pruefen\Woerter`, vorhandene Dateien bleiben. Meldung mit Anzahlen. Originale bleiben unverändert. Im Hintergrund.
- `legacy/` wird gelöscht (die Geschichte bleibt über die Tags `archivemanager-*`). Der Test, der die Anleitung unter `legacy/` liest, verliert diesen Teil.
- `BackupJobStore` verliert Laden, Speichern und Suchen in `jobs.json`; `OtherJobs`, `Normalize` und die Konfliktliste bleiben. `BackupCli` entfällt bis auf die Abbildung der Rückgabewerte (zieht nach `CommandLineCli`). Tests, die `jobs.json` schreiben, laufen über `JobStore`.
- Konzept 5.9 und 6 sowie Zusammenführungsplan U5/U6: „erledigt (0.8.0)“; Abschnitt 5 Vorschlag 1 des Plans bekommt die Korrektur „gilt nicht – Verschlüsselung nur für Sichern, mit restic“.
- Neue Prüfliste `docs/Pruefliste-Sichern.md`.

## 5. Prüfen

- Kern mit echtem restic gegen lokale Repositorys, Cloud-Weg über ein rclone-Konto vom lokalen Typ (wie v1.9.0). Kein Netz in Tests; fehlt `tools\restic.exe`, scheitern die betroffenen Tests mit klarer Meldung.
- Pflichtfälle: erster und zweiter Lauf, mehrere Quellen, Ausschlüsse gleich wie bei Zeitreise, Probelauf schreibt nichts, Abbruch und Fortsetzen, falsches und fehlendes Kennwort, fehlendes und vertauschtes Repository, unbestätigtes Notfallblatt (Fenster, Infobereich, Kommandozeile), Verbinden, Kennwortwechsel mit Scheitern in jedem Schritt, verworfener Dialog hinterlässt nichts, Kindprozesse enden mit.
- **Kein Klartext:** nach einem Lauf im Zielordner weder Job-Name noch Quellpfade noch Dateinamen; in Job-Datei, Protokollen und Befehlszeilen kein Kennwort.
- **Notfallblatt hält:** die Befehle des Blatts werden wörtlich ausgeführt (lokales Ziel) und die zurückgeholten Dateien mit der Quelle verglichen.
- Oberfläche: kopflose Tests für jedes neue und jedes geänderte Fenster.
- Echte Cloud-Konten, echtes Anstecken und echtes Drucken prüft der Autor nach `docs/Pruefliste-Sichern.md`.

## 6. Dokumentation

README: Abschnitt „Version 0.8.0 – Sichern“ und Statuszeile; Hinweise zu `versionen` (wachsen ohne Ausdünnen), Notfallblatt, Wiederherstellen, Anstecken, `--cli job` 20/21. `THIRD-PARTY-NOTICES.md` (restic). Prüfliste. Konzept und Zusammenführungsplan (4.14).

## 7. Dem Umsetzer überlassen

Aufteilung in Dateien (partials), Gestaltung im Rahmen der vorhandenen Fenster, Wortlaut der Texte außer den hier festgelegten, restic-Schalter im Einzelnen, Form der Fortschrittsanzeige beim Wiederherstellen, Reihenfolge der Spalten.
