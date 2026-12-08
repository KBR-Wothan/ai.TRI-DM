using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ToxArchiv
{
    /// <summary>
    /// Selbsttests der exe: --cli selftest &lt;Bereich&gt; csv=&lt;Ausgabedatei&gt;. Schreibt je Prüfung „OK …“ oder „FEHLER …“,
    /// Rückgabe = Anzahl der Fehler. Alle Zeichenketten hier sind @"…", damit tools\lang.ps1 sie nicht als Oberflächentexte sammelt.
    /// </summary>
    static class SelfTest
    {
        static readonly List<string> lines = new List<string>();
        static int failures;

        public static int Run(string area, string outFile)
        {
            lines.Clear();
            failures = 0;
            string tmp = Path.Combine(Path.GetTempPath(), @"cssam-selftest-" + area + @"-" + Guid.NewGuid().ToString(@"N").Substring(0, 8));
            Directory.CreateDirectory(tmp);
            try
            {
                L.Init(@"de");
                Settings.Load(tmp);
                switch (area)
                {
                    case @"abbr": AbbrTests(tmp); break;
                    case @"ai": AiTests(); break;
                    default: Check(false, @"unbekannter Bereich " + area); break;
                }
            }
            catch (Exception e) { Check(false, @"Ausnahme: " + e); }
            finally { Remove(tmp); }
            string text = string.Join(Environment.NewLine, lines) + Environment.NewLine;
            if (outFile != null) File.WriteAllText(outFile, text, new UTF8Encoding(true));
            else Console.Write(text);
            return failures;
        }

        static void Check(bool ok, string what)
        {
            lines.Add((ok ? @"OK " : @"FEHLER ") + what);
            if (!ok) failures++;
        }

        static void Remove(string dir)
        {
            try
            {
                foreach (string f in Directory.GetFiles(dir, @"*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(dir, true);
            }
            catch (Exception) { }
        }

        static string Sub(string tmp, string name)
        {
            string d = Path.Combine(tmp, name);
            Directory.CreateDirectory(d);
            return d;
        }

        static AbbrEntry E(string lng, string shrt) { return new AbbrEntry { Long = lng, Short = shrt }; }

        static AbbrEntry Find(List<AbbrEntry> list, string lng)
        {
            return list.FirstOrDefault(e => string.Equals(e.Long, lng, StringComparison.OrdinalIgnoreCase));
        }

        static string Pairs(IEnumerable<AbbrEntry> list) { return string.Join(@"|", list.Select(e => e.Long + @"=" + e.Short)); }

        // ---------- Bereich ai: Anfrage an Claude (ohne echten Abruf) ----------
        static void AiTests()
        {
            var items = new List<AiNames.Item> { new AiNames.Item { Id = 1, Name = @"Zusammenfassung der Sitzung", Max = 15, Folder = @"Ordner" } };
            var abbr = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>(@"Zusammenfassung", @"Zsfg"),
                new KeyValuePair<string, string>(@"GmbH", @""),
            };
            string json = Claude.ShortenInput(items, @"de", abbr);
            Check(json.Contains(@"""abbreviations"":[{""long"":""Zusammenfassung"",""short"":""Zsfg""},{""long"":""GmbH"",""short"":""""}]"),
                @"ShortenInput: Liste mit Abkürzung und Wort zum Weglassen (" + json + @")");
            Check(json.Contains(@"""names"":[{""id"":1,") && json.Contains(@"""note_language"":""de"""), @"ShortenInput: Namen und Sprache wie bisher");
            string json2 = Claude.ShortenInput(items, @"de", new List<KeyValuePair<string, string>>());
            Check(!json2.Contains(@"abbreviations"), @"ShortenInput: ohne Liste kein Feld abbreviations (" + json2 + @")");
            Check(!Claude.ShortenInput(items, @"de", null).Contains(@"abbreviations"), @"ShortenInput: null wie leere Liste");
            Check(Claude.AskFirst, @"AskFirst: ab Werk an");
            Settings.Set(@"KIRueckfrage", false);
            Check(!Claude.AskFirst, @"AskFirst: aus nach KIRueckfrage=0");
            Settings.Set(@"KIRueckfrage", true);
            Check(Claude.AskFirst, @"AskFirst: wieder an");
            Check(Claude.Instructions.Contains(@"""abbreviations"""), @"Anweisung nennt abbreviations");
        }

        // ---------- Bereich abbr: Abkürzungsliste in der ini ----------
        static void AbbrTests(string tmp)
        {
            const string oldName = @"abkuerzungen.txt", migratedName = @"abkuerzungen (übernommen).txt", iniName = @"CSS ArchiveManager.ini";

            // Einträge ab Werk
            List<AbbrEntry> def = Abbr.Defaults();
            Check(def.Count == 53, @"ab Werk 53 Einträge (" + def.Count + @")");
            Check(def.Count(e => e.Omit) == 18, @"ab Werk 18 zum Weglassen (" + def.Count(e => e.Omit) + @")");
            Check(new[] { @"der", @"für", @"of" }.All(w => def.Any(e => e.Omit && e.Long == w)), @"der, für, of sind weglassen-Einträge");
            Check(def.Any(e => e.Long == @"Zusammenfassung" && e.Short == @"Zsfg"), @"Zusammenfassung → Zsfg ab Werk");
            Check(def.All(e => e.Source == AbbrSource.Factory && e.On), @"ab Werk: alle Factory und an");

            // erster Start ohne Liste und ohne alte Datei
            string d1 = Sub(tmp, @"leer");
            Settings.Load(d1);
            Abbr.Init(d1);
            List<AbbrEntry> l1 = Abbr.Load();
            Check(l1.Count == 53 && l1.All(e => e.Source == AbbrSource.Factory), @"Init ohne Datei: 53 Factory (" + l1.Count + @")");
            Check(Settings.GetBool(@"AbkuerzungenGespeichert", false), @"Init ohne Datei: AbkuerzungenGespeichert gesetzt");
            Check(File.Exists(Path.Combine(d1, iniName)), @"Init ohne Datei: ini geschrieben");
            Check(!File.Exists(Path.Combine(d1, oldName)), @"Init ohne Datei: keine abkuerzungen.txt angelegt");

            // Übernahme einer selbst gepflegten alten Datei mit Ausreißern
            string d2 = Sub(tmp, @"alt");
            File.WriteAllText(Path.Combine(d2, oldName), string.Join(Environment.NewLine, new[] { @"# Kommentar", @"Zusammenfassung=Zsfg", @"Wirtschaftsprüfung=WP", @"kaputt ohne Gleich", @"Lang=Länger",
                @"wirtschaftsprüfung=WPG", @"C++ Projekt=CPP", @"Kostenstelle=$1", @"GmbH=" }), new UTF8Encoding(true));
            Settings.Load(d2);
            Abbr.Init(d2);
            List<AbbrEntry> l2 = Abbr.Load();
            Check(l2.Count == 23, @"Übernahme: 23 Einträge (" + l2.Count + @": " + Pairs(l2) + @")");
            AbbrEntry z = Find(l2, @"Zusammenfassung"), wp = Find(l2, @"Wirtschaftsprüfung"), gmbh = Find(l2, @"GmbH");
            Check(z != null && z.Source == AbbrSource.Factory, @"Übernahme: Zusammenfassung ist Factory");
            Check(wp != null && wp.Short == @"WP" && wp.Source == AbbrSource.Own, @"Übernahme: Wirtschaftsprüfung=WP ist Own (erste von zwei)");
            Check(gmbh != null && gmbh.Omit && gmbh.Source == AbbrSource.Own, @"Übernahme: GmbH ist Own und weglassen");
            Check(Find(l2, @"C++ Projekt") != null && Find(l2, @"Kostenstelle") != null, @"Übernahme: Sonderzeichen-Einträge vorhanden");
            Check(Find(l2, @"Lang") == null && Find(l2, @"kaputt ohne Gleich") == null, @"Übernahme: ungültige Zeilen weggelassen");
            Check(File.Exists(Path.Combine(d2, migratedName)) && !File.Exists(Path.Combine(d2, oldName)), @"Übernahme: Datei umbenannt");

            // gespeichert und neu geladen bleibt alles, wie es ist
            Abbr.Save(l2);
            Settings.Load(d2);
            List<AbbrEntry> l2b = Abbr.Load();
            AbbrEntry g2 = Find(l2b, @"GmbH"), der2 = Find(l2b, @"der");
            Check(g2 != null && g2.Omit && g2.Source == AbbrSource.Own, @"neu geladen: GmbH weiterhin weglassen/Own");
            Check(der2 != null && der2.Omit && der2.Source == AbbrSource.Factory, @"neu geladen: der weiterhin Factory");

            // eine später wieder auftauchende alte Datei wird nicht noch einmal übernommen
            File.WriteAllText(Path.Combine(d2, oldName), @"Neu=N", new UTF8Encoding(true));
            Settings.Load(d2);
            Abbr.Init(d2);
            Check(File.Exists(Path.Combine(d2, oldName)) && Abbr.Load().Count == 23, @"zweites Init: Datei bleibt, Liste unverändert");

            // leere Liste bleibt leer
            Abbr.Save(new List<AbbrEntry>());
            Settings.Load(d2);
            Check(Abbr.Load().Count == 0 && Abbr.Active().Count == 0, @"leere Liste bleibt nach Neustart leer");

            // Speichern der ini schlägt fehl → alte Datei bleibt liegen
            string d6 = Sub(tmp, @"schreibgeschuetzt");
            File.WriteAllText(Path.Combine(d6, oldName), @"Wirtschaftsprüfung=WP", new UTF8Encoding(true));
            string ini6 = Path.Combine(d6, iniName);
            File.WriteAllText(ini6, @"Sprache=de", new UTF8Encoding(true));
            File.SetAttributes(ini6, FileAttributes.ReadOnly);
            Settings.Load(d6);
            Abbr.Init(d6);
            Check(File.Exists(Path.Combine(d6, oldName)) && !File.Exists(Path.Combine(d6, migratedName)), @"ini nicht schreibbar: alte Datei bleibt");
            Check(Find(Abbr.Load(), @"Wirtschaftsprüfung") != null, @"ini nicht schreibbar: Liste gilt trotzdem für diesen Lauf");
            File.SetAttributes(ini6, FileAttributes.Normal);

            // Active(): beide Arten, längste zuerst, ausgeschaltete fehlen
            string d3 = Sub(tmp, @"aktiv");
            Settings.Load(d3);
            List<AbbrEntry> l3 = Abbr.Defaults();
            l3.Add(E(@"GmbH", @""));
            Find(l3, @"Bericht").On = false;
            Abbr.Save(l3);
            List<KeyValuePair<string, string>> act = Abbr.Active();
            Check(act.Count == 53, @"Active: 53 eingeschaltete (" + act.Count + @")");
            Check(act.Any(kv => kv.Key == @"GmbH" && kv.Value == @""), @"Active: GmbH mit leerem Wert");
            Check(!act.Any(kv => kv.Key == @"Bericht"), @"Active: ausgeschaltetes Bericht fehlt");
            bool sorted = true;
            for (int i = 1; i < act.Count; i++) if (act[i].Key.Length > act[i - 1].Key.Length) sorted = false;
            Check(sorted, @"Active: längste Langform zuerst");

            // Weglassen nur beim Kürzen, nur ganze Wörter, nie unter 6 Zeichen
            Check(Rules.Shorten(@"GmbH Akte", 40, @"", act, false) == @"GmbH Akte", @"Weglassen: passender Name bleibt");
            var log = new Rules.ShortenLog();
            string r = Rules.Shorten(@"Angebot der Firma GmbH Nord", 20, @"", act, false, null, log);
            Check(!r.Contains(@"GmbH") && r.Length <= 20, @"Weglassen: GmbH fällt weg (" + r + @")");
            Check(log.Steps.Contains(@"Füllwort weggelassen: GmbH"), @"Weglassen: Protokoll nennt GmbH (" + string.Join(@" / ", log.Steps) + @")");
            r = Rules.Shorten(@"Ab und Zu", 4, @"", act, false);
            Check(r == @"Ab und Zu", @"Weglassen: nie unter 6 Zeichen (" + r + @")");
            r = Rules.Shorten(@"Order Wanderer Liste", 10, @"", act, false);
            Check(r == @"Order Wanderer Liste", @"Weglassen: nur ganze Wörter (" + r + @")");

            // Prüfungen
            var empty = new List<AbbrEntry>();
            Check(Abbr.Check(empty, E(@"Projekt", @"Proj")) == null, @"Check: Projekt/Proj gültig");
            Check(Abbr.Check(empty, E(@"Projekt", @"Projekte")) != null, @"Check: Kurzform länger ungültig");
            Check(Abbr.Check(empty, E(@"A/B", @"x")) != null, @"Check: / ungültig");
            Check(Abbr.Check(empty, E(@"x=y", @"x")) != null, @"Check: = ungültig");
            Check(Abbr.Check(empty, E(@"Proj|ekt", @"P")) != null, @"Check: | ungültig");
            Check(Abbr.Check(empty, E(@" ", @"")) != null, @"Check: leere Langform ungültig");
            Check(Abbr.Check(Abbr.Defaults(), E(@"zusammenfassung", @"Zf")) != null, @"Check: doppelte Langform ungültig");
            List<AbbrEntry> dl = Abbr.Defaults();
            Check(Abbr.Check(dl, dl[0]) == null, @"Check: Eintrag zählt nicht als sein eigenes Doppel");
            Check(Abbr.Check(empty, E(@"GmbH", @"")) == null, @"Check: GmbH ohne Kurzform gültig");

            // Text hin und zurück
            List<AbbrEntry> back = Abbr.ParseText(Abbr.ToText(dl));
            Check(Pairs(back) == Pairs(dl), @"ParseText(ToText) ergibt dieselben Einträge");
            dl[1].On = false;
            Check(Abbr.ParseText(Abbr.ToText(dl)).Count == 52, @"ToText: nur eingeschaltete");

            // Import
            var il = new List<AbbrEntry> { E(@"A", @"1") };
            int added, changed;
            Abbr.Import(il, new List<AbbrEntry> { E(@"A", @"2"), E(@"B", @"3") }, out added, out changed);
            Check(added == 1 && changed == 1 && Find(il, @"A").Short == @"2" && il.Count == 2, @"Import: 1 neu, 1 geändert");

            // ab Werk wiederherstellen
            List<AbbrEntry> rl = Abbr.Defaults();
            rl.Remove(Find(rl, @"Projekt"));
            Find(rl, @"Rechnung").Short = @"Rechn";
            Find(rl, @"Bericht").On = false;
            rl.Remove(Find(rl, @"und"));
            int n = Abbr.RestoreDefaults(rl);
            Check(n == 4, @"RestoreDefaults: 4 zurückgeholt (" + n + @")");
            Dictionary<string, string> orig = Abbr.Defaults().ToDictionary(e => e.Long, e => e.Short);
            Check(rl.Count == 53 && rl.All(e => e.Source == AbbrSource.Factory && e.On && orig[e.Long] == e.Short), @"RestoreDefaults: 53 Factory, an, Original-Kurzformen");

            // Sonderzeichen werden wörtlich ersetzt
            string d5 = Sub(tmp, @"sonderzeichen");
            Settings.Load(d5);
            List<AbbrEntry> l5 = Abbr.Defaults();
            l5.Add(E(@"C++ Projekt", @"CPP"));
            l5.Add(E(@"Kostenstelle", @"$1"));
            Abbr.Save(l5);
            List<KeyValuePair<string, string>> act5 = Abbr.Active();
            r = Rules.Shorten(@"Kosten C++ Projekt Übersicht", 20, @"", act5, true);
            Check(r.Contains(@"CPP"), @"Sonderzeichen: C++ Projekt → CPP (" + r + @")");
            r = Rules.Shorten(@"Kostenstelle Nord Süd West Ost", 20, @"", act5, true);
            Check(r.Contains(@"$1"), @"Sonderzeichen: Kostenstelle → $1 (" + r + @")");
        }
    }
}
