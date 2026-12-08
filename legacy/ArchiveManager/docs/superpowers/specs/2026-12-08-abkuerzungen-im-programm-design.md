# Abkürzungsliste im Programm pflegen – Kurzbeschreibung

Stand: 2026-12-08, zur Freigabe

## Anlass und Ziel

Heute steht die Abkürzungsliste in `abkuerzungen.txt` neben der exe (`Langform=Kurzform`, `#` = Kommentar). Das Programm liest sie nur beim Start, die Datei liegt im öffentlichen GitHub-Projekt, und die KI kennt sie nicht.

Ziel (Wunsch des Users): Die Liste ist **zentral im Programm** einsehbar, erweiterbar und änderbar, und **beim Kürzen** lassen sich neue Abkürzungen direkt aus den Vorschlägen anlegen.

## Ziele, Nicht-Ziele, was nicht passieren darf

- **Ziele:** Liste ansehen, suchen, anlegen, ändern, ein- und ausschalten, löschen; Abkürzung aus einem Vorschlag heraus anlegen; Änderungen wirken sofort, ohne Neustart.
- **Nicht-Ziele (vorerst):** Lernen aus von Hand geänderten Namen; eigene Listen je Profil; frei einstellbare Reihenfolge (es bleibt: längste Langform zuerst).
- **Darf nicht passieren:** Beim Neuberechnen gehen Häkchen oder von Hand geänderte Namen verloren; das Neuberechnen löst ungefragt einen KI-Abruf aus; eigene Kürzel landen im öffentlichen Projekt; die vorhandene Liste geht bei der Umstellung verloren.

## Varianten für „beim Kürzen hinzufügen“

1. Rechtsklick auf einen Vorschlag → „Abkürzung anlegen…“ (kleines Fenster, Wort aus dem alten Namen wählen, Kurzform eintippen).
2. Lernen aus Handänderungen (Programm erkennt ersetzte Wörter und bietet sie an).
3. Knopf „Abkürzungen…“ im Vorschlagsfenster, öffnet die zentrale Liste.

**Gewählt: 1 und 3 zusammen** (User). 1 ist der schnelle Weg für ein einzelnes Wort, 3 der Weg zur ganzen Liste; beide nutzen dieselbe Neuberechnung. 2 kann später folgen.

## Festlegungen

**Zentrales Fenster „Abkürzungen“**, erreichbar über
- das Zahnrad (neue Gruppe „Abkürzungen“: Anzahl der Einträge, Knopf „Bearbeiten…“),
- einen Link „Abkürzungen…“ in ③, wenn „Ändere überlange Dateinamen“ oder „Ändere überlange Pfade“ gewählt ist,
- den Knopf „Abkürzungen…“ im Vorschlagsfenster (nur bei Namen und Pfaden, nicht bei „Repariere Namen“ oder Verweisen).

Inhalt: Tabelle mit den Spalten An, Langform, Kurzform, spart (Zeichen), Herkunft („ab Werk“, „ab Werk, geändert“, „eigene“); Suchfeld; Neu, Löschen, Importieren…, Exportieren…; Feld „Ausprobieren“ (Testname, Länge vorbelegt mit „Max. Dateiname“ aus dem Hauptfenster, zeigt das Ergebnis und die angewendeten Regeln wie die Spalte „Herkunft“); „Abkürzungen ab Werk wiederherstellen“; Speichern, Abbrechen.

Prüfungen beim Eintragen: Kurzform kürzer als Langform (leere Kurzform = Wort weglassen); jede Langform nur einmal (Groß-/Kleinschreibung egal); keine in Dateinamen verbotenen Zeichen und kein `=` oder `|`.

**Fenster „Abkürzung anlegen“** (Rechtsklick im Vorschlagsfenster): Auswahlfeld mit den Wörtern des alten Namens (längste zuerst, mehrere Wörter eintippbar), Feld Kurzform, Anzeige „spart n Zeichen · betrifft n weitere Vorschläge“. „Anlegen“ speichert in die Liste.

**Neuberechnung im Vorschlagsfenster** nach „Anlegen“ oder nach dem Schließen der zentralen Liste: alle Vorschläge neu planen; von Hand geänderte Namen und Häkchen bleiben erhalten. Kein neuer KI-Abruf: Vorhandene KI-Vorschläge werden weiterverwendet; passt ein Name dank der neuen Abkürzung ohne Abschneiden, gilt der Regel-Vorschlag.

**Speicherort:** in der Einstellungsdatei des Programms (ini). Beim ersten Start übernimmt das Programm eine vorhandene `abkuerzungen.txt` einmalig und benennt sie in `abkuerzungen (übernommen).txt` um, damit niemand mehr eine wirkungslose Datei bearbeitet. Ohne Datei gelten die Abkürzungen ab Werk aus dem Programm. Import und Export nutzen das bisherige Textformat. Die Datei wird aus dem GitHub-Projekt genommen und in `.gitignore` eingetragen.

**KI:** Die eingeschalteten Abkürzungen gehen bei der KI-Kürzung als eigenes Feld mit, und Claude soll sie verwenden. Die Anweisung an Claude bleibt fest (eine Zeile dazu). Texte, die beschreiben, was gesendet wird, werden angepasst: Rückfrage vor dem Senden, Hinweis bei „Mit KI kürzen“, Info-Fenster, README.

**Sonstiges:** Version 1.6; englische Übersetzungen; Info-Fenster um die Abkürzungsliste ergänzen.

## Dem Umsetzenden überlassen

Genaues Layout der Fenster, Format der Einträge in der ini, Aufteilung des Namens in Wörter, Testmodi (Bildschirmfotos der neuen Fenster, Neuberechnung, Übernahme der alten Datei, KI-Anfrage mit Abkürzungen ohne echten Abruf).

## Festlegungen von Claude (nicht vom User entschieden)

- Speicherort ini statt eigener Datei; Übernahme und Umbenennen der alten Datei; Herausnahme aus dem GitHub-Projekt.
- KI bekommt die Liste mit (sendet mehr als heute: zusätzlich die Liste selbst).
- Abkürzungen ab Werk lassen sich ausschalten und löschen; „wiederherstellen“ holt fehlende und geänderte zurück.
- Import ergänzt neue Einträge und überschreibt bei gleicher Langform die Kurzform; die Meldung nennt die Zahlen.
- Leere Kurzform ist erlaubt und bedeutet „Wort weglassen“.
