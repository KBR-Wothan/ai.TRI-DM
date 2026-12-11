# Prüfliste Stand 2.1 (Version 0.2.1) – Test von Hand

Für den Autor vor der Freigabe. Was die automatischen Tests nicht sehen können: echte Fenster mit Windows-Rahmen, echte
Tastatur, die echte Zwischenablage, Explorer und Taskleiste. Jeden Punkt abhaken; Abweichungen mit Datum notieren. Die Prüflisten
von Stand 1 ([Pruefliste-Stand-1.md](Pruefliste-Stand-1.md)) und Stand 2 ([Pruefliste-Stand-2.md](Pruefliste-Stand-2.md)) gelten
weiter; hier steht nur, was Stand 2.1 dazubringt.

**Vorbereitung:** `build.cmd release` (oder das Release-Zip) und den Ordner `ai.TRI` an einen lokalen Ort kopieren – nie vom
Netzlaufwerk starten. Testdateien in einem eigenen Ordner anlegen (mindestens zwölf Dateien und zwei Unterordner, darunter eine
Datei mit sehr langem Namen) und am Ende wieder löschen. Zwei Explorer-Fenster und einen Editor (z. B. Notepad) bereithalten.

## A. Symbol und Titelleiste

- [ ] **Programmsymbol** in `ai.TRI.exe` im **Explorer** (große und kleine Ansicht), in der **Taskleiste**, in **Alt+Tab** und links
      in der Titelleiste vor dem Titel – nicht das Standardsymbol. Auch die Fenster des Programms (Betrachter, Dialoge) tragen es.
- [ ] Titel „ai.TRI DATAmanager 0.2.1“ in der Titelleiste und im Infofenster.
- [ ] **Fensterrahmen:** Der Rahmen ist der echte Windows-Rahmen. Prüfen: Fenster **ziehen** (an freier Fläche der Titelleiste),
      **Doppelklick** auf die Titelleiste maximiert und stellt wieder her, **Andocken** mit Win+←/→/↑/↓ und per Ziehen an den
      Bildschirmrand, Größe an Rand und Ecken ändern, Minimieren/Maximieren/Schließen.
- [ ] Zahnrad und ⓘ rechts: beim Überfahren etwas dunkler, beim Drücken noch dunkler; Tooltip nennt „Einstellungen (Strg+,)“ bzw.
      „Über ai.TRI“; Klick öffnet Einstellungen bzw. Infofenster. Die Knöpfe nehmen keinen Fokus (Tab läuft daran vorbei), und ein
      Ziehen **an** den Knöpfen verschiebt das Fenster nicht. Zwischen ihnen und den Fensterknöpfen bleibt sichtbar Abstand.
- [ ] **Dunkles Thema:** Zahnrad, ⓘ und Palettenfeld beim Überfahren sichtbar heller bzw. abgesetzt (nicht unsichtbar auf dunklem
      Grund), beim Drücken deutlich.
- [ ] **Fenster schmal ziehen:** Das Palettenfeld verschwindet bei schmalem Fenster zuerst; Zahnrad und ⓘ bleiben, überdecken die
      Fensterknöpfe nie und lassen sich weiter anklicken; Titel und Symbol schneiden sauber ab.
- [ ] Feld „Befehl suchen … Strg+P“: Klick öffnet die Befehlspalette. In der Tastenbelegung Strg+P ändern (oder entfernen): das Feld
      zeigt die neue Taste bzw. keinen Tastentext.
- [ ] **Infofenster** (ⓘ oder Palette „Über ai.TRI“): Name, Version, Untertitel, Abschnitte Zweck, Funktionen, Bedienung (Tasten
      stimmen mit der geltenden Belegung), Urheber, Nutzungsbedingungen, Haftungsausschluss; mit ↑/↓ und Bild↑/↓ blättern, Eingabe
      und Esc schließen. Auch in hell/dunkel und Englisch lesbar.
- [ ] Hohe Bildschirmskalierung (125 %, 150 %, 200 %): das Symbol bleibt scharf, nichts überlappt.

## B. F-Tasten

- [ ] **Aus der Befehlszeile:** Strg+K, dann (Schreibmarke bleibt im Feld) F7 → Dialog „Neuer Ordner“; auf einer markierten Datei F5 →
      Kopierdialog; F8 → Rückfrage Papierkorb. Esc bringt zurück.
- [ ] **Texteingabe bleibt Texteingabe:** In der Befehlszeile Text tippen und prüfen: Strg+C/V/X/A/Z/Y, Strg+←/→, Umschalt+Pfeile,
      Pos1/Ende, Rücktaste, Entf wirken im Feld und lösen keinen Befehl aus. Dasselbe im Palettenfeld, im Pfadfeld (Strg+L) und beim
      Umbenennen (F2).
- [ ] **Grund-Meldungen:** Cursor auf „..“ (nichts markiert): F5, F6, F8, F2, F3, F4 melden jeweils, warum nichts geschieht. F5, F6
      und F8 wirken auf Markierte: „„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Einfg markieren.“ (ebenso
      „Verschieben“, „In den Papierkorb“). F2, F3 und F4 wirken nur auf die Cursorzeile und verweisen nicht aufs Markieren:
      „„Umbenennen“: kein Eintrag gewählt – mit ↑/↓ einen Eintrag wählen.“ (ebenso „Ansehen“, „Bearbeiten“). Mit nur einem Tab:
      „Tab schließen“ (Strg+W) meldet „Es ist nur ein Tab offen.“; Alt+← ganz am Anfang meldet „Kein Ordner im Verlauf.“ Die Meldung
      erscheint, ohne dass etwas passiert.
- [ ] **F-Tasten-Leiste:** zeigt alle Plätze auf einmal (F2, F3, F4, F5, F6, F7, F8, Umschalt+F4, Umschalt+F8, Alt+F1/F2, Strg+F3…F6,
      Strg+P) und bricht bei schmalem Fenster in eine zweite Zeile um. Auf „..“ sind nicht verfügbare Plätze blass; ein Klick darauf
      zeigt den Grund. Umschalt gehalten hebt die Umschalt-Plätze hervor; ebenso Strg und Alt.
- [ ] **Gruppenplatz per Maus:** Klick auf „Laufwerk links/rechts“ öffnet die kleine Auswahl darüber, der Fokus liegt in der Auswahl
      (↑/↓ und Eingabe wählen sofort, Esc schließt und gibt den Fokus an die Liste zurück). Ebenso „Sortieren“.
- [ ] **Eigene Belegung:** In der Tastenbelegung F5 für „Kopieren“ durch eine andere Taste ersetzen: die Leiste zeigt die neue Taste;
      Taste ganz entfernen: der Platz verschwindet; die Palette und später das Rechtsklickmenü zeigen dieselbe Taste. Vorlage
      „Mac-tauglich“ wählen: die Leiste zeigt Mac-Tasten. Danach wieder „Commander“.
- [ ] **Fn-Sperre:** Auf einer Tastatur, deren F-Tasten Sonderfunktionen haben (Laptop): F5 ohne Fn löst eine Sonderfunktion
      statt Kopieren aus. Fn-Sperre (oft Fn+Esc oder „F Lock“) einschalten: F5 kopiert. Ist die Sperre aus, lassen sich die Befehle
      über die Leiste anklicken. (Bei einer Tastatur ohne Sonderbelegung entfällt der Punkt – vermerken.)

## C. Rechtsklickmenü

Vorbereitung: Ordner mit mindestens zehn Dateien; drei Dateien markiert (Einfg), Cursor auf einer vierten, nicht markierten.

- [ ] **Rechtsklick auf eine nicht markierte Zeile**, während andere markiert sind: Menü erscheint, Kopf nennt den Namen dieser
      Zeile, die Markierungen **bleiben**; „In den Papierkorb“ fragt **nur** nach dieser einen Datei (Dialog nennt sie), die
      markierten bleiben unberührt. Gegenprobe: danach liegt nur diese Datei im Papierkorb.
- [ ] **Rechtsklick auf eine markierte Zeile:** Kopf „3 markierte Elemente“, die Befehle wirken auf alle drei (Dialog nennt sie).
      Ausnahme: Öffnen, Ansehen und Bearbeiten wirken auch dann nur auf die Zeile, auf die geklickt wurde (Cursorzeile).
- [ ] Menü auf einer Zeile (Öffnen, Ansehen, Bearbeiten, Kopieren, Verschieben, Umbenennen bzw. Mehrfach-Umbenennen,
      In den Papierkorb, Endgültig löschen, Pfad kopieren, Neuer Ordner): neben jedem Eintrag die richtige Taste; Einträge, die gerade
      nicht gehen, sind abgeblendet, der Tooltip nennt den Grund.
- [ ] Rechtsklick auf die Datei mit sehr langem Namen: der Kopf zeigt den Namen gekürzt (Anfang, „…“, Endung), das Menü bleibt schmal.
- [ ] **Rechtsklick markiert nicht mehr** (Änderung gegenüber 0.2.0): auch Rechtsklick und Ziehen über mehrere Zeilen ändert die
      Markierung nicht. Markieren geht weiter mit Einfg, Leertaste und Strg+Klick.
- [ ] **Freie Fläche** unter der Liste: Neuer Ordner, Neue Datei, Neu laden, Ausgeblendete Dateien (Häkchen stimmt), Spalten …; Cursor
      und Markierung bleiben. Rechtsklick auf „..“ zeigt dasselbe Menü.
- [ ] **Spaltenkopf:** „Spalten wählen …“; der Rechtsklick sortiert nicht.
- [ ] **Tab** (mit zwei oder mehr Tabs): Schließen, Duplizieren (neuer Tab gleich hinter dem Original, gleicher Ordner),
      Andere schließen. Mit einem Tab ist „Andere schließen“ abgeblendet.
- [ ] **Tab im inaktiven Panel:** Rechtsklick auf einen nicht aktiven Tab des anderen Panels: Panel und Tab werden aktiv, „Schließen“
      schließt genau diesen Tab.
- [ ] **Per Tastatur:** **Umschalt+F10** und die **Kontextmenütaste** öffnen das Menü der Cursorzeile direkt unter dem Namen; Pfeile,
      Eingabe und Esc bedienen es; das Loslassen der Taste schließt es nicht wieder.
- [ ] **Kontextmenütaste gedrückt halten** (Tastenwiederholung), dann loslassen: das Menü erscheint einmal und flackert nicht, solange
      die Taste gehalten wird. Bekannt und für später vorgemerkt: nach einer Tastenwiederholung kann das Loslassen das Menü wieder
      schließen. Vermerken, ob es offen bleibt oder schließt; beides ist in Stand 2.1 kein Fehler.
- [ ] **Umschalt+F10, Umschalt zuerst loslassen**, dann F10: erwartet bleibt das Menü offen. Schließt es, vermerken; bekannt und für
      später vorgemerkt, kein Fehler von Stand 2.1.
- [ ] **Umschalt+F10 in der Befehlszeile** (Strg+K, Schreibmarke im Feld): öffnet das Menü der Cursorzeile der Liste. Das ist bekannt und
      bis auf Weiteres so gewollt (kein Menü des Textfelds).
- [ ] **Mit eigener Belegung** (einen Befehl ohne Taste, einen anderen mit geänderter Taste): das Menü zeigt genau diese Tasten, der
      Befehl ohne Taste steht ohne Tastentext.
- [ ] Menü am rechten und unteren Bildschirmrand öffnen (Fenster verschoben): es bleibt vollständig sichtbar.
- [ ] Hell, dunkel, Deutsch, Englisch: Menü gut lesbar, keine deutschen Reste im englischen Menü.
- [ ] Mac-Vorlage (nur Tastenbelegung prüfen): Strg+Cmd+M ist dem Rechtsklickmenü zugeordnet. (Strg+Klick öffnet das Menü, Cmd+Klick
      markiert – lässt sich erst auf einem Mac prüfen, vermerken.)

## D. Pfad kopieren und Adresszeile

- [ ] **Strg+Umschalt+C** mit drei markierten Dateien, dann **im Explorer** in die Adressleiste und **in einen Editor** einfügen: im
      Editor stehen drei vollständige Pfade, einer je Zeile; Meldung „3 Pfade kopiert“. Ohne Markierung: der Pfad der Cursorzeile;
      auf „..“ in einem leeren Ordner: der Ordnerpfad.
- [ ] Der eingefügte Pfad im Explorer-Adressfeld öffnet den Ordner bzw. zeigt die Datei (ein Pfad mit Leerzeichen und Umlauten).
- [ ] **Sehr viele Einträge:** 1.000 Dateien markieren (Strg+A in einem großen Ordner), Strg+Umschalt+C: kein Einfrieren, im Editor
      stehen alle Pfade vollständig (Zeilen zählen); lange Pfade (über 260 Zeichen) werden nicht gekürzt.
- [ ] Auch über die Befehlspalette („Pfad kopieren“) und im Rechtsklickmenü der Zeile.
- [ ] **Klick auf die freie Fläche** rechts neben den Pfadteilen: Eingabefeld mit markiertem Pfad; ein Klick auf einen Pfadteil
      wechselt dagegen den Ordner. Enter springt zum getippten Pfad, Esc bricht ab.
- [ ] **Rechtsklick auf die Pfadleiste:** „Ordnerpfad kopieren“ (der Ordner, nicht die Auswahl) und „Pfad bearbeiten“.
- [ ] **▾ ganz rechts:** zeigt höchstens 15 zuletzt besuchte Ordner (neueste zuerst, ohne den aktuellen); Auswahl wechselt den Ordner
      in diesem Panel. Mit Tastatur: Strg+L, dann F4 oder Alt+↓. Die Palette bietet dasselbe als „Zuletzt besuchte Ordner“.
- [ ] **„Zuletzt besuchte Ordner“ aus der Palette** (Strg+P, „zuletzt“, Eingabe): die Liste unter der Pfadleiste öffnet sich und bleibt
      offen, der Fokus liegt in ihr (↑/↓ wählen, Eingabe wechselt den Ordner, Esc schließt).

## E. Befehlspalette: Suchwörter

In der Palette (Strg+P oder Klick auf das Feld in der Titelleiste) eintippen:

- [ ] „löschen“ → **„In den Papierkorb“ steht vor „Endgültig löschen“**; beide sind zu finden.
- [ ] „optionen“ → Einstellungen; „tastatur“ → Tastenbelegung; „verlauf“ → Zuletzt besuchte Ordner (und Besuchsverlauf);
      „version“ oder „lizenz“ → Über ai.TRI; „verborgen“ → Versteckte Dateien ein/aus; „beenden“ → Beenden.
- [ ] Englisch (Sprache umstellen): „delete“ → „Move to Recycle Bin“ zuerst, danach „Delete permanently“; „settings“, „options“.
- [ ] Gefährliche Befehle (Endgültig löschen, Beenden) stehen bei gleichem Treffer **hinter** den harmlosen.
- [ ] Mit eingerichteter KI: ein ganzer Satz wird weiter von der KI gedeutet; ein einzelnes Suchwort löst keine Anfrage aus.

## F. Dialoge mit Namen

- [ ] **Löschdialog mit vielen Namen:** 12 Dateien markieren, F8: der Dialog nennt „12 markierte Elemente“, die ersten fünf Namen
      und „und 7 weitere“, die Zahl der Dateien (und Größe); keine Angabe „0 Ordner“. Ordner und Dateien gemischt: „1 Ordner, 2 Dateien“.
- [ ] Ein einzelner Eintrag: „1 Element: <Name>“. Sehr langer Name: gekürzt auf höchstens 60 Zeichen (Anfang, „…“,
      Endung sichtbar); der Dialog bleibt bedienbar, nichts ragt aus dem Fenster. Ebenso im Kopierdialog.
- [ ] Umschalt+F8 (endgültig): dieselben Namen, Standardknopf ist „Abbrechen“. Auf einem Netzlaufwerk ohne Papierkorb: die Rückfrage
      nennt ebenfalls die Namen.
- [ ] **Kopierdialog (F5):** nennt die Quelle (Namen und „aus <Ordner>“) und das Ziel.
- [ ] Der Cursor steht auf einer anderen Zeile als die Markierung: der Dialog nennt die **markierten**, nicht die Cursorzeile.

## G. Start, Leistung, Rückwärtsverträglichkeit

- [ ] `ai.TRI.exe --selftest start out=start.txt limit=2000`, danach zweimal mit `limit=1000`: jeweils `ok`, Exit 0.
- [ ] `ai.TRI.exe --selftest perf dir=<leerer lokaler Ordner> out=perf.txt`: alle Zeilen `ok`, Exit 0, Ordner danach leer.
- [ ] Mit den Einstellungen von 0.2.0 (Ordner `Einstellungen` daneben) starten: alles wie vorher, eigene Tastenbelegung bleibt
      erhalten; neue Befehle (Pfad kopieren, Rechtsklickmenü, Über ai.TRI, Tab duplizieren, Andere Tabs schließen, Zuletzt besuchte
      Ordner) sind belegt bzw. in der Palette zu finden.
- [ ] **Kollision eigene Belegung ↔ neue Standardtaste:** Die eigene Belegung von 0.2.0 gibt Strg+Umschalt+C (oder Umschalt+F10) einem
      anderen Befehl. Soll: Die eigene Belegung gilt – die Taste löst den eigenen Befehl aus. Der verdrängte Befehl („Pfad kopieren“
      bzw. „Rechtsklickmenü“) zeigt die verdeckte Taste nirgends: nicht in der F-Tasten-Leiste, nicht im Rechtsklickmenü, nicht in
      der Palette, nicht in der Titelleiste und nicht in Grund-Meldungen. Er bleibt erreichbar: „Pfad kopieren“ über Palette und
      Rechtsklickmenü, das Rechtsklickmenü über die rechte Maustaste und die Kontextmenütaste.
- [ ] Hell, dunkel, Deutsch, Englisch jeweils kurz durchsehen: Titelleiste, Leiste, Menüs, Infofenster, Löschdialog.
