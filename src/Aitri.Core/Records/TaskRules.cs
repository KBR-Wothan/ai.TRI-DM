using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace Aitri
{
    /// <summary>Zustand einer Aufgabe: offen, wartet (auf jemand anderen), erledigt. In der Datenbank als „offen“, „wartet“, „erledigt“.</summary>
    public enum TaskState { Open, Waiting, Done }

    /// <summary>
    /// Was eine Regel aus einem Beleg ableitet (Konzept „Daten aus Belegen“, Stufe B): <see cref="Key"/> eindeutig je Beleg und Regel (so
    /// entsteht beim erneuten Speichern keine zweite Aufgabe), Titel, Fälligkeit und Erinnerung (null = ohne Datum), die
    /// <see cref="Basis"/> (welche Regel, aus welchem Feld, mit Fundstelle; berechnete Fristen „ohne Gewähr“) und ob ein benutztes Feld
    /// unsicher oder die Belegdaten zu prüfen waren.
    /// </summary>
    public sealed record TaskDraft(string Key, string Rule, string Title, DateOnly? Due, DateOnly? Remind, string Basis, bool Uncertain);

    /// <summary>
    /// Regeln, nicht die KI, leiten Aufgaben und Fristen ab – jede Frist bleibt nachrechenbar (Konzept: „Regeln leiten Aufgaben und Fristen
    /// ab“). Deterministisch, nur aus den gespeicherten Belegdaten:
    /// <list type="bullet">
    /// <item><b>zahlung</b>: Rechnung, Immobilien-, Gesundheits-, Versorgerrechnung (Nachzahlung &gt; 0) oder Gebührenbescheid ohne Raten,
    /// nicht bezahlt, keine Lastschrift/Karte/bar/verrechnet: „überweisen“ zum Zahlungsziel. Ohne Zahlungsziel nur bei ausdrücklicher
    /// Überweisung (ohne Datum).</item>
    /// <item><b>rate</b>: je Rate eines Gebührenbescheids (ohne Lastschrift) eine Aufgabe zum Ratendatum.</item>
    /// <item><b>rechtsbehelf</b>: Gebührenbescheid (Widerspruch) und Steuerbescheid (Einspruch): bis zur Frist laut Bescheid, sonst berechnet
    /// – Bekanntgabe = Belegdatum + 4 Tage (§ 122 Abs. 2 AO seit 2025), Frist = Bekanntgabe + 1 Monat, Ende am Wochenende → nächster Montag
    /// (§ 108 Abs. 3 AO; Feiertage nicht berücksichtigt) – immer „ohne Gewähr“ und als unsicher.</item>
    /// <item><b>kuendigung</b>: Vertrag mit nächstem Kündigungstermin: fällig zum Termin abzüglich der Kündigungsfrist, wenn sie sich lesen
    /// lässt („3 Monate“, „6 Wochen“, „30 Tage“), sonst zum Termin (unsicher).</item>
    /// <item><b>sonderkuendigung</b>: Beitragserhöhung: Sonderkündigung prüfen bis Belegdatum + 1 Monat (ohne Gewähr).</item>
    /// <item><b>vertragsende</b>: Laufzeit bis … vormerken.</item>
    /// <item><b>einreichen</b>: Gesundheitsrechnung bei der Versicherung einreichen (ohne Datum) – nicht, wenn sie als eingereicht oder
    /// erstattet ausgewiesen ist.</item>
    /// <item><b>hu</b>, <b>leasingende</b> (Stufe E): Fahrzeugbeleg mit HU-Termin bzw. Leasingende vormerken.</item>
    /// <item><b>mahnung</b> (Stufe E): Mahnung (Mahnstufe &gt; 0) klären bis zur Frist laut Mahnung.</item>
    /// </list>
    /// Erinnert wird <see cref="RemindDays"/> Tage vor der Fälligkeit (bei Rechtsbehelf und Kündigung früher).
    /// </summary>
    public static class TaskRules
    {
        /// <summary>Vorgabe: so viele Tage vor der Fälligkeit erinnern.</summary>
        public const int RemindDays = 7;

        const int RemindDaysLegal = 10, RemindDaysContract = 30;
        const int NoticeDays = 4;   // Bekanntgabefiktion § 122 Abs. 2 AO in der Fassung ab 2025

        static readonly string[] NoTransfer = [@"lastschrift", @"bar", @"karte", @"verrechnet"];
        static readonly string[] PayTypes = [@"rechnung", @"immobilienrechnung", @"gesundheitsrechnung", @"versorgerabrechnung", @"gebuehrenbescheid"];
        static readonly Regex Period = new(@"^\s*(\d{1,3})\s*(Monat|Monate|Monaten|Woche|Wochen|Tag|Tage|Tagen)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>Die Aufgaben zu einem Beleg mit Prüfsumme <paramref name="sha"/>; <paramref name="sender"/> = Kurzform des Absenders oder null.</summary>
        public static IReadOnlyList<TaskDraft> For(string sha, DocData d, string? sender)
        {
            ArgumentException.ThrowIfNullOrEmpty(sha);
            ArgumentNullException.ThrowIfNull(d);
            var list = new List<TaskDraft>();
            string who = string.IsNullOrWhiteSpace(sender) ? (d.Addressee.Length > 0 && d.AddresseeKind == @"firma" ? d.Addressee : DocTypes.TypeName(d.Type)) : sender!;
            string key = sha.ToLowerInvariant();
            bool review = d.NeedsReview;

            // Zahlung
            bool paid = d.Value(@"bezahlt") == @"ja";
            bool transfer = !NoTransfer.Contains(d.Value(@"zahlungsart") ?? "");
            string? rates = d.Value(@"raten");
            if (PayTypes.Contains(d.Type) && !paid && transfer && !(d.Type == @"gebuehrenbescheid" && rates != null))
            {
                string amountKey = d.Type == @"versorgerabrechnung" ? @"nachzahlung" : @"brutto";
                decimal? amount = Dec(d.Value(amountKey));
                bool due = Date(d.Value(@"faelligAm")) is not null;
                bool explicitTransfer = d.Value(@"zahlungsart") == @"ueberweisung";
                if ((d.Type != @"versorgerabrechnung" || amount > 0) && (due || explicitTransfer))
                {
                    DateOnly? at = Date(d.Value(@"faelligAm"));
                    string number = d.Value(@"rechnungsnummer") is { } n ? " " + L.F("(Nr. {0})", n) : "";
                    string what = amount is { } a ? Money(a, d.Value(@"waehrung")) : L.T("Betrag");
                    string title = L.F("{0}: {1} überweisen", who, what) + number + (at == null ? " – " + L.T("Zahlungsziel prüfen") : "");
                    string basis = at == null ? L.T("Regel Zahlung: Überweisung ohne erkanntes Zahlungsziel.")
                        : L.F("Regel Zahlung: Zahlungsziel {0} laut Beleg{1}.", Shown(at.Value), Where(d, @"faelligAm"));
                    list.Add(new TaskDraft(@"zahlung:" + key, @"zahlung", title, at, at?.AddDays(-RemindDays), basis,
                        review || Low(d, @"faelligAm", amountKey)));
                }
            }

            // Raten eines Gebührenbescheids
            if (d.Type == @"gebuehrenbescheid" && rates != null && transfer && !paid)
            {
                string kind = d.Value(@"gebuehrenart") is { } g ? " (" + g + ")" : "";
                foreach (string part in rates.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                {
                    string[] kv = part.Split('=');
                    if (kv.Length != 2 || Date(kv[0]) is not { } at || Dec(kv[1]) is not { } a) continue;
                    list.Add(new TaskDraft(@"rate:" + key + ":" + kv[0], @"rate", L.F("{0}: Rate {1} zahlen", who, Money(a, d.Value(@"waehrung"))) + kind,
                        at, at.AddDays(-RemindDays), L.F("Regel Rate: Ratenplan laut Bescheid{0}.", Where(d, @"raten")), review || Low(d, @"raten")));
                }
            }

            // Widerspruch bzw. Einspruch
            if (d.Type is @"gebuehrenbescheid" or @"steuerbescheid")
            {
                bool tax = d.Type == @"steuerbescheid";
                string remedy = tax ? L.T("Einspruch") : L.T("Widerspruch");
                if (Date(d.Value(@"widerspruchBis")) is { } stated)
                {
                    list.Add(new TaskDraft(@"rechtsbehelf:" + key, @"rechtsbehelf", L.F("{0}: Bescheid prüfen – {1} bis {2}", who, remedy, Shown(stated)),
                        stated, stated.AddDays(-RemindDaysLegal), L.F("Regel Rechtsbehelf: Frist laut Bescheid{0}. Ohne Gewähr.", Where(d, @"widerspruchBis")),
                        review || Low(d, @"widerspruchBis")));
                }
                else if (Date(d.Value(@"belegdatum")) is { } issued)
                {
                    DateOnly known = issued.AddDays(NoticeDays);
                    DateOnly end = NextWorkday(known.AddMonths(1));
                    list.Add(new TaskDraft(@"rechtsbehelf:" + key, @"rechtsbehelf", L.F("{0}: Bescheid prüfen – {1} bis {2}", who, remedy, Shown(end)),
                        end, end.AddDays(-RemindDaysLegal),
                        L.F("Regel Rechtsbehelf: berechnet – Bescheid vom {0}, Bekanntgabe angenommen am {1} (+4 Tage), Frist 1 Monat, Wochenende verschoben; Feiertage nicht berücksichtigt. Ohne Gewähr – Frist im Bescheid prüfen.",
                            Shown(issued), Shown(known)),
                        true));
                }
            }

            // Verträge
            if (d.Type == @"vertrag")
            {
                if (Date(d.Value(@"naechsterKuendigungstermin")) is { } term)
                {
                    string? notice = d.Value(@"kuendigungsfrist");
                    DateOnly? last = notice != null ? Minus(term, notice) : null;
                    DateOnly due = last ?? term;
                    string basis = last != null
                        ? L.F("Regel Kündigung: Termin {0} abzüglich Kündigungsfrist „{1}“{2}. Ohne Gewähr.", Shown(term), notice!, Where(d, @"naechsterKuendigungstermin"))
                        : L.F("Regel Kündigung: Termin {0}; Kündigungsfrist nicht lesbar – rechtzeitig vorher kündigen. Ohne Gewähr.", Shown(term));
                    list.Add(new TaskDraft(@"kuendigung:" + key, @"kuendigung", L.F("{0}: Kündigung prüfen (Termin {1})", who, Shown(term)),
                        due, due.AddDays(-RemindDaysContract), basis, review || last == null || Low(d, @"naechsterKuendigungstermin", @"kuendigungsfrist")));
                }
                if (d.Value(@"beitragserhoehung") == @"ja" && Date(d.Value(@"belegdatum")) is { } letter)
                {
                    DateOnly due = letter.AddMonths(1);
                    list.Add(new TaskDraft(@"sonderkuendigung:" + key, @"sonderkuendigung", L.F("{0}: Beitragserhöhung – Sonderkündigung prüfen", who),
                        due, due.AddDays(-RemindDays),
                        L.F("Regel Sonderkündigung: Schreiben vom {0} + 1 Monat (übliche Frist nach Zugang). Ohne Gewähr – Frist im Schreiben prüfen.", Shown(letter)),
                        true));
                }
                if (Date(d.Value(@"laufzeitBis")) is { } until)
                {
                    list.Add(new TaskDraft(@"vertragsende:" + key, @"vertragsende", L.F("{0}: Vertragsende {1} vormerken", who, Shown(until)),
                        until, until.AddDays(-RemindDaysContract), L.F("Regel Vertragsende: Laufzeit bis {0} laut Beleg{1}.", Shown(until), Where(d, @"laufzeitBis")),
                        review || Low(d, @"laufzeitBis")));
                }
            }

            // Gesundheit
            if (d.Type == @"gesundheitsrechnung" && d.Value(@"eingereicht") != @"ja" && d.Value(@"erstattet") == null)
            {
                list.Add(new TaskDraft(@"einreichen:" + key, @"einreichen", L.F("{0}: Rechnung bei der Versicherung einreichen", who), null, null,
                    L.T("Regel Einreichen: Gesundheitsrechnung."), review));
            }

            // Fahrzeug (Stufe E): Hauptuntersuchung und Leasingende vormerken
            if (d.Type == @"fahrzeugbeleg")
            {
                string car = d.Value(@"kennzeichen") is { } plate ? " " + plate : "";
                if (Date(d.Value(@"tuevBis")) is { } hu)
                    list.Add(new TaskDraft(@"hu:" + key, @"hu", L.F("{0}: Hauptuntersuchung{1} bis {2}", who, car, Shown(hu)), hu, hu.AddDays(-RemindDaysContract),
                        L.F("Regel HU: fällig laut Beleg{0}.", Where(d, @"tuevBis")), review || Low(d, @"tuevBis")));
                if (Date(d.Value(@"leasingEnde")) is { } end)
                    list.Add(new TaskDraft(@"leasingende:" + key, @"leasingende", L.F("{0}: Leasingende{1} am {2} vormerken", who, car, Shown(end)), end,
                        end.AddDays(-90), L.F("Regel Leasingende: laut Beleg{0}.", Where(d, @"leasingEnde")), review || Low(d, @"leasingEnde")));
            }

            // Mahnung (Stufe E): klären bis zur neuen Frist
            if (d.Type == @"bestellung" && Dec(d.Value(@"mahnstufe")) is { } level && level > 0)
            {
                string reference = d.Value(@"bezugRechnung") ?? d.Value(@"rechnungsnummer") ?? "";
                DateOnly? due = Date(d.Value(@"faelligAm"));
                list.Add(new TaskDraft(@"mahnung:" + key, @"mahnung",
                    L.F("{0}: Mahnung klären{1}", who, reference.Length > 0 ? " " + L.F("(Nr. {0})", reference) : ""), due, due?.AddDays(-3),
                    L.F("Regel Mahnung: Mahnstufe {0} laut Beleg{1}.", level.ToString(@"0", CultureInfo.InvariantCulture), Where(d, @"mahnstufe")), review));
            }
            return list;
        }

        /// <summary>Termin minus Frist („3 Monate“, „6 Wochen“, „30 Tage“ am Anfang des Texts); sonst null.</summary>
        public static DateOnly? Minus(DateOnly term, string notice)
        {
            Match m = Period.Match(notice ?? "");
            if (!m.Success || !int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n == 0) return null;
            string unit = m.Groups[2].Value.ToLowerInvariant();
            return unit.StartsWith(@"monat", StringComparison.Ordinal) ? term.AddMonths(-n)
                : unit.StartsWith(@"woche", StringComparison.Ordinal) ? term.AddDays(-7 * n)
                : term.AddDays(-n);
        }

        /// <summary>Fällt das Fristende auf Samstag oder Sonntag: der folgende Montag (§ 108 Abs. 3 AO, § 193 BGB); Feiertage nicht.</summary>
        public static DateOnly NextWorkday(DateOnly d) => d.DayOfWeek switch
        {
            DayOfWeek.Saturday => d.AddDays(2),
            DayOfWeek.Sunday => d.AddDays(1),
            _ => d,
        };

        static DateOnly? Date(string? s)
            => s != null && DateOnly.TryParseExact(s.Trim(), @"yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly d) ? d : null;

        static decimal? Dec(string? s)
            => s != null && decimal.TryParse(s.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal v) ? v : null;

        static bool Low(DocData d, params string[] keys) => d.Fields.Any(f => keys.Contains(f.Name) && f.Certainty == Certainty.Low);

        /// <summary>„ (Seite 2: „zahlbar bis 15.01.“)“ – die Fundstelle des Felds, wenn bekannt.</summary>
        static string Where(DocData d, string key)
        {
            DocField? f = d.Fields.FirstOrDefault(x => x.Name == key);
            if (f == null || (f.Page <= 0 && f.Excerpt.Length == 0)) return "";
            string page = f.Page > 0 ? L.F("Seite {0}", f.Page) : "";
            string text = f.Excerpt.Length > 0 ? "„" + f.Excerpt + "“" : "";
            return " (" + string.Join(": ", new[] { page, text }.Where(x => x.Length > 0)) + ")";
        }

        static string Shown(DateOnly d) => d.ToString(@"d", CultureInfo.CurrentCulture);

        static string Money(decimal v, string? currency) => v.ToString(@"N2", CultureInfo.CurrentCulture) + " " + (currency ?? @"EUR");
    }
}
