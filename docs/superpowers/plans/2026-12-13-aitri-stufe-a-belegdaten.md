# ai.TRI – Stufe A „Daten aus Belegen“ (Belegdaten) Implementation Plan

**Goal:** Der Belegeingang liest mit derselben KI-Anfrage, die den Namen vorschlägt, strukturierte Belegdaten ab (Belegtyp, gemeinsame
Felder inkl. Mandant, Typfelder der Prio 1–3), ai.TRI prüft sie selbst auf Plausibilität, zeigt sie in der Vorschlagsliste und speichert
sie mit dem Ablegen in einer lokalen SQLite-Datenbank. Nachtrag zu Stand 3 Task 9 (Entscheidung 11.12.2026: „Antwortschema schon in
Stand 3“).

**Spec:** Claude Doc „KI-Funktionen für ai.TRI – Marktrecherche“, Abschnitt „Konzept: Daten aus Belegen“ (Stufe A, Entscheidungen vom
11.12.2026: Mandant-Feld ab Start, nichts in PDFs schreiben, nur SQLite im Einstellungsort, Rechnungen zuerst).

## Festlegungen

- **Schema:** Im Belegeingang (`ContentNamer.Schema(includeFolder: true)`) kommt das Pflichtfeld `beleg` dazu: `typ` (Aufzählung,
  `DocTypes.Types`), `adressat`, `adressatArt` (`person|firma|unbekannt`), `felder` = Liste von `{name (Aufzählung aller Feldschlüssel),
  wert, sicherheit, seite, fundstelle}`. Streng wie bisher (alle Felder Pflicht, keine weiteren). Mehrfach-Umbenennen bleibt unverändert.
- **Anweisung:** „Die KI liest nur ab“ – nie rechnen, umrechnen oder raten; feste Formate (Datum `yyyy-MM-dd`, Beträge mit Punkt, max.
  2 Nachkommastellen, `waehrung` ISO, `nachzahlung` negativ = Guthaben, `raten` als `yyyy-MM-dd=Betrag; …`).
- **Prüfung der Antwort** (`DocDataAnswer.Parse`): falsche Form des Teils → keine Belegdaten + `DataProblem`; der Namensvorschlag gilt
  trotzdem. Einzelne Felder mit unbekanntem Namen, nicht zum Typ passend, doppelt oder mit unbrauchbarem Wert fallen weg (Hinweis).
  Fehlt `beleg` (ältere Antwort), gibt es keine Belegdaten, ohne Hinweis.
- **Plausibilität** (`DocDataCheck`, deterministisch): Brutto = Netto + USt (± 0,02); Fälligkeit ≥ Belegdatum; Leistungszeitraum und
  Ablesungen in Reihenfolge; Zählerstand steigt; Verbrauch = Differenz (± 1); Firma als Adressat → „Mandant prüfen“. Jeder Befund setzt
  `NeedsReview`. Niedrige Sicherheit wird nur genannt.
- **Vorschlag:** `Proposal.Data`/`DataProblem`; `ProposalCheck.Check`/`Recheck` prüfen und setzen bei Befund oder Problem
  `Marks.DataCheck` (nicht in den „sicheren“ Marken → nie sicher, nie automatisch abgelegt).
- **Mandant:** Feld in jedem Datensatz, Vorgabe `privat`; Firmenbelege werden markiert, nie umgehängt.
- **Speicher:** `DocStore` = `<Einstellungsort>\Belegdaten.db` (Microsoft.Data.Sqlite), Tabellen `beleg` (SHA-256 eindeutig, Pfad,
  Mandant, Typ, Absender, Belegdatum, Adressat, Job, Quelle, Befunde, Zeiten) und `feld`; `user_version` = 1, neuere Fassung wird nie
  geändert; Rollback-Journal (kein WAL, Netzlaufwerk), `busy_timeout` 10 s, keine offene Verbindung. Gespeichert in `Filer.Bookkeep`
  nach dem Verschieben (Freigabe und automatisches Ablegen); Fehler werden wie die übrigen Vermerke als Problem gemeldet.
- **Anzeige:** `DocDataText.Lines` unter der Begründung im Belegeingang-Fenster; Marke „Belegdaten prüfen“.
- **Bewusst nicht in Stufe A:** Bearbeiten der Belegdaten in der Liste, Lernen aus Korrekturen der Daten, Vorjahresvergleich (braucht
  Bestand, Stufe C), Rücknahme des Datensatzes bei Rückgängig (der nächste Ablegen ersetzt ihn), Typfelder Prio 4–6 (Stufe E).

## Tasks

- [x] Task A1: `DocTypes` (Typen, Felder, Namen), `DocData`, `DocDataAnswer` (Schema, Anweisung, Parse, Normalisierung), `DocDataCheck`.
- [x] Task A2: Einbau in `ContentNamer` (Schema, Anweisung, Parse) und `NamingFields`.
- [x] Task A3: `Proposal.Data`, `Marks.DataCheck`, `ProposalCheck`, `TransferStore` (Ergänzen fehlender Werte).
- [x] Task A4: `DocStore` (SQLite), `JobStore.SettingsDir`, `Filer` speichert beim Ablegen; Fenster und Lauf geben die Datenbank mit.
- [x] Task A5: Anzeige im Belegeingang-Fenster, Sprachen (de/en), README, `THIRD-PARTY-NOTICES.md`, Prüfliste.
- [x] Tests: `DocDataTests` (Schema, Anfrage, Parse, Normalisierung, Plausibilität, Anzeige, Transfer.json, Datenbank),
      `ProposalCheckTests.Data_CheckedAttached_ImplausibleOrBrokenNeverSafe`, `FilerTests.File_DataSavedToStore_FileUnchanged`.
