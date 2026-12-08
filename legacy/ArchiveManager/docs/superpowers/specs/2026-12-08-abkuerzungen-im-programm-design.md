# Abkürzungsliste und Ideenspeicher im Programm – Beschreibung

Stand: 2026-12-08, freigegeben; ergänzt um „Wörter zum Weglassen“ (zur Freigabe). Umfang: Version 1.6, gebaut in zwei Schritten.

## Anlass und Ziel

Heute steht die Abkürzungsliste in `abkuerzungen.txt` neben der exe (`Langform=Kurzform`, `#` = Kommentar). Das Programm liest sie nur beim Start, die Datei liegt im öffentlichen GitHub-Projekt, und die KI kennt sie nicht. Welche Abkürzungen sich lohnen würden, sieht man nur zufällig beim Kürzen.

Wünsche des Users:
1. Die Liste ist **zentral im Programm** einsehbar, erweiterbar und änderbar.
2. **Beim Kürzen** lassen sich neue Abkürzungen direkt aus den Vorschlägen anlegen.
3. Ein **Ideenspeicher** sammelt die langen Wörter aus allen eingelesenen Ordnern mit ihrer Häufigkeit; daraus arbeitet man Abkürzungen von Hand ab oder gibt KI-Vorschläge frei bzw. passt sie an.
4. Ob vor jeder Übertragung an die KI nachgefragt wird, ist **zentral einstellbar** (der User braucht die Rückfrage nicht, andere schon).
5. Wörter, die beim Kürzen **ersatzlos wegfallen** dürfen, werden genauso verwaltet wie Abkürzungen.

## Ziele, Nicht-Ziele, was nicht passieren darf

- **Ziele:** Liste ansehen, suchen, anlegen, ändern, ein- und ausschalten, löschen; Abkürzung aus einem Vorschlag heraus anlegen; Änderungen wirken sofort, ohne Neustart; Ideenspeicher zeigt, welche Abkürzungen am meisten bringen; Rückfrage vor dem Senden an die KI ein- und ausschaltbar.
- **Nicht-Ziele (vorerst):** Lernen aus von Hand geänderten Namen; eigene Abkürzungslisten je Profil; frei einstellbare Reihenfolge (es bleibt: längste Langform zuerst); Wörter auch aus Namen entfernen, die kurz genug sind.
- **Darf nicht passieren:** Beim Neuberechnen gehen Häkchen oder von Hand geänderte Namen verloren; das Programm sendet ungefragt etwas an die KI, wenn die Rückfrage eingeschaltet ist; eigene Kürzel oder gezählte Wörter landen im öffentlichen Projekt; die vorhandene Liste geht bei der Umstellung verloren; ein Ordner zählt doppelt.

## Varianten

**Beim Kürzen hinzufügen** (entschieden vom User: 1 und 3)
1. Rechtsklick auf einen Vorschlag → „Abkürzung anlegen…“. **Gewählt.**
2. Lernen aus Handänderungen. Später möglich.
3. Knopf „Abkürzungen…“ im Vorschlagsfenster. **Gewählt.**

**Bestand für den Ideenspeicher** (entschieden vom User: B)
- A: nur der gerade eingelesene Ordner – einfach, aber kein Gedächtnis.
- B: alle je eingelesenen Ordner, je Ordner gespeichert und zusammengezählt. **Gewählt**, weil Abkürzungen über viele Archive hinweg lohnen sollen.

**Wann Wörter zum Weglassen wegfallen** (entschieden vom User: A)
- A: nur beim Kürzen zu langer Namen, wie die bisherigen Füllwörter. **Gewählt**, weil nur geändert wird, was am Ziel Probleme macht.
- B: immer – bräuchte einen neuen Befund und eine eigene Funktion und würde auch Namen ändern, die heute in Ordnung sind.

## Schritt 1: Abkürzungsliste

**Fenster „Abkürzungen“, Registerkarte „Liste“.** Erreichbar über
- das Zahnrad (neue Gruppe „Abkürzungen“: Anzahl der Einträge, Knopf „Bearbeiten…“),
- einen Link „Abkürzungen…“ in ③, wenn „Ändere überlange Dateinamen“ oder „Ändere überlange Pfade“ gewählt ist,
- den Knopf „Abkürzungen…“ im Vorschlagsfenster (nur bei Namen und Pfaden, nicht bei „Repariere Namen“ oder Verweisen).

Inhalt: Tabelle mit An, Art („abkürzen“ oder „weglassen“), Langform, Kurzform (bei „weglassen“ leer), spart (Zeichen), Herkunft („ab Werk“, „ab Werk, geändert“, „eigene“, „aus Ideenspeicher“); Suchfeld; Neu, Löschen, Importieren…, Exportieren…; Feld „Ausprobieren“ (Testname, Länge vorbelegt mit „Max. Dateiname“ aus dem Hauptfenster; zeigt Ergebnis und angewendete Regeln wie die Spalte „Herkunft“); „Abkürzungen ab Werk wiederherstellen“; Speichern, Abbrechen.

Prüfungen beim Eintragen: bei „abkürzen“ ist die Kurzform nicht leer und kürzer als die Langform, bei „weglassen“ bleibt sie leer; jede Langform nur einmal (Groß-/Kleinschreibung egal); keine in Dateinamen verbotenen Zeichen und kein `=` oder `|`.

**Wörter zum Weglassen** (Art „weglassen“): Die bisher fest eingebauten 18 Füllwörter (der, die, das, den, dem, des, und, für, von, vom, zur, zum, mit, bei, the, of, and, for) stehen als „weglassen · ab Werk“ in der Liste und lassen sich ausschalten, löschen und um eigene ergänzen (z. B. „GmbH“). Sie greifen **nur beim Kürzen zu langer Namen**, an derselben Stelle wie bisher: nach Datum, „Kopie“, Abkürzungen und Wörtern aus dem Ordnernamen. Ein Wort fällt nur weg, wenn der Name danach noch mindestens 6 Zeichen hat; nur ganze Wörter. Namen, die kurz genug sind, bleiben unverändert. Im Vorschlagsfenster steht in der Spalte „Herkunft“ z. B. „Füllwort weggelassen: GmbH“.

**Fenster „Abkürzung anlegen“** (Rechtsklick im Vorschlagsfenster): Auswahlfeld mit den Wörtern des alten Namens (längste zuerst; mehrere Wörter eintippbar), Wahl „abkürzen“ oder „weglassen“, Feld Kurzform (bei „weglassen“ gesperrt), Anzeige „spart n Zeichen · betrifft n weitere Vorschläge“. „Anlegen“ speichert in die Liste.

**Neuberechnung im Vorschlagsfenster** nach „Anlegen“ oder nach dem Schließen der zentralen Liste: alle Vorschläge neu planen; von Hand geänderte Namen und Häkchen bleiben erhalten. Kein neuer KI-Abruf: vorhandene KI-Vorschläge werden weiterverwendet; passt ein Name dank der neuen Abkürzung ohne Abschneiden, gilt der Regel-Vorschlag.

**Speicherort der Liste:** in der Einstellungsdatei des Programms (ini im Programmordner). Beim ersten Start übernimmt das Programm eine vorhandene `abkuerzungen.txt` einmalig – nur wenn die ini noch keine Liste enthält – und benennt sie in `abkuerzungen (übernommen).txt` um; die 18 Wörter zum Weglassen ab Werk kommen dabei dazu (sie waren bisher fest eingebaut und standen nie in der Datei). Ohne Datei gelten die Einträge ab Werk aus dem Programm. Import und Export nutzen das bisherige Textformat. Die Datei wird aus dem GitHub-Projekt genommen und in `.gitignore` eingetragen.

**KI beim Kürzen:** Die eingeschalteten Einträge gehen als eigenes Feld der Anfrage mit (Wörter zum Weglassen mit leerer Kurzform); Claude soll die Abkürzungen verwenden und darf die Wörter zum Weglassen streichen. Die feste Anweisung an Claude bekommt dafür eine Zeile.

**Einstellung „Vor dem Senden an Claude nachfragen“** (Zahnrad, Gruppe „KI-Kürzung (Claude)“), ab Werk an. Gilt für jede Übertragung: Kürzen von Namen und KI-Vorschläge im Ideenspeicher. Aus: Das Programm sendet ohne Rückfrage und nennt in der Statuszeile, was gesendet wurde (z. B. „12 Namen an Claude gesendet“). Wie alle Einstellungen gilt sie für die Programminstallation: Wer das Programm aus demselben Ordner startet, teilt sie.

Texte, die beschreiben, was gesendet wird und ob gefragt wird, werden angepasst: Rückfrage vor dem Senden, Hinweis bei „Mit KI kürzen“, Info-Fenster, README.

## Schritt 2: Ideenspeicher

**Fenster „Abkürzungen“, Registerkarte „Ideen“:** Tabelle mit Markierung, Wort, Namen (Anzahl Namen mit diesem Wort), davon zu lang, Vorschlag (änderbar), Herkunft des Vorschlags (KI / von Hand), Knöpfe Übernehmen und Verwerfen; Suchfeld; „Verworfene anzeigen“; „Gezählte Ordner…“; „KI-Vorschläge für markierte…“.

- **Gezählt** werden Wörter ab 8 Buchstaben; reine Zahlen und Datumsangaben nicht. Jeder Name zählt je Wort einmal; Groß- und Kleinschreibung egal (angezeigt wird die häufigste Schreibweise). Datei- und Ordnernamen zählen beide.
- **„davon zu lang“** = Namen, die in der jeweils letzten Befundliste des Ordners als „Überlanger Dateiname“ oder „Überlanger Pfad“ gemeldet sind (aktualisiert bei jedem Einlesen und jeder Neubewertung). Sortiert wird danach.
- **Nicht angezeigt:** Wörter, die als Langform schon in der Abkürzungsliste stehen.
- **Wann gezählt wird:** nach jedem „Einlesen & Auditieren“ automatisch; ein erneutes Einlesen ersetzt die Zahlen des Ordners. Beim ersten Öffnen werden alle vorhandenen Befundlisten ausgewertet, der Speicher ist also sofort gefüllt.
- **Überlappende Ordner:** Liegt ein Ordner in einem schon gezählten (oder umgekehrt), zählt nur der größere. Wird ein Unterordner eines gezählten Ordners neu eingelesen, bleiben die Zahlen des größeren Ordners, bis dieser selbst neu eingelesen wird.
- **Welche Namen bei „Überlanger Pfad“:** gezählt wird das Wort im Namen des gemeldeten Eintrags selbst (nicht in allen Ordnern darüber).
- **„Gezählte Ordner…“:** Liste der Ordner mit Datum und Anzahl der Namen; einzelne Ordner lassen sich herausnehmen.
- **KI-Vorschläge:** für die markierten Wörter. Gesendet werden nur diese Wörter (keine Namen, keine Pfade), mit Rückfrage gemäß der Einstellung oben. Eigene Anfrage mit eigener fester Anweisung (kurze, verständliche Abkürzung in der Sprache des Worts; vorhandene Abkürzungen der Liste als Vorbild), gleiches Modell und gleicher Schlüssel wie beim Kürzen.
- **Übernehmen:** nur mit gültigem Vorschlag (gleiche Prüfungen wie in der Liste); das Wort wandert mit Herkunft „aus Ideenspeicher“ in die Liste und verschwindet aus den Ideen.
- **Weglassen:** übernimmt das Wort ohne Kurzform als „weglassen“, sonst wie „Übernehmen“.
- **Verwerfen:** blendet das Wort dauerhaft aus (z. B. Kunden- und Firmennamen); „Verworfene anzeigen“ holt es zurück.
- **Speicherort:** Zählungen je Ordner und die Entscheidungen bei den Befundlisten unter `%LOCALAPPDATA%\CSS ArchiveManager`, also je Windows-Benutzer und nicht im Programmordner. Die übernommenen Abkürzungen selbst landen in der Liste der Installation.

## Allgemein

Version 1.6; englische Übersetzungen; Info-Fenster und README um Abkürzungsliste (mit Wörtern zum Weglassen), Ideenspeicher und die neue Einstellung ergänzen.

## Dem Umsetzenden überlassen

Genaues Layout der Fenster; Format der Einträge in der ini und der Zähldateien; Aufteilung der Namen in Wörter; Testmodi (Bildschirmfotos der neuen Fenster, Neuberechnung, Übernahme der alten Datei, Zählen und Überlappung, KI-Anfragen ohne echten Abruf).

## Festlegungen von Claude (nicht vom User entschieden)

- Liste in der ini statt eigener Datei; Übernahme und Umbenennen der alten Datei; Herausnahme aus dem GitHub-Projekt.
- KI bekommt beim Kürzen die Liste mit (sendet mehr als heute: zusätzlich die Liste selbst).
- Abkürzungen ab Werk lassen sich ausschalten und löschen; „wiederherstellen“ holt fehlende und geänderte zurück.
- Import ergänzt neue Einträge und überschreibt bei gleicher Langform die Kurzform; die Meldung nennt die Zahlen.
- Wörter zum Weglassen stehen in derselben Liste (Spalte „Art“) und werden als Eintrag mit leerer Kurzform gespeichert; Import und Export nutzen dafür `Wort=`. Sie greifen wie die Abkürzungen in der Reihenfolge „längste zuerst“ (bisher feste Reihenfolge der Füllwörter, Unterschied ohne praktische Bedeutung). Die KI bekommt sie mit leerer Kurzform.
- Rückfrage vor dem Senden ab Werk **an**; ohne Rückfrage nennt die Statuszeile, was gesendet wurde; die Einstellung gilt je Programminstallation.
- Ideenspeicher: ab 8 Buchstaben, ohne Zahlen und Datumsangaben, Sortierung nach „davon zu lang“, Zählungen und Entscheidungen je Windows-Benutzer, KI nur auf Knopfdruck.
- Reihenfolge: erst Schritt 1 (Liste, Anlegen beim Kürzen, Einstellung), dann Schritt 2 (Ideenspeicher).
