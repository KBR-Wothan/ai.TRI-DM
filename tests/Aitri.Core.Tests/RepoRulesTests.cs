using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Regeln für das öffentliche Repository: keine unsichtbaren Zeichen als Literal in Code und Oberflächenbeschreibungen (immer als Escape mit Backslash, u und vier Hexziffern).</summary>
    public class RepoRulesTests
    {
        /// <summary>Unsichtbare oder missverständliche Zeichen, die nur als Escape im Quelltext stehen dürfen (Codepunkte hexadezimal, damit diese Datei selbst keines enthält).</summary>
        static bool IsInvisible(char c) =>
            c is (char)0xFEFF or (char)0x00AD or (char)0x2028 or (char)0x2029
            || (c >= (char)0x200B && c <= (char)0x200F)
            || (c >= (char)0x202A && c <= (char)0x202E)
            || (c >= (char)0x2060 && c <= (char)0x2064)
            || (c >= (char)0xE000 && c <= (char)0xF8FF);

        /// <summary>Die Wurzel des Repositorys: der Ordner mit <c>Directory.Build.props</c>, vom Testordner aus aufwärts gesucht.</summary>
        static string FindRoot()
        {
            for (string? dir = AppContext.BaseDirectory; dir != null; dir = Path.GetDirectoryName(dir))
                if (File.Exists(Path.Combine(dir, @"Directory.Build.props"))) return dir;
            throw new DirectoryNotFoundException(@"Directory.Build.props nicht gefunden");
        }

        [Fact]
        public void RepoRules_NoLiteralInvisibleCharacters()
        {
            string root = FindRoot();
            var found = new List<string>();
            int scannedCs = 0, scannedAxaml = 0;      // der Lauf darf nicht „leer“ bestehen (falsche Wurzel, Dateiendungen, Filter)
            foreach (string top in new[] { @"src", @"tests" })
            {
                string dir = Path.Combine(root, top);
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.EnumerateFiles(dir, @"*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(file);
                    if (ext != @".cs" && ext != @".axaml") continue;
                    string rel = Path.GetRelativePath(root, file);
                    string[] parts = rel.Split(Path.DirectorySeparatorChar);
                    if (parts.Contains(@"bin") || parts.Contains(@"obj")) continue;
                    if (ext == @".cs") scannedCs++;
                    else scannedAxaml++;
                    int line = 1;
                    // ReadAllText entfernt das BOM am Dateianfang: das ist Kodierung, kein Literal im Text
                    foreach (char c in File.ReadAllText(file, Encoding.UTF8))
                    {
                        if (c == '\n') line++;
                        else if (IsInvisible(c)) found.Add($"{rel}:{line} U+{(int)c:X4}");
                    }
                }
            }
            Assert.True(scannedCs > 0 && scannedAxaml > 0, $"Es wurden keine Dateien geprüft (.cs: {scannedCs}, .axaml: {scannedAxaml}); Wurzel: {root}");
            Assert.True(found.Count == 0, "Unsichtbare Zeichen als Literal:\n" + string.Join("\n", found));
        }

        /// <summary>Textdateien, die ins Repository gehören (Quelltext, Oberflächen, Sprachdateien, Dokumentation, Skripte, Projektdateien).</summary>
        static readonly string[] TextExtensions =
            [@".cs", @".axaml", @".txt", @".md", @".ps1", @".json", @".xml", @".csproj", @".props", @".targets", @".yml", @".yaml", @".ini", @".sln"];

        /// <summary>
        /// Persönliche Pfade: ein Pfad auf dem Laufwerk V: oder unter C:\Users\ (auch mit / oder doppeltem \ wie in C#-Zeichenketten). Ein
        /// Pfad heißt: nach dem Trenner folgt ein Name. Die Regel selbst („keine Pfade wie `C:\Users\…` oder `V:\`“) und die Suchmuster in
        /// tools\release.ps1 nennen nur den Anfang ohne Namen dahinter und gelten deshalb nicht als Pfad.
        /// </summary>
        static readonly System.Text.RegularExpressions.Regex PersonalPath = new(
            @"(?<![A-Za-z0-9])V:(\\{1,2}|/)[A-Za-z0-9_]|C:(\\{1,2}|/)Users(\\{1,2}|/)[A-Za-z0-9_]",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        [Theory]
        [InlineData(@"(""V" + @":\A\B\x.tmp"" -> qDir\V\A\B\x.tmp)", true)]
        [InlineData(@"string p = ""v" + @":\\Daten\\a.txt"";", true)]
        [InlineData(@"C" + @":\Users\Muster\Desktop", true)]
        [InlineData(@"C" + @":/Users/Muster", true)]
        [InlineData(@"keine Pfade wie `C:\Users\…` oder `V:\`", false)]
        [InlineData(@"if ($x) { $found += 'V:\' }", false)]
        [InlineData(@"(""X:\A\B\x.tmp"" -> qDir\X\A\B\x.tmp)", false)]
        [InlineData(@"DEV:\Daten", false)]
        public void RepoRules_PersonalPathPattern(string line, bool personal) => Assert.Equal(personal, PersonalPath.IsMatch(line));

        /// <summary>
        /// Öffentliches Repository: keine persönlichen Pfade (Laufwerk V:, Benutzerordner unter C:\Users\) in den Textdateien unter src, tests,
        /// docs, tools und in README.md. tools\test.ps1 spiegelt diese Ordner mit; fehlt einer (außer tools), scheitert der Test, statt leer zu
        /// bestehen.
        /// </summary>
        [Fact]
        public void RepoRules_NoPersonalPaths()
        {
            string root = FindRoot();
            var found = new List<string>();
            var scanned = new Dictionary<string, int>();
            var files = new List<string>();
            foreach (string top in new[] { @"src", @"tests", @"docs", @"tools" })
            {
                string dir = Path.Combine(root, top);
                scanned[top] = 0;
                if (!Directory.Exists(dir)) continue;
                foreach (string file in Directory.EnumerateFiles(dir, @"*", SearchOption.AllDirectories))
                {
                    string[] parts = Path.GetRelativePath(root, file).Split(Path.DirectorySeparatorChar);
                    // Build, geladene Werkzeuge und unverändert übernommene Lizenztexte Dritter (tools\licenses: deren Beispiele, nicht unsere)
                    if (parts.Contains(@"bin") || parts.Contains(@"obj") || parts.Contains(@"tesseract") || parts.Contains(@"licenses")) continue;
                    if (!TextExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) continue;
                    files.Add(file);
                    scanned[top]++;
                }
            }
            string readme = Path.Combine(root, @"README.md");
            Assert.True(File.Exists(readme), "README.md fehlt in " + root);
            files.Add(readme);
            foreach (string file in files)
            {
                string rel = Path.GetRelativePath(root, file);
                int line = 0;
                foreach (string text in File.ReadLines(file, Encoding.UTF8))
                {
                    line++;
                    if (PersonalPath.Match(text) is { Success: true } m) found.Add($"{rel}:{line}: …{m.Value}…");
                }
            }
            Assert.True(scanned[@"src"] > 0 && scanned[@"tests"] > 0 && scanned[@"docs"] > 0,
                $"Es wurden zu wenige Dateien geprüft (src {scanned[@"src"]}, tests {scanned[@"tests"]}, docs {scanned[@"docs"]}); Wurzel: {root}");
            Assert.True(found.Count == 0, "Persönliche Pfade im Repository:\n" + string.Join("\n", found));
        }
    }
}
