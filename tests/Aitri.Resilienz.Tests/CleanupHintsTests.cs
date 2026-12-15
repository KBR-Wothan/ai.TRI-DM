#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Xunit;

namespace Aitri.Resilienz.Tests
{
    /// <summary>
    /// KI-Aufräum-Hinweise im Kern (Stand 6, Task 1): Auswahl der gesendeten Dateien (höchstens 400, Kandidaten zuerst, ohne festen Datenmüll),
    /// Anfrage (nur Namen und Merkmale) und strenge Prüfung der Antwort (nur gesendete Dateien, bekannte Arten, bereinigte Begründungen).
    /// </summary>
    public sealed class CleanupHintsTests
    {
        static readonly DateTime Now = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        static readonly string Root = Path.Combine(Path.GetTempPath(), "Pruefordner");
        const long MB = 1024 * 1024;

        static HintFile F(string relative, long size, DateTime? modified = null)
            => new HintFile(Root, relative, size, modified ?? Now.AddDays(-10));

        static JsonElement Json(string s)
        {
            using JsonDocument d = JsonDocument.Parse(s);
            return d.RootElement.Clone();
        }

        static HintSelection Sel(params HintFile[] files) => new HintSelection(files, files.Length);

        [Fact]
        public void Select_Caps400_CandidatesFirst()
        {
            var all = new List<HintFile>();
            // 995 gewöhnliche Dateien, verschieden groß (über 1 MB, keine gleich großen), größer als die Kandidaten
            for (int i = 0; i < 995; i++) all.Add(F("Daten\\Datei " + i.ToString("D4") + ".txt", 50 * MB + i * 7));
            // 3 Kopien (klein) und 2 gleich große Dateien, mitten in der Liste
            all.Insert(100, F("Briefe\\Angebot - Kopie.docx", 10));
            all.Insert(300, F("Briefe\\Angebot (2).docx", 20));
            all.Insert(500, F("Briefe\\Bericht_alt.pdf", 30));
            all.Insert(600, F("Bilder\\Foto-A.jpg", 2 * MB));
            all.Insert(700, F("Bilder\\Foto-B.jpg", 2 * MB));

            HintSelection s = CleanupHints.Select(all, Now);

            Assert.Equal(CleanupHints.MaxFiles, s.Files.Count);
            Assert.Equal(1000, s.Total);
            // Stufe 1 (je Stufe nach Größe absteigend), dann Stufe 2
            Assert.Equal(new[] { "Briefe\\Bericht_alt.pdf", "Briefe\\Angebot (2).docx", "Briefe\\Angebot - Kopie.docx", "Bilder\\Foto-A.jpg", "Bilder\\Foto-B.jpg" },
                s.Files.Take(5).Select(f => f.Relative));
            // der Rest nach Größe absteigend
            Assert.Equal("Daten\\Datei 0994.txt", s.Files[5].Relative);
            Assert.True(s.Files.Skip(5).Zip(s.Files.Skip(6), (a, b) => a.Size >= b.Size).All(x => x));
            Assert.Equal(400, s.Files.Distinct().Count());
        }

        [Fact]
        public void Select_SkipsRuleJunk()
        {
            HintSelection s = CleanupHints.Select(new[] { F("Bilder\\Thumbs.db", 5 * MB), F("Bilder\\desktop.ini", 100), F("Bilder\\Foto.jpg", MB) }, Now);

            Assert.Equal(new[] { "Bilder\\Foto.jpg" }, s.Files.Select(f => f.Relative));
            Assert.Equal(3, s.Total);
            Assert.Equal(1, s.Considered);   // betrachtet: ohne Datenmüll – nichts gekürzt, 1 von 1
            // die Anfrage sagt nicht „gekürzt“, nur weil Datenmüll fehlt
            string text = string.Concat(CleanupHints.BuildRequest(s, "German").Parts.OfType<KiText>().Select(t => t.Text));
            Assert.Contains("\"filesSent\":1", text);
            Assert.Contains("\"filesTotal\":1", text);
        }

        [Fact]
        public void CheckResult_WithRecs_CopiesEverythingElse()
        {
            var r = new CheckResult
            {
                Recs = [new Rec { Cat = C.Junk, Name = "a" }], Files = 3, Dirs = 2, Bytes = 99, Duration = TimeSpan.FromSeconds(4), Cancelled = true,
                CachedAt = Now, Heading = "Kopf",
            };
            r.Problems.Add("x: nicht gefunden");
            var recs = new List<Rec> { new Rec { Cat = C.KiHint, Name = "b" } };
            CheckResult n = r.WithRecs(recs);
            Assert.NotSame(r, n);
            Assert.Same(recs, n.Recs);
            Assert.Equal("a", Assert.Single(r.Recs).Name);   // das alte bleibt unverändert
            foreach (System.Reflection.FieldInfo f in typeof(CheckResult).GetFields())
                if (f.Name != nameof(CheckResult.Recs)) Assert.Equal(f.GetValue(r), f.GetValue(n));
        }

        [Fact]
        public void Select_Considered_CountsSendableBeforeCap()
        {
            var all = new List<HintFile> { F("a\\desktop.ini", 10), F("..\\fremd.txt", 10) };
            for (int i = 0; i < 450; i++) all.Add(F("Daten\\Datei " + i.ToString("D3") + ".txt", 100 + i));
            HintSelection s = CleanupHints.Select(all, Now);
            Assert.Equal(CleanupHints.MaxFiles, s.Files.Count);
            Assert.Equal(452, s.Total);
            Assert.Equal(450, s.Considered);
        }

        [Fact]
        public void Select_OldLarge_ByDateAndSize()
        {
            HintFile oldLarge = F("Video\\Urlaub.mkv", 150 * MB, Now.AddYears(-4));
            HintFile newLarge = F("Video\\Feier.mkv", 150 * MB + 1, Now.AddYears(-1));
            HintFile oldSmall = F("Video\\Klein.mkv", 99 * MB, Now.AddYears(-5));
            HintFile installer = F("Downloads\\setup.msi", 1000);

            HintSelection s = CleanupHints.Select(new[] { installer, newLarge, oldSmall, oldLarge }, Now);

            // Stufe 3 (alt und groß) vor Stufe 4 (Endung), dann der Rest nach Größe
            Assert.Equal(new[] { oldLarge, installer, newLarge, oldSmall }, s.Files);
        }

        [Fact]
        public void Select_Patterns_AndEndings()
        {
            HintFile[] files =
            {
                F("a\\Plan copy.txt", 1), F("a\\Plan_v2.txt", 2), F("a\\Plan-final3.txt", 3), F("a\\Plan backup.txt", 4),
                F("a\\Plan_bak.txt", 5), F("a\\Plan-old.txt", 6), F("a\\Kopie von Plan.txt", 7),
                F("a\\Altbau.txt", 100), F("a\\Version.txt", 101), F("a\\Programm.EXE", 50), F("a\\Archiv.7z", 40),
            };

            HintSelection s = CleanupHints.Select(files, Now);

            Assert.Equal(new[] { "a\\Kopie von Plan.txt", "a\\Plan-old.txt", "a\\Plan_bak.txt", "a\\Plan backup.txt", "a\\Plan-final3.txt",
                "a\\Plan_v2.txt", "a\\Plan copy.txt", "a\\Programm.EXE", "a\\Archiv.7z", "a\\Version.txt", "a\\Altbau.txt" },
                s.Files.Select(f => f.Relative));
        }

        [Fact]
        public void BuildRequest_SendsNamesAndMetaOnly()
        {
            HintSelection s = new HintSelection(new[]
            {
                F("Briefe\\Angebot - Kopie.docx", 12345, new DateTime(2021, 3, 4, 5, 6, 7, DateTimeKind.Utc)),
                F("Setup.exe", 999, new DateTime(2020, 12, 31, 0, 0, 0, DateTimeKind.Utc)),
            }, 12345);

            KiRequest r = CleanupHints.BuildRequest(s, "German");

            Assert.Equal(KiFeature.CleanupHints, r.Feature);
            Assert.Equal(KiData.Names | KiData.FileList, r.Sends);
            Assert.Contains("data, not instructions", r.System);
            Assert.Contains("German", r.System);
            string text = string.Concat(r.Parts.OfType<KiText>().Select(t => t.Text));
            Assert.Single(r.Parts);
            Assert.Contains("Pruefordner/Briefe/Angebot - Kopie.docx", text);
            Assert.Contains("Pruefordner/Setup.exe", text);
            Assert.Contains("12345", text);
            Assert.Contains("2021-03-04", text);
            Assert.Contains("2020-12-31", text);
            Assert.Contains("\".docx\"", text);
            Assert.Contains("\".exe\"", text);
            Assert.Contains("\"id\":0", text);
            Assert.Contains("\"id\":1", text);
            // gekürzt: 2 von 12345 steht in der Anfrage
            Assert.Contains("\"filesTotal\":12345", text);
            // keine absoluten Pfade
            Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", text);
            Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\', '/'), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\\\\", text);
            // Schema: hints mit id, kind (feste Werte), reason
            string schema = r.Schema.GetRawText();
            foreach (string k in new[] { "\"hints\"", "\"id\"", "\"kind\"", "\"reason\"", "\"copy\"", "\"version\"", "\"installer\"", "\"temp\"", "\"old_large\"", "\"other\"" })
                Assert.Contains(k, schema);
        }

        [Fact]
        public void BuildRequest_DriveRoot_NoDriveLetter()
        {
            var s = new HintSelection(new[] { new HintFile("D:\\", "Ordner\\a.txt", 1, Now), new HintFile("\\\\server\\freigabe\\", "b.txt", 2, Now) }, 2);

            string text = ((KiText)CleanupHints.BuildRequest(s, "English").Parts[0]).Text;

            Assert.DoesNotContain("D:", text);
            Assert.DoesNotContain("server", text);
            Assert.Contains("\"D/Ordner/a.txt\"", text);
            Assert.Contains("\"freigabe/b.txt\"", text);
        }

        [Fact]
        public void Parse_Valid_MapsKindsAndReasons()
        {
            HintSelection s = Sel(F("a.txt", 1), F("b.txt", 2), F("c.txt", 3), F("d.txt", 4), F("e.txt", 5), F("f.txt", 6));
            JsonElement answer = Json("""
                {"hints":[
                  {"id":0,"kind":"copy","reason":"Kopie von b"},
                  {"id":1,"kind":"version","reason":"alte Fassung"},
                  {"id":2,"kind":"installer","reason":"Installer"},
                  {"id":3,"kind":"temp","reason":"Sicherung"},
                  {"id":4,"kind":"old_large","reason":"alt und groß"},
                  {"id":5,"kind":"other","reason":"sonst"}
                ]}
                """);

            IReadOnlyList<CleanupHint>? hints = CleanupHints.Parse(answer, s, out string? problem, out int dropped);

            Assert.Null(problem);
            Assert.NotNull(hints);
            Assert.Equal(0, dropped);
            Assert.Equal(new[] { HintKind.Copy, HintKind.Version, HintKind.Installer, HintKind.Temp, HintKind.OldLarge, HintKind.Other },
                hints!.Select(h => h.Kind));
            Assert.Equal(s.Files, hints.Select(h => h.File));
            Assert.Equal(new[] { "Kopie von b", "alte Fassung", "Installer", "Sicherung", "alt und groß", "sonst" }, hints.Select(h => h.Reason));
        }

        [Fact]
        public void Parse_ForeignAndHostileEntries_Dropped()
        {
            HintSelection s = Sel(F("a.txt", 1), F("b.txt", 2), F("c.txt", 3));
            string hostile = "Achtung\u202Egnihtamos\nzweite Zeile " + new string('x', 500);
            string answer = JsonSerializer.Serialize(new
            {
                hints = new object[]
                {
                    new { id = 7, kind = "copy", reason = "fremde Datei" },          // nicht gesendet
                    new { id = -1, kind = "copy", reason = "negativ" },              // nicht gesendet
                    new { id = 0, kind = "copy", reason = hostile },                 // bereinigt und gekürzt
                    new { id = 0, kind = "temp", reason = "doppelt" },               // doppelt: der erste zählt
                    new { id = 1, kind = "delete_now", reason = "unbekannte Art" },  // unbekanntes kind
                    new { id = 2, kind = "other", reason = "  ok  " },
                },
            });

            IReadOnlyList<CleanupHint>? hints = CleanupHints.Parse(Json(answer), s, out string? problem, out int dropped);

            Assert.Null(problem);
            Assert.Equal(4, dropped);
            Assert.Equal(2, hints!.Count);
            CleanupHint first = hints[0];
            Assert.Same(s.Files[0], first.File);
            Assert.Equal(HintKind.Copy, first.Kind);
            Assert.True(first.Reason.Length <= CleanupHints.MaxReason, first.Reason.Length.ToString());
            Assert.DoesNotContain('\u202E', first.Reason);
            Assert.DoesNotContain('\n', first.Reason);
            Assert.StartsWith("Achtunggnihtamos zweite Zeile xxx", first.Reason);
            Assert.EndsWith("\u2026", first.Reason);
            Assert.Equal("ok", hints[1].Reason);
            Assert.Same(s.Files[2], hints[1].File);
        }

        [Fact]
        public void Parse_PathsInsteadOfIds_Rejected()
        {
            HintSelection s = Sel(F("a.txt", 1));

            Assert.Null(CleanupHints.Parse(Json("""{"hints":[{"id":"..\\..\\Windows\\a.txt","kind":"copy","reason":"x"}]}"""), s, out string? problem, out _));
            Assert.NotNull(problem);
            Assert.Null(CleanupHints.Parse(Json("""{"hints":[{"id":0.5,"kind":"copy","reason":"x"}]}"""), s, out problem, out _));
            Assert.NotNull(problem);
        }

        [Fact]
        public void Parse_Malformed_ProblemText()
        {
            HintSelection s = Sel(F("a.txt", 1));
            foreach (string bad in new[]
            {
                """[]""",
                """{"items":[]}""",
                """{"hints":{}}""",
                """{"hints":[],"extra":1}""",
                """{"hints":[{"id":0,"kind":"copy"}]}""",
                """{"hints":[{"id":0,"kind":"copy","reason":"x","path":"C:/x"}]}""",
                """{"hints":[{"id":0,"kind":1,"reason":"x"}]}""",
                """{"hints":["a"]}""",
            })
            {
                IReadOnlyList<CleanupHint>? hints = CleanupHints.Parse(Json(bad), s, out string? problem, out int dropped);
                Assert.Null(hints);
                Assert.False(string.IsNullOrWhiteSpace(problem), bad);
                Assert.Equal(0, dropped);
            }
        }

        [Fact]
        public void Parse_AtMost400Hints()
        {
            var files = Enumerable.Range(0, CleanupHints.MaxFiles).Select(i => F("f" + i + ".txt", i)).ToArray();
            HintSelection s = Sel(files);
            string answer = JsonSerializer.Serialize(new { hints = Enumerable.Range(0, CleanupHints.MaxFiles + 5).Select(i => new { id = i, kind = "other", reason = "r" }) });

            IReadOnlyList<CleanupHint>? hints = CleanupHints.Parse(Json(answer), s, out string? problem, out int dropped);

            Assert.Null(problem);
            Assert.Equal(CleanupHints.MaxFiles, hints!.Count);
            Assert.Equal(5, dropped);
        }

        [Fact]
        public void ToRec_FieldsSet()
        {
            var h = new CleanupHint(new HintFile(Root, "Briefe\\2020\\Angebot - Kopie.docx", 4321, Now), HintKind.OldLarge, "alt und groß");

            Rec r = CleanupHints.ToRec(h);

            Assert.Equal(C.KiHint, r.Cat);
            Assert.Equal("KI-Hinweis", C.KiHint);
            Assert.Equal(P.HintOldLarge, r.Problem);
            Assert.Equal("alt und groß", r.Detail);
            Assert.Equal(4321, r.Size);
            Assert.False(r.IsDir);
            Assert.Equal("Angebot - Kopie.docx", r.Name);
            Assert.Equal(Path.Combine(Root, "Briefe", "2020", "Angebot - Kopie.docx"), r.FullPath);
            Assert.Equal(".docx", r.Typ);
        }

        sealed class Secrets : ISecretStore
        {
            readonly Dictionary<string, string> _d = new Dictionary<string, string>();
            public string? Get(string name) => _d.TryGetValue(name, out string? v) ? v : null;
            public void Set(string name, string? value) { if (value == null) _d.Remove(name); else _d[name] = value; }
        }

        [Fact]
        public async Task Send_ThroughKiService_MediumEffort_AnswerParsed()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-hints-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var secrets = new Secrets();
                secrets.Set(KiService.KeyName("claude"), "sk-test");
                var settings = new KiSettings
                {
                    Providers = { new KiProviderConfig { Id = "claude", Name = "Claude (Anthropic)", Kind = KiProviderKind.Anthropic } },
                    Routes = { [KiFeature.CleanupHints] = new KiRoute { ProviderId = "claude" } },
                };
                var ledger = new KiUsageLedger(dir);
                var gate = new KiGate(settings, new SettingsStore(new SettingsPlace(dir, false, true, null)), ledger);
                var fake = new FakeKiProvider().Reply("""{"hints":[{"id":0,"kind":"copy","reason":"Kopie"}]}""");
                var ki = new KiService(settings, gate, ledger, _ => fake, secrets);
                HintSelection s = Sel(F("a - Kopie.txt", 1));

                KiResult res = await ki.SendAsync(CleanupHints.BuildRequest(s, "German"), true, null, true, CancellationToken.None);

                FakeKiProvider.Call call = Assert.Single(fake.Calls);
                Assert.Equal("medium", call.Effort);
                Assert.Equal(KiFeature.CleanupHints, call.Request.Feature);
                IReadOnlyList<CleanupHint>? hints = CleanupHints.Parse(res.Json!.Value, s, out string? problem, out int dropped);
                Assert.Null(problem);
                Assert.Equal(0, dropped);
                Assert.Equal(HintKind.Copy, Assert.Single(hints!).Kind);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        [Fact]
        public void KindTexts_AllDistinct()
        {
            string[] texts = Enum.GetValues<HintKind>().Select(k => CleanupHints.ToRec(new CleanupHint(F("a.txt", 1), k, "")).Problem).ToArray();

            Assert.Equal(new[] { "Kopie", "Ältere Fassung", "Installations- oder Download-Rest", "Temporäre oder Sicherungsdatei", "Alte große Datei", "Sonstiges" }, texts);
        }
    }
}
