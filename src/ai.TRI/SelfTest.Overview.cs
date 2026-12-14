using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    // Selbsttest „overview“ (Konzept 5.8): eigene Übersichten über 10.000 erzeugte Belege. Siehe SelfTest.
    public static partial class SelfTest
    {
        /// <summary>Messungen des Übersichtstests in der Reihenfolge der Ausgabe, mit fester Grenze in ms (Konzept 5.8).</summary>
        static readonly (string Name, int LimitMs)[] OverviewLimits = { (@"overviewList", 1000), (@"overviewGrouped", 1000), (@"overviewCrosstab", 1000) };

        /// <summary>Feste Zufallssaat: jeder Lauf rechnet über dieselben Belege.</summary>
        const int OverviewSeed = 20261213;

        static readonly string[] OverviewInvoiceTypes = { @"rechnung", @"immobilienrechnung", @"gebuehrenbescheid", @"versorgerabrechnung", @"gesundheitsrechnung", @"fahrzeugbeleg" };

        static readonly string[] OverviewClients = { DocTypes.DefaultClient, @"Musterfirma", @"Mustervermietung" };
        static readonly string[] OverviewCurrencies = { @"EUR", @"EUR", @"EUR", @"CHF" };
        static readonly string[] OverviewCostCenters = { @"immobilie", @"energie", @"gesundheit", @"privat" };
        static readonly string[] OverviewCategories = { @"wiederkehrend", @"reparatur", @"sanierung", @"sonstiges" };

        /// <summary>
        /// Übersichtstest (siehe Klassenbeschreibung): erzeugt <see cref="SelfTestRequest.Count"/> Belege im Speicher und rechnet je eine eigene
        /// Übersicht als Liste, gruppiert und als Kreuztabelle (<see cref="CustomOverviews.Build"/>). Es wird nichts geschrieben außer der
        /// Ausgabedatei; kein Index, keine Datenbank. Exit = Zahl der überschrittenen Grenzen.
        /// </summary>
        public static int RunOverview(SelfTestRequest request)
        {
            List<string> lines;
            try { lines = MeasureOverview(request.Count); }
            catch (InvalidOperationException ex) { return Fail(ex.Message); }
            if (!Write(request, lines)) return ErrorExit;
            return lines.Count(l => !l.EndsWith(" ok", StringComparison.Ordinal));
        }

        static List<string> MeasureOverview(int count)
        {
            var data = new Overviews.Data(MakeDocs(count), [], [], [], [], null);
            var today = new DateOnly(2026, 12, 14);
            string[] invoiceTypes = OverviewInvoiceTypes;

            OverviewDef list = OverviewTemplates.For(OverviewKind.Invoices) ?? throw new InvalidOperationException();
            OverviewDef grouped = new()
            {
                Name = @"Test",
                Types = [.. invoiceTypes],
                Layout = OverviewLayout.Grouped,
                GroupBy = [OverviewFields.Mandant, OverviewFields.Jahr],
                Measures = [new() { Fn = MeasureFn.Count }, new() { Fn = MeasureFn.Sum, Field = OverviewFields.Betrag }],
                Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }],
            };
            OverviewDef cross = OverviewTemplates.For(OverviewKind.InvoicesBySender) ?? throw new InvalidOperationException();

            var times = new Dictionary<string, TimeSpan>(StringComparer.Ordinal)
            {
                [@"overviewList"] = Build(list, data, today),
                [@"overviewGrouped"] = Build(grouped, data, today),
                [@"overviewCrosstab"] = Build(cross, data, today),
            };
            return OverviewLimits.Select(p => Line(p.Name, times[p.Name], p.LimitMs)).ToList();
        }

        /// <summary>Rechnet die Übersicht; ohne Zeilen oder mit Problemen der Beschreibung ist der Test selbst falsch (Fehler statt falscher Zahl).</summary>
        static TimeSpan Build(OverviewDef def, Overviews.Data data, DateOnly today)
        {
            var sw = Stopwatch.StartNew();
            OverviewResult result = CustomOverviews.Build(def, data, null, today);
            TimeSpan elapsed = sw.Elapsed;
            if (result.Problems.Count > 0) throw new InvalidOperationException(result.Problems[0]);
            if (result.Table.Rows.Count == 0) throw new InvalidOperationException(def.Name + @": no rows");
            return elapsed;
        }

        /// <summary>
        /// Belege wie aus der Datenbank: alle Belegtypen (die Rechnungstypen häufiger), drei Mandanten, 50 Absender, 20 Objekte, zwei
        /// Währungen, Daten 2015–2026, Beträge von 1 bis 5.000. Namen und Beträge neutral.
        /// </summary>
        static List<DocRecord> MakeDocs(int count)
        {
            var rnd = new Random(OverviewSeed);
            IReadOnlyList<DocTypeDef> types = DocTypes.Types;
            string[] invoiceTypes = OverviewInvoiceTypes;
            var docs = new List<DocRecord>(count);
            var created = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
            for (int i = 0; i < count; i++)
            {
                string type = rnd.Next(4) == 0 ? types[rnd.Next(types.Count)].Key : invoiceTypes[rnd.Next(invoiceTypes.Length)];
                string client = OverviewClients[rnd.Next(OverviewClients.Length)];
                var date = new DateOnly(2015 + rnd.Next(12), 1 + rnd.Next(12), 1 + rnd.Next(28));
                string day = date.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture);
                var fields = new List<DocField>
                {
                    Field(@"belegdatum", day),
                    Field(@"rechnungsnummer", @"R-" + (1000 + i).ToString(CultureInfo.InvariantCulture)),
                    Field(@"kostenstelle", OverviewCostCenters[rnd.Next(OverviewCostCenters.Length)]),
                    Field(@"kategorie", OverviewCategories[rnd.Next(OverviewCategories.Length)]),
                    Field(@"objekt", @"Objekt " + (1 + rnd.Next(20)).ToString(CultureInfo.InvariantCulture)),
                    Field(@"brutto", (rnd.Next(100, 500_000) / 100m).ToString(@"0.00", CultureInfo.InvariantCulture)),
                    Field(@"waehrung", OverviewCurrencies[rnd.Next(OverviewCurrencies.Length)]),
                };
                string sha = i.ToString(@"x64", CultureInfo.InvariantCulture);
                docs.Add(new DocRecord(sha, FsPath.Combine(@"Rechnungen", @"R-" + (1000 + i).ToString(CultureInfo.InvariantCulture) + @".pdf"), client, type,
                    @"Absender " + (1 + rnd.Next(50)).ToString(@"000", CultureInfo.InvariantCulture), day, "", @"unbekannt", "", @"ki", created, created, fields, [], false));
            }
            return docs;
        }

        static DocField Field(string name, string value) => new() { Name = name, Value = value, Certainty = Certainty.High };
    }
}
