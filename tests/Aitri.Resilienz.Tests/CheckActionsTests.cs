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
            Assert.Equal(0, CheckActions.Count(junk, CheckFix.ShortNames));
            Assert.Equal(1, CheckActions.Count(junk, CheckFix.Clean));
            Assert.Equal(1, CheckActions.Count(r.Recs, CheckFix.ShortNames));
            int[] counts = CheckActions.Counts(r.Recs);
            foreach (CheckFix fix in Enum.GetValues<CheckFix>()) Assert.Equal(CheckActions.Count(r.Recs, fix), counts[(int)fix]);
            Assert.Equal(new[] { 1, 0, 0, 0 }, CheckActions.Counts(junk));
            var none = new List<KeyValuePair<string, string>>();
            Assert.Empty(CheckActions.Plan(r, CheckFix.ShortNames, junk, Opt, none, new Progress(), null));
            Assert.Empty(CheckActions.Plan(r, CheckFix.Repair, junk, Opt, none, new Progress(), null));
            List<Rec> longName = r.Recs.Where(x => x.Problem == P.LongName).ToList();
            Assert.Single(CheckActions.Plan(r, CheckFix.ShortNames, longName, Opt, none, new Progress(), null));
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
