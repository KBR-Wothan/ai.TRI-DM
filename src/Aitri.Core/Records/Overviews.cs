using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>Eine Spalte einer Übersicht; <see cref="Numeric"/> rechtsbündig.</summary>
    public sealed record ReportColumn(string Name, bool Numeric = false);

    /// <summary>Eine Zeile einer Übersicht: Zellen (fertig formatiert) und – wenn sie auf einen Beleg zeigt – dessen Pfad. <see cref="Total"/>: Summenzeile.</summary>
    public sealed record ReportRow(IReadOnlyList<string> Cells, string? DocPath = null, bool Total = false, bool Warning = false);

    /// <summary>Eine Übersicht als Tabelle: Titel, Spalten, Zeilen und Hinweise (was nicht mitgezählt wurde und warum).</summary>
    public sealed record ReportTable(string Title, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<ReportRow> Rows, IReadOnlyList<string> Notes);

    /// <summary>Zahlungsstand einer Rechnung: offen, bezahlt, unbekannt.</summary>
    public enum PayState { Unknown, Open, Paid }

    /// <summary>Eine Rechnung (bzw. ein Beleg mit Betrag) aus den Belegdaten, für die Übersichten.</summary>
    public sealed record InvoiceRow(string Sha, string Path, string Client, string Type, string Sender, DateOnly? Date, string Number, string CostCenter,
        string Object, string Category, decimal? Amount, string Currency, DateOnly? Due, PayState State, string What)
    {
        public int? Year => Date?.Year;
    }

    /// <summary>Was eine Übersicht zeigt (Auswahl im Übersichtsfenster).</summary>
    public enum OverviewKind
    {
        Invoices, InvoicesBySender, InvoicesByCostCenter, InvoicesByObject, InvoicesByCategory, FixedCosts, Meters, Readings, Consumption, UnitPrice,
        // Stufe E
        OpenItems, AncillaryCosts, Contracts, Taxes, TaxWages, Vehicles, Loans, Health,
    }

    /// <summary>
    /// Übersichten aus den Belegdaten (Konzept „Daten aus Belegen“, Stufe C): Rechnungen (Liste und Langzeitvergleich je Jahr nach Absender,
    /// Kostenstelle, Objekt, Kategorie), Fixkosten (aus Belegen erkannt und aus der eingelesenen Fixkostenliste), Zähler, Ablesungen, Verbrauch
    /// und Arbeitspreis je Jahr. Gepflegt, nicht einmalig erzeugt: jede Übersicht wird aus den gespeicherten Daten neu gerechnet. Rechnet nur
    /// ai.TRI (die KI liest nur ab); jede Zeile mit Beleg zeigt auf ihn. Rein, ohne Datenbank und Oberfläche.
    /// </summary>
    public static partial class Overviews
    {
        /// <summary>Die Belegtypen der Rechnungsübersichten (auch für deren Vorlagen, <see cref="OverviewTemplates"/>).</summary>
        internal static readonly string[] InvoiceTypes = [@"rechnung", @"immobilienrechnung", @"gebuehrenbescheid", @"versorgerabrechnung", @"gesundheitsrechnung", @"fahrzeugbeleg"];
        static readonly string[] NoTransfer = [@"lastschrift", @"bar", @"karte", @"verrechnet"];

        /// <summary>Die Übersichten in der Reihenfolge der Auswahl, mit Namen.</summary>
        public static IReadOnlyList<(OverviewKind Kind, string Name)> Kinds =>
        [
            (OverviewKind.Invoices, L.T("Rechnungen")),
            (OverviewKind.InvoicesBySender, L.T("Rechnungen je Jahr nach Absender")),
            (OverviewKind.InvoicesByCostCenter, L.T("Rechnungen je Jahr nach Kostenstelle")),
            (OverviewKind.InvoicesByObject, L.T("Rechnungen je Jahr nach Objekt")),
            (OverviewKind.InvoicesByCategory, L.T("Rechnungen je Jahr nach Kategorie")),
            (OverviewKind.FixedCosts, L.T("Fixkosten")),
            (OverviewKind.Meters, L.T("Zähler")),
            (OverviewKind.Readings, L.T("Ablesungen")),
            (OverviewKind.Consumption, L.T("Verbrauch je Jahr")),
            (OverviewKind.UnitPrice, L.T("Arbeitspreis je Jahr")),
            (OverviewKind.OpenItems, L.T("Offene Posten")),
            (OverviewKind.AncillaryCosts, L.T("Nebenkosten (BetrKV) je Jahr")),
            (OverviewKind.Contracts, L.T("Verträge und Versicherungen")),
            (OverviewKind.Taxes, L.T("Steuerbescheide")),
            (OverviewKind.TaxWages, L.T("Lohnanteile § 35a je Jahr")),
            (OverviewKind.Vehicles, L.T("Fahrzeugkosten je Jahr")),
            (OverviewKind.Loans, L.T("Darlehen")),
            (OverviewKind.Health, L.T("Gesundheit")),
        ];

        /// <summary>Alles, woraus die Übersichten rechnen.</summary>
        /// <param name="Paid">Belege, denen ein Kontoumsatz bestätigt zugeordnet ist (Stufe F) – sie gelten als bezahlt; null = keine.</param>
        public sealed record Data(IReadOnlyList<DocRecord> Docs, IReadOnlyList<TaskItem> Tasks, IReadOnlyList<MeterInfo> Meters,
            IReadOnlyList<MeterReading> Readings, IReadOnlyList<FixedCost> FixedCosts, IReadOnlyCollection<string>? Paid = null);

        /// <summary>Die Übersicht <paramref name="kind"/> für Mandant <paramref name="client"/> (null = alle) und Zahlungsstand (null = alle; nur Rechnungen).</summary>
        public static ReportTable Build(OverviewKind kind, Data data, string? client, PayState? state)
        {
            ArgumentNullException.ThrowIfNull(data);
            IReadOnlyList<DocRecord> docs = data.Docs.Where(d => client == null || Same(d.Client, client)).ToList();
            List<InvoiceRow> invoices = Invoices(docs, data.Tasks, data.Paid).Where(r => state == null || r.State == state).ToList();
            string title = Kinds.First(k => k.Kind == kind).Name;
            return kind switch
            {
                OverviewKind.Invoices => InvoiceList(title, invoices),
                OverviewKind.InvoicesBySender => ByYear(title, L.T("Absender"), invoices, r => r.Sender),
                OverviewKind.InvoicesByCostCenter => ByYear(title, L.T("Kostenstelle"), invoices, r => r.CostCenter),
                OverviewKind.InvoicesByObject => ByYear(title, L.T("Objekt"), invoices, r => r.Object),
                OverviewKind.InvoicesByCategory => ByYear(title, L.T("Kategorie"), invoices, r => r.Category),
                OverviewKind.FixedCosts => FixedCostTable(title, Invoices(docs, data.Tasks, data.Paid),
                    data.FixedCosts.Where(f => client == null || Same(f.Client, client)).ToList()),
                OverviewKind.Meters => MeterTable(title, docs, data.Meters.Where(m => client == null || Same(m.Client, client)).ToList(), data.Readings),
                OverviewKind.Readings => ReadingTable(title, AllReadings(docs, data.Readings, data.Meters, client)),
                OverviewKind.Consumption => MeterYears(title, docs, consumption: true),
                OverviewKind.UnitPrice => MeterYears(title, docs, consumption: false),
                _ => More(kind, title, docs, data.Tasks, invoices, data.Paid),
            };
        }

        // ---------- Rechnungen ----------

        /// <summary>
        /// Die Rechnungen (Belege mit Betrag der Typen Rechnung, Immobilien-, Versorger-, Gesundheitsrechnung, Gebührenbescheid, Fahrzeugbeleg).
        /// Zahlungsstand: „bezahlt“ laut Beleg, Lastschrift/Karte/bar/verrechnet oder erledigte Zahlungsaufgaben → bezahlt; offene
        /// Zahlungsaufgabe → offen; sonst unbekannt. Ein bestätigt zugeordneter Kontoumsatz (<paramref name="paid"/>, Stufe F) → bezahlt.
        /// </summary>
        public static List<InvoiceRow> Invoices(IEnumerable<DocRecord> docs, IEnumerable<TaskItem> tasks, IReadOnlyCollection<string>? paid = null)
        {
            ILookup<string, TaskItem> paying = Paying(tasks);
            var list = new List<InvoiceRow>();
            foreach (DocRecord d in docs.Where(x => InvoiceTypes.Contains(x.Type)))
            {
                string? V(string k) => d.Fields.FirstOrDefault(f => f.Name == k)?.Value;
                decimal? amount = Dec(V(@"brutto")) ?? (d.Type == @"versorgerabrechnung" ? Dec(V(@"nachzahlung")) : null);
                PayState state = PayStateOf(d, paying, paid);
                string what = V(@"betrkvKostenart") ?? V(@"gebuehrenart") ?? DocTypes.TypeName(d.Type);
                list.Add(new InvoiceRow(d.Sha, d.Path, d.Client, d.Type, Sender(d), Date(V(@"belegdatum")) ?? Date(d.DocDate), V(@"rechnungsnummer") ?? V(@"aktenzeichen") ?? "",
                    Choice(V(@"kostenstelle")), V(@"objekt") ?? V(@"gebaeude") ?? "", Choice(V(@"kategorie")), amount, V(@"waehrung") ?? @"EUR",
                    Date(V(@"faelligAm")), state, what));
            }
            return list.OrderBy(r => r.Date ?? DateOnly.MinValue).ThenBy(r => r.Sender, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        /// <summary>Die Zahlungs- und Ratenaufgaben je Beleg (Prüfsumme) – Grundlage von <see cref="PayStateOf"/>.</summary>
        internal static ILookup<string, TaskItem> Paying(IEnumerable<TaskItem> tasks)
            => tasks.Where(t => t.DocSha != null && t.Rule is @"zahlung" or @"rate").ToLookup(t => t.DocSha ?? "", StringComparer.Ordinal);

        /// <summary>
        /// Zahlungsstand eines Belegs (Regeln siehe <see cref="Invoices"/>): „bezahlt“ laut Beleg, bestätigt zugeordneter Kontoumsatz
        /// (<paramref name="paid"/>) oder Lastschrift/Karte/bar/verrechnet → bezahlt; offene Zahlungsaufgabe → offen; nur erledigte →
        /// bezahlt; „bezahlt: nein“ → offen; sonst unbekannt. Auch für die eigenen Übersichten (<c>@zahlungsstand</c>).
        /// </summary>
        internal static PayState PayStateOf(DocRecord d, ILookup<string, TaskItem> paying, IReadOnlyCollection<string>? paid)
        {
            string? V(string k) => d.Fields.FirstOrDefault(f => f.Name == k)?.Value;
            return V(@"bezahlt") == @"ja" || paid?.Contains(d.Sha) == true || NoTransfer.Contains(V(@"zahlungsart") ?? "") ? PayState.Paid
                : paying[d.Sha].Any(t => t.State != TaskState.Done) ? PayState.Open
                : paying[d.Sha].Any() ? PayState.Paid
                : V(@"bezahlt") == @"nein" ? PayState.Open
                : PayState.Unknown;
        }

        static ReportTable InvoiceList(string title, List<InvoiceRow> rows)
        {
            ReportColumn[] cols =
            [
                new(L.T("Datum")), new(L.T("Absender")), new(L.T("Typ")), new(L.T("Nummer")), new(L.T("Kostenstelle")), new(L.T("Objekt")),
                new(L.T("Kategorie")), new(L.T("Betrag"), true), new(L.T("Stand")), new(L.T("Fällig")),
            ];
            var list = rows.Select(r => new ReportRow(
                [Shown(r.Date), r.Sender, DocTypes.TypeName(r.Type), r.Number, r.CostCenter, r.Object, r.Category, Money(r.Amount, r.Currency), StateName(r.State), Shown(r.Due)],
                r.Path)).ToList();
            var notes = new List<string>();
            AddTotals(list, cols.Length, 7, rows, notes);
            return new ReportTable(title, cols, list, notes);
        }

        /// <summary>Summenzeile je Währung in Spalte <paramref name="at"/>; Rechnungen ohne Betrag als Hinweis.</summary>
        static void AddTotals(List<ReportRow> list, int width, int at, List<InvoiceRow> rows, List<string> notes)
        {
            foreach (var g in rows.Where(r => r.Amount != null).GroupBy(r => r.Currency).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var cells = Enumerable.Repeat("", width).ToArray();
                cells[0] = L.T("Summe");
                cells[at] = Money(g.Sum(r => r.Amount!.Value), g.Key);
                list.Add(new ReportRow(cells, Total: true));
            }
            int missing = rows.Count(r => r.Amount == null);
            if (missing > 0) notes.Add(missing == 1 ? L.T("1 Beleg ohne Betrag ist nicht mitgezählt.") : L.F("{0} Belege ohne Betrag sind nicht mitgezählt.", missing));
        }

        /// <summary>
        /// Langzeitvergleich: je Gruppe (Absender, Kostenstelle …) eine Zeile, je Jahr eine Spalte mit der Summe, rechts die Gesamtsumme;
        /// sortiert nach Summe, unten die Summenzeile. Nur Euro und mit Datum; was fehlt, steht als Hinweis da.
        /// </summary>
        static ReportTable ByYear(string title, string group, List<InvoiceRow> rows, Func<InvoiceRow, string> key)
        {
            var notes = new List<string>();
            List<InvoiceRow> usable = rows.Where(r => r.Amount != null && r.Year != null && r.Currency == @"EUR").ToList();
            int left = rows.Count - usable.Count;
            if (left > 0) notes.Add(L.F("{0} Belege ohne Betrag, Datum oder in anderer Währung als EUR sind nicht mitgezählt.", left));
            List<int> years = Years(usable.Select(r => r.Year!.Value));
            var cols = new List<ReportColumn> { new(group) };
            cols.AddRange(years.Select(y => new ReportColumn(y.ToString(CultureInfo.InvariantCulture), true)));
            cols.Add(new ReportColumn(L.T("Summe"), true));
            var list = new List<ReportRow>();
            foreach (var g in usable.GroupBy(r => Or(key(r)), StringComparer.CurrentCultureIgnoreCase).OrderByDescending(g => g.Sum(r => r.Amount!.Value)))
            {
                var cells = new List<string> { g.Key };
                cells.AddRange(years.Select(y => Num(g.Where(r => r.Year == y).Sum(r => r.Amount!.Value), blankZero: true)));
                cells.Add(Num(g.Sum(r => r.Amount!.Value)));
                list.Add(new ReportRow(cells, g.OrderBy(r => r.Date).Last().Path));
            }
            if (list.Count > 0)
            {
                var total = new List<string> { L.T("Summe") };
                total.AddRange(years.Select(y => Num(usable.Where(r => r.Year == y).Sum(r => r.Amount!.Value), blankZero: true)));
                total.Add(Num(usable.Sum(r => r.Amount!.Value)));
                list.Add(new ReportRow(total, Total: true));
            }
            return new ReportTable(title, cols, list, notes);
        }

        // ---------- Fixkosten ----------

        /// <summary>
        /// Wiederkehrende Kosten: aus den Belegen alles mit Kategorie „wiederkehrend“ oder vom selben Absender zum selben Objekt und Zweck in
        /// mindestens zwei Jahren; dazu die Einträge der eingelesenen Fixkostenliste (gleicher Absender und gleiches Objekt → eine Zeile,
        /// Quelle „Liste + Belege“). Je Zeile: wer, wofür, Objekt, Rhythmus (aus der Liste oder geschätzt aus der Zahl der Belege je Jahr),
        /// letzter Betrag und die Summe je Jahr.
        /// </summary>
        static ReportTable FixedCostTable(string title, List<InvoiceRow> rows, List<FixedCost> listed)
        {
            List<InvoiceRow> usable = rows.Where(r => r.Amount != null && r.Year != null && r.Currency == @"EUR").ToList();
            var groups = usable.GroupBy(r => (Sender: Norm(r.Sender), Object: Norm(r.Object), What: Norm(r.What)))
                .Where(g => g.Any(r => r.Category == Choice(@"wiederkehrend")) || g.Select(r => r.Year).Distinct().Count() >= 2).ToList();
            List<int> years = Years(groups.SelectMany(g => g).Select(r => r.Year!.Value));
            var cols = new List<ReportColumn> { new(L.T("Wer")), new(L.T("Wofür")), new(L.T("Objekt")), new(L.T("Rhythmus")), new(L.T("Betrag zuletzt"), true) };
            cols.AddRange(years.Select(y => new ReportColumn(y.ToString(CultureInfo.InvariantCulture), true)));
            cols.Add(new ReportColumn(L.T("Quelle")));
            var list = new List<ReportRow>();
            var used = new HashSet<FixedCost>();
            foreach (var g in groups.OrderBy(g => g.First().Object, StringComparer.CurrentCultureIgnoreCase).ThenBy(g => g.First().Sender, StringComparer.CurrentCultureIgnoreCase))
            {
                InvoiceRow last = g.OrderBy(r => r.Date).Last();
                FixedCost? match = listed.FirstOrDefault(f => !used.Contains(f) && Norm(f.Who) == g.Key.Sender && Norm(f.Object) == g.Key.Object);
                if (match != null) used.Add(match);
                var cells = new List<string>
                {
                    last.Sender, match is { What.Length: > 0 } ? match.What : last.What, last.Object,
                    match is { Rhythm.Length: > 0 } ? match.Rhythm : Rhythm(g.ToList()), Num(last.Amount!.Value),
                };
                cells.AddRange(years.Select(y => Num(g.Where(r => r.Year == y).Sum(r => r.Amount!.Value), blankZero: true)));
                cells.Add(match != null ? L.T("Liste + Belege") : L.T("Belege"));
                list.Add(new ReportRow(cells, last.Path));
            }
            foreach (FixedCost f in listed.Where(f => !used.Contains(f)))
            {
                var cells = new List<string> { f.Who, f.What, f.Object, f.Rhythm, f.Amount is { } a ? Num(a) : "" };
                cells.AddRange(years.Select(_ => ""));
                cells.Add(L.T("Liste"));
                list.Add(new ReportRow(cells));
            }
            var notes = new List<string>();
            if (listed.Count == 0) notes.Add(L.T("Noch keine Fixkostenliste eingelesen – gezeigt wird, was die Belege als wiederkehrend ausweisen."));
            return new ReportTable(title, cols, list, notes);
        }

        /// <summary>Rhythmus aus der Zahl der Belege je Jahr (Median): ≥ 10 monatlich, ≥ 3 vierteljährlich, 2 halbjährlich, sonst jährlich.</summary>
        static string Rhythm(List<InvoiceRow> rows)
        {
            List<int> perYear = rows.GroupBy(r => r.Year).Select(g => g.Count()).OrderBy(n => n).ToList();
            int median = perYear[perYear.Count / 2];
            return median >= 10 ? L.T("monatlich") : median >= 3 ? L.T("vierteljährlich") : median == 2 ? L.T("halbjährlich") : L.T("jährlich");
        }

        // ---------- Zähler ----------

        /// <summary>Was eine Versorgerabrechnung zu einem Zähler sagt.</summary>
        sealed record Bill(string Meter, DocRecord Doc, DateOnly? From, decimal? Old, DateOnly? To, decimal? New, decimal? Used, string Unit, decimal? Price, int? Year);

        static List<Bill> Bills(IEnumerable<DocRecord> docs)
        {
            var list = new List<Bill>();
            foreach (DocRecord d in docs.Where(x => x.Type == @"versorgerabrechnung"))
            {
                string? V(string k) => d.Fields.FirstOrDefault(f => f.Name == k)?.Value;
                string meter = DocStore.MeterKey(V(@"zaehlernummer") ?? "");
                if (meter.Length == 0) continue;
                DateOnly? to = Date(V(@"ablesedatumNeu")) ?? Date(V(@"leistungBis")) ?? Date(V(@"belegdatum"));
                decimal? old = Dec(V(@"zaehlerstandAlt")), @new = Dec(V(@"zaehlerstandNeu"));
                decimal? used = Dec(V(@"verbrauch")) ?? (old != null && @new != null ? @new - old : null);
                list.Add(new Bill(meter, d, Date(V(@"ablesedatumAlt")), old, Date(V(@"ablesedatumNeu")), @new, used, V(@"einheit") ?? "", Dec(V(@"arbeitspreis")), to?.Year));
            }
            return list;
        }

        /// <summary>Alle Ablesungen: eingelesene und die aus den Versorgerabrechnungen (alt und neu), je Zähler und Tag einmal (Beleg vor Liste).</summary>
        public static List<MeterReading> AllReadings(IEnumerable<DocRecord> docs, IEnumerable<MeterReading> listed, IEnumerable<MeterInfo> meters, string? client)
        {
            HashSet<string>? mine = client == null ? null : meters.Where(m => Same(m.Client, client)).Select(m => DocStore.MeterKey(m.Number)).ToHashSet(StringComparer.Ordinal);
            List<DocRecord> own = docs.Where(d => client == null || Same(d.Client, client)).ToList();
            var all = new Dictionary<(string, DateOnly), MeterReading>();
            foreach (MeterReading r in listed)
                if (mine == null || mine.Contains(DocStore.MeterKey(r.Meter))) all[(DocStore.MeterKey(r.Meter), r.Date)] = r with { Meter = DocStore.MeterKey(r.Meter) };
            foreach (Bill b in Bills(own))
            {
                if (b.From is { } f && b.Old is { } o) all[(b.Meter, f)] = new MeterReading(b.Meter, f, o, @"beleg", b.Doc.Path);
                if (b.To is { } t && b.New is { } n) all[(b.Meter, t)] = new MeterReading(b.Meter, t, n, @"beleg", b.Doc.Path);
            }
            return all.Values.OrderBy(r => r.Meter, StringComparer.Ordinal).ThenBy(r => r.Date).ToList();
        }

        static ReportTable ReadingTable(string title, List<MeterReading> readings)
        {
            ReportColumn[] cols = [new(L.T("Zähler")), new(L.T("Datum")), new(L.T("Stand"), true), new(L.T("seit voriger"), true), new(L.T("Quelle"))];
            var list = new List<ReportRow>();
            int falling = 0;
            foreach (var g in readings.GroupBy(r => r.Meter))
            {
                MeterReading? prev = null;
                foreach (MeterReading r in g)
                {
                    bool down = prev != null && r.Value < prev.Value;
                    if (down) falling++;
                    list.Add(new ReportRow([r.Meter, Shown(r.Date), Num(r.Value, decimals: 0), prev == null ? "" : Num(r.Value - prev.Value, decimals: 0),
                        r.Source == @"beleg" ? L.T("Beleg") : L.T("Liste")], r.DocPath, Warning: down));
                    prev = r;
                }
            }
            var notes = new List<string>();
            if (falling > 0) notes.Add(L.F("{0} Ablesungen sind kleiner als die vorige (Zählertausch oder Lesefehler?) – markiert.", falling));
            if (readings.Count == 0) notes.Add(L.T("Noch keine Ablesungen – sie kommen aus Versorgerabrechnungen und aus der eingelesenen Zählerliste."));
            return new ReportTable(title, cols, list, notes);
        }

        static ReportTable MeterTable(string title, IReadOnlyList<DocRecord> docs, List<MeterInfo> meters, IReadOnlyList<MeterReading> listed)
        {
            List<Bill> bills = Bills(docs);
            var byKey = meters.ToDictionary(m => DocStore.MeterKey(m.Number), StringComparer.Ordinal);
            foreach (Bill b in bills)
                if (!byKey.ContainsKey(b.Meter))
                {
                    string? V(string k) => b.Doc.Fields.FirstOrDefault(f => f.Name == k)?.Value;
                    byKey[b.Meter] = new MeterInfo(b.Meter, b.Doc.Client, V(@"objekt") ?? V(@"gebaeude") ?? "", "", b.Unit, Sender(b.Doc), V(@"vertragskonto") ?? "", "", "");
                }
            List<MeterReading> readings = AllReadings(docs, listed, meters, null);
            ReportColumn[] cols =
            [
                new(L.T("Zähler")), new(L.T("Objekt")), new(L.T("Medium")), new(L.T("Art")), new(L.T("Versorger")), new(L.T("Vertragskonto")),
                new(L.T("Einheit")), new(L.T("Letzte Ablesung")), new(L.T("Stand"), true), new(L.T("Quelle")),
            ];
            var list = new List<ReportRow>();
            foreach (var (key, m) in byKey.OrderBy(kv => kv.Value.Object, StringComparer.CurrentCultureIgnoreCase).ThenBy(kv => kv.Key, StringComparer.Ordinal))
            {
                MeterReading? last = readings.Where(r => r.Meter == key).OrderBy(r => r.Date).LastOrDefault();
                bool listedMeter = meters.Any(x => DocStore.MeterKey(x.Number) == key);
                bool billed = bills.Any(b => b.Meter == key);
                string unit = m.Unit.Length > 0 ? m.Unit : bills.Where(b => b.Meter == key).Select(b => b.Unit).FirstOrDefault(u => u.Length > 0) ?? "";
                list.Add(new ReportRow([key, m.Object, m.Medium, m.Kind, m.Supplier, m.Account, unit, Shown(last?.Date), last == null ? "" : Num(last.Value, decimals: 0),
                    listedMeter && billed ? L.T("Liste + Belege") : listedMeter ? L.T("Liste") : L.T("Belege")],
                    bills.Where(b => b.Meter == key).OrderBy(b => b.To).LastOrDefault()?.Doc.Path));
            }
            var notes = new List<string>();
            if (meters.Count == 0) notes.Add(L.T("Noch keine Zählerliste eingelesen – gezeigt werden die Zähler aus Versorgerabrechnungen."));
            return new ReportTable(title, cols, list, notes);
        }

        /// <summary>Verbrauch (Summe) bzw. Arbeitspreis (letzter) je Zähler und Jahr des Abrechnungsendes.</summary>
        static ReportTable MeterYears(string title, IReadOnlyList<DocRecord> docs, bool consumption)
        {
            List<Bill> bills = Bills(docs).Where(b => b.Year != null && (consumption ? b.Used != null : b.Price != null)).ToList();
            List<int> years = Years(bills.Select(b => b.Year!.Value));
            var cols = new List<ReportColumn> { new(L.T("Zähler")), new(L.T("Einheit")) };
            cols.AddRange(years.Select(y => new ReportColumn(y.ToString(CultureInfo.InvariantCulture), true)));
            if (consumption) cols.Add(new ReportColumn(L.T("Änderung zum Vorjahr"), true));
            var list = new List<ReportRow>();
            var notes = new List<string>();
            foreach (var g in bills.GroupBy(b => b.Meter).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                string unit = g.Select(b => b.Unit).FirstOrDefault(u => u.Length > 0) ?? "";
                var cells = new List<string> { g.Key, consumption ? unit : unit.Length > 0 ? L.F("EUR/{0}", unit) : "" };
                var values = years.Select(y =>
                {
                    var inYear = g.Where(b => b.Year == y).OrderBy(b => b.To).ToList();
                    return inYear.Count == 0 ? (decimal?)null : consumption ? inYear.Sum(b => b.Used!.Value) : inYear.Last().Price;
                }).ToList();
                cells.AddRange(values.Select(v => v is { } x ? Num(x, decimals: consumption ? 0 : 4) : ""));
                bool warn = false;
                if (consumption)
                {
                    var present = values.Where(v => v != null).Select(v => v!.Value).ToList();
                    if (present.Count >= 2 && present[^2] != 0)
                    {
                        decimal change = (present[^1] - present[^2]) / present[^2] * 100m;
                        warn = Math.Abs(change) > 30m;   // Konzept: Verbrauch weicht nicht mehr als 30 % vom Vorjahr ab
                        cells.Add(L.F("{0} %", Num(change, decimals: 0)));
                    }
                    else cells.Add("");
                }
                list.Add(new ReportRow(cells, g.OrderBy(b => b.To).Last().Doc.Path, Warning: warn));
            }
            if (consumption && list.Any(r => r.Warning)) notes.Add(L.T("Markiert: Verbrauch weicht mehr als 30 % vom Vorjahr ab – Abrechnung prüfen."));
            if (list.Count == 0) notes.Add(L.T("Noch keine Versorgerabrechnung mit Zählernummer und Verbrauch."));
            return new ReportTable(title, cols, list, notes);
        }

        // ---------- Helfer ----------

        internal static List<int> Years(IEnumerable<int> years)
        {
            var l = years.Distinct().ToList();
            return l.Count == 0 ? [] : Enumerable.Range(l.Min(), l.Max() - l.Min() + 1).ToList();
        }

        internal static string Sender(DocRecord d) => string.IsNullOrWhiteSpace(d.Sender) ? L.T("(Absender unbekannt)") : d.Sender!;

        static string Or(string s) => string.IsNullOrWhiteSpace(s) ? L.T("(ohne)") : s;

        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        static string Norm(string s) => (s ?? "").Trim().ToLowerInvariant();

        /// <summary>Anzeigename eines Auswahlwerts (Kostenstelle, Kategorie); leer bleibt leer.</summary>
        public static string Choice(string? key) => key switch
        {
            null or "" => "",
            @"immobilie" => L.T("Immobilie"),
            @"energie" => L.T("Energie"),
            @"gesundheit" => L.T("Gesundheit"),
            @"privat" => L.T("Privat"),
            @"wiederkehrend" => L.T("Wiederkehrend"),
            @"reparatur" => L.T("Reparatur/Wartung"),
            @"sanierung" => L.T("Sanierung/Projekte"),
            @"sonstiges" => L.T("Sonstiges"),
            _ => key,
        };

        /// <summary>Name des Zahlungsstands.</summary>
        public static string StateName(PayState s) => s switch { PayState.Open => L.T("offen"), PayState.Paid => L.T("bezahlt"), _ => L.T("unbekannt") };

        internal static DateOnly? Date(string? s)
            => s != null && DateOnly.TryParseExact(s.Trim(), @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d : null;

        internal static decimal? Dec(string? s)
            => s != null && decimal.TryParse(s.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal v) ? v : null;

        internal static string Shown(DateOnly? d) => d?.ToString(@"d", CultureInfo.CurrentCulture) ?? "";

        internal static string Num(decimal v, bool blankZero = false, int decimals = 2)
            => blankZero && v == 0 ? "" : v.ToString(@"N" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.CurrentCulture);

        internal static string Money(decimal? v, string currency) => v is { } x ? Num(x) + (currency == @"EUR" ? "" : " " + currency) : "";
    }
}
