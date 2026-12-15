using System.Collections.Generic;
using System.Runtime.Versioning;
using Aitri.Resilienz;
using Aitri.Testing;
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

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_CheckProposals() => Variants("check-proposals", 20_000, RenderProposals);

        /// <summary>Ohne ai.TRI dahinter: zeigt nichts, ohne KI und ohne Rückgängig.</summary>
        [SupportedOSPlatform("windows")]
        sealed class ShotCheckHost : ICheckHost
        {
            public System.Threading.Tasks.Task ShowInFilesAsync(string dir, string name) => System.Threading.Tasks.Task.CompletedTask;
            public System.Threading.Tasks.Task<IReadOnlyList<KeyValuePair<string, string>>> TermsAsync()
                => System.Threading.Tasks.Task.FromResult<IReadOnlyList<KeyValuePair<string, string>>>([]);
            public KiService? Ki => null;
            public bool KiAvailable(KiFeature f) => false;
            public System.Threading.Tasks.Task<KiResult?> SendKiAsync(KiRequest r, System.Threading.CancellationToken ct, System.Action<string>? failed = null, Avalonia.Controls.Window? owner = null) => System.Threading.Tasks.Task.FromResult<KiResult?>(null);
            public UndoJournal? Undo => null;
            readonly FakePlatform _platform = new();
            public IFileSystem Fs => _platform.Fs;
            public void Changed(IReadOnlyList<PathChange> changes) { }
            public KeyMap Keys { get; } = KeyMap.FromTemplate(KeyMapTemplates.Commander);
            public Job? DeletePermanent(IReadOnlyList<string> paths) => null;
        }

        /// <summary>Vorschläge „Namen kürzen“ mit Herkunft Regeln, KI, abgeschnitten und einem nicht kürzbaren Eintrag.</summary>
        [SupportedOSPlatform("windows")]
        static void RenderProposals(string lang, ThemeMode theme, string? file)
        {
            L.Init(lang);
            App.ApplyTheme(theme);
            bool de = lang == "de";
            string dir = de ? @"D:\Archiv\Verträge" : @"D:\Archive\Contracts";
            RenameProposal P(string old, string nw, Origin origin, string? ai = null, bool manual = false)
            {
                var p = new RenameProposal { Dir = dir, OldName = old, NewName = nw, Origin = origin, AiNote = ai, Manual = manual, Checked = !manual };
                p.Reason = manual ? L.T("Nicht automatisch kürzbar – bitte manuell anpassen") : L.F("{0} ({1} → {2} Zeichen)", L.T(Aitri.Resilienz.P.LongName), old.Length - 4, nw.Length - 4);
                return p;
            }
            var props = de
                ? new List<RenameProposal>
                {
                    P("Mietvertrag Wohnung Musterstraße 5 inklusive aller Anlagen und Nachträge.pdf", "Mietvertrag Whg Musterstr 5 inkl Anl u Nachtr.pdf", Origin.Rules),
                    P("Auftragsbestätigung Heizungswartung Elektro Beispiel GmbH 2026.pdf", "AB Heizungswartung Elektro Beispiel 2026.pdf", Origin.Rules),
                    P("Zusammenfassung der Besprechung zur Hausratversicherung vom Frühjahr.docx", "Bespr Hausratvers Frühjahr Zsfg.docx", Origin.Ai, "Datum und Füllwörter gestrichen"),
                    P("Kündigungsbestätigung Fitnessstudio Mitgliedschaft Nummer 4711 Kopie.pdf", "Kündigungsbest Fitnessstudio Mitgl 4711 Ko.pdf", Origin.Cut),
                    P("Grundstücksverkehrsgenehmigungszuständigkeitsübertragungsverordnung.pdf", "Grundstücksverkehrsgenehmigungszuständigkeitsübertragungsverordnung.pdf", Origin.None, manual: true),
                }
                : new List<RenameProposal>
                {
                    P("Rental agreement flat 5 Sample Street including all annexes and addenda.pdf", "Rental agmt flat 5 Sample St incl annexes addenda.pdf", Origin.Rules),
                    P("Order confirmation heating maintenance Sample Electric Ltd 2026.pdf", "Order conf heating maint Sample Electric 2026.pdf", Origin.Rules),
                    P("Summary of the meeting about the household insurance in spring.docx", "Mtg household insurance spring summary.docx", Origin.Ai, "dropped filler words"),
                    P("Cancellation confirmation gym membership number 4711 copy.pdf", "Cancellation conf gym membership 4711 co.pdf", Origin.Cut),
                    P("Pneumonoultramicroscopicsilicovolcanoconiosis_supplementaryreport.pdf", "Pneumonoultramicroscopicsilicovolcanoconiosis_supplementaryreport.pdf", Origin.None, manual: true),
                };
            var w = new ProposalsWindow(L.T("Namen kürzen"), props, null);
            w.Show();
            Shoot(w, lang, file);
            w.Close();
        }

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
                Files = 1_284, Dirs = 96, Bytes = 3_412_000_000, CachedAt = new System.DateTime(2026, 12, 12, 18, 40, 0),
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
            var w = new CheckWindow(new[] { root }, new ShotCheckHost(), autoCheck: false) { Width = 1180, Height = 720 };
            w.Show();
            w.ShowResultForTest(result);
            Shoot(w, lang, file);
            w.Close();
        }

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_CheckHints() => Variants("check-hints", 20_000, RenderCheckHints);

        /// <summary>
        /// Das Prüffenster mit KI-Hinweisen (Stand 6): neutrale Beispieldaten, die Hinweise wie nach einer Antwort der KI (ohne echte Anfrage)
        /// über <see cref="CleanupHints.ToRec"/> zu Befunden gemacht, daneben ein gewöhnlicher Befund.
        /// </summary>
        [SupportedOSPlatform("windows")]
        static void RenderCheckHints(string lang, ThemeMode theme, string? file)
        {
            L.Init(lang);
            App.ApplyTheme(theme);
            bool de = lang == "de";
            string root = de ? @"D:\Archiv" : @"D:\Archive";
            System.DateTime when = new(2024, 3, 14, 9, 0, 0, System.DateTimeKind.Utc);
            CleanupHint H(string rel, long size, HintKind kind, string reason) => new(new HintFile(root, rel, size, when), kind, reason);
            var hints = de
                ? new List<CleanupHint>
                {
                    H(@"Verträge\Mietvertrag - Kopie.pdf", 880_000, HintKind.Copy, "Name mit „Kopie“, gleiche Größe wie Mietvertrag.pdf"),
                    H(@"Berichte\Quartal 3 alt.docx", 412_000, HintKind.Version, "Ältere Fassung neben Quartal 3.docx"),
                    H(@"Downloads\setup-beispiel-2.1.exe", 148_000_000, HintKind.Installer, "Installationsdatei, nach der Einrichtung entbehrlich"),
                    H(@"Entwürfe\~Skizze.tmp", 3_072, HintKind.Temp, "Temporäre Datei"),
                    H(@"Fotos\Rohmaterial 2019.mov", 8_400_000_000, HintKind.OldLarge, "Groß und seit über drei Jahren unverändert"),
                }
                : new List<CleanupHint>
                {
                    H(@"Contracts\Rental agreement - copy.pdf", 880_000, HintKind.Copy, "Name contains “copy”, same size as Rental agreement.pdf"),
                    H(@"Reports\Quarter 3 old.docx", 412_000, HintKind.Version, "Older version next to Quarter 3.docx"),
                    H(@"Downloads\setup-sample-2.1.exe", 148_000_000, HintKind.Installer, "Installer, not needed after setup"),
                    H(@"Drafts\~Sketch.tmp", 3_072, HintKind.Temp, "Temporary file"),
                    H(@"Photos\Raw footage 2019.mov", 8_400_000_000, HintKind.OldLarge, "Large and unchanged for over three years"),
                };
            var recs = new List<Rec>();
            foreach (CleanupHint h in hints) recs.Add(CleanupHints.ToRec(h));
            recs.Add(new Rec { Cat = C.Junk, Problem = Rules.JunkReason("Thumbs.db", false), Dir = root + @"\Scans", Name = "Thumbs.db", Size = 24_576 });
            var result = new CheckResult
            {
                Files = 1_284, Dirs = 96, Bytes = 3_412_000_000, Recs = recs,
                Heading = L.F("{0} Hinweise aus {1} von {2} Dateien", 5, 400, 1_284),
            };
            var w = new CheckWindow(new[] { root }, new ShotCheckHost(), autoCheck: false) { Width = 1180, Height = 720 };
            w.Show();
            w.ShowResultForTest(result);
            Shoot(w, lang, file);
            w.Close();
        }
    }
}
