using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Eingebaute Übersichten als Vorlage für eigene (Konzept Stand 5, 5.5): genau die fünf Rechnungsübersichten lassen sich mit den
    /// Bausteinen beschreiben. „Rechnungen“ = Liste der sechs Rechnungstypen mit den Spalten der eingebauten Liste und Summen je Währung;
    /// „Rechnungen je Jahr nach …“ = Kreuztabelle Absender/Kostenstelle/Objekt/Kategorie × Jahr, Summe des Betrags, absteigend nach der
    /// Summe. Für Belege in EUR mit Datum rechnet die Kopie dieselben Zahlen wie das Original; was das Original mit Hinweis weglässt
    /// (andere Währungen, ohne Datum), zeigt die Kopie zusätzlich getrennt bzw. unter „(ohne Angabe)“.
    /// </summary>
    public static class OverviewTemplates
    {
        /// <summary>Lässt sich die eingebaute Übersicht als eigene kopieren?</summary>
        public static bool CanCopy(OverviewKind k) => k is OverviewKind.Invoices or OverviewKind.InvoicesBySender or OverviewKind.InvoicesByCostCenter
            or OverviewKind.InvoicesByObject or OverviewKind.InvoicesByCategory;

        /// <summary>Name einer Kopie (eingebaute wie eigene Übersicht): „Kopie von {Name}“ – eine Regel für alle Kopien.</summary>
        public static string CopyName(string name) => L.F("Kopie von {0}", name);

        /// <summary>Eine neue, eigenständige Beschreibung als Kopie der eingebauten Übersicht; null, wenn sie sich nicht kopieren lässt.</summary>
        public static OverviewDef? For(OverviewKind k)
        {
            if (!CanCopy(k)) return null;
            string name = Overviews.Kinds.First(x => x.Kind == k).Name;
            var def = new OverviewDef
            {
                Name = CopyName(name),
                Description = L.F("Kopie der eingebauten Übersicht „{0}“.", name),
                Types = [.. Overviews.InvoiceTypes],
                Totals = true,
            };
            if (k == OverviewKind.Invoices)
            {
                def.Layout = OverviewLayout.List;
                def.Columns =
                [
                    OverviewFields.Datum, OverviewFields.Absender, OverviewFields.Typ, OverviewFields.Nummer, @"kostenstelle", OverviewFields.Objekt,
                    @"kategorie", OverviewFields.Betrag, OverviewFields.Zahlungsstand, @"faelligAm",
                ];
                def.Sort = [new() { By = OverviewFields.Datum }, new() { By = OverviewFields.Absender }];
                return def;
            }
            def.Layout = OverviewLayout.Crosstab;
            def.GroupBy =
            [
                k switch
                {
                    OverviewKind.InvoicesBySender => OverviewFields.Absender,
                    OverviewKind.InvoicesByCostCenter => @"kostenstelle",
                    OverviewKind.InvoicesByObject => OverviewFields.Objekt,
                    _ => @"kategorie",
                },
            ];
            def.ColumnsBy = OverviewFields.Jahr;
            def.Measures = [new() { Fn = MeasureFn.Sum, Field = OverviewFields.Betrag }];
            def.Sort = [new() { By = OverviewDef.ByMeasure, Desc = true }];
            return def;
        }
    }
}
