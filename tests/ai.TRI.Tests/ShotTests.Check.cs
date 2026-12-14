using System.Collections.Generic;
using System.Runtime.Versioning;
using Aitri.Resilienz;
using Aitri.Views;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Bildschirmfoto „Resilienz › Prüfen“ (U3, hell/dunkel, deutsch/englisch): das Prüffenster mit Beispielbefunden unter „D:\“ – ohne
    /// Einlesen (der Prüfkern liest echte Ordner über Windows), die Befunde sind vorgegeben.
    /// </summary>
    public partial class ShotTests
    {
        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_Check() => Variants("check", 20_000, RenderCheck);

        [SupportedOSPlatform("windows")]
        static void RenderCheck(string lang, ThemeMode theme, string? file)
        {
            L.Init(lang);
            App.ApplyTheme(theme);
            bool de = lang == "de";
            string root = de ? @"D:\Archiv" : @"D:\Archive";
            static Rec R(string cat, string problem, string dir, string name, bool isDir, long size, string detail)
                => new() { Cat = cat, Problem = problem, Dir = dir, Name = name, IsDir = isDir, Size = size, Detail = detail };
            static Rec Named(string dir, string name)
            {
                var probs = new List<KeyValuePair<string, string>>();
                Rules.NameProblems(name, false, probs);
                return R(C.Name, probs[0].Key, dir, name, false, 120_000, L.T(probs[0].Value));
            }
            var result = new CheckResult
            {
                Files = 1_284, Dirs = 96, Bytes = 3_412_000_000,
                Recs = new List<Rec>
                {
                    R(C.Struct, P.LongPath, root + (de ? @"\Projekte\2019 Umbau Musterstraße 5\Planung\Ausführungsplanung" : @"\Projects\2019 Renovation 5 Sample Street\Planning\Execution planning"),
                        de ? "Lüftungskonzept Obergeschoss Variante B final überarbeitet.pdf" : "Ventilation concept upper floor variant B final revised.pdf", false, 2_400_000, L.F("{0} Zeichen (Grenze {1})", 412, 400)),
                    R(C.Struct, P.LongName, root + (de ? @"\Verträge" : @"\Contracts"),
                        de ? "Mietvertrag Wohnung Musterstraße 5 inklusive aller Anlagen und Nachträge.pdf" : "Rental agreement flat 5 Sample Street including all annexes and addenda.pdf", false, 880_000, L.F("{0} Zeichen ohne Endung (Grenze {1})", 68, 50)),
                    Named(root + (de ? @"\Rechnungen" : @"\Invoices"), "R-1041: Stadtwerke?.pdf"),
                    R(C.Junk, Rules.JunkReason("Thumbs.db", false), root + @"\Scans", "Thumbs.db", false, 24_576, ""),
                    R(C.Junk, Rules.JunkReason(".DS_Store", false), root + (de ? @"\Fotos" : @"\Photos"), ".DS_Store", false, 6_148, ""),
                    R(C.Struct, P.Big, root + (de ? @"\Fotos" : @"\Photos"), de ? "Urlaub 2024 Rohmaterial.mov" : "Holiday 2024 raw footage.mov", false, 291_000_000_000, L.F("{0} (Grenze {1})", "271 GB", "250 GB")),
                },
            };
            var w = new CheckWindow(new[] { root }, (_, _) => System.Threading.Tasks.Task.CompletedTask, autoCheck: false) { Width = 1180, Height = 720 };
            w.Show();
            w.ShowResultForTest(result);
            Shoot(w, lang, file);
            w.Close();
        }
    }
}
