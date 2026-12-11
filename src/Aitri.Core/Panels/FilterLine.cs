using System.Globalization;

namespace Aitri
{
    /// <summary>Text der Filterzeile über der Liste (B5): Filter, wie viele Einträge sichtbar sind und wie viele der Ordner hat.</summary>
    public static class FilterLine
    {
        /// <summary>Null, wenn kein Filter aktiv ist; sonst z. B. "pro · 2 von 11 sichtbar" (Textfilter und Kriterien mit ", " verbunden).</summary>
        public static string? Text(DirectoryView view, CultureInfo culture)
        {
            if (!view.IsFiltered) return null;
            string? criteria = view.Criteria?.Describe(culture);
            string filter = view.Filter.Length > 0 && !string.IsNullOrEmpty(criteria) ? view.Filter + @", " + criteria
                : view.Filter.Length > 0 ? view.Filter
                : criteria ?? "";
            return L.F("{0} · {1} von {2} sichtbar", filter, view.ShownCount.ToString("N0", culture), view.UnfilteredCount.ToString("N0", culture));
        }
    }
}
