# ai.TRI – Stufe B „Daten aus Belegen“ (Aufgaben und Fristen) Implementation Plan

**Goal:** Aus den in Stufe A gespeicherten Belegdaten leiten Regeln (nicht die KI) Aufgaben und Fristen ab; einfache Tickets mit
Verlauf, Liste mit Filtern, Erinnerung am Symbol im Infobereich, iCal-Export als Zusatz. Jede Frist trägt Fundstelle, Regel und „ohne
Gewähr“; unsichere Fristen werden nie still übernommen. Keine Zuweisung an Personen, keine Boards.

**Spec:** Claude Doc „KI-Funktionen für ai.TRI – Marktrecherche“, Abschnitt „Konzept: Daten aus Belegen“, Stufe B.

## Festlegungen

- **Regeln** (`TaskRules.For`, deterministisch, nur aus den gespeicherten Feldern): zahlung, rate, rechtsbehelf (Frist laut Bescheid,
  sonst Belegdatum + 4 Tage + 1 Monat, Wochenende → Montag; immer unsicher), kuendigung (Termin minus lesbarer Frist), sonderkuendigung,
  vertragsende, einreichen. Schlüssel `<regel>:<sha>[:<datum>]` – eindeutig, so entsteht beim erneuten Speichern kein Doppel.
  Erinnerung 7 Tage vorher (Rechtsbehelf 10, Verträge 30).
- **Unsicher:** ein benutztes Feld mit Sicherheit „low“, Belegdaten „zu prüfen“ oder eine berechnete Frist.
- **Speicher** (`DocStore`, Fassung 2): Tabellen `aufgabe` (Schlüssel, Mandant, Titel, Zustand offen/wartet/erledigt, Fälligkeit,
  Erinnerung, Herkunft regel/hand, Regel, Beleg-SHA, unsicher, Grundlage, Zeitstempel) und `aufgabe_verlauf`. `Save` wendet die Regeln
  in derselben Transaktion an: neu anlegen, nachführen (nur nicht erledigte, mit Vermerk), nicht mehr zutreffende Regeln erledigen,
  Folgebeleg (gleicher Absender + Rechnungsnummer) bezahlt → Zahlung erledigt, Mahnung → Vermerk. Fassung 1 → 2: Tabellen anlegen und
  Aufgaben der vorhandenen Belege ableiten (`Backfill`). Lesen der Aufgaben öffnet schreibend (hebt an), ohne Datei: keine.
- **Oberfläche:** `TasksWindow` (eigenes Fenster neben dem Hauptfenster, eines je Hauptfenster), Befehl `tasks.open` „Aufgaben öffnen“
  (Palette, ohne Taste), `--tasks` beim Start. Filter und Texte in `TaskList` (testbar ohne Oberfläche), iCal in `TaskCalendar`.
- **Infobereich:** liest bei jedem Neulesen `DocStore.Summary(heute)`; überfällig/bald fällig → Zustand „Belege warten“, Tooltipzeile,
  eine Meldung je Änderung (Klick öffnet `--tasks`), Menüeintrag „Aufgaben öffnen“.

## Tasks

1. `TaskRules` + Tests (jede Regel, `Minus`, `NextWorkday`, unsicher). ✓
2. `DocStore` Fassung 2, `DocStore.Tasks.cs` (Lesen, Hand-Aufgaben, Zustand, Notiz, Fälligkeit, Regeln beim Speichern, Backfill) + Tests. ✓
3. `TaskList`, `TaskCalendar` + Tests. ✓
4. `TasksWindow`, `IUiHost.OpenTasksAsync`, Befehl, `--tasks` + Fenstertest. ✓
5. Infobereich (Zustand, Tooltip, Meldung, Menü) + Test. ✓
6. Sprachen (de/en), README, Prüfliste Stufe B. ✓
