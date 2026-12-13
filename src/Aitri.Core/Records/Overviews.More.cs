using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Weitere Übersichten (Konzept „Daten aus Belegen“, Stufe E): offene Posten (Rechnung, Mahnung, Zahlung über Nummern verkettet),
    /// Nebenkosten nach BetrKV je Gebäude und Kostenart, Verträge und Versicherungen mit Beitragsentwicklung, Steuerbescheide, Lohnanteile nach
    /// § 35a EStG, Fahrzeugkosten, Darlehen (Tilgungsverlauf) und Gesundheit (eingereicht, erstattet, Eigenanteil). Wie Stufe C: rein, aus den
    /// gespeicherten Belegdaten gerechnet, jede Zeile mit Beleg zeigt auf ihn, ohne Gewähr.
    /// </summary>
    public static partial class Overviews
    {
        static ReportTable More(OverviewKind kind, string title, IReadOnlyList<DocRecord> docs, IReadOnlyList<TaskItem> tasks, List<InvoiceRow> invoices,
            IReadOnlyCollection<string>? paid)
            => kind switch
            {
                OverviewKind.OpenItems => OpenItems(title, docs, Invoices(docs, tasks, paid)),
                OverviewKind.AncillaryCosts => Ancillary(title, docs),
                OverviewKind.Contracts => Contracts(title, docs),
                OverviewKind.Taxes => Taxes(title, docs),
                OverviewKind.TaxWages => TaxWages(title, docs),
                OverviewKind.Vehicles => Vehicles(title, docs),
                OverviewKind.Loans => Loans(title, docs),
                _ => HealthTable(title, docs, tasks),
            };

        static string? V(DocRecord d, string key) => d.Fields.FirstOrDefault(f => f.Name == key)?.Value;

        static DateOnly? DocDay(DocRecord d) => Date(V(d, @"belegdatum")) ?? Date(d.DocDate);

        /// <summary>Langzeitvergleich allgemein: Schlüsselspalten, je Jahr eine Summe, Summe gesamt, Summenzeile.</summary>
        static ReportTable YearTable(string title, string[] keyNames, IEnumerable<(string[] Keys, int Year, decimal Amount, string Path)> items, List<string> notes)
        {
            var rows = items.ToList();
            List<int> years = Years(rows.Select(r => r.Year));
            var cols = keyNames.Select(k => new ReportColumn(k)).ToList();
            cols.AddRange(years.Select(y => new ReportColumn(y.ToString(CultureInfo.InvariantCulture), true)));
            cols.Add(new ReportColumn(L.T("Summe"), true));
            var list = new List<ReportRow>();
            foreach (var g in rows.GroupBy(r => string.Join("\u001f", r.Keys.Select(Norm))).OrderBy(g => string.Join(" ", g.First().Keys), StringComparer.CurrentCultureIgnoreCase))
            {
                var cells = g.First().Keys.Select(Or).ToList();
                cells.AddRange(years.Select(y => Num(g.Where(r => r.Year == y).Sum(r => r.Amount), blankZero: true)));
                cells.Add(Num(g.Sum(r => r.Amount)));
                list.Add(new ReportRow(cells, g.OrderBy(r => r.Year).Last().Path));
            }
            if (list.Count > 0)
            {
                var total = new List<string> { L.T("Summe") };
                total.AddRange(Enumerable.Repeat("", keyNames.Length - 1));
                total.AddRange(years.Select(y => Num(rows.Where(r => r.Year == y).Sum(r => r.Amount), blankZero: true)));
                total.Add(Num(rows.Sum(r => r.Amount)));
                list.Add(new ReportRow(total, Total: true));
            }
            return new ReportTable(title, cols, list, notes);
        }

        // ---------- Offene Posten ----------

        /// <summary>
        /// Nicht bezahlte Rechnungen (offen oder Stand unbekannt) mit ihren Mahnungen: eine Mahnung (Belegtyp Bestellung/Mahnung mit Mahnstufe)
        /// gehört zu einer Rechnung, wenn „zu Rechnung“ oder ihre Rechnungsnummer gleich ist (Leerzeichen und Groß/klein egal). Mahnungen ohne
        /// passende Rechnung stehen für sich. Überfällige (Fälligkeit vor heute) sind markiert. Sortiert nach Fälligkeit.
        /// </summary>
        static ReportTable OpenItems(string title, IReadOnlyList<DocRecord> docs, List<InvoiceRow> invoices)
        {
            static string Key(string? s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            var reminders = docs.Where(d => d.Type == @"bestellung" && Dec(V(d, @"mahnstufe")) is > 0)
                .Select(d => (Doc: d, Ref: Key(V(d, @"bezugRechnung") ?? V(d, @"rechnungsnummer")), Level: Dec(V(d, @"mahnstufe"))!.Value)).ToList();
            DateOnly today = DateOnly.FromDateTime(DateTime.Today);
            ReportColumn[] cols =
            [
                new(L.T("Fällig")), new(L.T("Absender")), new(L.T("Nummer")), new(L.T("Datum")), new(L.T("Betrag"), true), new(L.T("Stand")),
                new(L.T("Mahnungen"), true), new(L.T("Mahnstufe"), true),
            ];
            var list = new List<ReportRow>();
            var usedReminders = new HashSet<DocRecord>();
            foreach (InvoiceRow r in invoices.Where(i => i.State != PayState.Paid).OrderBy(i => i.Due ?? DateOnly.MaxValue).ThenBy(i => i.Date))
            {
                string key = Key(r.Number);
                var mine = key.Length == 0 ? [] : reminders.Where(m => m.Ref == key).ToList();
                foreach (var m in mine) usedReminders.Add(m.Doc);
                bool late = r.Due is { } due && due < today;
                list.Add(new ReportRow(
                    [Shown(r.Due), r.Sender, r.Number, Shown(r.Date), Money(r.Amount, r.Currency), StateName(r.State),
                        mine.Count == 0 ? "" : mine.Count.ToString(CultureInfo.CurrentCulture), mine.Count == 0 ? "" : Num(mine.Max(m => m.Level), decimals: 0)],
                    r.Path, Warning: late || mine.Count > 0));
            }
            foreach (var m in reminders.Where(m => !usedReminders.Contains(m.Doc)))
                list.Add(new ReportRow(
                    [Shown(Date(V(m.Doc, @"faelligAm"))), Sender(m.Doc), V(m.Doc, @"bezugRechnung") ?? V(m.Doc, @"rechnungsnummer") ?? "", Shown(DocDay(m.Doc)),
                        Money(Dec(V(m.Doc, @"brutto")), V(m.Doc, @"waehrung") ?? @"EUR"), L.T("Mahnung ohne Rechnung"), "1", Num(m.Level, decimals: 0)],
                    m.Doc.Path, Warning: true));
            var notes = new List<string> { L.T("Ohne Gewähr: bezahlt ist, was der Beleg, die Zahlungsart, eine erledigte Zahlungsaufgabe oder ein zugeordneter Kontoumsatz ausweist.") };
            return new ReportTable(title, cols, list, notes);
        }

        // ---------- Nebenkosten ----------

        /// <summary>Umlagefähige Kosten (Feld „umlagefähig“ = ja) je Gebäude, Einheit und Kostenart (BetrKV, sonst Gebührenart bzw. Typ) und Jahr.</summary>
        static ReportTable Ancillary(string title, IReadOnlyList<DocRecord> docs)
        {
            var notes = new List<string>();
            var items = new List<(string[] Keys, int Year, decimal Amount, string Path)>();
            int skipped = 0;
            foreach (DocRecord d in docs.Where(d => V(d, @"umlagefaehig") == @"ja"))
            {
                decimal? amount = Dec(V(d, @"brutto"));
                int? year = Date(V(d, @"leistungBis"))?.Year ?? DocDay(d)?.Year;
                if (amount == null || year == null) { skipped++; continue; }
                string kind = V(d, @"betrkvKostenart") ?? V(d, @"gebuehrenart") ?? DocTypes.TypeName(d.Type);
                items.Add(([V(d, @"gebaeude") ?? V(d, @"objekt") ?? "", V(d, @"einheit") ?? "", kind], year.Value, amount.Value, d.Path));
            }
            if (skipped > 0) notes.Add(L.F("{0} umlagefähige Belege ohne Betrag oder Datum sind nicht mitgezählt.", skipped));
            notes.Add(L.T("Jahr = Ende des Leistungszeitraums, sonst Belegdatum. Grundlage der Abrechnung, keine Abrechnung."));
            return YearTable(title, [L.T("Gebäude"), L.T("Einheit"), L.T("Kostenart")], items, notes);
        }

        // ---------- Verträge ----------

        /// <summary>
        /// Je Vertrag (Absender und Vertragsnummer, sonst Absender und Objekt) der jüngste Stand: Beitrag, Zahlweise, Laufzeit, nächster
        /// Kündigungstermin, Kündigungsfrist; dazu der Beitrag je Jahr (jüngster Beleg des Jahres) – die Beitragsentwicklung. Eine Erhöhung
        /// gegenüber dem Vorjahr ist markiert.
        /// </summary>
        static ReportTable Contracts(string title, IReadOnlyList<DocRecord> docs)
        {
            var contracts = docs.Where(d => d.Type == @"vertrag")
                .GroupBy(d => (Norm(Sender(d)), Norm(V(d, @"vertragsnummer") ?? V(d, @"objekt") ?? ""))).ToList();
            List<int> years = Years(contracts.SelectMany(g => g).Select(DocDay).Where(x => x != null).Select(x => x!.Value.Year));
            var cols = new List<ReportColumn>
            {
                new(L.T("Absender")), new(L.T("Vertragsnummer")), new(L.T("Objekt")), new(L.T("Beitrag"), true), new(L.T("Zahlweise")),
                new(L.T("Laufzeit bis")), new(L.T("Kündigungstermin")), new(L.T("Kündigungsfrist")),
            };
            cols.AddRange(years.Select(y => new ReportColumn(y.ToString(CultureInfo.InvariantCulture), true)));
            var list = new List<ReportRow>();
            foreach (var g in contracts.OrderBy(g => Sender(g.First()), StringComparer.CurrentCultureIgnoreCase))
            {
                List<DocRecord> byDate = g.OrderBy(d => DocDay(d) ?? DateOnly.MinValue).ToList();
                DocRecord last = byDate[^1];
                string? Latest(string key) => byDate.Select(d => V(d, key)).LastOrDefault(v => v != null);
                var perYear = years.Select(y => byDate.Where(d => DocDay(d)?.Year == y).Select(d => Dec(V(d, @"beitrag"))).LastOrDefault(b => b != null)).ToList();
                bool raised = false;
                for (int i = 1; i < perYear.Count; i++)
                    if (perYear[i] is { } now && perYear.Take(i).LastOrDefault(b => b != null) is { } before && now > before) raised = true;
                var cells = new List<string>
                {
                    Sender(last), Latest(@"vertragsnummer") ?? "", Latest(@"objekt") ?? "", Dec(Latest(@"beitrag")) is { } b ? Num(b) : "", Latest(@"zahlweise") ?? "",
                    Shown(Date(Latest(@"laufzeitBis"))), Shown(Date(Latest(@"naechsterKuendigungstermin"))), Latest(@"kuendigungsfrist") ?? "",
                };
                cells.AddRange(perYear.Select(b => b is { } x ? Num(x) : ""));
                list.Add(new ReportRow(cells, last.Path, Warning: raised || Latest(@"beitragserhoehung") == @"ja"));
            }
            var notes = new List<string>();
            if (list.Count == 0) notes.Add(L.T("Noch keine Verträge, Policen oder Beitragsrechnungen in den Belegdaten."));
            else notes.Add(L.T("Je Jahr: Beitrag laut jüngstem Beleg des Jahres. ⚠ = Beitrag gestiegen oder Beitragserhöhung angekündigt."));
            return new ReportTable(title, cols, list, notes);
        }

        // ---------- Steuer ----------

        /// <summary>Steuerbescheide: Steuerjahr, Art, Behörde, Steuernummer, festgesetzt, Nachzahlung (−: Erstattung), Vorauszahlung, Einspruch bis.</summary>
        static ReportTable Taxes(string title, IReadOnlyList<DocRecord> docs)
        {
            ReportColumn[] cols =
            [
                new(L.T("Steuerjahr")), new(L.T("Steuerart")), new(L.T("Absender")), new(L.T("Steuernummer")), new(L.T("Bescheid vom")),
                new(L.T("festgesetzt"), true), new(L.T("Nachzahlung (−: Erstattung)"), true), new(L.T("Vorauszahlung"), true), new(L.T("Einspruch bis")),
            ];
            var list = docs.Where(d => d.Type == @"steuerbescheid")
                .OrderBy(d => V(d, @"steuerjahr") ?? "").ThenBy(d => V(d, @"steuerart") ?? "").ThenBy(d => DocDay(d))
                .Select(d => new ReportRow(
                    [V(d, @"steuerjahr") ?? "", TaxName(V(d, @"steuerart")), Sender(d), V(d, @"steuernummer") ?? "", Shown(DocDay(d)),
                        Money(Dec(V(d, @"festgesetzt")), @"EUR"), Money(Dec(V(d, @"nachzahlung")), @"EUR"), Money(Dec(V(d, @"vorauszahlung")), @"EUR"),
                        Shown(Date(V(d, @"widerspruchBis")))], d.Path)).ToList();
            var notes = new List<string>();
            if (list.Count == 0) notes.Add(L.T("Noch keine Steuerbescheide in den Belegdaten."));
            return new ReportTable(title, cols, list, notes);
        }

        static string TaxName(string? key) => key switch
        {
            null => "",
            @"einkommensteuer" => L.T("Einkommensteuer"),
            @"grundsteuer" => L.T("Grundsteuer"),
            @"kfzSteuer" => L.T("Kfz-Steuer"),
            @"gewerbesteuer" => L.T("Gewerbesteuer"),
            @"umsatzsteuer" => L.T("Umsatzsteuer"),
            _ => L.T("sonstige"),
        };

        /// <summary>Lohnanteile (§ 35a EStG, Handwerker und haushaltsnahe Dienste) je Jahr und Absender – für die Steuererklärung.</summary>
        static ReportTable TaxWages(string title, IReadOnlyList<DocRecord> docs)
        {
            var items = docs.Where(d => Dec(V(d, @"lohnanteil")) != null && DocDay(d) != null)
                .Select(d => (Keys: new[] { Sender(d), V(d, @"gebaeude") ?? V(d, @"objekt") ?? "" }, DocDay(d)!.Value.Year, Dec(V(d, @"lohnanteil"))!.Value, d.Path));
            var notes = new List<string> { L.T("Jahr = Belegdatum; maßgeblich für § 35a ist das Jahr der Zahlung. Ohne Gewähr.") };
            return YearTable(title, [L.T("Absender"), L.T("Objekt")], items, notes);
        }

        // ---------- Fahrzeuge ----------

        /// <summary>Kosten je Fahrzeug (Kennzeichen, sonst Objekt) und Kostenart je Jahr; letzter Kilometerstand und HU-Termin als Hinweis.</summary>
        static ReportTable Vehicles(string title, IReadOnlyList<DocRecord> docs)
        {
            List<DocRecord> cars = docs.Where(d => d.Type == @"fahrzeugbeleg").ToList();
            var items = cars.Where(d => Dec(V(d, @"brutto")) != null && DocDay(d) != null)
                .Select(d => (Keys: new[] { V(d, @"kennzeichen") ?? V(d, @"objekt") ?? "", CarCost(V(d, @"fahrzeugkosten")) }, DocDay(d)!.Value.Year, Dec(V(d, @"brutto"))!.Value, d.Path));
            var notes = new List<string>();
            foreach (var g in cars.GroupBy(d => V(d, @"kennzeichen") ?? V(d, @"objekt") ?? "").Where(g => g.Key.Length > 0))
            {
                var parts = new List<string>();
                if (g.Where(d => Dec(V(d, @"kilometerstand")) != null).OrderBy(d => DocDay(d)).LastOrDefault() is { } km)
                    parts.Add(L.F("{0} km am {1}", Num(Dec(V(km, @"kilometerstand"))!.Value, decimals: 0), Shown(DocDay(km))));
                if (g.Select(d => Date(V(d, @"tuevBis"))).Where(x => x != null).Max() is { } hu) parts.Add(L.F("HU bis {0}", Shown(hu)));
                if (g.Select(d => Date(V(d, @"leasingEnde"))).Where(x => x != null).Max() is { } le) parts.Add(L.F("Leasingende {0}", Shown(le)));
                if (parts.Count > 0) notes.Add(g.Key + ": " + string.Join(", ", parts));
            }
            return YearTable(title, [L.T("Fahrzeug"), L.T("Kostenart")], items, notes);
        }

        static string Payer(string? key) => key switch
        {
            null => "",
            @"pkv" => L.T("PKV"),
            @"gkv" => L.T("GKV"),
            @"beihilfe" => L.T("Beihilfe"),
            _ => L.T("keine"),
        };

        static string CarCost(string? key) => key switch
        {
            null => "",
            @"kraftstoff" => L.T("Kraftstoff"),
            @"werkstatt" => L.T("Werkstatt"),
            @"versicherung" => L.T("Versicherung"),
            @"steuer" => L.T("Steuer"),
            @"leasing" => L.T("Leasing"),
            @"pruefung" => L.T("Prüfung (HU/AU)"),
            _ => L.T("Sonstiges"),
        };

        // ---------- Darlehen ----------

        /// <summary>Tilgungsverlauf: je Darlehen (Absender und Vertragsnummer) und Stichtag Rate, Zinsen, Tilgung, Restschuld; je Darlehen eine Zeile mit den Summen.</summary>
        static ReportTable Loans(string title, IReadOnlyList<DocRecord> docs)
        {
            ReportColumn[] cols =
            [
                new(L.T("Darlehen")), new(L.T("Stichtag")), new(L.T("Rate"), true), new(L.T("Zinsen"), true), new(L.T("Tilgung"), true), new(L.T("Restschuld"), true),
            ];
            var list = new List<ReportRow>();
            foreach (var g in docs.Where(d => d.Type == @"darlehenKontoauszug")
                .GroupBy(d => Sender(d) + (V(d, @"vertragsnummer") is { } n ? " " + n : "")).OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                List<DocRecord> rows = g.OrderBy(d => Date(V(d, @"stichtag")) ?? DocDay(d) ?? DateOnly.MinValue).ToList();
                decimal? prev = null;
                foreach (DocRecord d in rows)
                {
                    decimal? rest = Dec(V(d, @"restschuld"));
                    list.Add(new ReportRow(
                        [g.Key, Shown(Date(V(d, @"stichtag")) ?? DocDay(d)), Money(Dec(V(d, @"rate")), @"EUR"), Money(Dec(V(d, @"zinsen")), @"EUR"),
                            Money(Dec(V(d, @"tilgung")), @"EUR"), Money(rest, @"EUR")], d.Path, Warning: rest != null && prev != null && rest > prev));
                    if (rest != null) prev = rest;
                }
                list.Add(new ReportRow([L.F("Summe {0}", g.Key), "", "", Num(rows.Sum(d => Dec(V(d, @"zinsen")) ?? 0)), Num(rows.Sum(d => Dec(V(d, @"tilgung")) ?? 0)),
                    prev is { } p ? Num(p) : ""], Total: true));
            }
            var notes = new List<string>();
            if (list.Count == 0) notes.Add(L.T("Noch keine Darlehens- oder Kontoauszüge mit Restschuld in den Belegdaten."));
            else notes.Add(L.T("⚠ = Restschuld höher als beim vorigen Auszug."));
            return new ReportTable(title, cols, list, notes);
        }

        // ---------- Gesundheit ----------

        /// <summary>
        /// Gesundheitsrechnungen: Datum, Absender, Patient, Betrag, Erstattung durch, Stand (erstattet, eingereicht – auch über die erledigte
        /// Aufgabe „einreichen“ –, offen), erstattet, Eigenanteil (Betrag − erstattet, wenn erstattet bekannt). Summen je Jahr als Hinweis.
        /// </summary>
        static ReportTable HealthTable(string title, IReadOnlyList<DocRecord> docs, IReadOnlyList<TaskItem> tasks)
        {
            var done = new HashSet<string>(tasks.Where(t => t.Rule == @"einreichen" && t.State == TaskState.Done && t.DocSha != null).Select(t => t.DocSha!), StringComparer.Ordinal);
            ReportColumn[] cols =
            [
                new(L.T("Datum")), new(L.T("Absender")), new(L.T("Patient")), new(L.T("Betrag"), true), new(L.T("Erstattung durch")), new(L.T("Stand")),
                new(L.T("erstattet"), true), new(L.T("Eigenanteil"), true),
            ];
            var list = new List<ReportRow>();
            var perYear = new SortedDictionary<int, (decimal Sum, decimal Own)>();
            foreach (DocRecord d in docs.Where(d => d.Type == @"gesundheitsrechnung").OrderBy(d => DocDay(d) ?? DateOnly.MinValue))
            {
                decimal? amount = Dec(V(d, @"brutto")), back = Dec(V(d, @"erstattet"));
                decimal? own = amount != null && back != null ? amount - back : null;
                string state = back != null ? L.T("erstattet") : V(d, @"eingereicht") == @"ja" || done.Contains(d.Sha) ? L.T("eingereicht") : L.T("offen");
                list.Add(new ReportRow([Shown(DocDay(d)), Sender(d), V(d, @"patient") ?? "", Money(amount, @"EUR"), Payer(V(d, @"erstattungsstelle")), state,
                    Money(back, @"EUR"), Money(own, @"EUR")], d.Path, Warning: state == L.T("offen")));
                if (DocDay(d)?.Year is { } y && amount != null)
                {
                    perYear.TryGetValue(y, out var t);
                    perYear[y] = (t.Sum + amount.Value, t.Own + (own ?? 0));
                }
            }
            var notes = perYear.Select(p => L.F("{0}: Rechnungen {1}, Eigenanteil (soweit erstattet) {2}", p.Key, Num(p.Value.Sum), Num(p.Value.Own))).ToList();
            if (list.Count == 0) notes.Add(L.T("Noch keine Gesundheitsrechnungen in den Belegdaten."));
            return new ReportTable(title, cols, list, notes);
        }
    }
}
