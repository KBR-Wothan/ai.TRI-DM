# Konzept: Stand 4 von ai.TRI – Suche mit Index, flache Ansicht, Ordnervergleich

Stand: 2026-12-11 · Status: **freigegeben** (Autor, 2026-12-11)

Gehört zu: [ai.TRI DATAmanager – Konzept](2026-12-09-dateimanager-design.md) (Hauptkonzept). Begriffe wie Kern, Plattformschicht, Warteschlange, Rückgängig, Leseprozess und die Grundregeln der KI (5.7a) sind dort definiert und gelten hier unverändert, soweit dieses Konzept nichts anderes sagt. Es präzisiert die Abschnitte 5.5 (Suche, flache Ansicht, Ordner vergleichen und angleichen) und setzt auf Stand 3 ([Belegeingang](2026-12-10-belegeingang-design.md)) auf.

## 1. Absicht und Anlass

Der Autor hält ein über Jahre gewachsenes Archiv aus vor allem **PDF- und Word-Dokumenten** (Belege, Verträge, Schriftverkehr). Seit Stand 3 legt der Belegeingang dort neue Scans mit Textebene ab. Stand 4 macht dieses Archiv **wiederfindbar**: über den Inhalt, nicht nur über den Namen, und so schnell, dass man im Alltag danach greift statt im Explorer zu klicken.

Dazu kommen zwei Werkzeuge, die beim Ordnen und Prüfen fehlen: die **flache Ansicht** (alle Dateien eines Baums in einer Liste) und der **Ordnervergleich**, mit dem der Autor **Unterschiede zwischen zwei Ordnerbäumen feststellen und genau benennen** will – einschließlich Unterordnern und einschließlich Dateien, die auf einer Seite nur umbenannt oder verschoben wurden.

## 2. Ziele, Nicht-Ziele, Anti-Ziele

**Ziele**
1. **Inhaltssuche in PDF und Word (.docx)**, standardmäßig über einen **lokalen Suchindex**, auf Wunsch ohne Index (Dateien werden bei der Suche frisch gelesen). Dazu Suche nach Name, Größe, Datum, Attributen.
2. Treffer **laufend** in einem eigenen Tab „Suchergebnis“, mit Ordner, Fundstelle und Seitenzahl; dort wirken alle gewohnten Befehle.
3. **Flache Ansicht** (Strg+B) eines Ordnerbaums.
4. **Ordnervergleich** der beiden Panels, rekursiv, mit **Erkennung verschobener und umbenannter Dateien**; danach optional **Angleichen** mit Vorschau über die Warteschlange, als eine Aktion rückgängig.
5. Die Vergleichslogik ist so gebaut, dass **„Sichern“ (Stand 7)** sie für die Vergleichsansicht Quelle ↔ Ziel übernimmt (wie das Job-Modell aus Stand 3).

**Nicht-Ziele (Stand 4)**
- KI-Funktionen Zusammenfassen, Ordner aufräumen, Fehler erklären: folgen als **Stand 4.1** (eigener Plan, gleiche Grundlage).
- Altes Word-Format (.doc), .odt, .rtf, E-Mails, Excel/PowerPoint als Suchinhalt (der Leser kann xlsx/pptx, sie werden aber nicht indiziert – siehe 7).
- Texterkennung, die Dateien verändert (Textebene in archivierte PDFs schreiben).
- Suche nach Bedeutung, Wortformen („Verträge“ findet „Vertrag“), Gewichtung nach Relevanz über die einfache Reihenfolge hinaus (Hauptkonzept „Später“).
- Dateien inhaltlich nebeneinander vergleichen (Textunterschiede) – bleibt „Später“.
- Index-Aktualisierung, während ai.TRI ganz geschlossen ist.

**Anti-Ziele (wäre ein Fehlschlag, auch wenn es technisch läuft)**
- Der Index **verlässt den Rechner** oder geht an eine KI.
- Die Suche verschweigt, was sie **nicht** durchsucht hat (Scans ohne Textebene, unlesbare Dateien) – ein leeres Ergebnis muss ehrlich sein.
- Der Vergleich meldet „fehlt“, obwohl die Datei nur verschoben oder umbenannt ist (Standard).
- Angleichen löscht oder überschreibt etwas ohne Vorschau, ohne Bestätigung oder ohne Rückweg.
- Indizieren macht ai.TRI oder den Rechner spürbar langsam.

## 3. Rahmenbedingungen

Unverändert aus dem Hauptkonzept (3): .NET 10, Avalonia, portabler Ordner, nur freizügige Lizenzen, Deutsch/Englisch über `L.T`/`L.F` und `tools\lang.ps1`, Mac-Portierung im Blick (Plattformaufrufe nur über die Plattformschicht), öffentliches Repository ohne Daten, Pfade oder Namen des Autors.

Zusätzlich gilt für Stand 4:
- **Text aus Dokumenten liest nur der abgeschottete Leseprozess** (`aitri-docreader`, Job Object, Speicher- und Zeitgrenze, Stand 2/3). Der Indexer darf Dokumente nicht im Hauptprozess parsen.
- **Neue Abhängigkeit:** `Microsoft.Data.Sqlite` (MIT) mit der mitgelieferten SQLite-Bibliothek (gemeinfrei), eingebaut mit FTS5. Läuft unter Windows und macOS.
- Archive liegen oft auf **Netzlaufwerken**; Dateisystem-Überwachung ist dort unzuverlässig, Zugriffe können hängen.

## 4. Ansätze

**Suchindex** (entschieden: Konzeptautor, vom Autor überlassen)

| Ansatz | Für | Gegen |
|---|---|---|
| **A – SQLite mit Volltextsuche (FTS5, Trigramm-Zerlegung)** | eine Datei, erprobt, schnell, findet Wortteile („kündig“ → „Kündigungsfrist“), läuft auf Windows und Mac, kleine Abhängigkeit | keine Wortformen ohne Zusatz; Trigramm-Index ist größer als ein Wortindex |
| B – Lucene.NET | deutsche Wortformen, Gewichtung | seit Jahren nur Vorabversion, groß, Index aus vielen Dateien |
| C – Windows-Suche mitbenutzen | kein eigener Index | nur Windows, Netzlaufwerke oft nicht erfasst, keine Kontrolle, gegen Mac-Ziel |

**Gewählt: A.** Einfachste robuste Lösung, hält den Mac-Weg offen; Wortformen lassen sich später ergänzen (zweite FTS-Tabelle mit Wortzerlegung), falls sie fehlen.

**Wann gesucht wird** (entschieden: Autor): standardmäßig mit Index, auf Wunsch ohne.

**Verschobene erkennen** (entschieden: Autor): ja – über Prüfsummen, nur für Dateien gleicher Größe.

**Aufteilung** (entschieden: Autor): Stand 4 = Suche, flache Ansicht, Vergleich; Stand 4.1 = KI-Funktionen.

## 5. Festlegungen

### 5.1 Gemeinsame Grundlage: Listen-Tabs

Heute zeigt jeder Panel-Tab genau **einen echten Ordner**; Befehle bilden Pfade als „Tab-Ordner + Name“. Suchergebnis und flache Ansicht zeigen dagegen Dateien aus **vielen Ordnern**. Stand 4 führt deshalb eine **Listenquelle** ein:

- Ein Tab hat entweder eine **Ordnerquelle** (wie bisher) oder eine **Listenquelle** (Suchergebnis, flache Ansicht). Jeder Eintrag einer Listenquelle kennt seinen **vollständigen Pfad**; Einträge sind über den Pfad eindeutig, nicht über den Namen.
- **Alle Befehle**, die auf Einträgen arbeiten (Ansehen, Bearbeiten, Kopieren, Verschieben, Löschen, Umbenennen, Mehrfach-Umbenennen, Eigenschaften, Kopieren des Pfads, Markieren, Schnellansicht, Rückgängig-Aufzeichnung), nehmen den Pfad des Eintrags statt „Tab-Ordner + Name“. **Kopieren/Verschieben aus einem Listen-Tab** (Entscheidung des Autors): standardmäßig **flach** – alle markierten Dateien landen direkt im Zielordner; gleiche Namen aus verschiedenen Ordnern laufen in den üblichen Konfliktdialog. Der Kopierdialog hat in Listen-Tabs zusätzlich den Schalter **„Ordnerstruktur beibehalten“** (Standard aus): dann kommt jede Datei mit ihrem Pfad relativ zum Ausgangsordner der Suche bzw. der flachen Ansicht an (fehlende Ordner werden angelegt und gehören zur selben Rückgängig-Aktion). Befehle, die einen Zielordner brauchen und keinen haben (z. B. „Neuer Ordner“ in einem Suchergebnis), sind dort nicht verfügbar und sagen warum.
- **Neue Spalte „Ordner“** (relativer Pfad zum Ausgangsordner, sonst voller Ordnerpfad), sortier- und ausblendbar. In Listen-Tabs standardmäßig sichtbar, in Ordner-Tabs nicht wählbar.
- **„Gehe zu Ordner“** (Standard Strg+Bild↑ bzw. Enter auf dem Eintrag mit Umschalt – genaue Taste: Umsetzer) öffnet den Ordner des Eintrags mit dem Cursor auf der Datei, im selben Panel als neuer Tab.
- Tab-Titel: „Suche: <Begriff>“ bzw. „Flach: <Ordnername>“. Listen-Tabs werden beim Beenden **nicht** wiederhergestellt (Sitzung merkt sich nur Ordner-Tabs).
- Typ-Filter, Filterzeile, Sortierung und Markieren wirken in Listen-Tabs wie gewohnt.
- Gelöschte, verschobene oder umbenannte Einträge verschwinden aus dem Listen-Tab bzw. werden nachgeführt, wenn ai.TRI selbst die Änderung ausführt; Änderungen durch andere Programme erscheinen erst beim Neuladen (Strg+R führt Suche bzw. Einlesen erneut aus).

### 5.2 Suchindex

**Suchorte.** In den Einstellungen (neue Gruppe „Suche“) eine Liste von Ordnern, die indiziert werden. ai.TRI schlägt die Archivordner der Belegeingang-Jobs von selbst vor (einmaliger Hinweis, nicht automatisch hinzugefügt). Unterordner werden mit erfasst; Ausschlüsse je Suchort sind möglich (Ordnerliste). Verknüpfungen, Junctions und symbolische Links werden **nicht** verfolgt; versteckte und Systemordner werden übersprungen (Schalter, Standard an). Sucht der Nutzer in einem Ordner ohne Index, bietet die Suche an: „Für diesen Ordner einen Index anlegen“ und sucht bis dahin ohne Index.

**Was in den Index kommt.**
- Für **alle Dateien** der Suchorte: Pfad, Name, Erweiterung, Größe, Änderungsdatum, Attribute (damit Name-, Größe-, Datum-Suche auch ohne Everything schnell ist).
- Für **PDF und .docx** zusätzlich der **Text** (Grenzen: höchstens 2 000 Seiten und 5 Mio. Zeichen je Datei; mehr wird abgeschnitten und als „gekürzt“ vermerkt). Seitenumbrüche bleiben erhalten, damit Treffer eine **Seitenzahl** haben. .docx hat keine Seiten: Fundstelle ohne Seitenzahl.
- Je Datei ein **Zustand**: indiziert · ohne Textebene (Scan) · verschlüsselt/geschützt · zu groß · nicht lesbar (mit Grund) · Format nicht unterstützt.

**Wie gelesen wird.** Über den bestehenden abgeschotteten Leseprozess, mit den neuen Grenzen. Für das Indizieren vieler Dateien darf der Leseprozess **mehrere Dateien nacheinander** verarbeiten (Protokoll-Erweiterung: mehrere Anfragen je Prozess, Neustart nach z. B. 200 Dateien, nach einem Fehler und immer nach Überschreiten einer Grenze). Abschottung, Speicher- und Zeitgrenze **je Datei** bleiben unverändert wirksam. Höchstens **2 Leseprozesse** gleichzeitig.

**Aktuell halten.**
- **Erstaufbau** im Hintergrund nach dem Hinzufügen eines Suchorts, mit Fortschritt in der Statuszeile („Index: 1.240 von 8.300“), anhaltbar, mit niedriger Priorität. Suchen ist währenddessen möglich (Hinweis „Index noch unvollständig“).
- **Während ai.TRI läuft:** Dateisystem-Überwachung der Suchorte (rekursiv), gebündelt; geänderte Dateien werden neu gelesen, gelöschte entfernt, umbenannte nachgeführt.
- **Beim Start und alle 15 Minuten** ein Abgleich: Durchlauf über die Ordner, Vergleich von Größe und Änderungszeit mit dem Index (Ordner mit unveränderter Änderungszeit dürfen übersprungen werden, wo das Dateisystem das zuverlässig meldet). Das deckt Netzlaufwerke und Änderungen ab, während ai.TRI geschlossen war.
- **Nicht erreichbarer Suchort** (Netzlaufwerk getrennt, USB abgezogen): Index bleibt erhalten, Treffer daraus werden als „Ort nicht erreichbar“ gekennzeichnet; nichts wird gelöscht, bis der Ort wieder erreichbar ist.

**Mehrere ai.TRI-Prozesse.** Den Index **schreibt immer nur ein Prozess**: das erste geöffnete Hauptfenster übernimmt über eine Sperre (wie `run.lock` des Job-Modells) Erstaufbau, Überwachung und Abgleich; weitere Fenster lesen nur (Suche funktioniert dort normal) und übernehmen das Schreiben, sobald das erste beendet wird. Der Infobereich-Prozess (`--tray`, Stand 3) pflegt den Index in Stand 4 **nicht** (Abschnitt 8); was er ablegt, holt der Abgleich beim nächsten Fensterstart nach.

**Wo der Index liegt.** Im Einstellungsordner unter `Index\`, **wenn dieser auf einem lokalen Laufwerk liegt**. Liegt der Einstellungsordner auf einem Netz- oder Wechsellaufwerk, liegt der Index im lokalen Programmdatenordner des Benutzers (Windows `%LOCALAPPDATA%\ai.TRI\Index`) – SQLite ist auf Netzlaufwerken nicht verlässlich. Die Einstellungsgruppe „Suche“ zeigt Ort und Größe des Index und hat **„Index löschen“** (je Suchort und gesamt). Der Index ist ein Zwischenspeicher: geht er verloren oder ist er beschädigt, baut ai.TRI ihn neu auf (beschädigte Datei wird umbenannt, nicht still verworfen; Hinweis an den Nutzer).

**Datenschutz.** Der Index enthält den Text der Dokumente und wird so behandelt: nur lokal, nie gesendet, nicht in exportierten Einstellungen, löschbar, Ort sichtbar. Er wird **nicht verschlüsselt** (Schutz über das Benutzerprofil wie die übrigen Einstellungen). Wird ein Suchort entfernt, werden seine Einträge aus dem Index gelöscht.

### 5.3 Suche (Alt+F7)

**Dialog.** Ein Overlay wie die übrigen Dialoge, vollständig per Tastatur:
- **Enthält Text** (Inhalt), **Name** (Muster mit `*`/`?`, Teilwort, oder regulärer Ausdruck – Umschalter), **Größe** (von/bis), **Geändert** (von/bis, auch „letzte 7 Tage“ usw.), **Typ** (alle · Dokumente PDF/Word · Ordner · eigene Endungen), **Attribute**.
- **Wo:** aktueller Ordner (mit Unterordnern, Standard) · alle Suchorte · markierte Ordner.
- **Wie:** „Index verwenden“ (Standard an). Aus = frisch lesen.
- Zuletzt benutzte Suchen als Liste (Pfeil runter), bleiben über Neustarts erhalten (lokal, löschbar).
- Die Felder für Größe, Datum und Typ entsprechen dem vorhandenen Filter (FilterCriteria); dieselbe Logik wird benutzt.

**Suchsprache für „Enthält Text“.**
- Mehrere Wörter: alle müssen vorkommen (in beliebiger Reihenfolge).
- `"genauer Satz"`: Wortfolge.
- `-wort`: darf nicht vorkommen.
- `oder` zwischen zwei Wörtern: eines genügt.
- Groß-/Kleinschreibung und Umlaut-Schreibweisen werden **nicht** unterschieden (ä = ae ist **nicht** gleich; nur Groß/Klein). Wortteile ab 3 Zeichen werden gefunden; kürzere Wörter nur als ganzes Wort.

**Ergebnis.** Treffer erscheinen **laufend** in einem Listen-Tab (5.1) im aktiven Panel mit den Spalten Name, Ordner, Fundstelle (Textausschnitt mit hervorgehobenem Suchwort und Seitenzahl „S. 2“), Größe, Geändert. Reihenfolge zuerst nach Ordner, dann Name (umsortierbar). Eine Kopfzeile zeigt Suchbegriff, Ort, Art (Index/ohne Index), Dauer und Trefferzahl; Esc bzw. „Abbrechen“ stoppt eine laufende Suche, bereits Gefundenes bleibt.

**Ehrlich über Lücken.** Unter den Treffern eine Zeile „N Dateien nicht durchsucht“ mit Aufklappliste nach Grund (Scan ohne Textebene, verschlüsselt, zu groß, Format nicht unterstützt, nicht lesbar, Ort nicht erreichbar, Index noch unvollständig). Für Scans ohne Textebene: **„Text erkennen“** – liest die Scans mit der Texterkennung aus Stand 3 (Tesseract) **nur in den Index**; die Dateien werden **nicht verändert**. Läuft im Hintergrund, anhaltbar, mit Fortschritt; das Ergebnis wird über die Prüfsumme der Datei gemerkt, sodass ein Umbenennen oder Verschieben die Erkennung nicht wiederholt.

**F3 auf einem Treffer** öffnet den Betrachter mit dem Suchbegriff als Suchtext (F7 im Betrachter springt zum nächsten Vorkommen). Für PDF zeigt der Betrachter den gelesenen Text (Betrachter-Fähigkeiten aus Stand 1 bleiben, eine PDF-Seitenansicht ist nicht Teil von Stand 4).

**Ohne Index** läuft die Suche über die Ordner, liest Kandidaten (nach Name/Größe/Datum/Typ vorgefiltert) über den Leseprozess und zeigt Treffer laufend. Dieselben Lücken-Angaben.

**Everything.** Ist Everything installiert und läuft, beantwortet es reine **Namenssuchen außerhalb der Suchorte** (und für Orte ohne Index) sofort; die Inhaltssuche filtert dann nur diese Treffer. Anbindung und Lizenzprüfung wie im Hauptkonzept 5.11 (Umsetzer). Ohne Everything funktioniert alles, nur langsamer.

**Befehlspalette und Tasten.** Neue Befehle mit Suchwörtern: „Suchen“ (Alt+F7), „Flache Ansicht“ (Strg+B), „Ordner vergleichen“ (Umsetzer wählt eine freie Taste, Vorschlag Umschalt+F2), „Gehe zu Ordner des Eintrags“, „Index jetzt aktualisieren“, „Suchorte verwalten“. Mac-Vorlage: Cmd+F für Suchen bleibt wie im Hauptkonzept.

### 5.4 Flache Ansicht (Strg+B)

- Wandelt den aktuellen Ordner-Tab in einen Listen-Tab „Flach: <Ordner>“ mit allen **Dateien** aller Unterordner (Ordner selbst erscheinen nicht). Strg+B noch einmal kehrt zur Ordneransicht zurück (Cursor auf dem Ordner der aktuellen Datei, wo möglich).
- Einlesen im Hintergrund, stückweise sichtbar, **abbrechbar** (Esc); abgebrochen = Teilliste mit Hinweis.
- Gleiche Regeln wie der Index: Links/Junctions nicht verfolgen, versteckte/System nach Einstellung.
- Ziel: 100.000 Dateien lokal einlesbar, Sortieren/Filtern wie im Hauptkonzept (< 200 ms).
- Wird auf einen Ordner mit Suchort-Index angewandt, darf die Liste aus dem Index kommen (sofort), mit anschließendem Abgleich.

### 5.5 Ordnervergleich

**Aufruf.** Befehl „Ordner vergleichen“: vergleicht die aktuellen Ordner des linken und rechten Panels. Optionen (gemerkt):
- **Unterordner einbeziehen** (Standard an).
- **Verschobene erkennen** (Standard an).
- **Inhalt vergleichen** (Standard aus): gleiche Größe und gleiches Datum werden zusätzlich Byte für Byte bzw. über Prüfsumme bestätigt.
- **Zeittoleranz** 2 s (fest) und **„1 Stunde Versatz ignorieren“** (Standard aus; für FAT/exFAT-Datenträger nach Sommerzeitwechsel).
- Ausschlüsse (Namensmuster, z. B. `Thumbs.db`, `desktop.ini`, `~$*`; Vorgabe änderbar).

**Zustände je Eintrag**
| Zustand | Bedeutung |
|---|---|
| gleich | gleicher relativer Pfad, gleiche Größe, Datum innerhalb Toleranz (bei „Inhalt vergleichen“: Inhalt gleich) |
| links neuer / rechts neuer | gleicher Pfad, Datum verschieden |
| verschieden | gleicher Pfad, gleiches Datum, aber Größe bzw. Inhalt verschieden |
| nur links / nur rechts | kein Gegenstück, auch nicht als verschobene Datei |
| verschoben/umbenannt | gleicher Inhalt (Prüfsumme) unter anderem relativem Pfad auf der anderen Seite; zeigt beide Pfade |
| Ordner umbenannt/verschoben | ein ganzer Ordner liegt auf der anderen Seite unter anderem Pfad (siehe unten); **eine** Zeile mit beiden Pfaden, aufklappbar |
| Typ verschieden | links Datei, rechts Ordner (oder umgekehrt) |
| nicht lesbar | Fehler beim Lesen (Grund), auf welcher Seite |

Groß-/Kleinschreibung: Pfade werden nach den Regeln des jeweiligen Dateisystems verglichen (Windows: ohne Unterschied). Unterscheidet sich nur die Schreibweise, gilt das als **umbenannt**.

**Verschobene erkennen.** Nach dem Pfadvergleich bleiben „nur links“ und „nur rechts“. Unter ihnen werden Paare gleicher Größe gesucht; nur deren Inhalt wird gehasht (SHA-256). Gleicher Hash → „verschoben/umbenannt“. Mehrere gleiche Dateien (Dubletten) werden nach Namensähnlichkeit gepaart, Überzählige bleiben „nur links/rechts“ mit Hinweis „Duplikat von …“. Leere Dateien (0 Byte) werden nie als verschoben gepaart.

**Ordner erkennen** (Entscheidung des Autors). Nach der Paarung der Dateien werden die Ordner betrachtet: Stimmen die Dateien eines Ordners links überwiegend (Richtwert ≥ 90 % der Dateien, mindestens 2) mit den Dateien **eines** Ordners rechts überein – gleiche relative Namen innerhalb des Ordners und gleicher Inhalt –, gilt der Ordner als **umbenannt/verschoben**. Die Ergebnisliste zeigt dann **eine** Zeile für den Ordner; aufgeklappt erscheinen die Abweichungen innerhalb (z. B. eine Datei, die zusätzlich geändert wurde). Verschachtelte Fälle werden von oben nach unten aufgelöst: Ist ein Ordner als umbenannt erkannt, gelten seine Unterordner relativ zum neuen Ort. Die Regel „Ordner nur auf einer Seite = eine Zeile“ gilt erst nach dieser Erkennung, damit sie verschobene Dateien nicht verdeckt.

**Ergebnisansicht.** Eine eigene Ansicht über **beide Panels** (wie die geplante Vergleichsansicht von „Sichern“): je Zeile linker relativer Pfad · Zustandssymbol · rechter relativer Pfad, dazu Größe und Datum beider Seiten. Kopfzeile mit Zählern je Zustand; Filter „nur Unterschiede“ (Standard an) und je Zustand. Baum- oder Listenform: Liste mit Ordnerspalte genügt; Ordner, deren Inhalt komplett nur auf einer Seite liegt, erscheinen als **eine** Zeile (aufklappbar). Tastatur: Pfeile, F3 öffnet die Datei der linken bzw. rechten Seite (Tab wechselt die Seite), Esc schließt die Ansicht. Läuft der Vergleich noch, füllt sich die Liste laufend; abbrechbar.

Text-Skizze:
```
 Vergleich  D:\Archiv  ↔  E:\Kopie   (Unterordner, Verschobene erkennen)   312 gleich · 9 Unterschiede
 ─────────────────────────────────────────────────────────────────────────────────────────────
  Links                          Zustand          Rechts
  Verträge\Telekom\Vertrag.pdf    ⇄ verschoben     2024\Telekom Vertrag.pdf
  Rechnungen\R-1043.pdf           ◀ links neuer    Rechnungen\R-1043.pdf
  Steuer\2023.docx                ← nur links
                                  → nur rechts     Fotos\IMG_0042.jpg
```

**Export.** Die Ergebnisliste lässt sich als Text/CSV kopieren oder speichern (Pfade relativ, CSV-Formeln neutralisiert wie im Belegeingang).

### 5.6 Angleichen

- Zweiter Schritt aus der Ergebnisansicht („Angleichen …“). Je Zeile eine **Aktion**: → (nach rechts kopieren), ← (nach links kopieren), ignorieren, löschen (links / rechts), bei „verschoben/umbenannt“ und „Ordner umbenannt/verschoben“: **„Gegenseite gleich benennen/verschieben“** (verschiebt/benennt auf der gewählten Seite um, statt zu kopieren und zu löschen; ein erkannter Ordner wird als **ein** Ordner umbenannt bzw. verschoben, Abweichungen darin werden danach einzeln behandelt).
- **Vorbelegung:** nur links → →; nur rechts → ←; links neuer → →; rechts neuer → ←; verschieden, Typ verschieden, nicht lesbar → ignorieren; verschoben → ignorieren. **Löschen ist nie vorbelegt.** Vorlagen „Rechts wie links“ (Spiegeln: nur rechts → löschen rechts, ausdrücklich wählen) und „Beide ergänzen“ (Standard).
- **Vorschau** mit Zählern (Kopieren →/←, Verschieben, Löschen, Überschreiben, Datenmenge) und der Liste der Aktionen; Ausführen erst nach Bestätigung. Überschreiben und Löschen werden in der Vorschau hervorgehoben.
- **Ausführen über die Warteschlange** als **ein** Auftrag „Angleichen“, der als **eine** Aktion rückgängig gemacht werden kann. Damit das auch für Überschreiben gilt, wird die überschriebene Zieldatei vorher **in den Papierkorb** gelegt (wo es keinen Papierkorb gibt, z. B. Netzlaufwerk: Hinweis in der Vorschau „nicht rückgängig“, Bestätigung nötig). Löschen geht in den Papierkorb (gleiche Regel).
- **Vor jeder Aktion** wird geprüft, ob sich Quelle oder Ziel seit dem Vergleich geändert haben (Größe/Datum); wenn ja, wird der Eintrag übersprungen und im Ergebnis gemeldet.
- Kopieren nutzt den vorhandenen Kopierkern (Teildateien, Konflikte, optionale Prüfsummen-Prüfung). Datum und Attribute werden übernommen.
- Nach dem Angleichen wird der Vergleich für die betroffenen Einträge aktualisiert.

### 5.7 Vergleichskern für „Sichern“

Die Vergleichslogik (Durchlauf, Zustände, Verschobene erkennen, Angleich-Plan) liegt im **Kern ohne Oberfläche** und arbeitet über eine schlanke Schnittstelle für „eine Seite“ (Auflisten, Stat, Lesen für Prüfsumme); Stand 4 liefert nur die Umsetzung für lokale/Netz-Ordner über die Plattformschicht. **Stand 7 übernimmt wie im Hauptkonzept (5.9) den Vergleich des Sicherungskerns (`TargetCompare`) unverändert**, mit dessen Zuständen (Quelle/Ziel, rclone-Prüfsummen). Stand 4 baut deshalb **keine** Sicherungs-Besonderheiten vorsorglich ein (Richtung Quelle → Ziel, MD5/SHA-1 der Cloud, „nur online“); gemeinsam genutzt werden später höchstens die **Ergebnisansicht** und das Zustandssymbol-Schema. Das MCP-Werkzeug „Unterschiede zweier Ordner“ (Stand 5) nutzt den Stand-4-Kern. *(Festlegung des Konzeptautors nach der Umsetzerprüfung: Hauptkonzept 5.9 hat Vorrang.)*

### 5.8 Leistung

- Suche mit Index: erste Treffer < 300 ms, vollständiges Ergebnis < 1 s bei 100.000 indizierten Dateien und 20.000 Dokumenten mit Text (lokaler Index).
- Erstaufbau: Richtwert ≥ 10 Dokumente/s lokal bei durchschnittlichen PDFs; die Oberfläche bleibt bedienbar.
- Vergleich ohne Inhalt: 100.000 Dateien je Seite lokal < 10 s; Prüfsummen nur für Kandidaten.
- Der Selbsttest (`--selftest`) wird um Index-Suche, flache Ansicht und Vergleich mit festen Grenzwerten erweitert.

## 6. Prüfung und Tests

- **Kern:** Index (Aufnahme, Aktualisieren bei Änderung/Löschen/Umbenennen, Abgleich nach Neustart, nicht erreichbarer Ort, beschädigte Datenbank, Grenzen „gekürzt“), Suchsprache (alle Formen aus 5.3, Groß/Klein, kurze Wörter), Ergebnis mit Seitenzahlen, Lücken-Zählung; Listenquelle (Befehle mit Pfaden aus vielen Ordnern, nicht verfügbare Befehle); flache Ansicht (Links/Junctions, Abbruch); Vergleich (alle Zustände, Toleranz, 1-Stunden-Versatz, Groß/Klein-Umbenennung, Verschobene inkl. Dubletten und 0-Byte, umbenannte/verschobene Ordner inkl. verschachtelter und teilweise geänderter, Ausschlüsse); Kopieren aus Listen-Tabs flach und mit Ordnerstruktur (Konflikte gleicher Namen, ein Rückgängig); Angleichen (Vorbelegung, Vorlagen, Prüfung „seither geändert“, ein Rückgängig für alles, Überschreiben über Papierkorb).
- **Leseprozess:** mehrere Dateien je Prozess, Neustart nach Fehler/Grenze, Grenze je Datei wirkt weiterhin.
- **Oberfläche (headless):** Alt+F7 → Suche → Treffer → F3; Strg+B hin und zurück; Vergleich → Filter → Angleichen → Vorschau → Ausführen → Strg+Z; jeder neue Befehl hat Taste oder Paletteneintrag; Bildschirmfotos der neuen Ansichten (hell/dunkel, de/en).
- **Prüfliste** für den Autor (echtes Archiv auf Netzlaufwerk, Everything an/aus, FAT-Stick für Zeitversatz).

## 7. Dem Umsetzer überlassen

- Tabellenaufbau des Index, FTS5-Einstellungen, Ausschnitt-Bildung, Speicherung der Seitengrenzen.
- Genaue Tasten für „Ordner vergleichen“ und „Gehe zu Ordner“ (frei, ohne Konflikt mit beiden Vorlagen).
- Ob xlsx/pptx, die der Leser schon kann, mit wenig Aufwand doch in den Index kommen (dann als Schalter, Standard aus).
- Darstellung der Vergleichsansicht im Detail (eigene Ansicht über beide Panels vs. Tab), solange 5.5 erfüllt ist.
- Wie die Prüfsumme für „Text erkennen“ und für Verschobene gemerkt wird (gemeinsamer Zwischenspeicher erlaubt).
- Zerlegung in Tasks und ob Stand 4 intern in Etappen gebaut wird (z. B. Listen-Tabs + flache Ansicht → Index + Suche → Vergleich + Angleichen).

## 8. Später

- Stand 4.1: KI-Funktionen Zusammenfassen, Ordner aufräumen, Fehler erklären (Hauptkonzept 5.7a).
- Wortformen (deutsche Stammformen), Relevanz-Sortierung, Suche nach Bedeutung.
- Textebene beim „Text erkennen“ auch in die Datei schreiben (verändert archivierte Dateien – eigene Entscheidung).
- Index-Pflege, während ai.TRI geschlossen ist (Infobereich-Job, Job-Modell aus Stand 3).
- .doc/.odt/.rtf, E-Mails als Suchinhalt.
- Dateien inhaltlich nebeneinander vergleichen.

## 9. Entscheidungen und Festlegungen

### Entscheidungen des Autors (2026-12-11)
- Wichtigste Suchinhalte: **PDF und Word**.
- **Standardmäßig mit Index, auf Wunsch ohne.**
- Zusammenfassung der Suche (Suchorte, Aktualisierung, Ort, Lücken, Treffer-Tab) bestätigt („passt so“).
- Ordnervergleich dient dazu, **Differenzen festzustellen und zu identifizieren, einschließlich Unterordnern**; **verschobene und umbenannte Dateien werden erkannt**.
- Zusammenfassung von Vergleich, Angleichen, flacher Ansicht und **Aufteilung 4 / 4.1** bestätigt („passt“).
- Wie es gebaut wird, überlässt der Autor dem Konzeptautor.
- Nach der Umsetzerprüfung: **umbenannte/verschobene Ordner werden als ein Ordner erkannt** (5.5); Kopieren/Verschieben aus Listen-Tabs **flach**, mit Schalter **„Ordnerstruktur beibehalten“** (5.1).

### Festlegungen des Konzeptautors (zur Prüfung)
- Suchindex mit SQLite/FTS5 (Ansatz A).
- Listen-Tabs als gemeinsame Grundlage; Listen-Tabs werden nicht wiederhergestellt.
- Index liegt neben den Einstellungen nur auf lokalem Laufwerk, sonst im lokalen Programmdatenordner; nicht verschlüsselt.
- „Text erkennen“ schreibt nur in den Index, verändert keine Dateien.
- Abgleich beim Start und alle 15 Minuten zusätzlich zur Überwachung.
- Grenzen 2 000 Seiten / 5 Mio. Zeichen je Datei; 2 Leseprozesse gleichzeitig; Leseprozess darf mehrere Dateien verarbeiten.
- Suchsprache (5.3); ä ≠ ae.
- Vergleich: Zustände wie 5.5; Dubletten-Paarung nach Namensähnlichkeit; 0-Byte-Dateien nie „verschoben“.
- Angleichen: Vorbelegung wie 5.6, Löschen nie vorbelegt; Überschreiben über Papierkorb, damit rückgängig machbar.
- Vergleichskern ohne Oberfläche, Grundlage für das MCP-Werkzeug; Stand 7 behält `TargetCompare` (Hauptkonzept 5.9), teilt höchstens die Ansicht.
- Index schreibt nur ein Hauptfenster (Sperre), weitere lesen; Infobereich-Prozess pflegt ihn nicht.
- Leistungsziele 5.8.

### Festlegungen während der Umsetzung (Stand 4)
- **Schon am Ziel (S4-R14):** Beim Kopieren/Verschieben aus einem Listen-Tab entfallen Einträge, die schon in ihrem Zielordner liegen – Verschieben hat nichts zu tun, Kopieren legt kein „Name (2)“ an; die übrigen laufen, eine Meldung nennt die Zahl der ausgelassenen. Liegen alle schon dort: „Quelle und Ziel sind derselbe Ordner“ mit dem ersten Eintrag (und der Zahl der übrigen). Ordner-Tabs unverändert.
- **Angelegte Ordner beim Verschieben (S4-R13):** Mit „Ordnerstruktur beibehalten“ gehören die angelegten Ordner nur zur Rückgängig-Aktion, wenn das Ziel einen Papierkorb hat; sonst wäre die ganze Aktion nicht rücknehmbar (alles oder nichts), die leeren Ordner bleiben dann nach der Rücknahme stehen. Flaches Verschieben zeichnet einen neu angelegten Zielordner weiterhin nicht auf – der Unterschied ist gewollt.
- **Nicht erreichbar auch beim Lesen (Task 6):** Ein Suchort gilt nicht nur dann als „nicht erreichbar“, wenn `Stat` nach 10 s nichts liefert, sondern auch, wenn der Durchlauf 10 s lang keinen Eintrag mehr liest (Netzlaufwerk hängt beim Aufzählen) – dann wird nichts entfernt, die Überwachung endet, der nächste Abgleich prüft erneut. Ein Durchlauf, der einen Ordner nicht (ganz) lesen kann, entfernt darunter nichts, und der Suchort gilt als unvollständig.
- **Anhalten (Task 6):** „Anhalten“ hält das Lesen von Dokumenttext an (laufende Dateien werden fertig gelesen); Abgleich (auch der alle 15 Minuten) und Überwachung laufen weiter, ebenso bei einem langen Rückstau an Dokumenttext – sie halten den Index richtig.
- **Index löschen (Task 6):** „Index löschen“ (je Suchort oder gesamt) löscht Einträge und erkannte Texte; Suchorte, die noch in den Einstellungen stehen, werden danach neu aufgebaut (die Einstellungen sind maßgeblich). Wer den Index nicht mehr will, entfernt den Suchort.
