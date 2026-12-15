using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>U3 Teil 2: Bereinigen, Namen reparieren und kürzen aus den Befunden einer Auswahl; Abkürzungen aus Benennung plus Füllwörter.</summary>
    public sealed class CheckActionsTests : IDisposable
    {
        readonly string _root = Path.Combine(Path.GetTempPath(), "aitri-checkfix-" + Guid.NewGuid().ToString("N"));

        public CheckActionsTests()
        {
            Directory.CreateDirectory(Path.Combine(_root, "a"));
            Directory.CreateDirectory(Path.Combine(_root, "b"));
            File.WriteAllText(Path.Combine(_root, "a", "Rechnung der Stadtwerke Musterstadt.pdf"), "1");
            File.WriteAllText(Path.Combine(_root, "a", "Thumbs.db"), "1");
            File.WriteAllText(@"\\?\" + Path.Combine(_root, "b", "Angebot ."), "1");   // Punkt am Ende: Namensproblem (nur mit \\?\ anlegbar)
        }

        public void Dispose()
        {
            try { Directory.Delete(@"\\?\" + _root, true); } catch (IOException) { }
        }

        static Options Opt(string root) => ArchiveTargets.Options(root, ArchiveTarget.OneDrive, 400, 20, 9999, 100, 250);

        [Fact]
        public void CleanRepairShorten_FromSelection_ThenSteps()
        {
            CheckResult r = CheckRun.Run(new[] { Path.Combine(_root, "a"), Path.Combine(_root, "b") }, Opt, new Progress());
            Assert.Equal(2, r.Parts.Count);
            Assert.Equal(new[] { "Thumbs.db" }, CheckActions.Junk(r).Select(x => x.Name).ToArray());
            Assert.Equal(1, CheckActions.Count(r, CheckFix.ShortNames));

            List<RenameProposal> repair = CheckActions.Plan(r, CheckFix.Repair, Opt, new List<KeyValuePair<string, string>>(), new Progress(), null);
            Assert.Equal("Angebot", Assert.Single(repair).NewName);

            var abbr = Abbr.ForShortening(new[] { new KeyValuePair<string, string>("Rechnung", "Rg"), new KeyValuePair<string, string>("Stadtwerke", "SW") });
            RenameProposal shortName = Assert.Single(CheckActions.Plan(r, CheckFix.ShortNames, Opt, abbr, new Progress(), null));
            Assert.True(shortName.NewName.Length - 4 <= 20, shortName.NewName);
            Assert.StartsWith("Rg", shortName.NewName, StringComparison.Ordinal);

            List<Rec> res = Engine.ExecRenames(repair.Concat(new[] { shortName }).ToList(), new Progress());
            var steps = CheckActions.Steps(res);
            Assert.Equal(2, steps.Count);
            Assert.All(steps, s => Assert.True(s.Renamed && File.Exists(s.To), s.To));

            List<Rec> moved = Engine.ExecDelete(CheckActions.Junk(r), Path.Combine(_root, "q"), false, new Progress());
            var (renamed, from, to) = Assert.Single(CheckActions.Steps(moved));
            Assert.False(renamed);
            Assert.False(File.Exists(from));
            Assert.True(File.Exists(to));
        }

        /// <summary>Nur für gewählte Befunde: zählen und planen betrifft nur sie (Prüffenster, Mehrfachauswahl).</summary>
        [Fact]
        public void CountAndPlan_OnlyForGivenFindings()
        {
            CheckResult r = CheckRun.Run(new[] { Path.Combine(_root, "a"), Path.Combine(_root, "b") }, Opt, new Progress());
            List<Rec> junk = CheckActions.Junk(r);
            Assert.Equal(0, CheckActions.Count(junk, CheckFix.ShortNames, marked: true));
            Assert.Equal(1, CheckActions.Count(junk, CheckFix.Clean, marked: true));
            Assert.Equal(1, CheckActions.Count(r.Recs, CheckFix.ShortNames, marked: false));
            int[] counts = CheckActions.Counts(r.Recs, marked: false);
            foreach (CheckFix fix in Enum.GetValues<CheckFix>()) Assert.Equal(CheckActions.Count(r.Recs, fix, marked: false), counts[(int)fix]);
            Assert.Equal(new[] { 1, 0, 0, 0 }, CheckActions.Counts(junk, marked: true));
            var none = new List<KeyValuePair<string, string>>();
            Assert.Empty(CheckActions.Plan(r, CheckFix.ShortNames, junk, Opt, none, new Progress(), null));
            Assert.Empty(CheckActions.Plan(r, CheckFix.Repair, junk, Opt, none, new Progress(), null));
            List<Rec> longName = r.Recs.Where(x => x.Problem == P.LongName).ToList();
            Assert.Single(CheckActions.Plan(r, CheckFix.ShortNames, longName, Opt, none, new Progress(), null));
        }

        // ---- KI-Hinweise (Stand 6): nur markiert ----

        /// <summary>Ein KI-Hinweis auf eine Datei in „a“ (wie ihn CleanupHints.ToRec liefert: mit Größe und Änderungszeit von jetzt).</summary>
        Rec Hint(string name, string content = "Inhalt")
        {
            string a = Path.Combine(_root, "a");
            string full = Path.Combine(a, name);
            if (!File.Exists(full)) File.WriteAllText(full, content);
            var info = new FileInfo(full);
            return CleanupHints.ToRec(new CleanupHint(new HintFile(a, name, info.Length, info.LastWriteTimeUtc), HintKind.Copy, "sieht aus wie eine Kopie"));
        }

        /// <summary>Review Focus 3: ohne Markierung bleiben KI-Hinweise außen vor (und werden gezählt); markiert gehen genau sie in die Quarantäne.</summary>
        [Fact]
        public void Clean_KiHintsOnlyWhenMarked()
        {
            CheckResult r = CheckRun.Run(new[] { Path.Combine(_root, "a"), Path.Combine(_root, "b") }, Opt, new Progress());
            Rec[] hints = { Hint("Bericht - Kopie.txt"), Hint("Bericht (2).txt"), Hint("Setup alt.exe") };
            Rec onJunk = Hint("Thumbs.db");                                       // dieselbe Datei wie ein Befund Datenmüll
            r.Recs.AddRange(hints);
            r.Recs.Add(onJunk);

            Assert.False(CheckActions.IsClean(hints[0], marked: false));
            Assert.True(CheckActions.IsClean(hints[0], marked: true));
            Assert.True(CheckActions.IsClean(CheckActions.Junk(r)[0], marked: false));
            Assert.Equal(1, CheckActions.Count(r.Recs, CheckFix.Clean, marked: false));
            Assert.Equal(1, CheckActions.Counts(r.Recs, marked: false)[(int)CheckFix.Clean]);
            Assert.Equal(1, CheckActions.Count(r, CheckFix.Clean));

            // nichts markiert: alle angezeigten – die Hinweise nicht, aber gezählt für den Satz in der Rückfrage
            CleanPlan none = CheckActions.PlanClean(r, r.Recs, marked: false, shown: r.Recs);
            Assert.Empty(none.Hints);
            Assert.Equal(4, none.HintsLeftOut);
            Assert.Equal(new[] { "Thumbs.db" }, none.Junk.Select(x => x.Name).ToArray());
            Assert.Equal(1, none.Count);

            // zwei markiert: genau die zwei; der dritte angezeigte bleibt außen vor
            var two = new List<Rec> { hints[0], hints[2] };
            Assert.Equal(2, CheckActions.Counts(two, marked: true)[(int)CheckFix.Clean]);
            CleanPlan plan = CheckActions.PlanClean(r, two, marked: true, shown: r.Recs);
            Assert.Equal(two, plan.Hints);
            Assert.Equal(2, plan.HintsLeftOut);
            Assert.Empty(plan.Junk);

            // ein markierter Hinweis auf eine Datei, die schon als Datenmüll geht, wird nur einmal verschoben
            CleanPlan both = CheckActions.PlanClean(r, new List<Rec> { CheckActions.Junk(r)[0], onJunk }, marked: true, shown: r.Recs);
            Assert.Single(both.Junk);
            Assert.Empty(both.Hints);
            Assert.Equal(3, both.HintsLeftOut);
            Assert.Equal(1, CheckActions.Counts(new List<Rec> { CheckActions.Junk(r)[0], onJunk }, marked: true)[(int)CheckFix.Clean]);   // Knopf zählt die Datei einmal
            Assert.Equal(1, CheckActions.Count(new List<Rec> { onJunk, CheckActions.Junk(r)[0] }, CheckFix.Clean, marked: true));

            string q = Path.Combine(_root, "q");
            List<Rec> res = Engine.ExecDelete(plan.Hints, q, false, new Progress());
            Assert.All(res, x => Assert.Equal(C.ResOk, x.Cat));
            var steps = CheckActions.Steps(res);
            Assert.Equal(2, steps.Count);
            Assert.All(steps, s => Assert.True(!File.Exists(s.From) && File.Exists(s.To) && s.To.StartsWith(q, StringComparison.OrdinalIgnoreCase), s.To));
            Assert.True(File.Exists(hints[1].FullPath));
        }

        /// <summary>Review Focus 5: zwischen Hinweis und Bereinigen gelöscht, vergrößert oder neu gespeichert – übersprungen mit Grund, nichts überschrieben.</summary>
        [Fact]
        public void Clean_KiHintFileChangedMeanwhile_Skipped()
        {
            Rec gone = Hint("weg.txt"), bigger = Hint("groesser.txt"), touched = Hint("gespeichert.txt"), ok = Hint("bleibt.txt");
            File.Delete(gone.FullPath);
            File.AppendAllText(bigger.FullPath, " und mehr");
            File.SetLastWriteTimeUtc(touched.FullPath, File.GetLastWriteTimeUtc(touched.FullPath).AddHours(1));   // gleiche Größe, neu gespeichert

            List<Rec> res = Engine.ExecDelete(new List<Rec> { gone, bigger, touched, ok }, Path.Combine(_root, "q"), false, new Progress());
            Assert.Equal(new[] { C.ResSkip, C.ResSkip, C.ResSkip, C.ResOk }, res.Select(x => x.Cat).ToArray());
            Assert.Contains(L.T("nicht mehr vorhanden"), res[0].Status, StringComparison.Ordinal);
            Assert.Contains(L.T("Datei hat sich seit dem Hinweis geändert"), res[1].Status, StringComparison.Ordinal);
            Assert.Contains(L.T("Datei hat sich seit dem Hinweis geändert"), res[2].Status, StringComparison.Ordinal);
            Assert.Equal("Inhalt und mehr", File.ReadAllText(bigger.FullPath));
            Assert.True(File.Exists(touched.FullPath));
            Assert.False(File.Exists(ok.FullPath));
            Assert.Single(CheckActions.Steps(res));
        }

        /// <summary>Ein markierter Hinweis auf die verbleibende Datei einer Gleich-Gruppe, aus der Bereinigen die andere entfernt: bleibt, mit Grund.</summary>
        [Fact]
        public void Clean_KiHintOnRemainingDuplicate_Kept()
        {
            Rec h1 = Hint("Foto.jpg", "gleich"), h2 = Hint("Foto (2).jpg", "gleich");
            ScanItem Item(Rec h) => new ScanItem { Path = h.FullPath, Size = h.Size, WriteTime = h.WriteTime };
            var g = new DupGroup { No = 1, Hash = new string('a', 64), Files = { Item(h1), Item(h2) } };
            var r = new CheckResult { Dups = { g } };
            r.Recs.AddRange(Engine.DupRecs(r.Dups));
            r.Recs.Add(h1);
            r.Recs.Add(h2);
            Rec dup2 = r.Recs.Single(x => x.Cat == C.Dup && x.Name == "Foto (2).jpg");

            // markiert: die Kopie „Foto (2).jpg“ als gleiche Datei und beide Hinweise – „Foto.jpg“ bleibt als letzte der Gruppe stehen
            CleanPlan plan = CheckActions.PlanClean(r, new List<Rec> { dup2, h1, h2 }, marked: true, shown: r.Recs);
            Assert.Equal(new[] { dup2 }, plan.Dups);
            Assert.Empty(plan.Hints);                                              // h2 geht schon als Kopie, h1 bleibt
            Assert.Equal(new[] { h1 }, plan.HintsKept);
            Rec skipped = Engine.SkippedQuarantine(h1, CleanPlan.KeptReason);
            Assert.Equal(C.ResSkip, skipped.Cat);
            Assert.Contains(L.T(CleanPlan.KeptReason), skipped.Status, StringComparison.Ordinal);
            Assert.Empty(CheckActions.Steps(new[] { skipped }));

            // ohne gleiche Kopie im Wirkungsbereich geht der Hinweis allein (die andere Kopie bleibt ja)
            CleanPlan only = CheckActions.PlanClean(r, new List<Rec> { h1 }, marked: true, shown: r.Recs);
            Assert.Equal(new[] { h1 }, only.Hints);
            Assert.Empty(only.HintsKept);
        }

        /// <summary>Hinweise überdauern neues Einlesen: übernommen wird, was noch da, unverändert und unter einem Prüfordner ist – einmal.</summary>
        [Fact]
        public void Keep_OnlyValidHintsUnderRoots()
        {
            Rec ok = Hint("bleibt.txt"), gone = Hint("weg.txt"), changed = Hint("anders.txt"), again = Hint("doppelt.txt");
            File.Delete(gone.FullPath);
            File.AppendAllText(changed.FullPath, "!");
            Assert.True(CleanupHints.StillValid(ok));
            Assert.False(CleanupHints.StillValid(gone));
            Assert.False(CleanupHints.StillValid(changed));

            var r = new CheckResult();
            r.Recs.Add(again);
            int n = CleanupHints.Keep(r, new[] { ok, gone, changed, again }, new[] { Path.Combine(_root, "a") });
            Assert.Equal(1, n);
            Assert.Equal(new[] { again, ok }, r.Recs);

            var other = new CheckResult();
            Assert.Equal(0, CleanupHints.Keep(other, new[] { ok }, new[] { Path.Combine(_root, "b") }));   // nicht unter dem Prüfordner
            Assert.Equal(1, CleanupHints.Keep(other, new[] { ok }, new[] { Path.Combine(_root, "a") + "\\" }));
        }
    }

    /// <summary>Abkürzungen fürs Kürzen: Begriffe aus Benennung zuerst, dazu fest die Füllwörter (ohne Dateizugriff, auf jedem System).</summary>
    public sealed class ShorteningTermsTests
    {
        [Fact]
        public void ForShortening_OwnTermsFirst_PlusOmitWords_LongestFirst()
        {
            var own = new[] { new KeyValuePair<string, string>("Rechnung", "Rech"), new KeyValuePair<string, string>("Stadtwerke", "SW") };
            List<KeyValuePair<string, string>> list = Abbr.ForShortening(own);
            Assert.Equal("Rech", list.Single(x => x.Key == "Rechnung").Value);
            Assert.Contains(list, x => x.Key == "der" && x.Value == "");          // Füllwort bleibt fest dabei
            Assert.DoesNotContain(list, x => x.Key == "Vertrag");                 // Werksliste nur über Benennung
            Assert.True(list.Select(x => x.Key.Length).SequenceEqual(list.Select(x => x.Key.Length).OrderByDescending(x => x)));
            Assert.Equal(Abbr.Defaults().Count(x => !x.Omit), Abbr.FactoryTerms().Count);
        }
    }
}
