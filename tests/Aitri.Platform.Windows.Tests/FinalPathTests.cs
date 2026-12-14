using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Aitri.Platform.Windows;
using Xunit;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// <see cref="WinFileSystem.FinalPath"/> und die MCP-Sichtbarkeit (<see cref="ShareGuard"/>) mit echten Verzweigungen (Junctions),
    /// Kurznamen (8.3) und subst-Laufwerken. Alles Angelegte wird auch bei Fehlschlag entfernt (Verzweigung, subst-Laufwerk); was die
    /// Umgebung nicht hergibt, wird übersprungen.
    /// </summary>
    public class FinalPathTests
    {
        readonly WinFileSystem fs = new();

        static McpShare Share(string path, McpAccess access = McpAccess.Read) => new() { Path = path, Access = access };

        [Fact]
        public void FinalPath_Windows_StripsPrefixes_UncAndLong()
        {
            using var t = new TempDir();
            string real = fs.FinalPath(t.Path)!;
            Assert.NotNull(real);
            Assert.False(real.StartsWith(@"\\", StringComparison.Ordinal), real);
            Assert.True(FsPath.IsFullyQualified(real), real);
            Assert.True(fs.IsSameFile(real, t.Path));

            // überlang (über 260 Zeichen): ohne \\?\ zurück, auch wenn die Anfrage es trägt
            string deep = t.Path;
            for (int i = 0; i < 5; i++) deep = Path.Combine(deep, new string((char)('a' + i), 60));
            Directory.CreateDirectory(TempDir.Raw(deep));
            File.WriteAllText(TempDir.Raw(Path.Combine(deep, "Rechnung.pdf")), "x");
            string expected = real + deep.Substring(t.Path.Length) + @"\Rechnung.pdf";
            Assert.True(expected.Length > 260);
            Assert.Equal(expected, fs.FinalPath(Path.Combine(deep, "Rechnung.pdf")));
            Assert.Equal(expected, fs.FinalPath(TempDir.Raw(Path.Combine(deep, "Rechnung.pdf"))));
            // Schreibweise wie auf dem Datenträger
            Assert.Equal(expected, fs.FinalPath(Path.Combine(deep, "RECHNUNG.PDF")));

            Assert.Null(fs.FinalPath(t.P("fehlt")));
            Assert.Null(fs.FinalPath(Path.Combine(t.P("fehlt"), "x.pdf")));

            // UNC (Verwaltungsfreigabe des eigenen Rechners): \\?\UNC\ wird zu \\
            string unc = @"\\localhost\" + real[0] + "$" + real.Substring(2);
            if (!Directory.Exists(unc)) Assert.Skip("Lokal geprüft; die Verwaltungsfreigabe " + unc.Substring(0, 14) + " ist hier nicht erreichbar.");
            string? viaUnc = fs.FinalPath(unc);
            Assert.NotNull(viaUnc);
            Assert.StartsWith(@"\\", viaUnc);
            Assert.False(viaUnc.StartsWith(@"\\?\", StringComparison.Ordinal), viaUnc);
            Assert.Equal(unc, viaUnc, ignoreCase: true);
        }

        [Fact]
        public void FinalPath_DanglingJunction_Null_ButStatSeesIt()
        {
            using var t = new TempDir();
            Directory.CreateDirectory(t.P("ziel"));
            string link = t.P("Verweis");
            if (Junction(link, t.P("ziel")) is { } why) Assert.Skip(why);
            try
            {
                Assert.Equal(fs.FinalPath(t.P("ziel")), fs.FinalPath(link));
                Directory.Delete(t.P("ziel"));
                Assert.Null(fs.FinalPath(link));
                Assert.NotNull(fs.Stat(link));
            }
            finally { RemoveJunction(link); }
        }

        [Fact]
        public void Resolve_ShortName_ResolvedInside()
        {
            using var t = new TempDir();
            string share = t.P("Archiv-mit-langem-Namen");
            string file = Path.Combine(share, "Rechnung-2025-Musterstadt.pdf");
            Directory.CreateDirectory(share);
            File.WriteAllText(file, "x");
            Directory.CreateDirectory(t.P("Archiv-mit-langem-Namen-Geheim"));
            File.WriteAllText(t.P(@"Archiv-mit-langem-Namen-Geheim\geheim-und-lang.txt"), "x");

            string shortFile = ShortPath(file);
            if (!FsPath.Name(shortFile).Contains('~')) Assert.Skip("Das Laufwerk erzeugt keine Kurznamen (8.3).");
            string shortSecret = ShortPath(t.P(@"Archiv-mit-langem-Namen-Geheim\geheim-und-lang.txt"));

            var g = new ShareGuard(fs, [Share(share)]);
            Assert.Equal("Archiv-mit-langem-Namen/Rechnung-2025-Musterstadt.pdf", g.Resolve(shortFile, true, McpAccess.Read)?.Display);
            Assert.Equal("Archiv-mit-langem-Namen/Rechnung-2025-Musterstadt.pdf",
                g.Resolve("Archiv-mit-langem-Namen/" + FsPath.Name(shortFile), true, McpAccess.Read)?.Display);
            Assert.Null(g.Resolve(shortSecret, true, McpAccess.Read));
            Assert.Null(g.Display(shortSecret));

            // die Freigabe selbst über den Kurznamen eingetragen
            var g2 = new ShareGuard(fs, [Share(ShortPath(share))]);
            Assert.Equal("Archiv-mit-langem-Namen", g2.Shares[0].Name);
            Assert.Equal("Archiv-mit-langem-Namen/Rechnung-2025-Musterstadt.pdf", g2.Display(file));
        }

        [Fact]
        public void Resolve_SymlinkOrJunctionLeavingShare_NotFound()
        {
            using var t = new TempDir();
            Directory.CreateDirectory(t.P(@"Archiv\2025"));
            File.WriteAllText(t.P(@"Archiv\2025\Rechnung.pdf"), "x");
            Directory.CreateDirectory(t.P("Privat"));
            File.WriteAllText(t.P(@"Privat\geheim.txt"), "x");
            Directory.CreateDirectory(t.P("weg"));
            string out1 = t.P(@"Archiv\Verweis"), inner = t.P(@"Archiv\Kurz"), dangling = t.P(@"Archiv\Kaputt");
            try
            {
                if ((Junction(out1, t.P("Privat")) ?? Junction(inner, t.P(@"Archiv\2025")) ?? Junction(dangling, t.P("weg"))) is { } why) Assert.Skip(why);
                Directory.Delete(t.P("weg"));
                var g = new ShareGuard(fs, [Share(t.P("Archiv"), McpAccess.Propose)]);

                Assert.Null(g.Resolve("Archiv/Verweis/geheim.txt", true, McpAccess.Read));
                Assert.Null(g.Resolve("Archiv/Verweis", true, McpAccess.Read));
                Assert.Null(g.Resolve("Archiv/Verweis/neu.txt", false, McpAccess.Propose));
                Assert.Null(g.Resolve(Path.Combine(out1, "geheim.txt"), true, McpAccess.Read));
                Assert.Null(g.Display(Path.Combine(out1, "geheim.txt")));
                Assert.Null(g.Resolve("Archiv/Kaputt", false, McpAccess.Propose));
                Assert.Null(g.Resolve("Archiv/Kaputt/neu.txt", false, McpAccess.Propose));
                // gleiche Antwort wie für eine fehlende Datei
                Assert.Null(g.Resolve("Archiv/gibts-nicht.txt", true, McpAccess.Read));

                Assert.Equal("Archiv/2025/Rechnung.pdf", g.Resolve("Archiv/Kurz/Rechnung.pdf", true, McpAccess.Read)?.Display);
            }
            finally
            {
                RemoveJunction(out1);
                RemoveJunction(inner);
                RemoveJunction(dangling);
            }
        }

        [Fact]
        public void Guard_RootsAndRequestsResolvedAlike_MappedDriveAndJunction()
        {
            using var t = new TempDir();
            foreach (string d in new[] { "Projekt", "Belege", "Geheim" })
            {
                Directory.CreateDirectory(t.P(@"Daten\" + d));
                File.WriteAllText(t.P(@"Daten\" + d + @"\" + d + ".txt"), "x");
            }
            Directory.CreateDirectory(t.P("Links"));
            string[] links = [t.P(@"Links\Projekt"), t.P(@"Links\Belege"), t.P(@"Links\Geheim")];
            char? drive = null;
            try
            {
                foreach (string l in links)
                    if (Junction(l, t.P(@"Daten\" + FsPath.Name(l))) is { } why) Assert.Skip(why);

                // Freigabe über die Verzweigung eingetragen, Anfrage über den echten Pfad – und umgekehrt
                var g = new ShareGuard(fs, [Share(t.P(@"Links\Projekt")), Share(t.P(@"Daten\Belege"))]);
                Assert.Equal("Projekt/Projekt.txt", g.Resolve(t.P(@"Daten\Projekt\Projekt.txt"), true, McpAccess.Read)?.Display);
                Assert.Equal("Projekt/Projekt.txt", g.Resolve(t.P(@"Links\Projekt\Projekt.txt"), true, McpAccess.Read)?.Display);
                Assert.Equal("Belege/Belege.txt", g.Resolve(t.P(@"Links\Belege\Belege.txt"), true, McpAccess.Read)?.Display);
                Assert.Null(g.Resolve(t.P(@"Links\Geheim\Geheim.txt"), true, McpAccess.Read));
                Assert.Null(g.Resolve(t.P(@"Daten\Geheim\Geheim.txt"), true, McpAccess.Read));

                // Laufwerk (subst) wie ein verbundenes Netzlaufwerk: Freigabe über das Laufwerk, Anfrage über den echten Pfad und umgekehrt
                drive = Subst(t.P("Daten"), out string? problem);
                if (drive == null) Assert.Skip("Verzweigungen geprüft; subst nicht möglich: " + problem);
                string x = drive + @":\";
                var s = new ShareGuard(fs, [Share(x + "Belege"), Share(t.P(@"Daten\Projekt"))]);
                Assert.Equal(fs.FinalPath(t.P(@"Daten\Belege")), s.Shares[0].Root);
                Assert.Equal("Belege/Belege.txt", s.Resolve(t.P(@"Daten\Belege\Belege.txt"), true, McpAccess.Read)?.Display);
                Assert.Equal("Belege/Belege.txt", s.Resolve(x + @"Belege\Belege.txt", true, McpAccess.Read)?.Display);
                Assert.Equal("Projekt/Projekt.txt", s.Resolve(x + @"Projekt\Projekt.txt", true, McpAccess.Read)?.Display);
                Assert.Null(s.Resolve(x + @"Geheim\Geheim.txt", true, McpAccess.Read));
                Assert.Null(s.Display(x + @"Geheim\Geheim.txt"));
            }
            finally
            {
                if (drive != null) Run("subst " + drive + ": /d", out _);
                foreach (string l in links) RemoveJunction(l);
            }
        }

        // ---------- Helfer (ohne P/Invoke: über cmd.exe) ----------

        static int Run(string command, out string output)
        {
            var psi = new ProcessStartInfo("cmd.exe", "/d /c " + command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi)!;
            output = (p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd()).Trim();
            p.WaitForExit();
            return p.ExitCode;
        }

        /// <summary>Ordnerverzweigung über mklink /J (ohne Administratorrechte); null = angelegt, sonst der Grund.</summary>
        static string? Junction(string link, string target)
            => Run("mklink /J \"" + link + "\" \"" + target + "\"", out string o) == 0 && Directory.Exists(link) ? null : "mklink /J fehlgeschlagen: " + o;

        /// <summary>Entfernt nur die Verzweigung selbst, nie das Ziel.</summary>
        static void RemoveJunction(string link)
        {
            try { if (Directory.Exists(link) || File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(link, false); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        /// <summary>Kurzname (8.3) des ganzen Pfads, wie cmd.exe ihn liefert.</summary>
        static string ShortPath(string path)
        {
            Run("for %I in (\"" + path + "\") do @echo %~sI", out string o);
            return o.Split('\n').Select(l => l.Trim()).Last(l => l.Length > 0);
        }

        /// <summary>Verbindet einen freien Laufwerksbuchstaben per subst; null mit Grund, wenn das nicht geht.</summary>
        static char? Subst(string target, out string? problem)
        {
            var used = DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])).ToHashSet();
            for (char c = 'Z'; c >= 'M'; c--)
            {
                if (used.Contains(c)) continue;
                if (Run("subst " + c + ": \"" + target + "\"", out string o) != 0) { problem = o; return null; }   // nichts angelegt
                if (Directory.Exists(c + @":\")) { problem = null; return c; }
                Run("subst " + c + ": /d", out _);   // angelegt, aber nicht nutzbar: wieder entfernen
                problem = "subst-Laufwerk nicht erreichbar";
                return null;
            }
            problem = "kein freier Laufwerksbuchstabe";
            return null;
        }
    }
}
