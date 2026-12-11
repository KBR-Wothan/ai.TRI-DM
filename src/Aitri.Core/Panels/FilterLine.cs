using System.Globalization;

namespace Aitri
{
    /// <summary>Text der Filterzeile über der Liste (B5): Filter, wie viele Einträge sichtbar sind und wie viele der Ordner hat.</summary>
    public static class FilterLine
    {
        /// <summary>
        /// Die beiden Teile der Zeile; null, wenn kein Filter aktiv ist. <c>Filter</c>: Textfilter und Kriterien mit ", " verbunden (z. B. "pro");
        /// Kriterien ohne Beschreibung (keine Bedingung) heißen schlicht „Filter“, damit die Zeile nie leer beginnt. <c>Count</c>: z. B.
        /// "2 von 11 sichtbar". Die Oberfläche kürzt nur den Filter, die Zahlen bleiben immer ganz zu sehen.
        /// </summary>
        public static (string Filter, string Count)? Parts(DirectoryView view, CultureInfo culture)
        {
            if (!view.IsFiltered) return null;
            string? criteria = view.Criteria?.Describe(culture);
            string filter = view.Filter.Length > 0 && !string.IsNullOrEmpty(criteria) ? view.Filter + @", " + criteria
                : view.Filter.Length > 0 ? view.Filter
                : !string.IsNullOrEmpty(criteria) ? criteria
                : L.T("Filter");
            return (filter, L.F("{0} von {1} sichtbar", view.ShownCount.ToString("N0", culture), view.UnfilteredCount.ToString("N0", culture)));
        }

        /// <summary>Null, wenn kein Filter aktiv ist; sonst beide Teile in einer Zeile, z. B. "pro · 2 von 11 sichtbar".</summary>
        public static string? Text(DirectoryView view, CultureInfo culture)
            => Parts(view, culture) is { } p ? p.Filter + @" · " + p.Count : null;
    }
}
