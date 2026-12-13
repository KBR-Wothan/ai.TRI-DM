# Prüfliste Stufe B „Aufgaben und Fristen“ – Test von Hand

Für den Autor vor dem nächsten Release. Die Prüflisten von Stand 3 und Stufe A gelten weiter; hier steht nur, was Stufe B dazubringt.
Fristen sind nachrechenbar, aber ohne Gewähr – dieser Test prüft, dass das überall so dasteht.

**Vorbereitung:** `tools\test.ps1` – alle Tests grün (insbesondere `TaskTests`, `TasksWindowTests`, `TrayTests`, `KeyMapTests`,
`InboxCommandsTests`). Eine `Belegdaten.db` aus Stufe A vorher sichern.

## A. Übernahme aus Stufe A

- [ ] ai.TRI mit einer `Belegdaten.db` aus Stufe A starten, Befehlspalette → „Aufgaben öffnen“. Die Datei wird angehoben (Tabellen
      `aufgabe`, `aufgabe_verlauf`, `PRAGMA user_version` = 2); die schon gespeicherten unbezahlten Rechnungen stehen als Aufgaben da.
- [ ] Erneut öffnen: keine doppelten Aufgaben.
- [ ] Eine ältere ai.TRI-Fassung (Stufe A) mit der angehobenen Datei: Belegdaten gehen weiter (`beleg`/`feld` unverändert); eine Fassung
      mit `user_version` < 2 schreibt nichts kaputt.

## B. Regeln

- [ ] Rechnung mit Zahlungsziel, nicht bezahlt: Aufgabe „<Absender>: 119,00 EUR überweisen (Nr. …)“, fällig zum Zahlungsziel; rechts
      „Grundlage: Regel Zahlung: Zahlungsziel … laut Beleg (Seite …: „…“)“.
- [ ] Rechnung mit Lastschrift oder „bezahlt“: keine Aufgabe.
- [ ] Gebührenbescheid mit Raten: je Rate eine Aufgabe; dazu „Bescheid prüfen – Widerspruch bis …“. Ohne Frist im Bescheid: berechnet,
      als „(unsicher)“ markiert, Grundlage nennt Bekanntgabe +4 Tage, 1 Monat, Wochenende, „Feiertage nicht berücksichtigt“ und „Ohne
      Gewähr“. Mit einem echten Bescheid nachrechnen.
- [ ] Steuerbescheid: „Einspruch bis …“.
- [ ] Vertrag/Police mit Kündigungstermin und „3 Monate“: fällig 3 Monate vor dem Termin; unlesbare Frist („siehe AGB“): fällig zum
      Termin, unsicher. Beitragserhöhung: „Sonderkündigung prüfen“, unsicher.
- [ ] Arzt-/Gesundheitsrechnung: Zahlung und „bei der Versicherung einreichen“ (ohne Datum).

## C. Nachführen und Folgebeleg

- [ ] Einen Beleg nach Änderung der Belegdaten erneut ablegen: dieselbe Aufgabe, Verlauf „Nach geänderten Belegdaten nachgeführt.“
- [ ] Erledigte Aufgabe, Beleg erneut ablegen: bleibt erledigt.
- [ ] Kontoauszug oder Zahlungsbestätigung desselben Absenders mit derselben Rechnungsnummer und „bezahlt“: Zahlungsaufgabe der Rechnung
      wird erledigt („Erledigt durch einen Folgebeleg …“). Mahnung zur Rechnung: Vermerk im Verlauf, Aufgabe bleibt offen.

## D. Aufgabenfenster

- [ ] Filter offen / fällig und überfällig / überfällig / erledigt / alle und Mandant wirken; Zähler oben stimmt.
- [ ] F3 bzw. „Beleg ansehen“ öffnet den Beleg im eingestellten Betrachter.
- [ ] Erledigt mit Text im Notizfeld: Verlauf „Zustand: erledigt – <Notiz>“. Wartet, Wieder öffnen, Notiz hinzufügen.
- [ ] Neue Aufgabe mit „24.12.“, „1.2.27“, leer (ohne Datum); unlesbares Datum → Meldung, nichts angelegt. „Fälligkeit setzen“ ändert
      Fälligkeit und Erinnerung.
- [ ] Englische Oberfläche: Texte englisch, Datumsformat der Kultur.
- [ ] Bildschirmleser (Erzähler): Liste, Filter und Mandant werden benannt; Zugriffstasten (Alt+E, Alt+W …) gehen.

## E. Infobereich und Kalender

- [ ] Infobereich mit einer überfälligen Aufgabe: Symbol „Belege warten“, Tooltip „1 Aufgabe überfällig“, eine Meldung „Aufgaben und
      Fristen: …“ – Klick öffnet das Aufgabenfenster. Erneutes Neulesen meldet nicht noch einmal; erledigt → Symbol ruhend.
- [ ] Menü des Infobereichs → „Aufgaben öffnen“ startet ai.TRI mit dem Aufgabenfenster (`--tasks`).
- [ ] „iCal exportieren …“: `.ics` in Outlook und in Google Kalender importieren – ganztägige Termine zum Fälligkeitstag, Erinnerung
      am Erinnerungstag, Beschreibung mit Grundlage und Belegpfad; Umlaute korrekt. Erneuter Export ersetzt (gleiche UID) statt zu
      verdoppeln (Outlook: beim Import prüfen).
