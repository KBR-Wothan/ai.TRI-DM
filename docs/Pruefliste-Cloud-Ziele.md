# Prüfliste: Sicherung auf Cloud-Ziele (Dropbox, OneDrive, Google Drive)

Diese Liste ist für den Test mit **echten Konten**. Die Anmeldung im Browser kann kein automatischer Test ersetzen. Jeder Schritt hat ein Kästchen und das erwartete Ergebnis. Bei Abweichung: Protokoll (Verlauf → „Protokoll …“) und Bildschirmfoto der Meldung aufheben.

Hinweise vorab

- Ein **eigenes, leeres Testkonto** oder einen eigenen Testordner nehmen, nie den einzigen Bestand echter Daten. Als Quelle einen Testordner mit etwa 20 kleinen Dateien in zwei Unterordnern anlegen (Texte, ein paar Bilder, eine Datei über 50 MB).
- Je Anbieter einen eigenen, leeren Zielordner beim Anbieter verwenden (z. B. `Pruefung-Zeitreise` und `Pruefung-Spiegel`), nie die oberste Ebene des Kontos.
- In diese Datei **keine** Kontonamen, Adressen oder echten Ordnernamen eintragen (öffentliches Repository). Eigene Notizen woanders machen.
- Die Abschnitte A bis C gelten je Anbieter; die Abschnitte D bis K betreffen Besonderheiten. Es genügt, die Sonderfälle bei dem Anbieter zu prüfen, für den sie genannt sind.
- Das Programm muss lokal laufen (nicht vom Netzlaufwerk), `tools\rclone.exe` liegt neben der exe.

Anbieter: ☐ Dropbox   ☐ OneDrive privat   ☐ OneDrive geschäftlich   ☐ Google Drive
Programmversion in der Titelleiste: 1.8 ☐

---

## A. Konto verbinden und Ziele einrichten (je Anbieter)

1. ☐ Bereich **Sichern** → **Neu …**: Auftrag „Test“ mit dem Testordner als Quelle anlegen, **Ziel hinzufügen**.
   Erwartet: Assistent mit Art-Auswahl (Lokal, Netz, Dropbox, OneDrive, Google Drive).
2. ☐ Art des Anbieters wählen, **Neues Konto anmelden** (bzw. „Anmelden …“).
   Erwartet: Bei Dropbox und OneDrive (ohne eigene Client-ID) steht vor „Anmelden …“ ein Hinweis, warum der Anbieter im Browser nach „rclone“ fragt. Der Browser öffnet die Anmeldeseite, das Programm zeigt „Bitte im Browser anmelden …“ mit **Abbrechen**; kein Konsolenfenster.
3. ☐ Im Browser anmelden und freigeben.
   Erwartet: Das Programm geht von selbst weiter (OneDrive: siehe Abschnitt E, Google Drive: Abschnitt D).
4. ☐ Ordner beim Anbieter wählen: **Neuer Ordner …** → `Pruefung-Zeitreise`. Danach **Neuer Ordner …** noch einmal mit `pruefung-zeitreise` (andere Schreibweise) und einmal mit `Test?`.
   Erwartet: Der Ordner erscheint und lässt sich wählen; die oberste Ebene des Kontos wird abgelehnt. Der zweite Versuch legt nichts an: „Einen Ordner … gibt es hier schon – er ist jetzt ausgewählt.“, im Baum steht der Ordner nur einmal. `Test?` wird schon im Eingabefenster abgelehnt (unzulässiges Zeichen), der eingegebene Name bleibt stehen.
5. ☐ Ablageart **Mit Zeitreise (empfohlen)**, Verbindungstest (Schritt 5 von 5).
   Erwartet: „Verbindung in Ordnung.“; darüber Ziel, Ablageart, „Name im Auftrag: …“ (Kontoname) und der Hinweis „Der Anbieter kann die Dateien lesen.“; der Knopf heißt **Speichern**.
6. ☐ **Speichern**, Auftrag speichern.
   Erwartet: Auftrag mit Ziel in der Liste, Zustand „noch nie gesichert“; das Ziel heißt wie das Konto (bei einem zweiten Ziel desselben Kontos „… 2“) und lässt sich im Auftragsfenster mit **Umbenennen …** ändern; neben dem Ziel steht „Anbieter kann lesen“.
7. ☐ **Ziel hinzufügen** ein zweites Mal, **mit vorhandenem Konto** verbinden, Ordner `Pruefung-Spiegel`, Ablageart **Spiegel**.
   Erwartet: Es wird nicht erneut im Browser angemeldet. Beim Wählen von „Spiegel“ erscheint „Ein Spiegel ist keine Sicherung …“ und, bei Cloud, der Tipp mit den Leserechten.
8. ☐ **Verbundene Konten …** öffnen.
   Erwartet: Das Konto steht mit seinen beiden Zielen in der Liste; **Abmelden** ist gesperrt oder meldet, dass noch Ziele es nutzen.
9. ☐ Eine Sicherung starten und, solange sie läuft, in einem anderen Auftrag **Ziel hinzufügen** mit dem **vorhandenen** Konto: Ordnerbaum aufklappen, **Neuer Ordner …**, Verbindungstest, Speichern.
   Erwartet: Alles geht, ohne auf die Sicherung zu warten; die Sicherung läuft ungestört weiter. Danach: die Sicherung endet ohne Anmeldefehler, und ein weiterer Lauf mit diesem Konto klappt (die gespeicherte Anmeldung gilt weiter – bei OneDrive besonders darauf achten).
10. ☐ Während die Sicherung läuft, im Assistenten **Anmelden …** (neues Konto) bzw. **Neu anmelden …** wählen.
   Erwartet: Meldung „Eine Sicherung läuft. Anmelden geht erst, wenn sie fertig ist …“ mit Grund und dem Hinweis, dass Ziele mit einem verbundenen Konto, lokale Ziele und Netzlaufwerke auch jetzt gehen; die Eingaben im Assistenten bleiben erhalten.

## B. Läufe mit Zeitreise (je Anbieter)

1. ☐ Das Zeitreise-Ziel wählen, **Probelauf**.
   Erwartet: Fenster „Geplante Änderungen“ mit allen Dateien als neu; beim Anbieter ist **nichts** entstanden (kein Ordner `_archivemanager`, keine Datei).
2. ☐ **Jetzt sichern** (erster Lauf).
   Erwartet: Fortschritt in der Statuszeile, am Ende „in Ordnung“ mit der Zahl der neuen Dateien; beim Anbieter liegen `aktuell\<Quellname>\…`, `versionen`, `_archivemanager` (mit `job.txt`) und `LIESMICH.txt`. Dateien lassen sich im Browser öffnen.
3. ☐ Sofort noch einmal **Jetzt sichern**.
   Erwartet: 0 neu, 0 geändert, 0 gelöscht.
4. ☐ In der Quelle: eine Datei ändern, eine löschen, eine neue anlegen. **Probelauf**, dann **Jetzt sichern**.
   Erwartet: Probelauf nennt 1 neu, 1 geändert, 1 gelöscht, ändert nichts. Der Lauf bringt dasselbe; die alten Fassungen liegen unter `versionen\<Stempel>\…`, `aktuell` hat den neuen Stand.
5. ☐ **Abgleichlauf** auf dem Ziel.
   Erwartet: läuft durch ohne Fehler; meldet keine Abweichungen.
6. ☐ Beim Anbieter eine Datei unter `aktuell` von Hand löschen und eine fremde Datei hineinlegen, dann **Abgleichlauf**.
   Erwartet: Das Protokoll führt beide Abweichungen auf; die gelöschte Datei ist wieder da, die fremde ist weg (oder versioniert).
7. ☐ **Ziel öffnen**.
   Erwartet: Die Webseite des Anbieters öffnet sich, so nah am Zielordner wie der Anbieter es per Adresse zulässt, sonst auf der Startseite.

## C. Abbrechen und Fortsetzen, große erste Sicherung, Drosselung

1. ☐ Eine neue, größere Quelle (einige hundert MB oder mehrere tausend kleine Dateien) in einem dritten Auftrag/Ziel sichern; **Abbrechen** in der Statuszeile nach einigen Sekunden.
   Erwartet: Der Lauf endet als abgebrochen, ohne Fehlerdialog; das Ziel ist nicht kaputt.
2. ☐ **Jetzt sichern** noch einmal.
   Erwartet: Der Lauf setzt fort und überträgt den Rest; Endstand 0 offene Dateien; ein weiterer Lauf meldet 0 neu.
3. ☐ Während des großen Laufs auf Meldungen zu Drosselung (Anbieter bremst, „too many requests“, Wartezeiten) achten.
   Erwartet: Der Lauf wartet und macht von selbst weiter; er scheitert nicht und zeigt keinen rätselhaften Fehlertext. Dauer und beobachtete Wartezeiten notieren.
4. ☐ Während eines Laufs das Programmfenster schließen.
   Erwartet: Rückfrage „Sicherung läuft – abbrechen und beenden?“; nach „Ja“ nächster Start ohne Schaden, Lauf setzt fort.
5. ☐ Während ein Lauf in der Oberfläche läuft: `"CSS ArchiveManager.exe" --cli job Test` in einer Eingabeaufforderung starten.
   Erwartet: Rückgabewert 15 (läuft bereits), nichts wird verändert.

## D. Google Drive: eigene Client-ID

Die gemeinsame Client-ID von rclone wird 2026 eingestellt. Der Normalweg ist deshalb eine **eigene** Client-ID.

1. ☐ Im Assistenten Google Drive wählen.
   Erwartet: Die Anleitung (Google-Cloud-Projekt, Drive-API aktivieren, Zustimmungsbildschirm „Extern“, Client-ID vom Typ Desktop) ist sofort sichtbar, mit Feldern für Client-ID und Clientschlüssel.
2. ☐ Der Anleitung folgen und den Status der App auf **„In Produktion“** setzen (im Status „Testen“ läuft die Anmeldung nach 7 Tagen still ab).
   Erwartet: Client-ID und -schlüssel lassen sich eintragen; die Anmeldung im Browser gelingt (ggf. mit Hinweis „nicht verifizierte App“, den man bei der eigenen App bestätigt).
3. ☐ Ohne Eintrag auf „Weiter“ gehen.
   Erwartet: Das Programm verlangt die Client-ID oder bietet „Trotzdem ohne eigene Client-ID weiter …“ mit der rclone-Warnung (gemeinsame ID wird eingestellt, Drosselung). Diesen Weg nur zum Ansehen der Meldung gehen und dann abbrechen.
4. ☐ Nach der Anmeldung Verbindungstest und ein Lauf wie in Abschnitt B.
   Erwartet: wie bei den anderen Anbietern.

## E. OneDrive: Fragen nach der Anmeldung

1. ☐ Neues Konto anmelden (privat), danach (geschäftlich) mit einem Firmenkonto, falls vorhanden.
   Erwartet: Nach der Browser-Anmeldung fragt das Programm, welches Laufwerk gesichert werden soll („Ist es das richtige?“ bzw. Laufwerksauswahl); beim Privatkonto ist es typischerweise eines, beim Firmenkonto können mehrere erscheinen (z. B. OneDrive und Bibliotheken). Die Fragen sind verständlich formuliert, nicht rclone-Rohtext. Notieren, welche Fragen kamen.
2. ☐ Nach dem Widerruf des Zugriffs (Abschnitt G) **Neu anmelden** für dasselbe Konto.
   Erwartet: Die Frage nach dem Laufwerk kommt erneut oder wird mit der früheren Wahl beantwortet; danach läuft derselbe Zielordner weiter, nichts wird neu angelegt.
3. ☐ Firmenkonto, bei dem die IT fremde Programme sperrt (falls vorhanden): Anmeldung versuchen.
   Erwartet: Verständliche Meldung „vom Unternehmen gesperrt“ statt rclone-Fehlertext; `--cli job` endet mit 18.

## F. Abbruch der Anmeldung (je Anbieter)

1. ☐ Beim Anmelden im **Browser** das Fenster schließen oder „Abbrechen/Ablehnen“ wählen.
   Erwartet: Das Programm bleibt bedienbar (nach kurzer Zeit oder nach „Abbrechen“); es meldet „Die Anmeldung ist nicht gelungen.“
2. ☐ Beim Anmelden im **Programm** auf **Abbrechen** klicken, während der Browser noch offen ist.
   Erwartet: „Wird abgebrochen …“, dann zurück im Assistenten; der Browser-Tab ist wirkungslos.
3. ☐ Danach **Verbundene Konten …** öffnen.
   Erwartet: Kein halbes oder neues Konto in der Liste; ein neuer Versuch gelingt.
4. ☐ Bei einem **vorhandenen** Konto **Neu anmelden …** wählen und abbrechen.
   Erwartet: Das Konto bleibt erhalten und wird nicht gelöscht.

## G. Zugriff beim Anbieter entziehen, „Neu anmelden“

1. ☐ Beim Anbieter den Zugriff für rclone/das Programm widerrufen (Dropbox: Kontoeinstellungen → Sicherheit → Verbundene Apps; OneDrive: Microsoft-Kontoseite → Datenschutz/Apps bzw. Firmenportal; Google: Konto → Sicherheit → Drittanbieter-Zugriff). Danach das Zeitreise-Ziel **Jetzt sichern**.
   Erwartet: Der Lauf endet mit **Anmeldung abgelaufen** (rot, Knopf **Neu anmelden**); im Protokoll steht der Grund; beim Ziel wird nichts verändert. `--cli job` endet mit 16.
2. ☐ **Neu anmelden** wählen und im Browser neu anmelden.
   Erwartet: Das Ziel bleibt dasselbe; nach dem nächsten **Jetzt sichern** läuft alles weiter (0 neu bei unveränderter Quelle).
3. ☐ Dasselbe über **Verbundene Konten … → Neu anmelden …**.
   Erwartet: Gleiches Ergebnis.
4. ☐ Mit eigener Client-ID (Dropbox oder OneDrive unter „Erweitert“, Google immer): Zugriff entziehen und **Neu anmelden**.
   Erwartet: Anmeldung gelingt. Bekannte Einschränkung: Ist nach „Anmeldedaten verloren“ (Abschnitt H) die eigene Client-ID eines Dropbox- oder OneDrive-Kontos weg, fällt die erneute Anmeldung auf rclones eingebaute ID zurück; das Konto funktioniert dann, nutzt aber die gemeinsame ID. Bei Google Drive wird die eigene ID erneut verlangt. Vermerken, was passiert.

## H. „Anmeldedaten verloren“ (nur nachstellen, wenn gewünscht)

Hier **nicht** den echten Datenordner löschen und keine Dateien darin von Hand verändern. Nachstellen nur mit einem **Test-Datenordner** (Programm mit `data=<leerer Testordner>` starten, dort ein Testkonto und Testziel einrichten) und darin die Datei `rclone.pass` verschieben.

1. ☐ Erwartet beim Test-Datenordner ohne `rclone.pass`: Alle Cloud-Ziele zeigen **Anmeldung fehlt** mit Knopf **Neu anmelden**; lokale und Netz-Ziele laufen normal weiter; Aufträge, Ziele und Sicherungen bleiben unverändert. `--cli job` endet mit 16.
2. ☐ **Neu anmelden**: Das Konto wird neu angelegt (die alte, unlesbare `rclone.conf` wird als `rclone.conf.verloren-<Stempel>` beiseitegelegt); danach läuft das Ziel weiter und findet seine vorhandenen Dateien wieder.
3. ☐ Abbrechen dieser Neuanmeldung: Das Konto fehlt weiter („Anmeldung fehlt“); Aufträge und Ziele bleiben.

## I. Dateinamen, die der Anbieter nicht zulässt

In der Quelle (je Anbieter) anlegen, soweit Windows es zulässt (ggf. per Eingabeaufforderung mit `\\?\`-Pfad oder aus einem Archivprogramm):

- Dateiname mit **Leerzeichen am Ende** oder **Punkt am Ende**
- Namen mit `#`, `%`, `&`, Umlauten und einem Emoji
- Ein **sehr langer Name** (ca. 200 Zeichen) und ein Pfad über 260 Zeichen
- Dateien nur mit Groß-/Kleinschreibung unterschieden, in verschiedenen Ordnern

1. ☐ **Jetzt sichern**.
   Erwartet: Die Dateien werden übertragen (Umkodierung durch rclone, die der Anbieter verlangt) oder – wo der Anbieter sie ganz ablehnt – als **Warnung** mit Dateiname im Protokoll aufgeführt; der Lauf endet nicht mit Fehler.
2. ☐ **Sofort noch einmal Jetzt sichern**, ohne etwas zu ändern.
   Erwartet: **0 neu, 0 geändert** (keine Datei wird immer wieder neu übertragen); im Protokoll steht der Originalname.
3. ☐ Im Browser des Anbieters ansehen, wie die Namen dort erscheinen; über **Vergleichen …** prüfen, dass die Dateien als „gleich“ gelten.

## J. Google Drive: Namen, die sich nur in der Schreibweise unterscheiden

Google Drive erlaubt doppelte und nur in der Schreibweise unterschiedliche Namen im selben Ordner. Ein regulärer Lauf („Jetzt sichern“) listet das Ziel nicht auf und sieht solche Namen deshalb nicht; erst ein **Abgleichlauf** liest das Ziel ganz (Fall 1). Doppelte Namen in den gesicherten Daten sind dann eine **Warnung**, der Lauf geht weiter. Liegt dagegen der Name einer Quelle selbst mehrfach im Zielordner eines Spiegels, verweigert der Lauf (Fall 2; in der Schlussprüfung dieser Stufe nachgebessert, gilt für Version 1.8.0).

**Fall 1: gleichnamige Einträge in den gesicherten Daten am Ziel** (Zeitreise und Spiegel)

1. ☐ Zuerst einen Lauf machen, damit das Ziel Dateien enthält. Dann im Google-Drive-Webportal im Zielordner (bei Zeitreise: `aktuell\<Quellname>\2025`, bei Spiegel: `<Quellname>\2025`) einen Ordner `Alt` anlegen und daneben einen zweiten Ordner `alt` (Rechtsklick → Neuer Ordner; Google erlaubt beides). In jeden eine kleine Datei hochladen, z. B. `eins.txt` in `Alt`, `zwei.txt` in `alt`. In der Quelle denselben Ordner `Alt` mit einer neuen Datei `neu.txt` anlegen.
2. ☐ **Abgleichlauf** (nicht „Jetzt sichern“ – der reguläre Lauf sieht die doppelten Namen nicht).
   Erwartet: Im Protokoll steht die Warnung „Am Ziel gibt es diesen Namen mehrfach: …“ mit dem Namen; der Lauf geht weiter und endet als Warnung, nicht als Fehler.
3. ☐ Im Webportal nachsehen, wo `neu.txt` liegt und was aus `eins.txt` und `zwei.txt` geworden ist.
   Erwartet: Der Abgleich bringt das Ziel auf den Stand der Quelle (Konzept 5.2a). `neu.txt` liegt in einem der beiden Ordner. Dateien am Ziel, die es in der Quelle nicht gibt (`eins.txt`, `zwei.txt`), nimmt der Abgleich aus dem gesicherten Stand: **bei Zeitreise** verschiebt er sie nach `versionen\<Stempel>\<Quellname>\2025\…` (nichts geht verloren), **beim Spiegel** löscht er sie und führt sie im Protokoll unter „am Ziel korrigiert“ auf. Was rclone wegen des doppelten Namens übergeht, bleibt unverändert liegen. Als Befund melden (Meldungstext, Ordner, Datei): eine Datei, die verschwunden ist, ohne bei Zeitreise in `versionen` zu liegen bzw. beim Spiegel als „am Ziel korrigiert“ im Protokoll zu stehen, oder ein Lauf, der mit Fehler endet.

**Fall 2: der Name einer Quelle mehrfach im Zielordner (nur Spiegel)**

1. ☐ Beim Anbieter im Zielordner des Spiegels zwei Ordner anlegen, deren Namen sich nur in der Schreibweise unterscheiden und dem Namen einer neuen Quelle entsprechen: `fotos` (leer) und `Fotos` mit einer Datei darin. Dann im Auftrag die Quelle `Fotos` neu hinzufügen (neue Quelle für diesen Spiegel).
2. ☐ **Jetzt sichern**.
   Erwartet: Der Lauf **verweigert** ohne Änderung mit der Meldung „Im Zielordner gibt es mehrere Ordner mit dem Namen einer Quelle, nur in der Schreibweise verschieden: Fotos – bitte sie zusammenführen oder einen anderen Zielordner wählen.“ Die Datei in `Fotos` bleibt unangetastet, nichts wird gelöscht oder hineingeschrieben. Wird stattdessen in einen der Ordner geschrieben oder dort gelöscht, als Befund melden.
3. ☐ Den leeren Ordner `fotos` löschen, sodass nur `Fotos` mit der Datei bleibt, und **Jetzt sichern**.
   Erwartet: Der Lauf verweigert weiter ohne Änderung, jetzt mit der Meldung „… nicht leer …“ (bitte leeren oder anderen Zielordner wählen). Erst wenn auch dieser Ordner leer ist oder fehlt, sichert der Lauf in ihn.

## K. Spiegel auf einem Cloud-Ziel

1. ☐ Spiegel-Ziel wählen, **Probelauf**, dann **Jetzt sichern**.
   Erwartet: Beim Anbieter liegen die Dateien als `<Zielordner>\<Quellname>\…`, genau eine Verwaltungsdatei `_ArchiveManager-Spiegel.txt` (lesbarer Text, Deutsch und Englisch), **kein** `aktuell`, **kein** `versionen`. Der Probelauf hat nichts geschrieben.
2. ☐ In der Quelle eine Datei löschen und eine ändern, **Jetzt sichern**.
   Erwartet: Die Datei ist am Ziel **gelöscht** (nicht versioniert), die geänderte ist ersetzt. Im Auftrag mit nur einem Spiegel-Ziel zeigt das Auftragsfenster den Hinweis, dass kein Ziel mit Zeitreise vorhanden ist.
3. ☐ Zielordner beim Anbieter **nur mit Leserechten** an eine zweite Person bzw. ein zweites Konto freigeben und dort ansehen.
   Erwartet: Die Leserin oder der Leser sieht die Kopie wie einen kopierten Quellordner und kann nichts ändern; die Datei `_ArchiveManager-Spiegel.txt` erklärt, dass es eine automatische Lesekopie ist.
4. ☐ Beim Anbieter in der Kopie eine Datei von Hand löschen und eine eigene hineinlegen, dann **Abgleichlauf**.
   Erwartet: Beide Abweichungen stehen im Protokoll als „am Ziel korrigiert“; der Stand entspricht wieder der Quelle.
5. ☐ Einen **zweiten Auftrag** auf denselben Zielordner zeigen lassen (Ziel hinzufügen, derselbe Ordner).
   Erwartet: Das Programm lehnt es beim Speichern ab (Ziel schon in einem anderen Auftrag); bei Umgehung scheitert der Lauf wegen der Bindung, ohne etwas zu ändern.
6. ☐ Ein bestehender, nicht leerer Ordner beim Anbieter mit demselben Namen wie eine Quelle (Spiegel-Erstlauf).
   Erwartet: Der Lauf scheitert ohne Änderung mit der Bitte, den Ordner zu leeren oder einen anderen Zielordner zu wählen.

## L. Vergleichsansicht und „Kopie holen“ am Cloud-Ziel

1. ☐ Zeitreise-Zielzeile wählen, **Vergleichen …**.
   Erwartet: Die Ansicht liest Quelle und Ziel ein (Fortschritt, Abbrechen möglich); zwei Panels zeigen denselben Ordner; Standard „Nur Unterschiede“ → „Keine Unterschiede – das Ziel passt zur Quelle.“ nach einem sauberen Lauf.
2. ☐ In der Quelle eine Datei ändern und eine neue anlegen (ohne zu sichern), **Neu einlesen**.
   Erwartet: Die geänderte Datei „verschieden“, die neue „nur Quelle“; die Zähler unten stimmen.
3. ☐ Auf „Alle“ umschalten; mit Pfeilen, Enter und Rücktaste durch die Ordner gehen.
   Erwartet: Beide Panels wechseln gemeinsam; Ordner zeigen die Zahl ihrer Unterschiede.
4. ☐ Eine Datei der Zielseite markieren, **Kopie holen** (F5), einen **neuen leeren** lokalen Ordner wählen.
   Erwartet: Die Datei liegt dort, mit richtigem Inhalt; Meldung „1 Datei vom Ziel geholt …“ mit „Im Explorer zeigen“; Quelle und Ziel sind unverändert.
5. ☐ Dieselbe Datei noch einmal in denselben Ordner holen.
   Erwartet: Zweite Datei mit „ (2)“ im Namen, die erste ist unangetastet.
6. ☐ Einen Ordner in der Quelle (oder im Ziel) als Ort für „Kopie holen“ wählen.
   Erwartet: Abgelehnt („nicht in einer Quelle und nicht im Ziel“).
7. ☐ Dasselbe (Schritte 1 bis 5) mit dem **Spiegel-Ziel**.
   Erwartet: Das rechte Panel zeigt `<Quellname>` direkt im Zielordner; `_ArchiveManager-Spiegel.txt` taucht nicht auf.
8. ☐ Vergleichen mit abgelaufener Anmeldung (Abschnitt G): Ansicht öffnen.
   Erwartet: Fehler im Fenster „Anmeldung abgelaufen“ mit **Neu anmelden …**.
9. ☐ **Abgleichlauf einreihen** im Vergleich.
   Erwartet: „Abgleichlauf eingereiht …“; nach dem Lauf zeigt „Neu einlesen“ den neuen Stand.

## M. Konto abmelden und Aufräumen

1. ☐ Alle Ziele eines Kontos entfernen (Auftrag bearbeiten → Ziel entfernen bzw. Auftrag **Löschen**).
   Erwartet: Die Sicherungen beim Anbieter bleiben erhalten (die Meldung sagt, wo); die Anmeldung bleibt bestehen.
2. ☐ **Verbundene Konten … → Abmelden** für das Konto ohne Ziel.
   Erwartet: Rückfrage mit dem Hinweis, dass der Zugriff zusätzlich beim Anbieter entzogen werden kann; danach ist das Konto weg und lässt sich neu verbinden.
3. ☐ Zugriff beim Anbieter zusätzlich entziehen und die Testordner beim Anbieter löschen.
4. ☐ Prüfen, dass im Datenordner keine Anmeldedaten im Klartext liegen: `rclone.conf` lässt sich nicht als Text lesen (beginnt mit einer Verschlüsselungskennung), und es steht kein Token darin.

## Ergebnis

Gesamtbewertung je Anbieter: ☐ alles wie erwartet   ☐ Abweichungen (Abschnitt und Schritt notieren)

Abweichungen bitte mit Abschnitt, Schritt und Meldungstext melden (ohne Konto- oder Ordnernamen).
