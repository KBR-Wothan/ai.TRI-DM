# Prüfliste Zwischenstand 3.1 (Version 0.3.1) – Test von Hand

Für den Autor vor der Freigabe. Was die automatischen Tests nicht sehen können: die echte Maus mit Zurück-/Vor-Taste und Mausrad,
die Akzentfarbe des Systems, echte Fenster mit Windows-Rahmen und echtes Ziehen der Fenstergröße. Jeden Punkt abhaken;
Abweichungen mit Datum notieren. Die Prüflisten von Stand 1 ([Pruefliste-Stand-1.md](Pruefliste-Stand-1.md)), Stand 2
([Pruefliste-Stand-2.md](Pruefliste-Stand-2.md)) und Stand 2.1 ([Pruefliste-Stand-2-1.md](Pruefliste-Stand-2-1.md)) gelten weiter;
hier steht nur, was Zwischenstand 3.1 dazubringt (Punkte B4 bis B10 der Ideensammlung, dazu B11 Schutz ungespeicherter Änderungen).

Mit **[nur von Hand]** sind Punkte gekennzeichnet, die kopflos nicht prüfbar sind (echte Maustasten, Systemfarben, echtes
Fenster). Alle anderen Punkte decken die automatischen Tests und die Bildschirmfotos (`tools\shots.ps1`) schon ab; die Prüfung von
Hand ist dort eine Gegenprobe.

**Vorbereitung:** `build.cmd release` (oder das Release-Zip) und den Ordner `ai.TRI` an einen lokalen Ort kopieren – nie vom
Netzlaufwerk starten. Testdateien in einem eigenen Ordner anlegen (mindestens zwölf Dateien, zwei Unterordner, darunter eine Datei
mit sehr langem Namen und eine mit Endung wie `Bericht.final.pdf`; dazu einen **leeren** Ordner und einen Ordner, der nur
versteckte Dateien enthält) und am Ende wieder löschen. Eine Maus mit Zurück-/Vor-Tasten (Daumentasten) und Mausrad bereithalten.

## B4. Maus: Zurück/Vor, ◀ ▶ ↑, × am Tab

- [ ] **[nur von Hand] Maustasten Zurück/Vor:** zwei, drei Ordner nacheinander öffnen (Eingabe auf Ordnern). Zurück-Taste der Maus
      geht zum vorigen Ordner, Vor-Taste wieder vor. Soll: wirkt auf das Panel **unter dem Zeiger**, nicht auf das, in dem der
      Cursor zuletzt war; das Panel unter dem Zeiger wird dabei aktiv.
- [ ] **[nur von Hand]** Ganz am Anfang des Verlaufs die Zurück-Taste drücken: Meldung „Kein Ordner im Verlauf.“, sonst passiert
      nichts.
- [ ] **[nur von Hand] Maustaste bei offenem Fenster:** Befehlspalette (Strg+P), Einstellungen (Strg+,) oder den Kopierdialog (F5)
      öffnen und die Zurück-Taste drücken: die Liste dahinter ändert sich **nicht**. Ebenso beim Bearbeiten der Adresszeile
      (Strg+L, Text steht im Feld): die Maustaste ändert nichts.
- [ ] **◀ ▶ ↑ links in der Pfadleiste:** je Panel drei Knöpfe. ◀ = Zurück, ▶ = Vor, ↑ = übergeordneter Ordner. Nicht mögliche
      Schritte sind abgeblendet (◀ im frischen Tab, ↑ an der Laufwerkswurzel). Klick wirkt auf das Panel des Knopfes und macht es aktiv.
- [ ] **Tooltips:** Zeiger auf ◀, ▶, ↑ ruhen lassen: „Zurück (Alt+←)“, „Vor (Alt+→)“, „Übergeordneter Ordner (Rücktaste)“ – mit
      der **geltenden** Taste. In der Tastenbelegung Alt+← ändern: der Tooltip zeigt die neue Taste; Taste entfernen: der Tooltip
      nennt nur den Namen. Danach wieder zurückstellen.
- [ ] Die Knöpfe nehmen keinen Fokus (Tab läuft daran vorbei). Strg+L (Adresszeile bearbeiten): die drei Knöpfe bleiben stehen.
- [ ] **× am Tab:** mit **zwei** oder mehr Tabs zeigt der aktive Tab ein ×, die anderen erst beim Überfahren; Klick auf × schließt
      diesen Tab (nicht den daneben). Mit **einem** Tab gibt es kein ×. Tooltip „Tab schließen (Strg+W)“.
- [ ] **Schneller Doppelklick auf ×** bei drei Tabs: es schließt sich höchstens ein Tab je Klick, und der letzte Tab bleibt immer
      stehen; das „+“, das nachrückt, legt dabei keinen neuen Tab an.
- [ ] **[nur von Hand] Mausrad-Klick (mittlere Taste) auf einen Tab** schließt ihn; auf dem letzten verbleibenden Tab geschieht
      nichts, auch **keine** Meldung.
- [ ] Mit nur einem Tab Strg+W drücken: der Tab bleibt, die Meldung „Es ist nur ein Tab offen.“ erscheint.
- [ ] **[nur von Hand] Maustaste im Textfeld:** Strg+K (Befehlszeile) drücken, etwas tippen, dann die Zurück-Taste der Maus über der Liste
      drücken: nichts navigiert, die Schreibmarke bleibt in der Befehlszeile. Ebenso in einem anderen Textfeld außerhalb eines Dialogs.
      Ist der Fokus wieder in der Liste (z. B. Tab), wirkt die Taste wieder.
- [ ] **Sprachwechsel und ×:** mit zwei Tabs in den Einstellungen Deutsch ↔ Englisch umschalten: Tooltip des × lautet sofort „Close tab …“
      bzw. „Tab schließen …“ (ohne Tab neu anzulegen); ein Screenreader/Inspect nennt denselben Namen.

- [ ] Hell, dunkel, Deutsch, Englisch: ◀ ▶ ↑ und × gut erkennbar; abgeblendete Knöpfe nur blasser, ohne graue Fläche dahinter. Tab-Titel
      werden nicht vom × überdeckt. Vgl. Bild `pathbar-tabs`.

## B5. Filterzeile

- [ ] In einem Ordner mit zwölf Dateien einen Filter tippen (z. B. „pro“): **über der Spaltenüberschrift** erscheint eine Zeile,
      links der Filter „pro“, rechts „2 von 11 sichtbar“ (Zahlen stimmen mit der Liste überein) und daneben das × am rechten Rand.
      Ohne Filter gibt es die Zeile nicht, die Liste springt nicht unnötig. Vgl. Bild `filter-line`.
- [ ] Sehr langen Filter tippen (oder Fenster schmal): nur der Filtertext wird mit „…“ gekürzt, „x von y sichtbar“ bleibt ganz zu
      lesen. Schriftgröße oder „Kompakte Zeilen“ bei sichtbarer Filterzeile ändern: die Zeile wird gleich mit der Liste höher/niedriger.
- [ ] Klick auf × hebt den Filter auf, die Liste ist wieder vollständig und der Fokus liegt in der Liste. Esc hebt ihn ebenso auf.
      Tooltip des ×: „Filter aufheben (Esc)“.
- [ ] Die **Statuszeile** unten zeigt keinen „Filter: …“-Text mehr, nur Markierungen, Größe und freien Platz.
- [ ] Filter in einem Panel setzen, ins andere wechseln: nur das Panel mit Filter zeigt die Zeile. Tabwechsel und Ordnerwechsel
      aktualisieren die Zeile (ein Ordner ohne Filter: keine Zeile).
- [ ] In einem Ordner mit sehr vielen Dateien (mehrere Tausend) einen Filter, der alles ausblendet: „0 von N sichtbar“, die
      Liste nennt den Grund (siehe B9). Zahlen mit Tausendertrennzeichen nach Sprache („10.000“ bzw. „10,000“).
- [ ] Hell, dunkel, Deutsch, Englisch: die Zeile ist abgesetzt (gelblich im hellen, bräunlich im dunklen Thema) und gut lesbar.

## B6. Markierung

- [ ] **Vorgabe:** drei Dateien markieren (Einfg). Die Zeilen tragen vorn ein **gezeichnetes Häkchen**, einen leicht getönten
      Hintergrund in der **Akzentfarbe**, halbfette Schrift – nicht mehr rot. Name und Symbol rutschen beim Markieren nicht
      seitlich (die Häkchen-Spalte ist immer reserviert). Vgl. Bild `mark-accent`.
- [ ] **Cursorzeile auf einer markierten Zeile:** Cursor (Pfeil) auf eine markierte Zeile stellen: Cursor und Markierung bleiben
      unterscheidbar (Cursorrahmen und kräftigere Tönung), das Häkchen bleibt sichtbar. Im hellen **und** im dunklen Thema.
- [ ] Cursor auf unmarkierter Zeile zwischen markierten Zeilen ist klar erkennbar (drei Dateien untereinander, die mittlere nicht
      markieren und den Cursor daraufstellen): die Cursorfarbe hebt sich deutlich von der blassen Tönung der Nachbarn ab, hell und
      dunkel.
- [ ] **Inaktives Panel:** Markierungen im nicht aktiven Panel bleiben zu erkennen.
- [ ] **Einstellungen → Aussehen → „Markierung“** (Alt+M, im Englischen Alt+G): „Akzentfarbe mit Häkchen“ (Vorgabe) und „Rot mit
      Häkchen“. Umstellen wirkt sofort in beiden Panels, bleibt nach Neustart erhalten. Rot: rote Schrift und rotes Häkchen auf
      hellrotem Grund wie früher, Häkchen auch hier. Vgl. Bild `mark-red`.
- [ ] **[nur von Hand] Akzentfarbe des Systems:** in den Windows-Einstellungen (Personalisierung → Farben) eine andere Akzentfarbe
      wählen (z. B. Grün, Orange, ein sehr helles Gelb), Programm neu starten: Markierung folgt der Farbe, das Häkchen ist auf dem
      getönten Grund gut zu erkennen (im hellen und im dunklen Thema). Bei zu schwachem Kontrast vermerken, Farbe notieren.
      Danach die Akzentfarbe zurückstellen.
- [ ] **[nur von Hand] Hoher Kontrast** (Windows-Designs für hohen Kontrast): Markierung bleibt erkennbar; Auffälligkeiten
      vermerken.
- [ ] Der Betrachter und die übrigen Fenster zeigen Markierungen unverändert (nicht vom Markierungsstil betroffen).

## B7. Knöpfe

- [ ] **Hauptknopf in Akzentfarbe, Gefahr in Rot:** in den Dialogen ist der Standardknopf (Eingabe) in der Akzentfarbe gefüllt:
      Kopieren (F5) bzw. Verschieben (F6), Neuer Ordner, Konflikt („Überspringen“ bzw. der vorbelegte Knopf), Spalten,
      Einstellungen („Schließen“), Favoriten, Mehrfach-Umbenennen, Rückgängig-Rückfrage, Löschen in den Papierkorb. Abbrechen und
      Nein sind nie farbig.
- [ ] **Gefahr rot:** Umschalt+F8 auf einer Datei (endgültig löschen): „Endgültig löschen“ ist **rot** und
      weiß beschriftet, der Standardknopf bleibt „Abbrechen“. Auf einem Netzlaufwerk ohne Papierkorb: „Ja, endgültig löschen“
      rot. Im Konfliktdialog ist „Überschreiben“ rot. Überfahren und Drücken färben dunkler; Hell und Dunkel gut lesbar. Vgl. Bild
      `delete-danger`.
- [ ] **Kopierdialog:** die Knöpfe heißen „Kopieren“ (bzw. „Verschieben“) und „Sofort starten“; darunter eine Erklärzeile
      („Kopieren reiht den Auftrag in die Warteschlange ein; Sofort starten läuft gleich und parallel zu anderen.“) und die Tastenzeile.
      Eingabe = Warteschlange, Alt+S = sofort starten; beides stimmt mit der Erklärung. Vgl. Bild `copy-dialog`.
- [ ] **Zugriffstasten:** in den Dialogen ist je Knopf ein Buchstabe unterstrichen (Alt gedrückt halten): z. B. im Konfliktdialog
      „Umbenennen“ (Alt+U) und „Überschreiben“ (Alt+B), im Kopierdialog Alt+K/Alt+V und Alt+S. Kein Buchstabe doppelt im selben
      Dialog; „Abbrechen“ hat keinen. Im Englischen entsprechend (z. B. Alt+R „Rename“, Alt+O „Overwrite“).
- [ ] Auch „Schließen“ hat überall eine Zugriffstaste: Einstellungen Alt+C („S_chließen“, Alt+S ist dort „Sprache“), Tastenbelegung,
      Spalten und Info Alt+S; englisch „Close“ überall Alt+C. KI-Anbieter: „Übernehmen“ Alt+Ü (englisch „Apply“ Alt+A); in den
      Einstellungen „Anbieter entfernen“ Alt+E (englisch „Remove provider“ Alt+R).
- [ ] Mehrfach-Umbenennen: „Umbenennen“, „Laden“, „Speichern“, „Löschen“ und die KI-Knöpfe sind per Alt-Taste erreichbar; keine
      Taste löst den falschen Knopf aus.

## B8. Einstellungen als Zentrale

- [ ] **Einstellungen (Strg+,):** ganz oben die Gruppe **„Anpassen“** (englisch „Customize“) mit drei Knöpfen „Tastenbelegung …“,
      „Spalten …“, „Favoriten …“. Jeder öffnet den jeweiligen Dialog (Tastenbelegung, Spalten, Favoriten); mit Esc zurück ins
      Hauptfenster. Zugriffstasten Alt+U, Alt+A, Alt+O (Englisch Alt+B, Alt+U, Alt+O). Vgl. Bild `settings-hub`.
- [ ] Das Suchfeld oben in den Einstellungen findet die drei Knöpfe („tasten“, „spalten“, „favoriten“, alle drei mit „anpassen“);
      Tab-Reihenfolge: Suchfeld, die drei Knöpfe, dann Thema usw. Das Infofenster heißt im Abschnitt weiter „Bedienung“.
- [ ] Die Tastenbelegung, die Spaltenauswahl und die Favoriten lassen sich weiter über ihre eigenen Tasten und die Palette öffnen
      (Strg+D für Favoriten).
- [ ] **Favoriten sind eine Überlagerung** im Hauptfenster (kein eigenes Fenster in der Taskleiste): Esc schließt, Eingabe
      bestätigt, Hintergrund und Rahmen wie andere Dialoge. Hinzufügen, Entfernen, Nach oben/unten, Name, Pfad und Taste ändern
      funktionieren wie vorher; „OK“ (Alt+O) übernimmt, „Abbrechen“ verwirft.
- [ ] Hauptfenster auf Mindestgröße (640×400) ziehen und Favoriten öffnen: die Liste wird niedriger, Name, Pfad,
      Taste sowie „OK“ und „Abbrechen“ bleiben ganz sichtbar (die Knöpfe neben der Liste lassen sich notfalls blättern).
- [ ] **Leere Favoriten:** Liste leer: statt einer leeren Fläche steht der Hinweis „Noch keine Favoriten. ‚Aktuellen Ordner
      hinzufügen‘ übernimmt den aktuellen Ordner.“ (nach dem Hinzufügen verschwindet er). Vgl. Bild `favorites-empty`.
- [ ] Hell, dunkel, Deutsch, Englisch: Knopfzeile der Gruppe „Anpassen“ ohne Abschneiden.

## B9. Leere Zustände

- [ ] **Leerer Ordner:** in den vorbereiteten leeren Ordner wechseln: unter „..“ steht mittig, gedämpft „Dieser Ordner ist leer –
      F7 legt einen Ordner an.“ (die Taste stimmt mit der geltenden Belegung; Belegung ändern: der Hinweis folgt, ohne Taste steht
      der Satz ohne Tastenteil). Die Statuszeile zeigt „leer“ statt „0 von 0 markiert, 0 B“; „frei“ bleibt. Nach F7 und Anlegen eines
      Ordners verschwindet der Hinweis. Vgl. Bild `empty-folder`.
- [ ] **Nur versteckte Dateien:** Ordner mit ausschließlich versteckten Dateien (versteckte nicht angezeigt): der Hinweis nennt, dass
      der Ordner nur versteckte Einträge enthält, und die Taste zum Einblenden (Strg+H); Strg+H zeigt sie, der Hinweis verschwindet.
- [ ] **Filter blendet alles aus:** in einem Ordner mit Dateien einen Filter tippen, der nichts trifft: „Kein Eintrag passt zum
      Filter – Esc hebt ihn auf.“ (nicht „Ordner ist leer“); Esc zeigt wieder alles.
- [ ] **Schnellsprung (Strg+G)** ohne besuchte Ordner und ohne Favoriten: statt „Keine Treffer“ steht „Noch keine Ordner besucht. Hier
      erscheinen zuletzt besuchte Ordner und Favoriten (Favoriten bearbeiten: Strg+D).“; mit Verlauf und einer Eingabe ohne Treffer
      steht weiter „Keine Treffer“.
- [ ] **Während des Ladens** (großer oder langsamer Ordner, Netzlaufwerk) und **bei einem Lesefehler** (Ordner ohne Zugriffsrecht):
      **kein** „leer“ und kein Leerhinweis, sondern wie bisher die Lade- bzw. Fehleranzeige.
- [ ] Hell, dunkel, Deutsch, Englisch: Hinweis lesbar, mittig, nicht von Spalten abgeschnitten; bei sehr schmalem Panel bricht er
      in mehrere Zeilen um (jede mittig), statt mit „…“ zu enden.
- [ ] **Bei einem Lesefehler** zeigt die Statuszeile des Tabs links **nichts** (nicht „0 von 0 markiert, 0 B“); die rote Fehlermeldung
      und „… frei“ bleiben stehen.

## B10. Schmales Fenster

- [ ] **Alle sechs Spalten einschalten** (Spalten …: Name, Endung, Größe, Geändert, Erstellt, Attribute). Fenster **breit** lassen: alle
      Spalten wie vorher, nichts hat sich verschoben.
- [ ] **[nur von Hand] Fenster schmaler ziehen** (an einem Rand und an der Ecke), Zwei-Panel-Ansicht: zuerst werden **Datum und Größe
      kürzer** (Datum „03.11.26“, Größe schmaler), danach fallen Spalten weg, in der Reihenfolge Attribute, Erstellt, Endung, Größe,
      Geändert; der **Name wird zuletzt gekürzt** und bleibt mindestens ca. 80 Pixel breit. Kopf (Spaltenüberschriften) und Liste stehen
      dabei **genau übereinander**, nichts ragt über den rechten Rand oder in das andere Panel.
- [ ] **[nur von Hand] Mindestbreite (640 Pixel):** das Fenster lässt sich nicht schmaler ziehen; beide Panels bleiben bedienbar,
      Statuszeile, F-Tasten-Leiste (bricht um) und Befehlszeile ohne Überdeckung. Vgl. Bild `narrow-window` (Name und kurzes Datum).
- [ ] **Endung bleibt sichtbar:** fällt die Spalte „Endung“ weg, zeigt der Name die Endung selbst („Bericht.final.pdf“,
      „Logo.png“); bei breitem Fenster und sichtbarer Endungsspalte steht sie wie bisher nur dort.
- [ ] Fenster wieder breiter ziehen: die Spalten kommen in umgekehrter Reihenfolge zurück, **mit den früher eingestellten Breiten**
      (nichts ist durch das Schmalziehen verstellt). Auch Neustart im schmalen Zustand und danach breit: Spalten und Breiten stimmen.
- [ ] Solange Datum und Größe schmal (kompakt) sind, gibt es an ihren Kanten im Kopf **keinen** Ziehgriff (Mauszeiger bleibt Pfeil,
      Drücken und Ziehen ändert nichts, ein Klick sortiert); die Endung lässt sich weiter ziehen. Wieder breit: alle Kanten ziehbar.
- [ ] Sortieren per Klick auf eine verbleibende Überschrift und Rechtsklick „Spalten wählen …“ funktionieren in jedem Zustand.
- [ ] Hohe Bildschirmskalierung (125 %, 150 %, 200 %): bei Mindestbreite überlappt nichts.

## B11. Ungespeicherte Änderungen (Favoriten, Absenderliste, Mehrfach-Umbenennen)

- [ ] **Favoriten (Strg+D):** einen Eintrag hinzufügen oder verschieben, dann **neben den Dialog klicken**: der Dialog bleibt offen, in der
      Meldezeile steht „Ungespeicherte Änderungen – Esc verwirft sie.“. Esc verwirft die Änderung und schließt. Erneut öffnen, nichts
      ändern, daneben klicken: der Dialog schließt. Änderung machen und wieder rückgängig machen (hinzufügen, dann entfernen): zählt als
      keine Änderung, Klick daneben schließt.
- [ ] **Absenderliste** (eigenes Fenster): eine Zeile ändern, dann das **Schließen-Kreuz der Titelleiste** drücken: das Fenster bleibt
      offen, der Hinweis steht in der Hinweiszeile des Dialogs. Esc oder „Abbrechen“ verwirft und schließt; „OK“ übernimmt. Ohne Änderung
      schließt das Kreuz.
- [ ] **Mehrfach-Umbenennen (Strg+M):** einen Namen von Hand ändern (F2 in der Vorschau) oder eine Zeile abwählen, dann daneben klicken:
      bleibt offen mit dem Hinweis. Nur ein Regelfeld ändern (z. B. den Zähler): gilt **nicht** als Änderung, der Klick daneben schließt.
- [ ] Hell, dunkel, Deutsch, Englisch: der Hinweis ist lesbar und überdeckt keine Knöpfe („Unsaved changes – Esc discards them.“).


## Gesamtdurchsicht

- [ ] Hell, dunkel, Deutsch, Englisch jeweils kurz durchsehen: Pfadleiste, Tabs, Filterzeile, Markierung, Dialoge mit Knöpfen,
      Einstellungen, Favoriten, leerer Ordner, schmales Fenster.
- [ ] `ai.TRI.exe --selftest start out=start.txt limit=2000` und `--selftest perf dir=<leerer lokaler Ordner> out=perf.txt`: alle Zeilen
      `ok`, Exit 0 (Start und Leistung durch die neue Zeichnung nicht schlechter).
- [ ] Mit den Einstellungen von 0.2.1 (Ordner `Einstellungen` daneben) starten: alles wie vorher, die neue Einstellung „Markierung“ steht
      auf „Akzentfarbe mit Häkchen“, eigene Tastenbelegung und Spalten bleiben erhalten.
