# Prüfliste Stand 5 (Version 0.5.0) – Test von Hand

Für den Autor vor der Freigabe. Was die automatischen Tests nicht sehen können: ein echtes Claude Desktop und Claude Code, echte
Shell-Erweiterungen im Explorer-Kontextmenü, das Eigenschaftenfenster von Windows, Windows Terminal, große zips aus anderen Programmen,
ein Netzlaufwerk, das hängt, und die eigenen Belegdaten. Jeden Punkt abhaken; Abweichungen mit Datum notieren. Die Prüflisten von Stand 1
bis 4.1 ([Pruefliste-Stand-1.md](Pruefliste-Stand-1.md), [Pruefliste-Stand-2.md](Pruefliste-Stand-2.md),
[Pruefliste-Stand-2-1.md](Pruefliste-Stand-2-1.md), [Pruefliste-Stand-3.md](Pruefliste-Stand-3.md),
[Pruefliste-Stand-3-1.md](Pruefliste-Stand-3-1.md), [Pruefliste-Stand-4.md](Pruefliste-Stand-4.md),
[Pruefliste-Stand-4-1.md](Pruefliste-Stand-4-1.md)) und die Prüfliste „Prüfen“ ([Pruefliste-Pruefen.md](Pruefliste-Pruefen.md), mit
0.5.0 erstmals auch die Abschnitte E und F) gelten weiter; hier steht nur, was Stand 5 dazubringt, und wie es mit den Versionen
0.4.1–0.4.3 zusammenspielt. Ob aus 0.5.0 die Version 1.0.0 wird, entscheidet dieser Test.

**Vorbereitung:**

- `build.cmd release` (oder das Release-Zip) und den Ordner `ai.TRI` an einen **lokalen** Ort kopieren; den Einstellungsordner vorher
  sichern (oder mit einer Kopie arbeiten). Belegdaten aus dem Belegeingang sollten vorhanden sein (mindestens zwei Mandanten).
- **Kopie-Ordner:** für alles, was ändert (Pläne, Entpacken, Packen), einen **Kopie**-Ordner eines Teilbaums des Archivs an einem lokalen
  Ort anlegen – nie im echten Archiv.
- Claude Desktop (aktuelle Fassung) und Claude Code installiert; zum Vergleichen 7-Zip und ein `sha256sum` (z. B. aus Git für Windows).
  Für Abschnitt F: Windows Terminal installiert und – für den zweiten Durchgang – ausgeschaltet bzw. deinstalliert.
- Testarchive: ein zip mit **100.000 Einträgen** und eines **über 4 GB** (z. B. mit 7-Zip aus großen Dateien gepackt), ein
  **verschlüsseltes** zip (7-Zip, ZipCrypto und AES-256), ein zip, das **macOS** gepackt hat (mit `__MACOSX`), ein **präpariertes** zip mit
  einem Eintrag `..\..\boese.txt` (z. B. mit einem kleinen Python-Skript über `zipfile.writestr`).
- Ein Netzlaufwerk (NAS oder Freigabe eines anderen Rechners), das sich während des Tests trennen lässt (Kabel/WLAN oder Freigabe beenden).
- Zum Nachsehen: Task-Manager, Explorer, PowerShell (`Get-FileHash`).

## A. Paket, Start und Selbsttests

- [ ] Titel „ai.TRI DATAmanager 0.5.0“; das Infofenster bietet „Nach Updates suchen“ – es öffnet die Seite der Veröffentlichungen im
      Browser, ai.TRI selbst lädt nichts. `THIRD-PARTY-NOTICES.md` nennt `Aitri.Mcp.dll` als eigene Datei; keine neue Fremdbibliothek.
- [ ] Aus dem Zip (an einem lokalen Ort entpackt): `ai.TRI.exe --selftest start out=start.txt` – `ok`, Exit 0; Startzeit wie in Stand 4
      (Wert notieren: ____ ms). Mit eingeschaltetem MCP-Server und einer eigenen Übersicht ebenso schnell.
- [ ] `ai.TRI.exe --selftest perf dir=<leerer lokaler Ordner> out=perf.txt` – alle Zeilen `ok`, darunter `mcpList` (< 500 ms).
- [ ] `ai.TRI.exe --selftest search dir=<leerer lokaler Ordner> out=search.txt` – sechs Zeilen `ok`.
- [ ] `ai.TRI.exe --selftest zip dir=<leerer lokaler Ordner> out=zip.txt` – `zipFirst`, `zipSort`, `zipFilter` alle `ok`, Exit 0;
      danach ist der Ordner leer bzw. weg.
- [ ] `ai.TRI.exe --selftest overview out=overview.txt` – `overviewList`, `overviewGrouped`, `overviewCrosstab` alle `ok`, Exit 0;
      im Einstellungsordner ist nichts Neues entstanden.
- [ ] Mit den Einstellungen von 0.4.3 starten (darunter eine `keys.json` mit der Vorlage „Windows Explorer“ und einer eigenen Taste,
      z. B. auf „Eigenschaften“ oder „In Terminal öffnen“): alles wie vorher, die eigene Taste gilt weiter; in den Einstellungen die neue
      Gruppe „KI-Programme (MCP)“, der Server ist **aus**, keine Freigabe.
- [ ] Befehlspalette: „zip“, „packen“, „entpacken“, „größe“, „prüfsumme“, „terminal“, „eigenschaften“, „weitere optionen“, „mcp“,
      „updates“ finden die neuen Befehle; jeder zeigt seine Taste (Als Archiv öffnen Strg+Bild↓, Packen Alt+F5, Entpacken Alt+F9, Markieren
      und Ordnergröße Leertaste, Alle Ordnergrößen Alt+Umschalt+Eingabe, Eigenschaften Alt+Eingabe, In Terminal öffnen Strg+Umschalt+T, Weitere
      Optionen (Windows) Strg+Umschalt+F10). Vorlage „Mac-tauglich“ kurz einschalten: Cmd+Alt+↓, Cmd+Alt+P, Cmd+Alt+X, Cmd+Alt+S, Cmd+I,
      Cmd+Alt+T stehen dort, „Weitere Optionen (Windows)“ nicht; zurückschalten.
- [ ] **Vorlage „Windows Explorer“** einschalten: Strg+Bild↓ öffnet ein zip als Archiv, die **Leertaste** markiert und berechnet auf einem
      Ordner seine Größe (bis 0.4.3 war sie dort frei), Einfg und Strg+Leertaste markieren ohne Größe; Alt+F5, Alt+F9, Alt+Umschalt+Eingabe,
      Alt+Eingabe, Strg+Umschalt+T und Strg+Umschalt+F10 wie im Commander; F3, Strg+F und Strg+E gehen ins Suchfeld, Strg+X/C/V wie im
      Explorer. Im Tastenfenster meldet die Vorlage keinen Konflikt; zurückschalten.
- [ ] **Menüs:** Rechtsklick auf eine Datei zeigt die Explorer-artigen Einträge (Öffnen mit …, Ausschneiden, Kopieren, In anderes Panel
      kopieren/verschieben, Als Pfad kopieren, Prüfen (Archivtauglichkeit) …), dazu die Einträge von Stand 5 (Prüfsummen erstellen und
      prüfen, Eigenschaften) und **„Weitere Optionen (Windows)“ als letzten Eintrag**; das Menü erscheint am Mauszeiger. Rechtsklick auf
      die freie Fläche: Ansicht, Sortieren nach (auch Aufsteigend/Absteigend), Einfügen, Neu, „Ordner prüfen (Archivtauglichkeit) …“,
      „In Terminal öffnen“, „Eigenschaften“ (des Ordners) – kein Eintrag doppelt, „Weitere Optionen (Windows)“ wieder zuletzt.

## B. Claude Desktop eintragen und nutzen

- [ ] Einstellungen → „KI-Programme (MCP) verwalten …“ → „MCP-Server erlauben“: beim ersten Mal kommt der Satz, dass das Gelesene an den
      Anbieter des KI-Programms geht und ai.TRI selbst nichts sendet. Ganz per Tastatur bedienbar (Tab, Alt+Buchstabe, Esc).
- [ ] Das Archiv **nur lesen** freigeben, den Kopie-Ordner mit **„lesen und Pläne vorschlagen“**. „Belegdaten freigeben“ einschalten und
      **einen** Mandanten anhaken.
- [ ] „In Claude Desktop eintragen“: die Rückfrage nennt die Datei; danach liegt daneben eine Sicherungskopie
      (`claude_desktop_config.json.ai.TRI-….bak`), andere Einträge und Einstellungen in der Datei sind unverändert. Claude Desktop neu
      starten: unter den Werkzeugen steht „ai.TRI“, im Task-Manager läuft ein `ai.TRI.exe --mcp` und ai.TRI im Infobereich (falls es vorher
      nicht lief, hat die Brücke es gestartet – ohne Hauptfenster).
- [ ] **Fragen an Belegdaten:** „Was habe ich 2025 für Handwerker bezahlt?“ – Claude benutzt `list_documents` bzw. `get_overview`; die
      Zahlen stimmen mit dem Übersichtsfenster (Mandant gefiltert) überein. Belege des **nicht** angehakten Mandanten kommen nicht vor.
- [ ] „Welche Rechnungen liegen im Ordner …?“, „Suche im Archiv nach …“, „Fasse die Datei … zusammen“: Antworten nennen Pfade nur relativ
      zur Freigabe (`Archiv/…`), nie `C:\…` oder einen Benutzernamen.
- [ ] **Plan zum Aufräumen des Kopie-Ordners:** Claude bitten, ihn zu ordnen (Ordner anlegen, verschieben, umbenennen, Doppelte in den
      Papierkorb). Am Infobereich erscheint die Meldung „Claude Desktop schlägt einen Plan vor (n Aktionen)“; Klick öffnet das Planfenster:
      Kopf mit Herkunft, Zeit und Zahl, je Aktion Häkchen, Art, Quelle → Ziel (lange Pfade im Tooltip). Eine Aktion mit der **Leertaste
      abwählen**; eine Eingabe gleich nach dem Erscheinen zählt nicht; dann **Eingabe** bzw. „Ausführen (n)“.
- [ ] Fortschritt und Ergebnis stehen je Zeile; die abgewählte Aktion ist unverändert („abgewählt“). Claude meldet auf Nachfrage
      (`get_plan`) dasselbe. Ein Ziel, das es schon gab, ist **übersprungen** (nichts überschrieben), nichts ist endgültig gelöscht.
- [ ] **Strg+Z im Hauptfenster** nimmt den ganzen Plan in einem Schritt zurück (der Rückgängig-Verlauf zeigt ihn mit Herkunft); der
      Kopie-Ordner sieht aus wie vorher.
- [ ] Einen zweiten Plan **ablehnen**: nichts ändert sich, Claude erfährt „abgelehnt“. Einen dritten mit Esc schließen: er wartet weiter
      (Menü des Infobereichs → „Pläne von KI-Programmen prüfen“ zeigt ihn).
- [ ] **Eigene Übersicht anlegen und ändern lassen:** „Lege eine Übersicht ‚Handwerker je Objekt‘ an (Reparaturen, gruppiert nach Objekt
      und Absender, Summe)“: das Planfenster zeigt die Vorschau der Tabelle; nach dem Ausführen steht sie im Übersichtsfenster unter „Eigene
      Übersichten“. Dann „Füge eine Spalte Anzahl hinzu“: das Planfenster zeigt „Was sich ändert“ (vorher/nachher). Strg+Z im
      Übersichtsfenster nimmt die Änderung zurück.
- [ ] Während das Formular dieser Übersicht offen ist, lässt man Claude sie ändern und bestätigt den Plan: Speichern im Formular meldet
      „inzwischen geändert“ und bietet „Neu laden“ – nichts wird still überschrieben.

## C. Claude Code, Server aus, Freigaben und Mandanten

- [ ] „Befehlszeile kopieren“ und in einer Konsole ausführen (`claude mcp add ai-tri -- "<Pfad>\ai.TRI.exe" --mcp`); in Claude Code
      `/mcp` zeigt ai-tri verbunden; eine Frage zum Archiv wird beantwortet. Claude Desktop und Claude Code **gleichzeitig** benutzen: beide
      antworten, der Verlauf führt beide mit ihrem Namen.
- [ ] **Server aus:** „MCP-Server erlauben“ ausschalten, ai.TRI im Infobereich beenden, Claude Desktop neu starten: ai.TRI meldet sich mit
      „In ai.TRI ist der MCP-Server ausgeschaltet – Einstellungen → KI-Programme.“ und listet keine Werkzeuge; der Infobereich wird
      **nicht** gestartet. Wieder einschalten.
- [ ] **Freigabe nur lesen:** Claude einen Plan im (nur lesend freigegebenen) Archiv vorschlagen lassen: abgelehnt mit Grund, es entsteht
      kein Plan.
- [ ] Nach einem Ordner **außerhalb** der Freigaben fragen (auch mit `..`, einem Kurznamen wie `ARCHIV~1`, über eine Junction oder ein
      verbundenes Laufwerk): „nicht gefunden“ – kein Unterschied zu einem Ordner, den es nicht gibt.
- [ ] **Mandant nicht freigegeben:** nach Belegen des anderen Mandanten fragen – er ist unsichtbar (auch in `list_shares` und den
      Übersichten). „Belegdaten freigeben“ aus: die Beleg-Werkzeuge verschwinden aus der Liste (Claude Desktop zeigt sie nach dem nächsten
      Abruf nicht mehr).
- [ ] **Verlauf ansehen, exportieren, leeren:** „Verlauf öffnen“ zeigt jede Anfrage mit Zeit, Programm, Werkzeug, Pfaden, Dauer und
      Ergebnis, bei Plänen Nummer und Entscheidung – **keine Inhalte** (kein gelesener Text, keine Beträge). Filter nach Programm, Werkzeug,
      Zeitraum; „Als CSV exportieren …“ öffnet sich in Excel richtig. „Verlauf leeren“ fragt nach und leert.
- [ ] **ai.TRI beenden bei offenem Plan:** einen Plan vorschlagen lassen, nicht entscheiden, ai.TRI im Infobereich beenden. Claude fragt
      nach (`get_plan`): „abgelaufen“; nach dem nächsten Start des Infobereichs wartet er nicht mehr.
- [ ] **Portablen Ordner verschieben:** den Ordner `ai.TRI` an einen anderen Ort verschieben und ai.TRI starten: einmal die Frage, den
      Eintrag in Claude Desktop zu korrigieren; „Ja“ schreibt ihn neu (mit Sicherungskopie), Claude Desktop findet ai.TRI nach einem Neustart
      wieder. Bei „Nein“ wird für diese exe nicht wieder gefragt.
- [ ] Eine `claude_desktop_config.json` mit Kommentar oder Komma am Ende: „Eintragen“ schreibt nichts und zeigt den Text zum Einfügen.

## D. zip-Archive

- [ ] Eingabe auf einem zip: Inhalt wie ein Ordner, Pfadleiste `…\Archiv.zip\…`, Rücktaste an der Wurzel verlässt es. F3 auf einer Datei
      zeigt sie im Betrachter; nach dem Schließen ist die Kopie im Temp-Ordner weg, nach dem Beenden der ganze Temp-Ordner von ai.TRI.
- [ ] Eine `.docx` mit Eingabe: öffnet Word; mit **Strg+Bild↓**: ihr Inhalt als Archiv.
- [ ] **Großes zip (100.000 Einträge):** die ersten Einträge sind sofort da, Sortieren und Filtern fühlen sich sofort an; flache Ansicht
      (Strg+B) zeigt alle Einträge.
- [ ] **zip über 4 GB** (zip64): öffnet, Einträge und Größen stimmen (mit 7-Zip vergleichen); ein Eintrag lässt sich entpacken.
- [ ] **Verschlüsseltes zip** (ZipCrypto und AES): Einträge mit Schloss; F3 und Entpacken melden „verschlüsselt – mit einem anderen
      Programm entpacken“, nichts Halbes entsteht.
- [ ] **zip aus macOS** (`__MACOSX`, Umlaute in Namen): Namen richtig, `__MACOSX` erscheint als gewöhnlicher Ordner; Entpacken gelingt.
- [ ] **Präpariertes zip mit `..`:** Entpacken schreibt den bösen Eintrag **nicht** (das Ergebnis nennt ihn mit Grund), außerhalb des Ziels
      liegt nichts.
- [ ] Im zip: F2, F6, F7, F8 und Kopieren **in** das zip sind nicht verfügbar und nennen den Grund („zip-Archive lassen sich nicht ändern –
      neu packen (Alt+F5).“).
- [ ] **Zwischenablage im zip:** Strg+X und Strg+V nennen denselben Grund; Strg+C nennt „Aus einem zip wird durch Entpacken kopiert
      (Alt+F9).“. Eine im Explorer kopierte Datei lässt sich im zip nicht einfügen, im Ordner daneben schon.
- [ ] **Suchfeld im zip** (Strg+F): sucht nur nach Namen (mit „Inhalt“ kommt der Hinweis „Im zip wird nur nach Namen gesucht.“), das
      Ergebnis erscheint in einem neuen Tab, das zip bleibt in seinem; eine zweite Suche aus dem Ergebnis ersetzt es im selben Tab.
- [ ] Im zip sind „Öffnen mit …“, „In neuem Tab öffnen“, „Eigenschaften“ der freien Fläche (Eigenschaften des Ordners), „Prüfen
      (Archivtauglichkeit) …“ und „Ordner prüfen …“ blass; der Tooltip nennt einen Grund, der vom zip spricht (nicht vom Suchergebnis).
- [ ] **Favoritenreiter mit zip:** einen Favoritenreiter (Doppelklick auf den Reiter) per Eingabe in ein zip und dort in einen Ordner
      wechseln, ai.TRI beenden und neu starten: der Favoritenreiter öffnet den Ordner, in dem das zip liegt (kein Fehler, kein „Ordner“
      mit dem Namen des zip). Ebenso, wenn der Reiter vor dem Beenden geschlossen wurde.
- [ ] **Packen** (Alt+F5) zweier Ordner ins andere Panel, Komprimierung „Schnell“; Esc während des Packens eines großen Ordners lässt kein
      halbes zip zurück; noch einmal packen auf denselben Namen: Konfliktdialog. Strg+Z legt das neue zip in den Papierkorb. Das zip öffnet
      sich in 7-Zip und im Explorer, Umlaute stimmen.
- [ ] **Entpacken** (Alt+F9) eines zips mit mehreren Einträgen oben: Vorgabe „in Unterordner“; Alt+D „direkt hinein“; gleiche Namen
      laufen in den Konfliktdialog. Strg+Z nimmt das Entpacken zurück. Aus dem geöffneten zip zwei markierte Einträge mit F5 ins andere Panel.

## E. Ordnergrößen und Prüfsummen

- [ ] Leertaste auf einem großen Ordner: markiert, rückt weiter, die Größe erscheint nach „…“; Alt+Umschalt+Eingabe für alle Ordner;
      Sortieren nach Größe (Strg+F6) berücksichtigt sie. Esc bricht ab; Strg+R lädt neu (Größen weg).
- [ ] **Netzlaufwerk:** Ordnergrößen auf dem NAS; mittendrin das Laufwerk trennen – ai.TRI bleibt bedienbar, Esc bricht ab. Ein Ordner
      mit gesperrtem Unterordner zeigt „mind. …“ mit Grund im Tooltip.
- [ ] **Prüfsummen erstellen** (SHA-256, gemeinsame Datei) für einen Ordner mit Unterordnern; mit `sha256sum -c <Datei>` (im selben Ordner)
      **und** mit 7-Zip („CRC SHA → Prüfsummendatei prüfen“) gegenprüfen: alles OK. Ebenso MD5 und „je Datei eine Datei“.
- [ ] Eine Prüfsummendatei, die 7-Zip bzw. `sha256sum` erzeugt hat (auch mit `*` vor den Namen), in ai.TRI prüfen: Eingabe → „Prüfen“;
      eine Datei vorher ändern, eine löschen: „Abweichend“ und „Fehlt“ stehen oben, die Zähler stimmen; Strg+S speichert das Ergebnis als
      Text.

## F. Terminal, Eigenschaften, Windows-Kontextmenü (echter Windows-Rechner, Vorlage „Commander“)

- [ ] **In Terminal öffnen** (Strg+Umschalt+T): Windows Terminal im Ordner des Panels; ohne Windows Terminal PowerShell im Ordner. In einer
      flachen Liste: der Ordner der Cursorzeile; im zip: der Ordner, in dem das zip liegt.
- [ ] **Eigenschaften** (Alt+Eingabe) auf einer Datei, einem Ordner und **mehreren** markierten Dateien: das Eigenschaftenfenster von
      Windows bzw. das gemeinsame Fenster öffnet sich, ist mit Tab bedienbar und bleibt offen, während ai.TRI bedienbar bleibt. Im zip:
      die eigene Anzeige von ai.TRI (gepackt/entpackt, Datum, verschlüsselt, Pfad im zip).
- [ ] Rechtsklick auf eine Datei → „Weitere Optionen (Windows)“; getrennt davon Umschalt+Rechtsklick auf eine Datei. Das Explorer-Menü
      erscheint **am Mauszeiger**, mit typischen Erweiterungen, die funktionieren: das Untermenü von 7-Zip (z. B. „Zu Archiv hinzufügen …“),
      ein Editor-Eintrag (z. B. „Mit Editor bearbeiten“ bzw. Notepad++), „Senden an“ (das Untermenü ist gefüllt). Esc oder ein Klick
      woanders in ai.TRI schließt das Menü, das Hauptfenster ist danach wieder aktiv.
- [ ] Strg+Umschalt+F10 auf der Cursorzeile: das Menü erscheint unter dem Namen der Cursorzeile – auch auf einem zweiten Bildschirm mit
      anderer Skalierung.
- [ ] Mehrere markierte Dateien in einem Ordner: das Menü zeigt die Befehle für mehrere. Flache Ansicht mit Markierungen aus zwei Ordnern:
      nur die Cursorzeile, mit Hinweis.
- [ ] Menü der freien Fläche, Umschalt+Rechtsklick auf die freie Fläche und Strg+Umschalt+F10 auf „..“: das Menü **des Ordners selbst**
      („Neu“, „Einfügen“, „Im Terminal öffnen“ …) – nie „Löschen“ oder „Ausschneiden“ für den Ordner. Über „Neu“ eine Textdatei anlegen und
      eine kopierte Datei mit „Einfügen“ einfügen.
- [ ] Umschalt+Rechtsklick auf eine Datei zeigt die **erweiterten Einträge** (z. B. „Als Pfad kopieren“); der eigene Menüeintrag und
      Strg+Umschalt+F10 zeigen sie nicht.
- [ ] Das Menü durch einen Klick in ein **anderes Programm** schließen: dieses Programm bleibt vorn (ai.TRI holt sich den Fokus nicht
      zurück); mit Esc schließen: ai.TRI ist wieder aktiv.
- [ ] Nach „Kopieren“ bzw. „Ausschneiden“ aus dem Windows-Menü funktioniert Einfügen im Explorer auch einige Sekunden später noch.
- [ ] **Netzlaufwerk:** Menü und Eigenschaften auf einem verbundenen Laufwerk bzw. UNC-Pfad wiederholen, auch mit nicht erreichbarem
      Server (Freigabe trennen). Nach höchstens 5 Sekunden kommt „Das Windows-Menü antwortet nicht …“ bzw. „Das Eigenschaftenfenster
      antwortet nicht …“, und die Oberfläche bleibt die ganze Zeit bedienbar. Kommt die Freigabe zurück, erscheint kein verspätetes Menü.
- [ ] Im zip-Tab ist „Weitere Optionen (Windows)“ blass mit dem Tooltip „Im zip gibt es das Windows-Menü nicht.“; Umschalt+Rechtsklick
      nennt diesen Grund.
- [ ] **Netzlaufwerk und Zwischenablage/Prüfen:** auf dem verbundenen Laufwerk Einträge markieren, die Freigabe trennen, dann Strg+C bzw.
      „Prüfen (Archivtauglichkeit) …“: ai.TRI bleibt bedienbar; nach höchstens 10 Sekunden kommt „Die Einträge antworten nicht – nichts
      in die Zwischenablage gelegt.“ bzw. im Prüffenster „Die Auswahl antwortet nicht – nichts geprüft. …“.

## G. Eigene Übersichten

- [ ] Übersichtsfenster → „Rechnungen je Jahr nach Absender“ → Strg+D (Kopieren): das Formular mit „Kopie von …“; speichern. Die Kopie
      zeigt für Belege in Euro mit Datum **dieselben Zahlen** wie das Original (Zeile für Zeile vergleichen, auch die Summe); was das
      Original weglässt (andere Währung, ohne Datum), steht in der Kopie getrennt bzw. unter „(ohne Angabe)“ mit Hinweis.
- [ ] Strg+N: eine neue Übersicht ganz per Tastatur (Alt+Buchstabe zu jedem Baustein, Filter hinzufügen, Darstellung „Kreuztabelle“,
      Kennzahl Summe); die Vorschau rechnet beim Ändern mit; Strg+S speichert. F2 umbenennen, Entf löschen (Papierkorb), Strg+Z holt sie
      zurück.
- [ ] Die JSON-Datei im Ordner `Übersichten` mit einem Editor ansehen: lesbar, keine Pfade. Ein Feld darin von Hand in einen unbekannten
      Namen ändern: die Übersicht zeigt oben den Hinweis und „Bearbeiten“; eine kaputte Datei steht als „… (nicht lesbar)“ und lässt sich
      löschen.
- [ ] Mit eigenen Belegdaten in zwei Währungen: nie eine Summe über beide; Hinweis unter der Tabelle.

## H. Bildschirmfotos und Sprachen

- [ ] `tools\shots.ps1`: die Bilder `zip-tab`, `pack-dialog`, `unpack-dialog`, `checksum-result`, `overview-custom`, `overview-editor`,
      `plan-window`, `mcp-settings`, `mcp-history` (hell/dunkel, deutsch/englisch) ansehen: nichts abgeschnitten, was gelesen werden muss,
      keine deutschen Reste im Englischen, nur neutrale Beispieldaten.
- [ ] Oberfläche auf Englisch: Pack- und Entpackdialog, Prüfsummen, Übersichtsfenster und Formular, Planfenster, „KI-Programme (MCP)“,
      Verlauf und die Meldung am Infobereich vollständig übersetzt; die Zugriffstasten jedes Dialogs sind eindeutig. Die Rückfrage auf einer
      Prüfsummendatei heißt „Verify checksums“ (Alt+V) bzw. „Open“ (Alt+O), wie im Hinweis darunter; im MCP-Verlauf steht „running“ klein
      wie die übrigen Zustände.

## Menüleiste (Version 0.5.3, echter Windows-Rechner)

- [ ] Unter der Titelleiste steht eine **Menüleiste** (keine Knöpfe mehr), so niedrig wie in einer klassischen Windows-Menüleiste:
      Dateien, Belege, Wissen, Ziele & Aufgaben, Daten verteilen, Resilienz, Ansicht, Hilfe. Die Einträge der sechs Bereiche sind dieselben
      wie in 0.5.2; „Spiegeln“ und „Daten sichern“ sind ausgegraut (kommt noch) und tun nichts. Rechts neben jedem Eintrag steht seine
      Taste in der Sprache des Programms („Strg+P“, nicht „Ctrl+P“).
- [ ] **Alt** drücken und loslassen: die Leiste hat den Fokus (erster Menütitel hervorgehoben), die Zugriffstasten sind unterstrichen;
      ↓ öffnet „Dateien“, Pfeiltasten wandern, Eingabe führt aus, Esc Esc gibt den Fokus der Dateiliste zurück. Dasselbe mit **F10**.
      Alt+← (Zurück), Alt+1 (Favorit), Alt+Druck und ein Klick mit gehaltenem Alt öffnen danach kein Menü; AltGr allein, AltGr+Q (@)
      und Umschalt+Alt im Suchfeld auch nicht (das Zeichen kommt an, der Fokus bleibt). F10 bei offener Leiste schließt sie. Aus dem
      Suchfeld oder der Befehlszeile geöffnet (Alt, F10, Strg+2), gibt Esc den Fokus dorthin zurück.
- [ ] **Alt+T, B, W, Z, L, R, A, H** öffnen die Menüs direkt; Vorlage „Windows Explorer“: Alt+D geht weiter in die Adressleiste, Alt+V,
      Alt+E, Alt+N, Alt+P wie bisher. Oberfläche Englisch: Alt+F, O, K, G, I, R, W, H.
- [ ] **Strg+1 … Strg+6** öffnen die Menüs der Bereiche (auch wenn schon eins offen ist); in einem Dialog nicht. Der Tooltip eines
      Menütitels nennt die Taste.
- [ ] Was gerade nicht geht, ist blass und nennt den Grund als Hinweis (z. B. „Ordner aufräumen (KI)“ ohne KI). In „Ansicht“ stehen
      Haken bei Versteckte Dateien, Flache Ansicht, Schnellansicht und ein Punkt bei der geltenden Sortierung.
- [ ] Ansicht und Hilfe: jeder Eintrag tut, was er in der Befehlspalette tut; „Letzten Fehler erklären (KI)“ ohne KI bzw. ohne
      fehlerhaften Auftrag meldet den Grund in der Meldungszeile. Nach einem Befehl, der einen Dialog öffnet, hat der Dialog den Fokus.
- [ ] Vorlage wechseln (Einstellungen → Tastenbelegung): die Tasten in den Menüs folgen sofort; Sprache wechseln: Menütitel und Einträge
      folgen sofort. `--selftest start` weiter unter 1 s.

## I. Offene Punkte (bewusst nicht in Stand 5)

- Ausbaustufe C: Belegdaten über ein KI-Programm ändern, Bestandsauswertung über ein KI-Programm (Ideensammlung C1).
- Passwort für verschlüsselte zips; ein bestehendes zip ändern; andere Archivformate (7z, rar, tar …).
- Eigene Übersichten aus weiteren Quellen (Aufgaben, Ablesungen, Fixkostenliste), Diagramme.
- Auf dem Mac: Terminal.app und das Informationen-Fenster statt der Windows-Funktionen.
