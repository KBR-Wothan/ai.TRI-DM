# Plan Stufe D „Bestandsauswertung“ (Konzept „Daten aus Belegen“)

Ziel: die schon abgelegten PDFs (~1.900) nachträglich mit der Cloud-KI auswerten – als eigener, unterbrechbarer Job in Häppchen, mit
Kostenschätzung vor dem Start, eigener Zustimmung und Prüfliste statt direkter Übernahme. Den kostenpflichtigen Lauf startet der Autor.

## Entscheidungen

- **Kein eigener KI-Funktionsschlüssel:** Die Anfrage läuft als `KiFeature.Inbox` mit der Route des gewählten Jobs, aber mit eigener
  Zustimmungs-Kennung `bestand-<Job-Id>` (`BestandRunner.ConsentId`). So gelten Anbieter, Modell und Monatslimit wie im Belegeingang,
  die Zustimmung des Eingangs deckt die Archivtexte aber nicht. Keine Änderung an KI-Einstellungen und -Oberfläche nötig.
- **Eigene, schlanke Anfrage** (`BestandRequest`): nur `absender` + `beleg` (Schema aus Stufe A), kein Name, kein Ordner. Gesendet:
  Dateiname (ohne Pfad), Absenderliste, Text der ersten Seiten; Seitenbilder nur mit „Seitenbilder senden“.
- **Zustand in Belegdaten.db** (Fassung 4): Tabelle `bestand` (je Prüfsumme: Pfad, Dubletten, Größe, Zeichen, Seiten, Stand, Meldung,
  Absender, Belegdaten als JSON, sicher, Kosten) und `beleg_ort` (Mehrfachzuordnung). Jedes Ergebnis wird sofort geschrieben → Abbruch
  verliert nichts, Fortsetzen ohne eigene Merkliste.
- **Dubletten** = gleiche SHA-256. Bei Übernahme alle Pfade als Orte eines Belegs; Dateien werden nie verschoben oder gelöscht.
- **Schätzung** lokal: Textlänge ÷ 3 Zeichen/Token + feste Anweisung (aus der echten Anfrage gemessen), 800 Token Antwort, 1.600 Token
  je Seitenbild; Preis aus `KiPrices`; „passt ins Limit“ kumuliert je Dokument.
- **Sicher** (Sammelübernahme): Prüfung ohne Befund, keine weggefallenen Felder, alle Felder „high“, Absender vorhanden, Typ nicht
  „sonstiges“.
- **Zählerstände**: kein eigener Nachtrag nötig – Stufe C liest Ablesungen live aus übernommenen Versorgerabrechnungen.
- Nicht in D: Batch-API des Anbieters, Bearbeiten einzelner Felder im Fenster, Übernahme als Lernbeispiel.

## Umsetzung

1. `DocStore.Bestand.cs`: Merge, Liste, Ergebnis, Übernahme (`Save` mit Herkunft „bestand“), Stand setzen, Orte, JSON.
2. `Bestand.cs`: `BestandScan`, `BestandEstimate`, `BestandRequest`, `BestandRunner` (Häppchen, Budget, Abbruch, Sperren).
3. `Reports/BestandWindow.cs`, Befehl `bestand.open`, `IUiHost.OpenBestandAsync`.
4. Tests: `BestandTests` (Kern, 23), `TasksWindowTests.Bestand_ProposalsTakeRejectExport` (Fenster).
5. Sprachdateien, README, `docs/Pruefliste-Stufe-D.md`.
