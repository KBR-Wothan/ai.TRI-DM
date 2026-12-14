using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Ein Feld, das eine eigene Übersicht verwenden kann: Schlüssel (Feld der Belegdaten oder abgeleitet mit „@“), Anzeigename, Art,
    /// feste Werte einer Auswahl (Schlüssel, nicht übersetzt), ob abgeleitet, und die Belegtypen, die es haben (leer = alle).
    /// </summary>
    public sealed record OverviewField(string Key, string Name, DocFieldKind Kind, bool Derived, IReadOnlyList<string>? Choices, IReadOnlyList<string> Types);

    /// <summary>Was die abgeleiteten Felder außer dem Beleg brauchen: Zahlungsaufgaben je Beleg und bestätigt bezahlte Belege (Stufe F).</summary>
    public sealed record OverviewContext(ILookup<string, TaskItem> Paying, IReadOnlyCollection<string>? Paid)
    {
        /// <summary>Der Zusammenhang aus allen Aufgaben (es zählen die Zahlungs- und Ratenaufgaben) und den bestätigt bezahlten Belegen.</summary>
        public static OverviewContext Of(IEnumerable<TaskItem> tasks, IReadOnlyCollection<string>? paid) => new(Overviews.Paying(tasks), paid);
    }

    /// <summary>
    /// Feldkatalog der eigenen Übersichten (Quelle „Belege“): die gemeinsamen Felder aller Belegtypen, die Typfelder (je Schlüssel einmal,
    /// mit den Typen, die es haben) und die abgeleiteten Felder mit Präfix „@“, die nach denselben Regeln gerechnet werden wie in den
    /// eingebauten Übersichten (<see cref="Overviews.Invoices"/>): Betrag = brutto, bei der Versorgerabrechnung ersatzweise die Nachzahlung;
    /// Objekt = objekt, sonst gebaeude; Nummer = rechnungsnummer, sonst aktenzeichen; Datum = belegdatum, sonst Dokumentdatum; Jahr und
    /// Monat (1–12) daraus; Währung = waehrung, sonst EUR; Zahlungsstand wie die Rechnungsübersicht (einschließlich bestätigter
    /// Kontoumsätze); Absender leer → „(Absender unbekannt)“; Dateiname des Belegs.
    /// </summary>
    public static class OverviewFields
    {
        public const string Typ = @"@typ", Mandant = @"@mandant", Absender = @"@absender", Betrag = @"@betrag", Waehrung = @"@waehrung", Objekt = @"@objekt",
            Nummer = @"@nummer", Datum = @"@datum", Jahr = @"@jahr", Monat = @"@monat", Zahlungsstand = @"@zahlungsstand", Datei = @"@datei";

        /// <summary>Rohwerte von <see cref="Zahlungsstand"/>.</summary>
        public const string StateOpen = @"offen", StatePaid = @"bezahlt", StateUnknown = @"unbekannt";

        /// <summary>Ein Feld ohne Anzeigenamen (der hängt an der Sprache und wird bei jedem Abruf gebildet).</summary>
        sealed record Spec(string Key, DocFieldKind Kind, bool Derived, IReadOnlyList<string>? Choices, IReadOnlyList<string> Types);

        static readonly IReadOnlyList<Spec> Specs = BuildSpecs();
        static readonly Dictionary<string, Spec> ByKey = Specs.ToDictionary(s => s.Key, StringComparer.Ordinal);

        static List<Spec> BuildSpecs()
        {
            var list = DocTypes.Common.Select(f => new Spec(f.Key, f.Kind, false, f.Choices, [])).ToList();
            foreach (var g in DocTypes.Types.SelectMany(t => t.Fields.Select(f => (Type: t.Key, Field: f))).GroupBy(x => x.Field.Key, StringComparer.Ordinal))
            {
                if (list.Any(s => s.Key == g.Key)) continue;
                var defs = g.Select(x => x.Field).ToList();
                // derselbe Schlüssel in verschiedener Art (z. B. „einheit“: Text und Auswahl) → Text ohne feste Werte
                bool same = defs.All(d => d.Kind == defs[0].Kind);
                IReadOnlyList<string>? choices = same && defs[0].Kind == DocFieldKind.Choice ? defs.SelectMany(d => d.Choices ?? []).Distinct().ToArray() : null;
                list.Add(new Spec(g.Key, same ? defs[0].Kind : DocFieldKind.Text, false, choices, g.Select(x => x.Type).Distinct().ToArray()));
            }
            list.Add(new Spec(Typ, DocFieldKind.Choice, true, DocTypes.Types.Select(t => t.Key).ToArray(), []));
            list.Add(new Spec(Mandant, DocFieldKind.Text, true, null, []));
            list.Add(new Spec(Absender, DocFieldKind.Text, true, null, []));
            list.Add(new Spec(Betrag, DocFieldKind.Amount, true, null, []));
            list.Add(new Spec(Waehrung, DocFieldKind.Text, true, null, []));
            list.Add(new Spec(Objekt, DocFieldKind.Text, true, null, []));
            list.Add(new Spec(Nummer, DocFieldKind.Text, true, null, []));
            list.Add(new Spec(Datum, DocFieldKind.Date, true, null, []));
            list.Add(new Spec(Jahr, DocFieldKind.Number, true, null, []));
            list.Add(new Spec(Monat, DocFieldKind.Number, true, null, []));
            list.Add(new Spec(Zahlungsstand, DocFieldKind.Choice, true, [StateOpen, StatePaid, StateUnknown], []));
            list.Add(new Spec(Datei, DocFieldKind.Text, true, null, []));
            return list;
        }

        /// <summary>Alle Felder: gemeinsame, Typfelder, abgeleitete – jeder Schlüssel einmal.</summary>
        public static IReadOnlyList<OverviewField> All => Specs.Select(Field).ToList();

        /// <summary>Das Feld zum Schlüssel oder null (unbekannt oder entfallen).</summary>
        public static OverviewField? Get(string key) => key != null && ByKey.TryGetValue(key, out Spec? s) ? Field(s) : null;

        static OverviewField Field(Spec s) => new(s.Key, NameOf(s.Key), s.Kind, s.Derived, s.Choices, s.Types);

        /// <summary>Anzeigename eines Felds (abgeleitete wie die Spalten der eingebauten Übersichten).</summary>
        static string NameOf(string key) => key switch
        {
            Typ => L.T("Typ"),
            Mandant => L.T("Mandant"),
            Absender => L.T("Absender"),
            Betrag => L.T("Betrag"),
            Waehrung => L.T("Währung"),
            Objekt => L.T("Objekt"),
            Nummer => L.T("Nummer"),
            Datum => L.T("Datum"),
            Jahr => L.T("Jahr"),
            Monat => L.T("Monat"),
            Zahlungsstand => L.T("Zahlungsstand"),
            Datei => L.T("Dateiname"),
            _ => DocTypes.FieldName(key),
        };

        /// <summary>
        /// Der Rohwert des Felds <paramref name="key"/> im Beleg: Auswahlschlüssel, Datum yyyy-MM-dd, Zahl mit Punkt; null = leer (auch bei
        /// unbekanntem Schlüssel). Der Absender ist nie leer („(Absender unbekannt)“ wie in den eingebauten Übersichten).
        /// </summary>
        public static string? Value(DocRecord d, string key, OverviewContext ctx)
        {
            ArgumentNullException.ThrowIfNull(d);
            ArgumentNullException.ThrowIfNull(ctx);
            switch (key)
            {
                case Typ: return Blank(d.Type);
                case Mandant: return Blank(d.Client);
                case Absender: return Overviews.Sender(d);
                case Betrag:
                    return Raw(d, @"brutto") is { } b && Overviews.Dec(b) != null ? b
                        : d.Type == @"versorgerabrechnung" && Raw(d, @"nachzahlung") is { } n && Overviews.Dec(n) != null ? n : null;
                case Waehrung: return Raw(d, @"waehrung") ?? @"EUR";
                case Objekt: return Raw(d, @"objekt") ?? Raw(d, @"gebaeude");
                case Nummer: return Raw(d, @"rechnungsnummer") ?? Raw(d, @"aktenzeichen");
                case Datum: return Day(d)?.ToString(@"yyyy-MM-dd", CultureInfo.InvariantCulture);
                case Jahr: return Day(d)?.Year.ToString(CultureInfo.InvariantCulture);
                case Monat: return Day(d)?.Month.ToString(CultureInfo.InvariantCulture);
                case Zahlungsstand:
                    return Overviews.PayStateOf(d, ctx.Paying, ctx.Paid) switch { PayState.Open => StateOpen, PayState.Paid => StatePaid, _ => StateUnknown };
                case Datei: return Blank(FsPath.Name(d.Path ?? ""));
                default: return key != null && ByKey.ContainsKey(key) ? Raw(d, key) : null;
            }
        }

        /// <summary>Datum des Belegs: belegdatum, sonst Dokumentdatum (wie die eingebauten Übersichten).</summary>
        internal static DateOnly? Day(DocRecord d) => Overviews.Date(Raw(d, @"belegdatum")) ?? Overviews.Date(d.DocDate);

        static string? Raw(DocRecord d, string key)
        {
            foreach (DocField f in d.Fields)
                if (f.Name == key) return Blank(f.Value);
            return null;
        }

        static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
