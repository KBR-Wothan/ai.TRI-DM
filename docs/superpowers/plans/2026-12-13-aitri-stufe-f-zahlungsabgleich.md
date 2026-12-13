# Stufe F: Kontoumsätze abgleichen – Plan

**Ziel:** Zahlungen digital abgleichen (Konzept „Daten aus Belegen“, Stufe F): CSV-Export des Online-Bankings einlesen, Abgänge mit
Rechnungen abgleichen, bezahlte Rechnungen erkennen und Zahlungsaufgaben schließen. Grenze: auslesen, erinnern, zeigen, exportieren –
kein Buchen, kein Banking.

## Bausteine

1. `BankStatement` (Aitri.Core/Records): CSV/XLSX → `BankTransaction`; Spalten per Namensliste (Commerzbank, Sparkasse, DKB, ING),
   Vorspann überspringen, Soll/Haben, Gläubiger-ID/Mandat aus Spalte oder Verwendungszweck, Schlüssel (SHA-256 aus Konto, Datum, Betrag,
   Gegenseite, Zweck, laufende Nummer) gegen doppeltes Einlesen.
2. `PaymentMatcher`: Treffer mit Sicherheit (sicher: Betrag + Nummer/Gläubiger-ID; wahrscheinlich: Betrag + Name; unsicher: Nummer + Name),
   Zeitfenster, `Unique` für die automatische Zuordnung.
3. `DocStore` Fassung 5: Tabellen `umsatz`, `zuordnung`; `ImportPayments`, `Rematch`, `Payments`, `PaidShas`, `ConfirmPayment`
   (erledigt Zahlungsaufgaben mit Vermerk `[U<id>]`), `RejectPayment` (öffnet sie wieder).
4. `Overviews.Data.Paid` / `Invoices(…, paid)`: bestätigt zugeordnete Belege gelten als bezahlt.
5. `PaymentViews`: Vorschläge, zugeordnet, Abgänge ohne Beleg, Rechnungen ohne Zahlung, alle – als `ReportTable` (Fenster + CSV).
6. Belegfelder `glaeubigerId`, `mandatsreferenz` (alle Typen).
7. Fenster `PaymentsWindow`, Befehl `payments.open`, IUiHost/UiHost, Tests (`PaymentTests`, `TasksWindowTests.Payments_…`), Sprachdateien,
   README, `docs/Pruefliste-Stufe-F.md`.

## Später

FinTS/HBCI (Zugangsdaten beim Nutzer), Kontoauszug-PDFs als Quelle, Gutschriften gegen Erstattungsbelege, Regeln „wiederkehrende
Abbuchung ohne Vertrag“.
