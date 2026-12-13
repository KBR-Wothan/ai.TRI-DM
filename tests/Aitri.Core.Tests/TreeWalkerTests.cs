using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Der gemeinsame Ordnerdurchlauf (<see cref="TreeWalker"/>) für flache Ansicht, Index, Suche und Vergleich: Links und Junctions werden
    /// nie verfolgt, versteckte und Systemordner nach Einstellung übersprungen, ausgeschlossene Ordner nie betreten, ein unlesbarer Ordner
    /// gemeldet (nie still übergangen), Abbruch sofort.
    /// </summary>
    public class TreeWalkerTests
    {
        static readonly string Root = Path.Combine(Path.GetTempPath(), "aitri-fake-walk");
        static string P(params string[] parts) => parts.Aggregate(Root, FsPath.Combine);
        static FileEntry F(string n) => FakeFileSystem.File(n);
        static FileEntry D(string n) => FakeFileSystem.Dir(n);
        static readonly WalkRules Plain = new(SkipHidden: true, ExcludedDirs: Array.Empty<string>());
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        /// <summary>Volle Pfade aller gelieferten Einträge (Ordner mit "\" am Ende), sortiert.</summary>
        static string[] Walk(IFileSystem fs, string root, WalkRules rules, bool includeDirs = false, Action<string, FsException>? onError = null)
            => TreeWalker.Walk(fs, root, rules, includeDirs, onError ?? ((_, _) => { }), Ct)
                .Select(i => FsPath.Combine(i.Dir, i.Entry.Name) + (i.Entry.IsDir ? Path.DirectorySeparatorChar.ToString() : ""))
                .Order(StringComparer.OrdinalIgnoreCase).ToArray();

        static string Dir(params string[] parts) => P(parts) + Path.DirectorySeparatorChar;

        // ---- Links und Junctions ----

        /// <summary>Ordnerverzweigung (Junction) über mklink /J – geht ohne Administratorrechte; scheitert sie, sagt der Rückgabewert warum.</summary>
        [SupportedOSPlatform("windows")]
        static string? TryJunction(string link, string target)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return p.ExitCode == 0 && Directory.Exists(link) ? null : "mklink /J fehlgeschlagen (" + p.ExitCode + "): " + output.Trim();
        }

        [Fact]
        [SupportedOSPlatform("windows")]
        public void Walk_SkipsLinksAndJunctions()
        {
            // Fake: ein Ordner mit IsLink wird gemeldet (mit includeDirs), aber nie betreten – auch wenn es dort etwas gäbe
            var link = new FileEntry { Name = "Verweis", Kind = EntryKind.Directory, IsLink = true };
            var fs = new FakeFileSystem()
                .AddDir(P("Baum"), F("a.txt"), link, D("Echt"))
                .AddDir(P("Baum", "Verweis"), F("drin.txt"))
                .AddDir(P("Baum", "Echt"), F("b.txt"));
            Assert.Equal(new[] { P("Baum", "a.txt"), P("Baum", "Echt", "b.txt") }, Walk(fs, P("Baum"), Plain));
            Assert.Equal(new[] { P("Baum", "a.txt"), Dir("Baum", "Echt"), P("Baum", "Echt", "b.txt"), Dir("Baum", "Verweis") },
                Walk(fs, P("Baum"), Plain, includeDirs: true));
            Assert.Contains(TreeWalker.Walk(fs, P("Baum"), Plain, true, (_, _) => { }, Ct), i => i.Entry.Name == "Verweis" && i.Entry.IsLink);
            // auch ohne Überspringen versteckter Ordner: ein Link bleibt unbetreten
            Assert.DoesNotContain(P("Baum", "Verweis", "drin.txt"), Walk(fs, P("Baum"), Plain with { SkipHidden = false }));

            // echt: eine Junction im Baum zeigt auf einen Ordner außerhalb – dessen Dateien erscheinen nicht
            using var t = new TempTree("aitri-walk-");
            t.File("echt/ziel.txt", "z");
            t.File("baum/x.txt", "x");
            t.File("baum/unter/y.txt", "y");
            if (TryJunction(t.P("baum/Verweis"), t.P("echt")) is { } why) Assert.Skip(why);
            IFileSystem win = TestPlatform.Windows().Fs;
            Assert.Equal(new[] { t.P("baum/unter/y.txt"), t.P("baum/x.txt") }, Walk(win, t.P("baum"), Plain));
            string[] withDirs = Walk(win, t.P("baum"), Plain, includeDirs: true);
            Assert.Contains(t.P("baum/Verweis") + Path.DirectorySeparatorChar, withDirs);
            Assert.DoesNotContain(withDirs, p => p.Contains("ziel.txt", StringComparison.OrdinalIgnoreCase));
            Assert.True(File.Exists(t.P("echt/ziel.txt")));   // das Ziel ist unberührt
        }

        // ---- versteckte und Systemordner ----

        [Fact]
        public void Walk_HiddenFolders_SkippedBySetting_ShownWhenOff()
        {
            var hidden = new FileEntry { Name = ".versteckt", Kind = EntryKind.Directory, IsHidden = true };
            var system = new FileEntry { Name = "Systemdaten", Kind = EntryKind.Directory, IsSystem = true };
            var hiddenFile = new FileEntry { Name = "geheim.txt", Kind = EntryKind.File, IsHidden = true };
            var fs = new FakeFileSystem()
                .AddDir(P("Archiv"), F("a.txt"), hiddenFile, hidden, system, D("$RECYCLE.BIN"), D("@eaDir"), D("Rechnungen"))
                .AddDir(P("Archiv", ".versteckt"), F("v.txt"))
                .AddDir(P("Archiv", "Systemdaten"), F("s.txt"))
                .AddDir(P("Archiv", "$RECYCLE.BIN"), F("r.txt"))
                .AddDir(P("Archiv", "@eaDir"), F("e.txt"))
                .AddDir(P("Archiv", "Rechnungen"), F("R-1043.pdf"));

            // Standard: versteckte und Systemordner (auch Papierkörbe ohne Attribut) übersprungen; versteckte Dateien bleiben – über die
            // zeigt wie im Ordner die Ansicht (Versteckte Dateien ein/aus)
            Assert.Equal(new[] { P("Archiv", "a.txt"), P("Archiv", "geheim.txt"), P("Archiv", "Rechnungen", "R-1043.pdf") },
                Walk(fs, P("Archiv"), Plain));
            Assert.Equal(new[] { P("Archiv", "a.txt"), P("Archiv", "geheim.txt"), Dir("Archiv", "Rechnungen"), P("Archiv", "Rechnungen", "R-1043.pdf") },
                Walk(fs, P("Archiv"), Plain, includeDirs: true));

            // Schalter aus: alles
            Assert.Equal(new[]
            {
                P("Archiv", "$RECYCLE.BIN", "r.txt"), P("Archiv", ".versteckt", "v.txt"), P("Archiv", "@eaDir", "e.txt"), P("Archiv", "a.txt"),
                P("Archiv", "geheim.txt"), P("Archiv", "Rechnungen", "R-1043.pdf"), P("Archiv", "Systemdaten", "s.txt"),
            }, Walk(fs, P("Archiv"), Plain with { SkipHidden = false }));

            // der Ausgangsordner selbst wird immer gelesen, auch wenn er versteckt ist
            Assert.Equal(new[] { P("Archiv", ".versteckt", "v.txt") }, Walk(fs, P("Archiv", ".versteckt"), Plain));
        }

        // ---- ausgeschlossene Ordner ----

        [Fact]
        public void Walk_ExcludedDir_Skipped()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("Archiv"), F("a.txt"), D("Alt"), D("Alt2"), D("B"))
                .AddDir(P("Archiv", "Alt"), F("alt.txt"), D("Tiefer"))
                .AddDir(P("Archiv", "Alt", "Tiefer"), F("tief.txt"))
                .AddDir(P("Archiv", "Alt2"), F("alt2.txt"))
                .AddDir(P("Archiv", "B"), F("b.txt"), D("Kopie"))
                .AddDir(P("Archiv", "B", "Kopie"), F("k.txt"));
            // volle Pfade; Schreibweise (Groß/Klein nach NameComparer, Trennzeichen am Ende) egal
            var rules = new WalkRules(true, [P("ARCHIV", "alt") + Path.DirectorySeparatorChar, P("Archiv", "B", "Kopie")]);

            Assert.Equal(new[] { P("Archiv", "a.txt"), P("Archiv", "Alt2", "alt2.txt"), P("Archiv", "B", "b.txt") }, Walk(fs, P("Archiv"), rules));
            // ausgeschlossene Ordner erscheinen auch selbst nicht; ein gleich beginnender Nachbar (Alt2) bleibt
            Assert.Equal(new[] { P("Archiv", "a.txt"), Dir("Archiv", "Alt2"), P("Archiv", "Alt2", "alt2.txt"), Dir("Archiv", "B"), P("Archiv", "B", "b.txt") },
                Walk(fs, P("Archiv"), rules, includeDirs: true));
        }

        // ---- Lesefehler ----

        [Fact]
        public void Walk_UnreadableFolder_ReportedAndContinues()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("Archiv"), F("a.txt"), D("Gesperrt"), D("Netz"), D("C"))
                .AddDir(P("Archiv", "Gesperrt"), F("g.txt"), D("Darunter"))
                .AddDir(P("Archiv", "Gesperrt", "Darunter"), F("d.txt"))
                .AddDir(P("Archiv", "Netz"), F("n1.txt"), F("n2.txt"), F("n3.txt"))
                .AddDir(P("Archiv", "C"), F("c.txt"));
            fs.Fail(P("Archiv", "Gesperrt"));
            // mitten im Ordner bricht die Verbindung ab: was schon gelesen war, bleibt; der Ordner wird gemeldet
            using var _ = fs.InterruptAfter(P("Archiv", "Netz"), 1, new FsException(FsError.NetworkUnreachable, P("Archiv", "Netz"), "Netz weg"));

            var errors = new List<(string Dir, FsException Error)>();
            string[] found = Walk(fs, P("Archiv"), Plain, onError: (dir, e) => errors.Add((dir, e)));

            Assert.Equal(new[] { P("Archiv", "a.txt"), P("Archiv", "C", "c.txt"), P("Archiv", "Netz", "n1.txt") }, found);
            Assert.Equal(2, errors.Count);
            Assert.Contains(errors, e => e.Dir == P("Archiv", "Gesperrt") && e.Error.Error == FsError.AccessDenied);
            Assert.Contains(errors, e => e.Dir == P("Archiv", "Netz") && e.Error.Error == FsError.NetworkUnreachable);

            // der Ausgangsordner selbst: ebenso gemeldet, nichts geliefert, kein Absturz
            errors.Clear();
            Assert.Empty(Walk(fs, P("Archiv", "Gesperrt"), Plain, onError: (dir, e) => errors.Add((dir, e))));
            Assert.Equal(P("Archiv", "Gesperrt"), Assert.Single(errors).Dir);

            // ohne Empfänger für Fehler: nie still übergehen – der Fehler wird geworfen
            var ex = Assert.Throws<FsException>(() => TreeWalker.Walk(fs, P("Archiv"), Plain, false, null, Ct).ToList());
            Assert.Equal(FsError.AccessDenied, ex.Error);
        }

        // ---- Abbruch ----

        [Fact]
        public async Task Walk_Cancel_StopsPromptly()
        {
            // ein sehr langsamer Ordner (je Eintrag 5 ms, 100.000 Einträge: über 8 Minuten); die Einträge kommen einzeln, nicht erst am Ende
            var fs = new FakeFileSystem()
                .AddDir(P("Archiv"), D("Langsam"), D("Danach"))
                .AddDir(P("Archiv", "Danach"), F("danach.txt"))
                .AddMany(P("Archiv", "Langsam"), 100_000);
            fs.Delay(P("Archiv", "Langsam"), 5);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var seen = new ConcurrentQueue<string>();
            Task walk = Task.Run(() =>
            {
                foreach (WalkItem item in TreeWalker.Walk(fs, P("Archiv"), Plain, false, (_, _) => { }, cts.Token)) seen.Enqueue(item.Entry.Name);
            }, Ct);

            var wait = Stopwatch.StartNew();
            while (seen.IsEmpty && wait.ElapsedMilliseconds < 10_000) await Task.Delay(5, Ct);
            Assert.False(seen.IsEmpty);   // die ersten Dateien des langsamen Ordners sind schon da

            var sw = Stopwatch.StartNew();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => walk.WaitAsync(TimeSpan.FromSeconds(5), Ct));
            Assert.True(sw.ElapsedMilliseconds < 1000, "Abbruch dauerte " + sw.ElapsedMilliseconds + " ms");
            Assert.True(seen.Count < 100_000);
            Assert.DoesNotContain("danach.txt", seen);
        }

        // ---- Reihenfolge ----

        [Fact]
        public void Walk_FolderBeforeItsContent()
        {
            var fs = new FakeFileSystem()
                .AddDir(P("Archiv"), D("A"), F("x.txt"))
                .AddDir(P("Archiv", "A"), D("B"), F("a.txt"))
                .AddDir(P("Archiv", "A", "B"), F("b.txt"));
            var order = TreeWalker.Walk(fs, P("Archiv"), Plain, true, (_, _) => { }, Ct).Select(i => FsPath.Combine(i.Dir, i.Entry.Name)).ToList();
            Assert.Equal(5, order.Count);
            Assert.True(order.IndexOf(P("Archiv", "A")) < order.IndexOf(P("Archiv", "A", "a.txt")));
            Assert.True(order.IndexOf(P("Archiv", "A", "B")) < order.IndexOf(P("Archiv", "A", "B", "b.txt")));
            Assert.True(order.IndexOf(P("Archiv", "A")) < order.IndexOf(P("Archiv", "A", "B")));
        }
    }
}
