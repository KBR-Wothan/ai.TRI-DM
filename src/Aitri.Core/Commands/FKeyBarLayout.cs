using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Ein Platz der F-Tasten-Leiste: Beschriftung, die Befehle dahinter (mehrere = Gruppe, z. B. Sortieren), der Tastentext aus der
    /// geltenden Belegung und die Umschalttasten, die zu ihm gehören (für die Hervorhebung, wenn sie gehalten werden).
    /// </summary>
    public sealed record FKeySlot(string Label, IReadOnlyList<string> CommandIds, string KeyText, Mods Modifier);

    /// <summary>
    /// Die feste Aufteilung der F-Tasten-Leiste (A5): alle wichtigen Belegungen auf einmal, in fester Reihenfolge. Der Tastentext kommt
    /// immer aus der geltenden <see cref="KeyMap"/> (erste Taste je Befehl, die auch wirklich auf ihm liegt); ein Befehl ohne Taste hat
    /// keinen Platz. Doppelte Belegungen (Umschalt+F6 = Umbenennen) und Alt+F4 erscheinen nicht. Die Explorer-Vorlage hat eine eigene
    /// Aufteilung (Zwischenablage, Umbenennen, Papierkorb, Suchen …).
    /// </summary>
    public static class FKeyBarLayout
    {
        public static IReadOnlyList<FKeySlot> Build(KeyMap keys)
        {
            bool mac = keys.Template == KeyMapTemplates.Mac;
            var slots = new List<FKeySlot>();

            void Slot(string label, params string[] ids)
            {
                var bound = new List<(string Id, KeyChord Chord)>();
                foreach (string id in ids)
                    if (keys.Effective(id) is { Count: > 0 } effective) bound.Add((id, effective[0]));
                if (bound.Count == 0) return;
                KeyChord[] chords = bound.Select(b => b.Chord).ToArray();
                slots.Add(new FKeySlot(label, bound.Select(b => b.Id).ToArray(), Text(chords, mac), chords[0].Mods));
            }

            if (keys.Template == KeyMapTemplates.Explorer)
            {
                // Explorer-Vorlage: die Leiste zeigt die Explorer-Kürzel, die Zwischenablage zuerst
                Slot(L.T("Ausschneiden"), "clip.cut");
                Slot(L.T("Kopieren"), "clip.copy");
                Slot(L.T("Einfügen"), "clip.paste");
                Slot(L.T("Umbenennen"), "file.rename");
                Slot(L.T("Papierkorb"), "file.delete");
                Slot(L.T("Neuer Ordner"), "file.mkdir");
                Slot(L.T("Suchen"), "search.box");
                Slot(L.T("Neu laden"), "nav.refresh");
                Slot(L.T("Eigenschaften"), "file.properties");
                Slot(L.T("Kopieren nach"), "file.copy");
                Slot(L.T("Verschieben nach"), "file.move");
                Slot(L.T("Alle Befehle"), "app.palette");
                return slots;
            }
            Slot(L.T("Umbenennen"), "file.rename");
            Slot(L.T("Ansehen"), "view.file");
            Slot(L.T("Bearbeiten"), "edit.file");
            Slot(L.T("Kopieren"), "file.copy");
            Slot(L.T("Verschieben"), "file.move");
            Slot(L.T("Neuer Ordner"), "file.mkdir");
            Slot(L.T("Papierkorb"), "file.delete");
            Slot(L.T("Neue Datei"), "file.newFile");
            Slot(L.T("Endgültig löschen"), "file.deletePermanent");
            Slot(L.T("Laufwerk links/rechts"), "nav.drivesLeft", "nav.drivesRight");
            Slot(L.T("Sortieren"), "view.sortName", "view.sortExt", "view.sortDate", "view.sortSize");
            Slot(L.T("Alle Befehle"), "app.palette");
            return slots;
        }

        static string Text(KeyChord[] chords, bool mac)
        {
            if (chords.Length == 1) return chords[0].Display(mac);
            if (Consecutive(chords))
            {
                string last = KeyNames.Display(chords[^1].Key, mac);
                return chords[0].Display(mac) + (chords.Length == 2 ? "/" : "…") + last;
            }
            return string.Join(" / ", chords.Select(k => k.Display(mac)));
        }

        /// <summary>Alle mit derselben Umschaltkombination, auf fortlaufenden F-Tasten (oder Ziffern) in aufsteigender Reihenfolge.</summary>
        static bool Consecutive(KeyChord[] chords)
        {
            if (chords.Any(k => k.Mods != chords[0].Mods)) return false;
            (char Prefix, int N)? prev = null;
            foreach (KeyChord k in chords)
            {
                if (k.Key.Length < 2 || (k.Key[0] != 'F' && k.Key[0] != 'D')
                    || !int.TryParse(k.Key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n)) return false;
                if (prev is { } p && (p.Prefix != k.Key[0] || n != p.N + 1)) return false;
                prev = (k.Key[0], n);
            }
            return true;
        }
    }
}
