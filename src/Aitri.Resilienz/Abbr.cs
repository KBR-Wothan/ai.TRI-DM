using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Aitri.Resilienz
{
    /// <summary>Woher ein Eintrag der Abkürzungsliste stammt.</summary>
    public enum AbbrSource { Factory, FactoryChanged, Own, Idea }

    /// <summary>Ein Eintrag der Abkürzungsliste. Leere Kurzform = Art „weglassen“: das Wort darf beim Kürzen ersatzlos wegfallen.</summary>
    public sealed class AbbrEntry
    {
        public string Long = "";
        public string Short = "";
        public bool On = true;
        public AbbrSource Source = AbbrSource.Own;
        public bool Omit { get { return Short.Length == 0; } }
        public int Saves { get { return Long.Length - Short.Length; } }
        public AbbrEntry Clone() { return (AbbrEntry)MemberwiseClone(); }
    }

    /// <summary>
    /// Abkürzungsliste samt Wörtern zum Weglassen. Gespeichert in der ini der Programminstallation;
    /// eine alte abkuerzungen.txt wird beim ersten Start einmalig übernommen.
    /// </summary>
    public static class Abbr
    {
        const string KeyList = "Abkuerzungen", KeyOff = "AbkuerzungenAus", KeyIdeas = "AbkuerzungenIdeen", KeySaved = "AbkuerzungenGespeichert";
        const string OldFile = "abkuerzungen.txt", MigratedPattern = "abkuerzungen (übernommen{0}).txt";
        static readonly char[] Forbidden = { '\\', '/', ':', '*', '?', '"', '<', '>', '|', '=' };

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>Einträge ab Werk: 35 Abkürzungen und die 18 Füllwörter zum Weglassen.</summary>
        public static List<AbbrEntry> Defaults()
        {
            return Lines(Rules.DefaultAbbr).Select(kv => new AbbrEntry { Long = kv.Key, Short = kv.Value, Source = AbbrSource.Factory }).ToList();
        }

        // Zeilen „Langform=Kurzform“; Kommentare (#), leere Zeilen und Zeilen ohne „=“ fallen weg
        static IEnumerable<KeyValuePair<string, string>> Lines(string text)
        {
            foreach (string line0 in (text ?? "").Split('\n'))
            {
                string line = line0.Trim().TrimStart('\uFEFF').Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                yield return new KeyValuePair<string, string>(line.Substring(0, i).Trim(), line.Substring(i + 1).Trim());
            }
        }

        // ab Werk / ab Werk, geändert ergibt sich aus dem Vergleich mit der Tabelle im Programm
        static void Classify(AbbrEntry e, List<AbbrEntry> defaults)
        {
            AbbrEntry d = defaults.FirstOrDefault(x => Same(x.Long, e.Long));
            if (d != null) e.Source = d.Short == e.Short ? AbbrSource.Factory : AbbrSource.FactoryChanged;
            else if (e.Source == AbbrSource.Factory || e.Source == AbbrSource.FactoryChanged) e.Source = AbbrSource.Own;
        }

        /// <summary>Herkunft nach einer Änderung neu bestimmen (ab Werk / ab Werk, geändert / eigene).</summary>
        internal static void Reclassify(AbbrEntry e) { Classify(e, Defaults()); }

        static HashSet<string> Names(string joined)
        {
            return new HashSet<string>(joined.Split('|').Select(s => s.Trim()).Where(s => s.Length > 0), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Beim Programmstart: legt die Liste an, falls die ini noch keine hat (übernimmt dabei einmalig eine alte abkuerzungen.txt).</summary>
        public static void Init(string exeDir)
        {
            if (Settings.GetBool(KeySaved, false)) return;
            List<AbbrEntry> list = Defaults();
            string old = Path.Combine(exeDir, OldFile);
            bool migrate = File.Exists(old);
            if (migrate)
            {
                try { list = ParseText(File.ReadAllText(old, Encoding.UTF8)); }
                catch (Exception) { return; }   // nicht lesbar: nichts festschreiben, beim nächsten Start erneut versuchen
                // die Wörter zum Weglassen waren bisher fest eingebaut und standen nie in der Datei
                foreach (AbbrEntry d in Defaults().Where(x => x.Omit))
                    if (!list.Any(x => Same(x.Long, d.Long))) list.Add(d);
            }
            // umbenannt wird nur, wenn die Liste sicher in der ini steht – sonst ginge sie beim nächsten Start verloren
            if (Save(list) && migrate && !Settings.ReadOnly)
            {
                try
                {
                    string target = Path.Combine(exeDir, string.Format(MigratedPattern, ""));
                    for (int i = 2; File.Exists(target); i++) target = Path.Combine(exeDir, string.Format(MigratedPattern, " " + i));
                    File.Move(old, target);
                }
                catch (Exception) { }
            }
        }

        /// <summary>Die gespeicherte Liste (ohne gespeicherte Liste: die Einträge ab Werk).</summary>
        public static List<AbbrEntry> Load()
        {
            if (!Settings.GetBool(KeySaved, false)) return Defaults();
            HashSet<string> off = Names(Settings.Get(KeyOff, "")), ideas = Names(Settings.Get(KeyIdeas, ""));
            List<AbbrEntry> defs = Defaults();
            var list = new List<AbbrEntry>();
            foreach (string part in Settings.Get(KeyList, "").Split('|'))
            {
                int i = part.IndexOf('=');
                if (i <= 0) continue;
                var e = new AbbrEntry { Long = part.Substring(0, i).Trim(), Short = part.Substring(i + 1).Trim() };
                if (e.Long.Length == 0) continue;
                e.On = !off.Contains(e.Long);
                e.Source = ideas.Contains(e.Long) ? AbbrSource.Idea : AbbrSource.Own;
                Classify(e, defs);
                list.Add(e);
            }
            return list;
        }

        /// <summary>Speichert die Liste in der ini. false = ini nicht schreibbar (oder Testlauf ohne Schreiben).</summary>
        public static bool Save(List<AbbrEntry> list)
        {
            Settings.Set(KeyList, string.Join("|", list.Select(e => e.Long + "=" + e.Short)));
            Settings.Set(KeyOff, string.Join("|", list.Where(e => !e.On).Select(e => e.Long)));
            Settings.Set(KeyIdeas, string.Join("|", list.Where(e => e.Source == AbbrSource.Idea).Select(e => e.Long)));
            Settings.Set(KeySaved, true);
            return Settings.Save();
        }

        /// <summary>
        /// Abkürzungen für das Kürzen in ai.TRI (U3, Entscheidung des Urhebers 2026-12-14: eine Liste, Werksliste in Benennung): die Begriffe aus
        /// Einstellungen → Benennung (<paramref name="own"/>) und dazu fest die Wörter zum Weglassen der Werksliste (dort ohne Kurzform nicht
        /// eintragbar). Längste Langform zuerst.
        /// </summary>
        public static List<KeyValuePair<string, string>> ForShortening(IEnumerable<KeyValuePair<string, string>> own)
        {
            var list = new List<KeyValuePair<string, string>>();
            foreach (var kv in own ?? Enumerable.Empty<KeyValuePair<string, string>>())
                if (!string.IsNullOrWhiteSpace(kv.Key) && !list.Any(x => Same(x.Key, kv.Key.Trim()))) list.Add(new KeyValuePair<string, string>(kv.Key.Trim(), (kv.Value ?? "").Trim()));
            foreach (AbbrEntry d in Defaults().Where(x => x.Omit))
                if (!list.Any(x => Same(x.Key, d.Long))) list.Add(new KeyValuePair<string, string>(d.Long, d.Short));
            return list.OrderByDescending(x => x.Key.Length).ToList();
        }

        /// <summary>Die Abkürzungen der Werksliste mit Kurzform – einmalig in die Begriffe von Benennung übernommen (eigene gehen vor).</summary>
        public static List<KeyValuePair<string, string>> FactoryTerms()
            => Defaults().Where(x => !x.Omit).Select(x => new KeyValuePair<string, string>(x.Long, x.Short)).ToList();

        /// <summary>Schlüssel in resilienz.ini: Werksliste schon in Benennung übernommen.</summary>
        public const string KeyFactoryMoved = "Pruefen.WerkslisteInBenennung";

        /// <summary>Eingeschaltete Einträge beider Arten für das Kürzen, längste Langform zuerst (weglassen = leerer Wert).</summary>
        public static List<KeyValuePair<string, string>> Active()
        {
            return Load().Where(e => e.On).OrderByDescending(e => e.Long.Length)
                .Select(e => new KeyValuePair<string, string>(e.Long, e.Short)).ToList();
        }

        /// <summary>Prüft einen Eintrag gegen die Liste. null = gültig, sonst die Meldung für den Benutzer.</summary>
        public static string Check(List<AbbrEntry> list, AbbrEntry e)
        {
            string lng = (e.Long ?? "").Trim(), shrt = (e.Short ?? "").Trim();
            if (lng.Length == 0) return L.T("Die Langform fehlt.");
            // # am Zeilenanfang kennzeichnet in der Textdatei einen Kommentar – so ein Eintrag ginge bei Export und Import verloren
            if (lng.StartsWith("#")) return L.T("Die Langform darf nicht mit # beginnen.");
            if (lng.IndexOfAny(Forbidden) >= 0 || shrt.IndexOfAny(Forbidden) >= 0 || lng.Any(char.IsControl) || shrt.Any(char.IsControl))
                return L.T("Lang- und Kurzform dürfen keines dieser Zeichen enthalten: \\ / : * ? \" < > | =");
            if (shrt.Length >= lng.Length) return L.T("Die Kurzform muss kürzer sein als die Langform.");
            if (list != null && list.Any(x => !ReferenceEquals(x, e) && Same((x.Long ?? "").Trim(), lng)))
                return L.F("„{0}“ steht schon in der Liste.", lng);
            return null;
        }

        /// <summary>Liest das Textformat „Langform=Kurzform“ (je Zeile; # = Kommentar). Ungültige und doppelte Zeilen fallen still weg.</summary>
        public static List<AbbrEntry> ParseText(string text)
        {
            List<AbbrEntry> defs = Defaults();
            var list = new List<AbbrEntry>();
            foreach (var kv in Lines(text))
            {
                var e = new AbbrEntry { Long = kv.Key, Short = kv.Value };
                if (Check(list, e) != null) continue;
                Classify(e, defs);
                list.Add(e);
            }
            return list;
        }

        /// <summary>Textformat für den Export – nur eingeschaltete Einträge.</summary>
        public static string ToText(List<AbbrEntry> list)
        {
            var sb = new StringBuilder();
            sb.Append("# ").Append(L.T("ai.TRI – Abkürzungen")).Append("\r\n");
            sb.Append("# ").Append(L.T("Format: Langform=Kurzform; leere Kurzform = Wort darf beim Kürzen wegfallen")).Append("\r\n");
            foreach (AbbrEntry e in list.Where(x => x.On)) sb.Append(e.Long).Append('=').Append(e.Short).Append("\r\n");
            return sb.ToString();
        }

        /// <summary>Ergänzt neue Einträge; bei gleicher Langform wird die Kurzform übernommen.</summary>
        public static void Import(List<AbbrEntry> list, List<AbbrEntry> incoming, out int added, out int changed)
        {
            added = 0;
            changed = 0;
            List<AbbrEntry> defs = Defaults();
            foreach (AbbrEntry inc in incoming)
            {
                AbbrEntry ex = list.FirstOrDefault(x => Same(x.Long, inc.Long));
                if (ex == null)
                {
                    AbbrEntry e = inc.Clone();
                    e.On = true;
                    if (e.Source != AbbrSource.Idea) e.Source = AbbrSource.Own;
                    Classify(e, defs);
                    list.Add(e);
                    added++;
                }
                else if (ex.Short != inc.Short)
                {
                    ex.Short = inc.Short;
                    Classify(ex, defs);
                    changed++;
                }
            }
        }

        /// <summary>Holt fehlende, geänderte und ausgeschaltete Einträge ab Werk zurück. Rückgabe = Anzahl.</summary>
        public static int RestoreDefaults(List<AbbrEntry> list)
        {
            int n = 0;
            foreach (AbbrEntry d in Defaults())
            {
                AbbrEntry ex = list.FirstOrDefault(x => Same(x.Long, d.Long));
                if (ex == null) { list.Add(d); n++; }
                else if (ex.Short != d.Short || !ex.On || ex.Source != AbbrSource.Factory)
                {
                    ex.Long = d.Long;
                    ex.Short = d.Short;
                    ex.On = true;
                    ex.Source = AbbrSource.Factory;
                    n++;
                }
            }
            return n;
        }
    }
}
