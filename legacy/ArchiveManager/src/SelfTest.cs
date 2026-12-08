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
                    case @"merge": MergeTests(); break;
                    case @"words": WordTests(tmp); break;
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

        // ---------- Bereich words: Ideenspeicher (Wörter zählen) ----------
        static MetaIndex.Entry En(string dir, string name, bool isDir)
        {
            return new MetaIndex.Entry { Dir = dir, Name = name, IsDir = isDir };
        }

        static Scanner Fake(params MetaIndex.Entry[] entries)
        {
            var sc = new Scanner(null, null);
            sc.Index = new MetaIndex();
            sc.Index.Entries.AddRange(entries);
            return sc;
        }

        static Idea IdeaOf(List<Idea> ideas, string w)
        {
            return ideas.FirstOrDefault(x => string.Equals(x.Word, w, StringComparison.OrdinalIgnoreCase));
        }

        static void WordTests(string tmp)
        {
            // eigener Datenordner, bevor irgendetwas AppPaths.Data liest
            string data = Sub(tmp, @"daten");
            Environment.SetEnvironmentVariable(@"CSSAM_DATA", data);
            Check(string.Equals(AppPaths.Data, data, StringComparison.OrdinalIgnoreCase), @"AppPaths.Data folgt CSSAM_DATA");
            WordStats.Reload();

            List<string> t = WordStats.Tokens(@"Lohnsteuerbescheinigung 2024-02-21 Müller Beitragsrechnung.pdf", false);
            Check(string.Join(@", ", t) == @"Lohnsteuerbescheinigung, Beitragsrechnung", @"Tokens: ab 8 Buchstaben, ohne Datum (" + string.Join(@", ", t) + @")");
            Check(WordStats.Tokens(@"Rechnungen rechnungen RECHNUNGEN.txt", false).Count == 1, @"Tokens: je Name ein Wort, ohne Groß-/Kleinschreibung");
            Check(WordStats.Tokens(@"20240221 123456789 Projektakte", false).SequenceEqual(new[] { @"Projektakte" }), @"Tokens: Zahlen nie");
            Check(WordStats.Tokens(@"Unterlagen.Archiviert", true).Contains(@"Archiviert"), @"Tokens: Ordnername ohne Endung abschneiden");

            // Zählen: Wort W zweimal in Name 1 (zählt einmal) und einmal in Name 2; Name 1 ist zu lang
            const string dir = @"C:\Test";
            var entries = new[]
            {
                En(dir, @"Wortbeispiel und Wortbeispiel eins.txt", false),
                En(dir, @"Wortbeispiel zwei.txt", false),
                En(dir, @"Anderes.txt", false),
            };
            var recs = new List<Rec> { new Rec { Dir = dir, Name = @"Wortbeispiel und Wortbeispiel eins.txt", Problem = ToxArchiv.P.LongName } };
            Dictionary<string, Idea> c = WordStats.Count(entries, recs);
            Idea w = c.ContainsKey(@"wortbeispiel") ? c[@"wortbeispiel"] : null;
            Check(w != null && w.Names == 2 && w.TooLong == 1, @"Count: Names 2, TooLong 1 (" + (w == null ? @"fehlt" : w.Names + @"/" + w.TooLong) + @")");

            // zweimal derselbe Ordner zählt nicht doppelt
            string kunde = data + @"\Kunde", kunden = data + @"\Kunden";
            Scanner s1 = Fake(En(kunde, @"Vertragsunterlagen Nord.pdf", false), En(kunde, @"Vertragsunterlagen Süd.pdf", false));
            s1.Recs.Add(new Rec { Dir = kunde, Name = @"Vertragsunterlagen Nord.pdf", Problem = ToxArchiv.P.LongPath });
            WordStats.Update(kunde, s1);
            WordStats.Update(kunde, s1);
            Idea v = IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Vertragsunterlagen");
            Check(v != null && v.Names == 2 && v.TooLong == 1, @"Update zweimal: nicht verdoppelt (" + (v == null ? @"fehlt" : v.Names + @"/" + v.TooLong) + @")");

            // Überlappung: Kunde und Kunden sind verschieden; ein Unterordner ändert nichts; der Elternordner ersetzt beide
            WordStats.Update(kunden, Fake(En(kunden, @"Kundenkorrespondenz.docx", false)));
            Check(WordStats.Folders().Count == 2, @"Überlappung: Kunde und Kunden sind zwei Ordner (" + WordStats.Folders().Count + @")");
            WordStats.Update(kunde + @"\Sub", Fake(En(kunde + @"\Sub", @"Unterordnerwort.txt", false)));
            Check(WordStats.Folders().Count == 2 && IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Unterordnerwort") == null, @"Überlappung: Unterordner eines gezählten Ordners ändert nichts");
            WordStats.Update(data, Fake(En(kunde, @"Vertragsunterlagen Nord.pdf", false), En(kunden, @"Kundenkorrespondenz.docx", false), En(data, @"Elternordnerwort.txt", false)));
            List<FolderInfo> fo = WordStats.Folders();
            Check(fo.Count == 1 && string.Equals(fo[0].Root, data, StringComparison.OrdinalIgnoreCase) && fo[0].Names == 3, @"Überlappung: Elternordner ersetzt beide (" + fo.Count + @")");

            // Herausnehmen
            WordStats.Update(tmp + @"\Anderer", Fake(En(tmp + @"\Anderer", @"Sonderwortliste.txt", false)));
            Check(IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Sonderwortliste") != null, @"Remove: vorher vorhanden");
            WordStats.Remove(tmp + @"\Anderer");
            Check(IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Sonderwortliste") == null && IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Elternordnerwort") != null, @"Remove: nur Wörter dieses Ordners weg");

            // Entscheidungen überstehen Reload; Liste und Verworfene werden ausgeblendet; Reihenfolge
            Scanner sr = Fake(
                En(tmp + @"\Reihe", @"Haeufigeswort A.txt", false), En(tmp + @"\Reihe", @"Haeufigeswort B.txt", false), En(tmp + @"\Reihe", @"Haeufigeswort C.txt", false),
                En(tmp + @"\Reihe", @"Langnamewort A.txt", false), En(tmp + @"\Reihe", @"Verwerfenwort.txt", false), En(tmp + @"\Reihe", @"Zusammenfassung Teil.txt", false));
            sr.Recs.Add(new Rec { Dir = tmp + @"\Reihe", Name = @"Langnamewort A.txt", Problem = ToxArchiv.P.LongName });
            WordStats.Update(tmp + @"\Reihe", sr);
            WordStats.Reject(@"verwerfenwort", true);
            WordStats.SetDraft(@"Haeufigeswort", @"HW", IdeaOrigin.Ai);
            WordStats.Reload();
            var list = new List<AbbrEntry> { E(@"zusammenfassung", @"Zsfg") };
            List<Idea> ideas = WordStats.Ideas(list, false);
            Check(IdeaOf(ideas, @"Verwerfenwort") == null && IdeaOf(ideas, @"Zusammenfassung") == null, @"Ideas: ohne Verworfene und ohne Langformen der Liste");
            Idea h = IdeaOf(ideas, @"Haeufigeswort");
            Check(h != null && h.Draft == @"HW" && h.Origin == IdeaOrigin.Ai, @"Ideas: Entwurf übersteht Reload");
            Idea rj = IdeaOf(WordStats.Ideas(list, true), @"Verwerfenwort");
            Check(rj != null && rj.Rejected, @"Ideas: Verworfene anzeigen");
            bool ordered = true;
            for (int i = 1; i < ideas.Count; i++)
                if (ideas[i].TooLong > ideas[i - 1].TooLong || (ideas[i].TooLong == ideas[i - 1].TooLong && ideas[i].Names > ideas[i - 1].Names)) ordered = false;
            Check(ordered && ideas.Count > 0 && ideas[0].TooLong >= 1, @"Ideas: sortiert nach zu lang, dann Namen");

            // Ende zu Ende: einlesen, Befundliste speichern → Wörter da; Wortdateien weg → FillFromCaches holt sie zurück
            string root = Sub(tmp, @"echt");
            File.WriteAllText(Path.Combine(root, @"Lohnsteuerbescheinigung Mitarbeiterin Nordniederlassung 2024.pdf"), @"x");
            File.WriteAllText(Path.Combine(root, @"Lohnsteuerbescheinigung Kurz.pdf"), @"x");
            var o = new Options { Root = root, MaxName = 30 };
            var sc = new Scanner(o, new Progress());
            sc.Run();
            ScanCache.Save(sc, o, DateTime.Now);
            Idea l = IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Lohnsteuerbescheinigung");
            Check(l != null && l.Names == 2 && l.TooLong == 1, @"Ende zu Ende: Wörter nach dem Speichern der Befundliste (" + (l == null ? @"fehlt" : l.Names + @"/" + l.TooLong) + @")");
            Check(ScanCache.Roots().Any(x => string.Equals(x, root, StringComparison.OrdinalIgnoreCase)), @"ScanCache.Roots kennt den Ordner");
            foreach (string f in Directory.GetFiles(Path.Combine(data, @"Woerter"), @"*.words")) File.Delete(f);
            WordStats.Reload();
            Check(IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Lohnsteuerbescheinigung") == null, @"Ende zu Ende: ohne Wortdateien leer");
            WordStats.FillFromCaches();
            Check(IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Lohnsteuerbescheinigung") != null, @"FillFromCaches: Wörter wieder da");

            // „Herausnehmen“ hält, bis der Ordner neu eingelesen wird – auch über FillFromCaches und Neuladen hinweg
            WordStats.Remove(root);
            WordStats.FillFromCaches();
            Check(IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Lohnsteuerbescheinigung") == null, @"Herausnehmen: bleibt draußen nach FillFromCaches");
            WordStats.Reload();
            WordStats.FillFromCaches();
            Check(IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Lohnsteuerbescheinigung") == null, @"Herausnehmen: bleibt draußen nach Neuladen");
            ScanCache.Save(sc, o, DateTime.Now);
            Check(IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Lohnsteuerbescheinigung") != null, @"Herausnehmen: neues Einlesen zählt wieder");

            // verschachtelte Wortdateien auf der Platte (anderes Programmfenster, fehlgeschlagenes Löschen) zählen nicht doppelt
            string par = tmp + @"\Nest", kid = par + @"\Kind";
            WordStats.Update(kid, Fake(En(kid, @"Kinderordnerwort.txt", false)));
            string kidFile = Path.Combine(data, @"Woerter", ScanCache.Hash(kid) + @".words");
            byte[] kidBytes = File.ReadAllBytes(kidFile);
            WordStats.Update(par, Fake(En(kid, @"Kinderordnerwort.txt", false), En(par, @"Elternwortliste.txt", false)));
            File.WriteAllBytes(kidFile, kidBytes);
            WordStats.Reload();
            Idea kw = IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Kinderordnerwort");
            Check(kw != null && kw.Names == 1 && !WordStats.Folders().Any(f => string.Equals(f.Root, kid, StringComparison.OrdinalIgnoreCase)),
                @"Verschachtelt: Unterordner-Datei zählt nicht doppelt (" + (kw == null ? @"fehlt" : kw.Names.ToString()) + @")");
            WordStats.Folders();
            File.WriteAllBytes(kidFile, kidBytes);   // ein anderes Fenster legt sie nach dem Laden wieder an
            WordStats.Update(par, Fake(En(kid, @"Kinderordnerwort.txt", false), En(par, @"Elternwortliste.txt", false)));
            kw = IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Kinderordnerwort");
            Check(!File.Exists(kidFile) && kw != null && kw.Names == 1, @"Verschachtelt: Einlesen des Elternordners sieht die Datei des anderen Fensters");

            // Entscheidungen: was ein anderes Fenster gespeichert hat, bleibt; eine gesperrte Datei wird nicht überschrieben
            string decFile = Path.Combine(data, @"Woerter", @"entscheidungen.txt");
            WordStats.Reject(@"Erstesverworfen", true);
            File.AppendAllText(decFile, @"Fremdverworfen" + "\t1\t\t0\r\n");
            WordStats.Reject(@"Drittesverworfen", true);
            string dec = File.ReadAllText(decFile);
            Check(dec.Contains(@"Erstesverworfen") && dec.Contains(@"Fremdverworfen") && dec.Contains(@"Drittesverworfen"), @"Entscheidungen: anderes Fenster bleibt erhalten");
            using (new FileStream(decFile, FileMode.Open, FileAccess.Read, FileShare.None)) WordStats.Reject(@"Gesperrtwort", true);
            WordStats.Reject(@"Nachherwort", true);
            dec = File.ReadAllText(decFile);
            Check(dec.Contains(@"Fremdverworfen") && dec.Contains(@"Gesperrtwort") && dec.Contains(@"Nachherwort"), @"Entscheidungen: nach gesperrter Datei geht nichts verloren");

            // Rückfrage vor dem Senden nennt alles, was gesendet wird
            Check(AbbrForm.AiConsentText(3).Contains(@"Abkürzungen"), @"Rückfrage nennt die mitgesendeten Abkürzungen");

            // Registerkarte „Ideen“: Übernehmen und Weglassen landen in der Arbeitskopie der Liste und verschwinden aus den Ideen
            Settings.Load(Sub(tmp, @"ideenfenster"));
            WordStats.SetDraft(@"Lohnsteuerbescheinigung", @"LStB", IdeaOrigin.Manual);
            WordStats.Update(tmp + @"\Weg", Fake(En(tmp + @"\Weg", @"Nordniederlassung Bericht.txt", false)));
            using (var af = new AbbrForm(50))
            {
                af.ShowIdeas();
                Check(af.TestHasIdea(@"Lohnsteuerbescheinigung") && af.TestHasIdea(@"Nordniederlassung"), @"Ideen-Fenster: Wörter vorhanden");
                af.TestTake(@"Lohnsteuerbescheinigung", false);
                af.TestTake(@"Nordniederlassung", true);
                Check(!af.TestHasIdea(@"Lohnsteuerbescheinigung") && !af.TestHasIdea(@"Nordniederlassung"), @"Ideen-Fenster: übernommene Wörter ausgeblendet");
                Check(af.TestRow(@"Lohnsteuerbescheinigung") == @"LStB|Idea|abkürzen" && af.TestRow(@"Nordniederlassung") == @"|Idea|weglassen",
                    @"Ideen-Fenster: in der Liste mit Herkunft Ideenspeicher (" + af.TestRow(@"Lohnsteuerbescheinigung") + @" / " + af.TestRow(@"Nordniederlassung") + @")");
            }
            Check(Find(Abbr.Load(), @"Lohnsteuerbescheinigung") == null, @"Ideen-Fenster: ohne Speichern bleibt die gespeicherte Liste unverändert");

            // nur geänderte Wortdateien werden neu gelesen
            WordStats.Folders();
            int read0 = WordStats.FilesRead;
            WordStats.Folders();
            WordStats.Ideas(new List<AbbrEntry>(), false);
            Check(WordStats.FilesRead == read0, @"Neu lesen: unveränderte Dateien nicht erneut (" + (WordStats.FilesRead - read0) + @")");
            string wf = Directory.GetFiles(Path.Combine(data, @"Woerter"), @"*.words")[0];
            File.AppendAllText(wf, @"Nachgetragenwort" + "\t1\t0\r\n");
            File.SetLastWriteTimeUtc(wf, DateTime.UtcNow.AddMinutes(1));
            WordStats.Folders();
            Check(WordStats.FilesRead == read0 + 1 && IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Nachgetragenwort") != null, @"Neu lesen: genau die geänderte Datei (" + (WordStats.FilesRead - read0) + @")");

            // Ersatzweg ohne Verzeichnis: ein Name mit mehreren Befunden zählt einmal
            var noIdx = new Scanner(null, null);
            noIdx.Recs.Add(new Rec { Dir = tmp + @"\OhneIndex", Name = @"Mehrfachbefund Datei.txt", Problem = ToxArchiv.P.LongName });
            noIdx.Recs.Add(new Rec { Dir = tmp + @"\OhneIndex", Name = @"Mehrfachbefund Datei.txt", Problem = ToxArchiv.P.LongPath });
            WordStats.Update(tmp + @"\OhneIndex", noIdx);
            Idea mb = IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Mehrfachbefund");
            Check(mb != null && mb.Names == 1 && mb.TooLong == 1, @"Ohne Verzeichnis: Name mit zwei Befunden zählt einmal (" + (mb == null ? @"fehlt" : mb.Names + @"/" + mb.TooLong) + @")");

            // derselbe Ordner über Laufwerksbuchstabe und Netzwerkpfad zählt einmal
            Func<string, string> oldResolver = WordStats.DriveToUnc;
            WordStats.DriveToUnc = d => string.Equals(d, @"Q:", StringComparison.OrdinalIgnoreCase) ? @"\\server\freigabe" : null;
            WordStats.Update(@"Q:\Archiv", Fake(En(@"Q:\Archiv", @"Laufwerksbuchstabe.txt", false)));
            WordStats.Update(@"\\server\freigabe\Archiv", Fake(En(@"\\server\freigabe\Archiv", @"Laufwerksbuchstabe.txt", false)));
            Idea lw = IdeaOf(WordStats.Ideas(new List<AbbrEntry>(), false), @"Laufwerksbuchstabe");
            Check(lw != null && lw.Names == 1 && WordStats.Folders().Count(f => f.Root.EndsWith(@"\Archiv")) == 1, @"Laufwerk und UNC: ein Ordner (" + (lw == null ? @"fehlt" : lw.Names.ToString()) + @")");
            WordStats.DriveToUnc = oldResolver;

            // Schreibfehler im Datenordner werden gemeldet
            string bad = Sub(tmp, @"kaputt");
            File.WriteAllText(Path.Combine(bad, @"Woerter"), @"keine Ordner");
            Environment.SetEnvironmentVariable(@"CSSAM_DATA", bad);
            WordStats.Reload();
            WordStats.Reject(@"Schreibfehlerwort", true);
            Check(WordStats.LastWriteError != null, @"Schreibfehler: gemeldet");
            Environment.SetEnvironmentVariable(@"CSSAM_DATA", data);
            WordStats.Reload();
            WordStats.Reject(@"Schreibfehlerwort", false);
            Check(WordStats.LastWriteError == null, @"Schreibfehler: nach erfolgreichem Schreiben zurückgesetzt");

            // Geschwindigkeit: 200.000 Einträge
            var big = new List<MetaIndex.Entry>(200000);
            for (int i = 0; i < 200000; i++)
                big.Add(En(@"C:\Gross\Ordner" + (i % 500), @"Lohnsteuerbescheinigung " + (i % 997) + @" Abteilungsbesprechung Quartalsbericht Nummer" + i + @".pdf", false));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Dictionary<string, Idea> bc = WordStats.Count(big, new List<Rec>());
            sw.Stop();
            Check(sw.ElapsedMilliseconds < 3000 && bc.Count >= 3, @"Count: 200.000 Einträge in " + sw.ElapsedMilliseconds + @" ms");
            Environment.SetEnvironmentVariable(@"CSSAM_DATA", null);
        }

        // ---------- Bereich merge: Neuberechnung im Vorschlagsfenster ----------
        static Proposal P(string old, string neu, Origin o, bool on)
        {
            return new Proposal { Dir = @"C:\Test", OldName = old, NewName = neu, Origin = o, Checked = on, Reason = @"Test" };
        }

        static void MergeTests()
        {
            var old = new List<Proposal>
            {
                P(@"A.txt", @"Hand.txt", Origin.Manual, true),
                P(@"B.txt", @"b1.txt", Origin.Rules, false),
                P(@"C.txt", @"c1.txt", Origin.Cut, true),
                P(@"E.txt", @"e1.txt", Origin.Manual, true),
            };
            old[0].Suggested = @"a1.txt"; old[0].SuggestedOrigin = Origin.Rules;
            var fresh = new List<Proposal>
            {
                P(@"A.txt", @"a2.txt", Origin.Rules, true),
                P(@"B.txt", @"b2.txt", Origin.Rules, true),
                P(@"C.txt", @"c2.txt", Origin.Rules, true),
                P(@"D.txt", @"d2.txt", Origin.Rules, true),
            };
            List<Proposal> m = ProposalForm.Merge(old, fresh);
            Func<string, Proposal> get = n => m.FirstOrDefault(x => x.OldName == n);
            Check(m.Count == 5, @"Merge: 5 Zeilen (" + m.Count + @")");
            Check(get(@"A.txt") != null && get(@"A.txt").NewName == @"Hand.txt" && get(@"A.txt").Origin == Origin.Manual && get(@"A.txt").Checked, @"Merge: Handänderung bleibt");
            Check(get(@"A.txt") != null && get(@"A.txt").Suggested == @"a2.txt", @"Merge: Handzeile merkt sich den neuen Vorschlag");
            Check(get(@"B.txt") != null && get(@"B.txt").NewName == @"b2.txt" && !get(@"B.txt").Checked, @"Merge: abgewähltes Häkchen bleibt aus");
            Check(get(@"C.txt") != null && get(@"C.txt").NewName == @"c2.txt" && get(@"C.txt").Origin == Origin.Rules && get(@"C.txt").Checked, @"Merge: neuer Vorschlag mit Herkunft Regeln, Häkchen an");
            Check(get(@"D.txt") != null, @"Merge: neue Zeile kommt dazu");
            Check(get(@"E.txt") != null && get(@"E.txt").NewName == @"e1.txt" && get(@"E.txt").Origin == Origin.Manual, @"Merge: Handzeile ohne neue Planung bleibt");

            var old2 = new List<Proposal> { P(@"F.txt", @"f1.txt", Origin.Rules, true), P(@"G.txt", @"G.txt", Origin.Cut, false) };
            var fresh2 = new List<Proposal> { P(@"F.txt", @"F.txt", Origin.Rules, true), P(@"G.txt", @"g2.txt", Origin.Rules, true) };
            List<Proposal> m2 = ProposalForm.Merge(old2, fresh2);
            Check(!m2.First(x => x.OldName == @"F.txt").Checked, @"Merge: unveränderter Name ist aus, auch wenn vorher an");
            Check(m2.First(x => x.OldName == @"G.txt").Checked, @"Merge: vorher nicht kürzbar, jetzt kürzbar → an");

            List<string> w = AbbrAddForm.Words(@"Protokoll Abteilungsbesprechung Lagerverwaltung 2024.pdf", false);
            Check(string.Join(@", ", w) == @"Abteilungsbesprechung, Lagerverwaltung, Protokoll", @"Words: längste zuerst, ohne Zahl und Endung (" + string.Join(@", ", w) + @")");
            List<string> wd = AbbrAddForm.Words(@"Ablage.Archiv Rechnungen", true);
            Check(wd.Contains(@"Archiv") && wd.Contains(@"Rechnungen"), @"Words: Ordnername ohne Endung abschneiden (" + string.Join(@", ", wd) + @")");

            var all = new List<Proposal>
            {
                P(@"Protokoll Sitzung.txt", @"x.txt", Origin.Cut, true),
                P(@"protokoll Nord.txt", @"y.txt", Origin.Cut, true),
                P(@"Protokollführung.txt", @"z.txt", Origin.Cut, true),
                P(@"Alt-Protokoll.txt", @"w.txt", Origin.Cut, true),
            };
            Check(AbbrAddForm.Affected(@"Protokoll", all, all[0]) == 2, @"Affected: ganze Wörter, ohne Groß-/Kleinschreibung, ohne eigene Zeile (" + AbbrAddForm.Affected(@"Protokoll", all, all[0]) + @")");

            // Pfad-Modus: Vorschlag und Warnzeile „nicht automatisch kürzbar“ haben denselben Schlüssel – beide müssen bleiben
            var old3 = new List<Proposal> { P(@"H", @"H1", Origin.Rules, true), P(@"H", @"H", Origin.None, false), P(@"I.txt", @"i1.txt", Origin.Rules, true) };
            var fresh3 = new List<Proposal> { P(@"H", @"H2", Origin.Rules, true), P(@"H", @"H", Origin.None, false), P(@"I.txt", @"i2.txt", Origin.Rules, true) };
            List<Proposal> m3 = ProposalForm.Merge(old3, fresh3);
            Check(m3.Count == 3 && m3.Count(x => x.OldName == @"H") == 2 && m3.Any(x => x.NewName == @"H2"), @"Merge: gleicher Schlüssel zweimal – beide Zeilen bleiben (" + m3.Count + @")");
            var fresh4 = new List<Proposal> { P(@"H", @"H2", Origin.Rules, true), P(@"H", @"H", Origin.None, false), P(@"H", @"H", Origin.None, false) };
            Check(ProposalForm.Merge(new List<Proposal> { P(@"H", @"H1", Origin.Rules, true) }, fresh4).Count == 3, @"Merge: zusätzliche neue Zeilen mit gleichem Schlüssel kommen dazu");

            // Handänderung auch dann merken, wenn die Spalte „Herkunft“ ausgeblendet ist (Vorschläge ohne Herkunft)
            Proposal pe = P(@"J.txt", @"J.txt", Origin.None, false);
            ProposalForm.ApplyEdit(pe, @"Eigener Name.txt", true);
            Check(pe.Origin == Origin.Manual && pe.NewName == @"Eigener Name.txt" && pe.Checked, @"ApplyEdit: Handänderung gemerkt");
            List<Proposal> m5 = ProposalForm.Merge(new List<Proposal> { pe }, new List<Proposal> { P(@"J.txt", @"j2.txt", Origin.Rules, true) });
            Check(m5.Count == 1 && m5[0].NewName == @"Eigener Name.txt", @"Merge: Handänderung ohne Herkunftsspalte bleibt");
            Proposal pr = P(@"K.txt", @"k1.txt", Origin.None, true);
            ProposalForm.ApplyEdit(pr, @"k2.txt", false);
            Check(pr.Origin == Origin.None && pr.NewName == @"k2.txt", @"ApplyEdit: ohne Herkunft (z. B. Repariere Namen) bleibt die Herkunft leer");

            // Fenster „Abkürzungen“: Import und „ab Werk wiederherstellen“ ändern halbfertige Zeilen nicht
            Settings.Load(Path.Combine(Path.GetTempPath(), @"cssam-selftest-merge-" + Guid.NewGuid().ToString(@"N").Substring(0, 8)));
            using (var f = new AbbrForm(50))
            {
                f.TestNewRow(@"Halbfertig");
                f.TestImport(new List<AbbrEntry> { E(@"Importiert", @"Imp") });
                Check(f.TestOmit(@"Halbfertig") == false && f.TestOmit(@"Importiert") == false, @"Import: halbfertige Zeile bleibt „abkürzen“");
                f.TestRestore();
                Check(f.TestOmit(@"Halbfertig") == false && f.TestOmit(@"der") == true, @"Wiederherstellen: halbfertige Zeile bleibt „abkürzen“");
            }

            // Vorschlagsfenster: ohne Rückfrage an Claude gesendet → steht im Hinweis oben (bleibt sichtbar, solange das Fenster offen ist)
            string hint = MainForm.RenameHint(new List<Proposal>(), @"Zusatz.", MainForm.SentNote(12));
            Check(hint.Contains(MainForm.SentNote(12)) && MainForm.SentNote(12).Contains(@"12"), @"Hinweis nennt die ohne Rückfrage gesendeten Namen");
            Check(!MainForm.RenameHint(new List<Proposal>(), @"Zusatz.", null).Contains(@"gesendet"), @"Hinweis ohne Sendung unverändert");
        }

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

            // Ideenspeicher: KI-Vorschläge für einzelne Wörter (ohne echten Abruf)
            string si = Claude.SuggestInput(new[] { @"Lohnsteuerbescheinigung" }, abbr, @"de");
            Check(si.Contains(@"""words"":[""Lohnsteuerbescheinigung""]") && si.Contains(@"""abbreviations"":[{""long"":""Zusammenfassung"",""short"":""Zsfg""}]") && si.Contains(@"""note_language"":""de"""),
                @"SuggestInput: Wörter, Abkürzungen als Vorbild (ohne Wörter zum Weglassen), Sprache (" + si + @")");
            Check(Claude.SuggestInstructions.Contains(@"""words""") && Claude.SuggestInstructions.Contains(@"""note_language"""), @"Anweisung für Wortvorschläge");
            string answer = @"{""items"":[" +
                @"{""word"":""Lohnsteuerbescheinigung"",""short"":""LStB"",""note"":""übliche Abkürzung""}," +
                @"{""word"":""Beitragsrechnung"",""short"":""Beitragsrechnungen"",""note"":""""}," +
                @"{""word"":""Fremdwort"",""short"":""X"",""note"":""""}," +
                @"{""word"":""Vertragsunterlagen"",""short"":""V/U"",""note"":""""}]}";
            var asked = new[] { @"Lohnsteuerbescheinigung", @"Beitragsrechnung", @"Vertragsunterlagen" };
            Dictionary<string, KeyValuePair<string, string>> res = Claude.ParseSuggestions(answer, asked, new List<AbbrEntry>());
            Check(res.Count == 1 && res.ContainsKey(@"Lohnsteuerbescheinigung") && res[@"Lohnsteuerbescheinigung"].Key == @"LStB" && res[@"Lohnsteuerbescheinigung"].Value == @"übliche Abkürzung",
                @"ParseSuggestions: nur gültige, angefragte Vorschläge (" + res.Count + @")");
            Check(Claude.ParseSuggestions(answer, asked, new List<AbbrEntry> { E(@"lohnsteuerbescheinigung", @"Lst") }).Count == 0, @"ParseSuggestions: schon in der Liste → verworfen");
            Check(Claude.ParseSuggestions(@"kein JSON", asked, new List<AbbrEntry>()).Count == 0, @"ParseSuggestions: unbrauchbare Antwort → nichts, keine Ausnahme");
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
            l5.Add(E(@"Angebot (neu)", @"AngN"));
            Abbr.Save(l5);
            List<KeyValuePair<string, string>> act5 = Abbr.Active();
            r = Rules.Shorten(@"Kosten C++ Projekt Übersicht", 20, @"", act5, true);
            Check(r.Contains(@"CPP"), @"Sonderzeichen: C++ Projekt → CPP (" + r + @")");
            r = Rules.Shorten(@"Kostenstelle Nord Süd West Ost", 20, @"", act5, true);
            Check(r.Contains(@"$1"), @"Sonderzeichen: Kostenstelle → $1 (" + r + @")");
            r = Rules.Shorten(@"Kunde Angebot (neu) Nord Süd Ost", 20, @"", act5, true);
            Check(r.Contains(@"AngN") && !r.Contains(@"("), @"Sonderzeichen: Angebot (neu) → AngN (" + r + @")");

            // zwei Programmfenster aus demselben Ordner: Speichern überschreibt nicht, was das andere inzwischen gespeichert hat
            string d7 = Sub(tmp, @"zwei");
            string ini7 = Path.Combine(d7, iniName);
            Settings.Load(d7);
            Abbr.Init(d7);
            Settings.Set(@"Sprache", @"de");
            Check(Settings.Save(), @"zwei Fenster: erstes Speichern");
            // das andere Fenster ergänzt die Liste und eine eigene Einstellung
            string[] other = File.ReadAllLines(ini7, Encoding.UTF8)
                .Select(x => x.StartsWith(@"Abkuerzungen=") ? x + @"|Zusatz=Z" : x).Concat(new[] { @"Fremd=1" }).ToArray();
            File.WriteAllLines(ini7, other, new UTF8Encoding(true));
            Settings.Set(@"Sprache", @"en");
            Check(Settings.Save(), @"zwei Fenster: zweites Speichern");
            string txt7 = File.ReadAllText(ini7, Encoding.UTF8);
            Check(txt7.Contains(@"Zusatz=Z") && txt7.Contains(@"Fremd=1") && txt7.Contains(@"Sprache=en"), @"zwei Fenster: Änderungen des anderen bleiben erhalten");
            Check(Find(Abbr.Load(), @"Zusatz") != null, @"zwei Fenster: nach dem Speichern gilt auch die Liste des anderen");
            // Auffrischen: neue Werte von der Platte, eigene ungespeicherte Änderungen gehen vor
            File.WriteAllText(ini7, File.ReadAllText(ini7, Encoding.UTF8).Replace(@"Fremd=1", @"Fremd=2") + @"Lokal=fremd" + "\r\n", new UTF8Encoding(true));
            Settings.Set(@"Lokal", @"eigen");
            Settings.Refresh();
            Check(Settings.Get(@"Fremd", @"") == @"2" && Settings.Get(@"Lokal", @"") == @"eigen", @"Refresh: fremde Werte neu, eigene ungespeicherte bleiben");

            // eine Langform mit # am Anfang ginge bei Export/Import als Kommentar verloren
            Check(Abbr.Check(new List<AbbrEntry>(), E(@"#Projekt", @"P")) != null, @"Check: Langform mit # am Anfang ungültig");
            Check(Abbr.Check(new List<AbbrEntry>(), E(@"Projekt#1", @"P1")) == null, @"Check: # in der Mitte gültig");

            // „Abkürzung anlegen“ schaltet einen ausgeschalteten Eintrag wieder ein (statt „steht schon in der Liste“)
            string d8 = Sub(tmp, @"einschalten");
            Settings.Load(d8);
            List<AbbrEntry> l8 = Abbr.Defaults();
            Find(l8, @"Bericht").On = false;
            Abbr.Save(l8);
            bool pers8;
            string err8 = AbbrAddForm.Add(@"bericht", @"Bt", out pers8);
            AbbrEntry b8 = Find(Abbr.Load(), @"Bericht");
            Check(err8 == null && b8 != null && b8.On && b8.Short == @"Bt" && Abbr.Load().Count == 53, @"Anlegen: ausgeschalteter Eintrag wird eingeschaltet und übernimmt die Kurzform");
            Check(AbbrAddForm.Add(@"Bericht", @"Bx", out pers8) != null, @"Anlegen: eingeschalteter Eintrag meldet weiterhin „steht schon in der Liste“");
        }
    }
}
