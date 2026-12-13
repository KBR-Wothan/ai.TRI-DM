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
    }
}
