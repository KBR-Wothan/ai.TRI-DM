# Prüfliste Stufe A „Daten aus Belegen“ – Test von Hand

Für den Autor vor dem nächsten Release. Die Prüfliste von Stand 3 ([Pruefliste-Stand-3.md](Pruefliste-Stand-3.md)) gilt weiter; hier
steht nur, was Stufe A dazubringt. Die automatischen Tests senden nie eine Anfrage ins Netz – ob ein echter Anbieter das Schema
annimmt und die Felder gut abliest, zeigt nur dieser Test.

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `DocDataTests`, `ProposalCheckTests`, `FilerTests`). Dann
`build.cmd release`; im Programmordner liegen `Microsoft.Data.Sqlite.dll`, `SQLitePCLRaw.*.dll` und `e_sqlite3.dll`, und der
Release-Lauf meldet keine Datei, die nicht in `THIRD-PARTY-NOTICES.md` steht.

## A. Anfrage und Antwort

- [ ] Mit Anthropic und mit einem lokalen Modell je eine Stromrechnung, einen Gebührenbescheid, eine Handwerkerrechnung und einen
      Versicherungsbrief durch den Belegeingang schicken. Jede Anfrage liefert einen Vorschlag (kein „Antwort hat nicht das erwartete
      Format“). Lehnt ein Anbieter das Schema ab, Fehlermeldung notieren.
- [ ] Belegeingang-Fenster: unter der Begründung steht „Belegdaten: <Typ> · Mandant privat · …“ mit plausiblen Werten (Beträge,
      Datum in deutscher Schreibweise, unsichere Werte mit „(?)“).
- [ ] Eine Rechnung, deren Summe nicht aufgeht (oder ein Beleg an eine Firma): Marke „Belegdaten prüfen“, Zeile nicht „sicher“,
      „Prüfen: …“ nennt den Grund. Im automatischen Ablegen wird sie nicht abgelegt.
- [ ] Zeile von Hand umbenennen: Belegdaten bleiben, Befunde stehen weiter da.
- [ ] Kosten im Verbrauch: Anfragen des Belegeingangs kosten mehr Ausgabe-Tokens als in Stand 3 (Belegdaten) – Größenordnung notieren.

## B. Speichern

- [ ] Freigeben: `Einstellungen\Belegdaten.db` entsteht (bzw. `%APPDATA%\ai.TRI\Belegdaten.db`). Mit einem SQLite-Betrachter
      (z. B. DB Browser for SQLite): Tabelle `beleg` mit SHA-256, Zielpfad, `mandant = privat`, Typ, Absender, Belegdatum; Tabelle
      `feld` mit den Feldern samt Sicherheit, Seite und Fundstelle.
- [ ] Die abgelegte PDF ist unverändert (`Get-FileHash` vor und nach dem Ablegen im Transfer bzw. Archiv gleich).
- [ ] Automatisch abgelegter sicherer Beleg: ebenfalls in der Datenbank.
- [ ] Fenster und Infobereich legen gleichzeitig ab: kein Fehler „database is locked“ (Wartezeit 10 s).
- [ ] Portabler Einstellungsort auf einem Netzlaufwerk: Ablegen funktioniert, `Belegdaten.db-journal` verschwindet nach dem Ablegen.
- [ ] Rückgängig des Ablegens, danach erneut ablegen: ein Datensatz (ersetzt), Pfad aktuell.
