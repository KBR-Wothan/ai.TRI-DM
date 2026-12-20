using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Job-Definitionen (Belegeingang), ihre Ablage unter &lt;Einstellungsort&gt;\Jobs, Vorautorisierung und Zustand. In der Sprach-Sammlung, weil
    /// Gründe wörtlich verglichen werden.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class JobStoreTests : IDisposable
    {
        readonly TempTree _t = new("aitri-jobs-");

        public JobStoreTests() => L.Init("de");

        public void Dispose() => _t.Dispose();

        string JobsDir => _t.P("Jobs");

        static InboxJob Inbox(string name) => new() { Name = name, InputDir = Path.Combine("Daten", "Scan"), ArchiveRoot = Path.Combine("Daten", "Archiv") };

        static string Json(JobDefinition j) => JsonSerializer.Serialize(j, JobStore.Json);

        // ---- Vorgaben ----

        [Fact]
        public void InboxJob_Defaults_FromSpec()
        {
            var j = new InboxJob { InputDir = Path.Combine("Daten", "Scan") };
            Assert.NotEqual(Guid.Empty, j.Id);
            Assert.NotEqual(j.Id, new InboxJob().Id);
            Assert.Equal("", j.Name);
            // Ordner: leer = Unterordner des Eingangs
            Assert.Equal("", j.TransferDir);
            Assert.Equal("", j.ErrorDir);
            Assert.Equal("", j.OriginalsDir);
            Assert.Equal(Path.Combine("Daten", "Scan", "Transfer"), j.TransferPath());
            Assert.Equal(Path.Combine("Daten", "Scan", "Fehler"), j.ErrorPath());
            Assert.Equal(Path.Combine("Daten", "Scan", "Originale"), j.OriginalsPath());
            // eigene Ordner gehen vor
            var k = new InboxJob { InputDir = "E", TransferDir = "T", ErrorDir = "F", OriginalsDir = "O" };
            Assert.Equal(("T", "F", "O"), (k.TransferPath(), k.ErrorPath(), k.OriginalsPath()));
            // Originale 30 Tage
            Assert.True(j.KeepOriginals);
            Assert.Equal(30, j.KeepDays);
            // Zeitplan aus, beim Öffnen prüfen aus
            Assert.Equal(new Schedule(ScheduleKind.Off), j.Schedule);
            Assert.False(j.RunOnAppStart);
            // Texterkennung deu+eng / 300 dpi / drehen an / vorhandene Textebene überspringen an
            Assert.Equal("deu+eng", j.OcrLanguages);
            Assert.Equal(300, j.OcrDpi);
            Assert.True(j.OcrRotate);
            Assert.True(j.OcrSkipText);
            // Vorlage, Höchstlänge 90 ohne Endung (gespeichert mit Endung: 94) / 255 ganzer Zielpfad, Text von höchstens 5 Seiten
            Assert.Equal("{Absender} - {Betreff} - {Datum:yyMMdd}", j.Naming.Template);
            Assert.Equal("", j.Naming.Hints);
            Assert.Equal(94, j.Naming.MaxNameLength);
            Assert.Equal(90, j.Naming.MaxNameLength - ".pdf".Length);
            Assert.Equal(255, j.MaxPathLength);
            Assert.Equal(5, j.Naming.MaxPages);
            Assert.False(j.Naming.ImagesIfNoText);
            Assert.False(j.SendPageImages);
            // Ablegen „Vorschlagsliste“, Grenzen 100 MB / 200 Seiten, Wartezeit 10 s, höchstens 30 Beispiele
            Assert.Equal(FilingMode.ProposalList, j.Filing);
            Assert.Equal(100, j.MaxMb);
            Assert.Equal(200, j.MaxPdfPages);
            Assert.Equal(10, InboxJob.SettleSeconds);
            Assert.Equal(30, j.MaxExamples);
            // KI: Standard der Grundlage, keine Vorautorisierung; Archiv ohne Ausschlüsse; eigene Absenderliste; nichts Liegengelassenes
            Assert.Null(j.Route);
            Assert.Null(j.Preauth);
            Assert.Equal("", j.ArchiveRoot);
            Assert.Empty(j.Excluded);
            Assert.Null(j.SendersOf);
            Assert.Null(j.Legacy.Input);
            Assert.Null(j.Legacy.Transfer);
            Assert.Null(j.Legacy.Error);
            Assert.Null(j.Legacy.Originals);
            // Einstellungen eines Jobs teilen nichts mit einem anderen (eigenes Namensprofil, eigene Liste)
            Assert.NotSame(j.Naming, new InboxJob().Naming);
        }

        [Fact]
        public void InboxJob_SettingsVersion_ChangesOnlyWithNamingInputs()
        {
            var ki = new KiSettings();
            InboxJob a = Inbox("A");
            string v = a.SettingsVersion(ki);
            Assert.Matches("^[0-9a-f]{16}$", v);
            Assert.Equal(v, Inbox("B").SettingsVersion(ki));   // Name und Id zählen nicht

            // was die Benennung nicht berührt, ändert die Fassung nicht
            InboxJob same = Inbox("A");
            same.Schedule = new Schedule(ScheduleKind.EveryMinutes, 15);
            same.OcrDpi = 400;
            same.KeepDays = 7;
            same.Filing = FilingMode.AutoSafe;
            same.MaxExamples = 10;
            same.InputDir = "anders";
            Assert.Equal(v, same.SettingsVersion(ki));

            Action<InboxJob>[] changes =
            [
                j => j.Naming.Template = "{Datum:yyMMdd} {Betreff}",
                j => j.Naming.Hints = "Hinweis",
                j => j.Naming.MaxNameLength = 80,
                j => j.MaxPathLength = 200,
                j => j.ArchiveRoot = "D",
                j => j.Excluded.Add("_Bilder"),
                j => j.Route = new KiRoute { ProviderId = "claude" },
                j => j.Naming.MaxPages = 3,
                j => j.SendPageImages = true,
            ];
            foreach (Action<InboxJob> change in changes)
            {
                InboxJob c = Inbox("A");
                change(c);
                Assert.NotEqual(v, c.SettingsVersion(ki));
            }
            // Route: anderes Modell zählt
            InboxJob r1 = Inbox("A"), r2 = Inbox("A");
            r1.Route = new KiRoute { ProviderId = "claude" };
            r2.Route = new KiRoute { ProviderId = "claude", Model = "claude-sonnet-5-5" };
            Assert.NotEqual(r1.SettingsVersion(ki), r2.SettingsVersion(ki));
        }

        /// <summary>
        /// Ohne eigene Route zählt die Route der Funktion „Belegeingang“ in ki.json: ändern sich dort Anbieter, sein Ziel (Art, Adresse) oder das
        /// Modell, entstanden ältere Vorschläge unter anderen Einstellungen. Was die Route nicht berührt (andere Funktionen, Limit), zählt nicht;
        /// mit eigener Route gilt nur sie.
        /// </summary>
        [Fact]
        public void InboxJob_SettingsVersion_FollowsEffectiveInboxRouteFromKiJson()
        {
            static KiSettings Ki(string provider = "claude", string model = "", string url = "https://api.example.com/v1")
            {
                var s = new KiSettings
                {
                    Providers =
                    {
                        new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic },
                        new KiProviderConfig { Id = "other", Name = "Anderer", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = url, DefaultModel = "fremd" },
                    },
                };
                s.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = provider, Model = model };
                return s;
            }
            InboxJob j = Inbox("A");
            string v = j.SettingsVersion(Ki());
            Assert.Equal(v, j.SettingsVersion(Ki()));
            Assert.NotEqual(v, j.SettingsVersion(new KiSettings()));                    // keine Route
            Assert.NotEqual(v, j.SettingsVersion(Ki(model: "claude-sonnet-5-5")));      // anderes Modell
            Assert.NotEqual(v, j.SettingsVersion(Ki(provider: "other")));               // anderer Anbieter
            Assert.NotEqual(j.SettingsVersion(Ki(provider: "other")), j.SettingsVersion(Ki(provider: "other", url: "https://proxy.example.com/v1")));   // anderes Ziel
            // das Modell aus der Vorgabe des Anbieters zählt wie ein ausdrücklich genanntes
            Assert.Equal(v, j.SettingsVersion(Ki(model: "claude-opus-5-5")));

            KiSettings unrelated = Ki();
            unrelated.MonthlyLimitUsd = 5m;
            unrelated.Routes[KiFeature.Palette] = new KiRoute { ProviderId = "other" };
            Assert.Equal(v, j.SettingsVersion(unrelated));

            // mit eigener Route zählt ki.json nicht
            j.Route = new KiRoute { ProviderId = "other" };
            Assert.Equal(j.SettingsVersion(Ki()), j.SettingsVersion(Ki(provider: "claude", model: "claude-sonnet-5-5")));
            Assert.NotEqual(j.SettingsVersion(Ki()), j.SettingsVersion(Ki(url: "https://proxy.example.com/v1")));   // ihr Anbieter hat ein anderes Ziel
        }

        // ---- Ändern unter der Sperre (Lauf neben dem Fenster) ----

        /// <summary>
        /// Update ändert den gespeicherten Job (nach Id, auch wenn er inzwischen umbenannt ist) auf dem frisch gelesenen Stand – was ein anderer
        /// inzwischen gespeichert hat, bleibt. Gibt die Änderung false zurück, wird nichts geschrieben; ohne Job, mit defekter Datei oder ohne
        /// CanSave: false, nichts geschrieben.
        /// </summary>
        [Fact]
        public void Update_ChangesStoredJobById_KeepsOtherEdits()
        {
            var store = new JobStore(_t.Root);
            InboxJob j = Inbox("Belege");
            j.Legacy.Error = Path.Combine("Daten", "AlterFehler");
            store.Save(j, null);
            InboxJob window = (InboxJob)store.Get("Belege")!;
            window.MaxExamples = 17;   // vom Fenster
            window.Name = "Belege neu";
            store.Save(window, "Belege");

            Assert.True(store.Update(j.Id, x =>
            {
                ((InboxJob)x).Legacy.Error = null;
                return true;
            }));
            var back = (InboxJob)Assert.Single(store.All());
            Assert.Equal(("Belege neu", 17), (back.Name, back.MaxExamples));
            Assert.Null(back.Legacy.Error);

            // nichts geändert: nichts geschrieben
            string file = Path.Combine(JobsDir, "Belege neu.json");
            DateTime before = File.GetLastWriteTimeUtc(file);
            File.SetLastWriteTimeUtc(file, before.AddMinutes(-5));
            Assert.False(store.Update(j.Id, _ => false));
            Assert.Equal(before.AddMinutes(-5), File.GetLastWriteTimeUtc(file));

            // unbekannte Id
            Assert.False(store.Update(Guid.NewGuid(), _ => true));

            // ohne CanSave: nichts
            var readOnly = new JobStore(new SettingsPlace(_t.Root, false, false, null));
            Assert.False(readOnly.CanSave);
            Assert.True(store.CanSave);
            Assert.False(readOnly.Update(j.Id, x => { x.Name = "anders"; return true; }));
            Assert.Equal("Belege neu", Assert.Single(store.All()).Name);
        }

        /// <summary>
        /// 0.8.1 (Review T9 M2): <see cref="JobStore.Save"/> mit <c>merge</c> – der Aufrufer bekommt unter derselben Sperre den gespeicherten Stand
        /// (frisch gelesen) und übernimmt daraus, was inzwischen ein anderer gespeichert hat; wirft er, wird nichts geschrieben.
        /// </summary>
        [Fact]
        public void Save_Merge_GetsStoredUnderLock_ThrowWritesNothing()
        {
            var store = new JobStore(_t.Root);
            InboxJob j = Inbox("Belege");
            store.Save(j, null);
            InboxJob draft = (InboxJob)store.Get("Belege")!;
            // inzwischen (anderer Prozess)
            Assert.True(store.Update(j.Id, x => { ((InboxJob)x).MaxExamples = 23; return true; }));

            draft.Name = "Belege neu";
            JobDefinition? seen = null;
            store.Save(draft, "Belege", stored =>
            {
                seen = stored;
                draft.MaxExamples = ((InboxJob)stored!).MaxExamples;
            });
            Assert.Equal(("Belege", j.Id), (seen!.Name, seen.Id));
            var back = (InboxJob)Assert.Single(store.All());
            Assert.Equal(("Belege neu", 23), (back.Name, back.MaxExamples));

            // neuer Job: null; wirft merge, bleibt alles, wie es war
            JobDefinition? none = Inbox("Anders");
            store.Save(Inbox("Neu"), null, stored => none = stored);
            Assert.Null(none);
            back.MaxExamples = 99;
            Assert.Throws<InvalidOperationException>(() => store.Save(back, "Belege neu", _ => throw new InvalidOperationException("Widerspruch")));
            Assert.Equal(23, ((InboxJob)store.Get("Belege neu")!).MaxExamples);
        }

        [Fact]
        public void Update_BrokenFile_NotOverwritten()
        {
            var store = new JobStore(_t.Root);
            InboxJob j = Inbox("Belege");
            store.Save(j, null);
            string file = Path.Combine(JobsDir, "Belege.json");
            File.WriteAllText(file, "{ kaputt");
            Assert.False(store.Update(j.Id, _ => true));
            Assert.Equal("{ kaputt", File.ReadAllText(file));
        }

        // ---- Ablage ----

        [Fact]
        public void Store_RoundTrip_Polymorphic()
        {
            InboxJob j = Inbox("Belegeingang privat");
            j.TransferDir = "T";
            j.ErrorDir = "F";
            j.OriginalsDir = "O";
            j.KeepOriginals = false;
            j.KeepDays = 12;
            j.Excluded = ["_Bilder", "Alt"];
            j.OcrLanguages = "deu";
            j.OcrDpi = 400;
            j.OcrRotate = false;
            j.OcrSkipText = false;
            j.Naming = new NamingProfile { Template = "{Datum:yyMMdd} {Absender}", Hints = "Hinweis", MaxNameLength = 84, MaxPages = 3, ImagesIfNoText = true };
            j.MaxPathLength = 200;
            j.Route = new KiRoute { ProviderId = "ollama", Model = "llama3", Effort = "low", AskEveryTime = false };
            j.SendPageImages = true;
            j.Filing = FilingMode.AutoSafe;
            j.MaxMb = 50;
            j.MaxPdfPages = 80;
            j.MaxExamples = 12;
            j.SendersOf = "Belegeingang Firma";
            j.Legacy = new LegacyDirs { Input = "altE", Transfer = "altT", Error = null, Originals = "altO" };
            j.Schedule = new Schedule(ScheduleKind.DailyAt, 60, new TimeOnly(7, 30));
            j.RunOnAppStart = true;
            j.Preauth = new JobPreauth
            {
                Sends = KiData.Content | KiData.Hints | KiData.Names | KiData.FileList | KiData.Images,
                ProviderId = "ollama",
                Target = "OpenAiCompatible|http://localhost:11434/v1|local",
                Model = "llama3",
                AutoChanges = true,
                Scheduled = true,
                ConfirmedUtc = new DateTime(2026, 12, 10, 9, 8, 7, DateTimeKind.Utc),
            };

            var store = new JobStore(_t.Root);
            Assert.Null(store.Validate(j, null));
            store.Save(j, null);
            string file = Path.Combine(JobsDir, "Belegeingang privat.json");
            Assert.True(File.Exists(file));
            Assert.Empty(Directory.GetFiles(JobsDir, "*.tmp"));
            string text = File.ReadAllText(file);
            Assert.Contains("\"art\": \"belegeingang\"", text);
            Assert.Contains("\"AutoSafe\"", text);   // Aufzählungen als Text
            Assert.Contains("\"DailyAt\"", text);

            JobDefinition loaded = Assert.Single(new JobStore(_t.Root).All());
            InboxJob back = Assert.IsType<InboxJob>(loaded);
            Assert.Equal(Json(j), Json(back));
            Assert.Equal(j.Id, back.Id);
            Assert.Equal(new TimeOnly(7, 30), back.Schedule.At);
            Assert.Equal(DateTimeKind.Utc, back.Preauth!.ConfirmedUtc.Kind);
            Assert.Equal(j.Preauth.Sends, back.Preauth.Sends);
            Assert.Empty(store.Problems);

            Assert.Equal(j.Id, store.Get("BELEGEINGANG PRIVAT")!.Id);   // ohne Groß-/Kleinschreibung
            Assert.Null(store.Get("gibt es nicht"));
            Assert.Equal(Path.Combine(JobsDir, "Belegeingang privat"), store.DirOf("Belegeingang privat"));
            Assert.ThrowsAny<ArgumentException>(() => store.DirOf(".."));
            Assert.ThrowsAny<ArgumentException>(() => store.DirOf(Path.Combine("a", "b")));

            // nochmal speichern ersetzt die Datei (gleicher Name)
            back.KeepDays = 13;
            store.Save(back, back.Name);
            Assert.Equal(13, Assert.IsType<InboxJob>(Assert.Single(store.All())).KeepDays);
        }

        [Fact]
        public void Store_CorruptFile_ReportedNotTouched()
        {
            var store = new JobStore(_t.Root);
            store.Save(Inbox("Gut"), null);
            string broken = _t.File("Jobs/Kaputt.json", "{ das ist kein JSON");
            string noKind = _t.File("Jobs/Ohne Art.json", "{\"Name\":\"Ohne Art\"}");
            string unknownKind = _t.File("Jobs/Sicherung.json", "{\"art\":\"sicherung\",\"Name\":\"Sicherung\"}");
            string[] files = [broken, noKind, unknownKind];
            DateTime stamp = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            foreach (string f in files) File.SetLastWriteTimeUtc(f, stamp);
            string[] before = files.Select(File.ReadAllText).ToArray();

            JobDefinition good = Assert.Single(store.All());
            Assert.Equal("Gut", good.Name);
            Assert.Equal(3, store.Problems.Count);
            Assert.Contains(store.Problems, p => p.Contains("Kaputt.json"));
            Assert.Contains(store.Problems, p => p.Contains("Ohne Art.json"));
            Assert.Contains(store.Problems, p => p.Contains("Sicherung.json"));
            Assert.Null(store.Get("Kaputt"));

            // der Name einer defekten Datei ist belegt: nie überschreiben, auch nicht beim Umbenennen
            Assert.NotNull(store.Validate(Inbox("kaputt"), null));
            Assert.ThrowsAny<ArgumentException>(() => store.Save(Inbox("Kaputt"), null));
            InboxJob g = Assert.IsType<InboxJob>(store.Get("Gut"));
            g.Name = "Sicherung";
            Assert.ThrowsAny<ArgumentException>(() => store.Save(g, "Gut"));
            // auch wer sie unter ihrem eigenen Namen speichern will, überschreibt sie nicht
            Assert.Throws<IOException>(() => store.Save(Inbox("Kaputt"), "Kaputt"));
            // anderes speichern lässt sie in Ruhe
            g.Name = "Gut";
            g.KeepDays = 5;
            store.Save(g, "Gut");
            store.Save(Inbox("Neu"), null);
            Assert.Equal(2, store.All().Count);

            Assert.Equal(before, files.Select(File.ReadAllText).ToArray());
            Assert.All(files, f => Assert.Equal(stamp, File.GetLastWriteTimeUtc(f)));
        }

        /// <summary>
        /// Minor 3: Eine Job-Datei ohne gültige Kennung („Id“ fehlt, ist leer oder lauter Nullen) ist beschädigt – sonst bekäme der Job bei jedem
        /// Lesen eine neue, seine Zustimmung griffe nie und Speichern scheiterte. Sie wird gemeldet (mit Grund), nie überschrieben. I2: Wer
        /// einen Job unter ihrem Namen anlegen will, erfährt, welche Datei den Namen belegt.
        /// </summary>
        [Fact]
        public void Store_JobFileWithoutValidId_Damaged_NameTakenSaysWhichFile()
        {
            var store = new JobStore(_t.Root);
            store.Save(Inbox("Gut"), null);
            var node = System.Text.Json.Nodes.JsonNode.Parse(Json(Inbox("x")))!.AsObject();
            node.Remove("Id");
            string noId = _t.File("Jobs/Ohne Id.json", node.ToJsonString());
            node["Id"] = "";
            string emptyId = _t.File("Jobs/Leere Id.json", node.ToJsonString());
            node["Id"] = Guid.Empty.ToString();
            string zeroId = _t.File("Jobs/Null Id.json", node.ToJsonString());
            string[] before = [File.ReadAllText(noId), File.ReadAllText(emptyId), File.ReadAllText(zeroId)];

            Assert.Equal("Gut", Assert.Single(store.All()).Name);
            Assert.Equal(3, store.Problems.Count);
            foreach (string file in new[] { "Ohne Id.json", "Leere Id.json", "Null Id.json" })
                Assert.Contains(L.F("Die Job-Datei {0} ist beschädigt und wird nicht geladen: {1}", file, L.T("Die Kennung („Id“) fehlt oder ist ungültig.")), store.Problems);

            string expected = L.F("Den Namen „{0}“ belegt die Job-Datei {1}, die sich nicht laden lässt – bitte sie reparieren oder entfernen oder einen anderen Namen wählen.",
                "ohne id", "Ohne Id.json");
            Assert.Equal(expected, store.Validate(Inbox("ohne id"), null));
            ArgumentException e = Assert.ThrowsAny<ArgumentException>(() => store.Save(Inbox("ohne id"), null));
            Assert.Equal(expected, e.Message.Split(" (Parameter")[0]);
            Assert.Throws<IOException>(() => store.Save(Inbox("Ohne Id"), "Ohne Id"));   // auch unter ihrem eigenen Namen nie überschrieben
            Assert.Equal(L.F("Es gibt schon einen Job „{0}“.", "Gut"), store.Validate(Inbox("gut"), null));   // ein ladbarer Job: wie bisher
            Assert.Equal(before, new[] { File.ReadAllText(noId), File.ReadAllText(emptyId), File.ReadAllText(zeroId) });
        }

        [Fact]
        public void Store_DuplicateNameIgnoringCase_Rejected()
        {
            var store = new JobStore(_t.Root);
            InboxJob a = Inbox("Belegeingang privat");
            store.Save(a, null);

            Assert.NotNull(store.Validate(Inbox("BELEGEINGANG PRIVAT"), null));
            Assert.ThrowsAny<ArgumentException>(() => store.Save(Inbox("belegeingang privat"), null));
            // Umbenennen auf einen vorhandenen Namen
            InboxJob b = Inbox("Firma");
            store.Save(b, null);
            b.Name = "Belegeingang PRIVAT";
            Assert.NotNull(store.Validate(b, "Firma"));
            Assert.ThrowsAny<ArgumentException>(() => store.Save(b, "Firma"));
            // derselbe Job unter seinem Namen (auch anders geschrieben) ist kein Doppel
            Assert.Null(store.Validate(a, "Belegeingang privat"));
            Assert.Null(store.Validate(a, "BELEGEINGANG PRIVAT"));
            // leer und ungültig
            Assert.NotNull(store.Validate(Inbox(""), null));
            Assert.NotNull(store.Validate(Inbox("   "), null));
            Assert.NotNull(store.Validate(Inbox("a:b"), null));
            Assert.NotNull(store.Validate(Inbox("Beleg."), null));
            Assert.NotNull(store.Validate(Inbox("CON"), null));
            Assert.NotNull(store.Validate(Inbox(".."), null));
            Assert.Null(store.Validate(Inbox("Belege 2026"), null));

            Assert.Equal(new[] { "Belegeingang privat", "Firma" }, store.All().Select(j => j.Name).OrderBy(n => n, StringComparer.Ordinal));
        }

        [Fact]
        public void Store_Rename_MovesFileAndFolder_IdKept()
        {
            var store = new JobStore(_t.Root);
            InboxJob j = Inbox("Alt");
            store.Save(j, null);
            Guid id = j.Id;
            string oldDir = store.DirOf("Alt");
            _t.File("Jobs/Alt/Transfer.json", "[]");
            _t.File("Jobs/Alt/Protokolle/20261210-120000.csv", "x");

            j.Name = "Neu";
            Assert.Null(store.Validate(j, "Alt"));
            store.Save(j, "Alt");

            Assert.False(File.Exists(Path.Combine(JobsDir, "Alt.json")));
            Assert.False(Directory.Exists(oldDir));
            Assert.True(File.Exists(Path.Combine(JobsDir, "Neu.json")));
            Assert.True(File.Exists(Path.Combine(store.DirOf("Neu"), "Transfer.json")));
            Assert.True(File.Exists(Path.Combine(store.DirOf("Neu"), "Protokolle", "20261210-120000.csv")));
            Assert.Null(store.Get("Alt"));
            Assert.Equal(id, store.Get("Neu")!.Id);
            Assert.Equal("Neu", Assert.Single(store.All()).Name);

            // nur Groß-/Kleinschreibung geändert
            j.Name = "NEU";
            store.Save(j, "Neu");
            JobDefinition only = Assert.Single(store.All());
            Assert.Equal("NEU", only.Name);
            Assert.Equal(id, only.Id);
            Assert.Equal(new[] { "NEU" }, Directory.GetDirectories(JobsDir).Select(Path.GetFileName));
            Assert.Equal(new[] { "NEU.json" }, Directory.GetFiles(JobsDir).Select(Path.GetFileName));
            Assert.True(File.Exists(Path.Combine(store.DirOf("NEU"), "Transfer.json")));

            // ohne Ordner (noch nie gelaufen): nur die Datei
            InboxJob k = Inbox("Ohne Ordner");
            store.Save(k, null);
            k.Name = "Umbenannt";
            store.Save(k, "Ohne Ordner");
            Assert.Equal(k.Id, store.Get("Umbenannt")!.Id);
            Assert.False(Directory.Exists(store.DirOf("Umbenannt")));
        }

        [Fact]
        public void Store_Rename_WhileRunLockHeld_Throws()
        {
            var store = new JobStore(_t.Root);
            InboxJob j = Inbox("Alt");
            store.Save(j, null);
            _t.File("Jobs/Alt/Transfer.json", "[]");

            using (IDisposable? run = RunLock.TryAcquire(store.DirOf("Alt")))
            {
                Assert.NotNull(run);
                j.Name = "Neu";
                Assert.Throws<IOException>(() => store.Save(j, "Alt"));
                // nichts geändert
                Assert.True(File.Exists(Path.Combine(JobsDir, "Alt.json")));
                Assert.False(File.Exists(Path.Combine(JobsDir, "Neu.json")));
                Assert.True(File.Exists(Path.Combine(store.DirOf("Alt"), "Transfer.json")));
                Assert.False(Directory.Exists(store.DirOf("Neu")));
                Assert.Equal("Alt", Assert.Single(store.All()).Name);
                // Einstellungen ändern ohne Umbenennen geht während eines Laufs (gilt ab dem nächsten)
                j.Name = "Alt";
                j.KeepDays = 3;
                store.Save(j, "Alt");
            }
            j.Name = "Neu";
            store.Save(j, "Alt");
            Assert.Equal(3, Assert.IsType<InboxJob>(store.Get("Neu")).KeepDays);
        }

        [Fact]
        public void Store_NoSaveWhileCanSaveFalse()
        {
            var place = new SettingsPlace(_t.Root, false, false, null);
            var store = new JobStore(place);
            store.Save(Inbox("Belege"), null);
            Assert.False(Directory.Exists(JobsDir));
            Assert.Empty(store.All());

            // vorhandener Job: weder ändern noch umbenennen
            InboxJob j = Inbox("Da");
            new JobStore(_t.Root).Save(j, null);
            _t.File("Jobs/Da/Transfer.json", "[]");
            string before = File.ReadAllText(Path.Combine(JobsDir, "Da.json"));
            j.KeepDays = 1;
            store.Save(j, "Da");
            j.Name = "Weg";
            store.Save(j, "Da");
            Assert.Equal(before, File.ReadAllText(Path.Combine(JobsDir, "Da.json")));
            Assert.False(File.Exists(Path.Combine(JobsDir, "Weg.json")));
            Assert.True(Directory.Exists(store.DirOf("Da")));
            Assert.Equal("Da", Assert.Single(store.All()).Name);
        }

        [Fact]
        public void Store_DuplicateId_SecondReported()
        {
            // von Hand kopierte Datei: gleiche Kennung – sonst gälte die Zustimmung des einen Jobs auch für den anderen
            var store = new JobStore(_t.Root);
            store.Save(Inbox("A"), null);
            File.Copy(Path.Combine(JobsDir, "A.json"), Path.Combine(JobsDir, "B.json"));
            Assert.Equal("A", Assert.Single(store.All()).Name);
            Assert.Contains(store.Problems, p => p.Contains("B.json"));
        }

        // ---- mehrere Fenster bzw. Prozesse ----

        [Fact]
        public void Store_NewJob_SameNameTwice_FirstFileUntouched()
        {
            var store = new JobStore(_t.Root);
            InboxJob first = Inbox("Belege"), second = Inbox("Belege");
            string file = Path.Combine(JobsDir, "Belege.json");
            // die Namensprüfung ist schon vorbei, als ein Schreiber ohne Sperre den ersten Job anlegt: der zweite ersetzt ihn nicht
            store.BeforeWrite = path =>
            {
                Assert.Equal(file, path);
                File.WriteAllText(path, Json(first));
            };
            Assert.Throws<IOException>(() => store.Save(second, null));
            store.BeforeWrite = null;

            Assert.Equal(Json(first), File.ReadAllText(file));
            Assert.Equal(first.Id, store.Get("Belege")!.Id);
            Assert.Empty(Directory.GetFiles(JobsDir, "*.tmp"));
            // auf dem gewöhnlichen Weg prüft Save unter der Sperre: der Name ist vergeben
            Assert.ThrowsAny<ArgumentException>(() => store.Save(second, null));
            Assert.Equal(Json(first), File.ReadAllText(file));
        }

        [Fact]
        public async Task Store_NewJob_SameNameFromTwoStores_OneWins()
        {
            // zwei Fenster legen gleichzeitig einen Job mit demselben Namen an: genau einer gewinnt, seine Datei bleibt
            var s1 = new JobStore(_t.Root);
            var s2 = new JobStore(_t.Root);
            for (int round = 0; round < 20; round++)
            {
                string name = "Rennen " + round;
                InboxJob a = Inbox(name), b = Inbox(name);
                using var start = new Barrier(2);
                Exception? Try(JobStore s, InboxJob j)
                {
                    start.SignalAndWait(TestContext.Current.CancellationToken);
                    try
                    {
                        s.Save(j, null);
                        return null;
                    }
                    catch (Exception e) when (e is ArgumentException || e is IOException)
                    {
                        return e;
                    }
                }
                Exception?[] results = await Task.WhenAll(
                    Task.Run(() => Try(s1, a), TestContext.Current.CancellationToken),
                    Task.Run(() => Try(s2, b), TestContext.Current.CancellationToken));
                Assert.Single(results, e => e == null);
                Guid winner = results[0] == null ? a.Id : b.Id;
                Assert.Equal(winner, s1.Get(name)!.Id);
            }
            Assert.Equal(20, s1.All().Count);
            Assert.Empty(s1.Problems);
        }

        [Fact]
        public void Store_SameNameSave_DifferentIdOnDisk_Throws_FileUntouched()
        {
            var store = new JobStore(_t.Root);
            InboxJob mine = Inbox("Belege");
            store.Save(mine, null);
            // inzwischen hat ein anderes Fenster den Job entfernt und unter dem Namen einen neuen angelegt
            InboxJob other = Inbox("Belege");
            other.KeepDays = 99;
            string file = Path.Combine(JobsDir, "Belege.json");
            File.WriteAllText(file, Json(other));
            string before = File.ReadAllText(file);

            mine.KeepDays = 1;
            Assert.Throws<IOException>(() => store.Save(mine, "Belege"));
            Assert.Equal(before, File.ReadAllText(file));
            Assert.Equal(other.Id, store.Get("Belege")!.Id);
            Assert.Empty(Directory.GetFiles(JobsDir, "*.tmp"));
        }

        [Fact]
        public void Store_Rename_OldFileHasOtherId_Throws_NothingMoved()
        {
            var store = new JobStore(_t.Root);
            InboxJob stale = Inbox("Alt");
            store.Save(stale, null);
            // unter „Alt“ liegt inzwischen ein anderer Job (mit eigenem Ordner)
            InboxJob other = Inbox("Alt");
            string file = Path.Combine(JobsDir, "Alt.json");
            File.WriteAllText(file, Json(other));
            _t.File("Jobs/Alt/Transfer.json", "[]");
            string before = File.ReadAllText(file);

            stale.Name = "Neu";
            Assert.Throws<IOException>(() => store.Save(stale, "Alt"));
            Assert.Equal(before, File.ReadAllText(file));
            Assert.True(File.Exists(Path.Combine(store.DirOf("Alt"), "Transfer.json")));
            Assert.False(Directory.Exists(store.DirOf("Neu")));
            Assert.False(File.Exists(Path.Combine(JobsDir, "Neu.json")));
            Assert.Equal(other.Id, Assert.Single(store.All()).Id);
        }

        [Fact]
        public void Store_StaleSaveUnderOldNameAfterRename_Throws()
        {
            var store = new JobStore(_t.Root);
            store.Save(Inbox("Alt"), null);
            // zwei Fenster mit demselben Job; das erste benennt ihn um
            InboxJob w1 = Assert.IsType<InboxJob>(store.Get("Alt")), w2 = Assert.IsType<InboxJob>(store.Get("Alt"));
            w1.Name = "Neu";
            store.Save(w1, "Alt");

            // das zweite speichert unter dem alten Namen: nichts wird dort neu angelegt
            w2.KeepDays = 7;
            Assert.Throws<IOException>(() => store.Save(w2, "Alt"));
            Assert.False(File.Exists(Path.Combine(JobsDir, "Alt.json")));
            // … benennt vom alten Namen um
            w2.Name = "Anders";
            Assert.Throws<IOException>(() => store.Save(w2, "Alt"));
            Assert.False(File.Exists(Path.Combine(JobsDir, "Anders.json")));
            // … oder legt ihn als neuen Job an (dieselbe Id gibt es schon)
            w2.Name = "Kopie";
            Assert.Throws<IOException>(() => store.Save(w2, null));
            Assert.False(File.Exists(Path.Combine(JobsDir, "Kopie.json")));

            InboxJob only = Assert.IsType<InboxJob>(Assert.Single(store.All()));
            Assert.Equal(("Neu", w1.Id, 30), (only.Name, only.Id, only.KeepDays));
            Assert.Empty(store.Problems);
        }

        [Fact]
        public async Task Store_TwoStoresParallel_NoLostOrCorruptFiles()
        {
            // zwei Prozesse speichern viele Jobs, ein dritter liest dabei laufend: nichts geht verloren, nichts scheitert
            const int Count = 20, Rounds = 3;
            var reader = new JobStore(_t.Root);
            Task Writer(string prefix) => Task.Run(() =>
            {
                var store = new JobStore(_t.Root);
                List<InboxJob> jobs = Enumerable.Range(0, Count).Select(i => Inbox(prefix + i)).ToList();
                for (int r = 1; r <= Rounds; r++)
                {
                    foreach (InboxJob j in jobs)
                    {
                        j.KeepDays = r;
                        store.Save(j, r == 1 ? null : j.Name);
                    }
                }
            }, TestContext.Current.CancellationToken);
            using var stop = new CancellationTokenSource();
            Task<int> reading = Task.Run(() =>
            {
                int n = 0;
                while (!stop.IsCancellationRequested)
                {
                    foreach (JobDefinition j in reader.All()) Assert.Equal(Inbox("x").ArchiveRoot, ((InboxJob)j).ArchiveRoot);
                    Assert.Empty(reader.Problems);
                    n++;
                    Thread.Sleep(1);
                }
                return n;
            }, TestContext.Current.CancellationToken);

            await Task.WhenAll(Writer("A "), Writer("B "));
            stop.Cancel();
            Assert.True(await reading > 0);

            var check = new JobStore(_t.Root);
            IReadOnlyList<JobDefinition> all = check.All();
            Assert.Empty(check.Problems);
            Assert.Equal(2 * Count, all.Count);
            Assert.Equal(2 * Count, all.Select(j => j.Id).Distinct().Count());
            Assert.All(all, j => Assert.Equal(Rounds, Assert.IsType<InboxJob>(j).KeepDays));
            Assert.Empty(Directory.GetFiles(JobsDir, "*.tmp"));
        }

        [Fact]
        public void Status_RoundTrip_Update_Defaults()
        {
            string jobDir = _t.P("Jobs/Belege");
            JobStatus s = JobStatus.Load(jobDir);   // fehlt: Vorgaben, kein Ordner angelegt
            Assert.Null(s.LastRunUtc);
            Assert.True(s.Notified);
            Assert.Empty(s.OriginalsToDelete);
            Assert.False(Directory.Exists(jobDir));

            s.LastRunUtc = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
            s.LastOutcome = "Done";
            s.LastSummary = "3 Belege warten";
            s.Pending = 3;
            s.Errors = 1;
            s.Notified = false;
            s.OriginalsToDelete.Add("Scan 1.pdf");
            s.Save(jobDir);
            Assert.True(File.Exists(Path.Combine(jobDir, "Zustand.json")));

            JobStatus back = JobStatus.Load(jobDir);
            Assert.Equal(s.LastRunUtc, back.LastRunUtc);
            Assert.Equal(DateTimeKind.Utc, back.LastRunUtc!.Value.Kind);
            Assert.Equal(("Done", "3 Belege warten", 3, 1, false), (back.LastOutcome, back.LastSummary, back.Pending, back.Errors, back.Notified));
            Assert.Equal(new[] { "Scan 1.pdf" }, back.OriginalsToDelete);

            // ändern über die Sperre, auf dem frisch gelesenen Stand
            JobStatus.Update(jobDir, x => x.Notified = true);
            JobStatus after = JobStatus.Load(jobDir);
            Assert.True(after.Notified);
            Assert.Equal(3, after.Pending);

            File.WriteAllText(Path.Combine(jobDir, "Zustand.json"), "{ kaputt");
            Assert.Equal(0, JobStatus.Load(jobDir).Pending);
        }

        // ---- Vorautorisierung ----

        static KiSettings Ki() => new()
        {
            Providers =
            [
                new KiProviderConfig { Id = "claude", Name = "Claude", Kind = KiProviderKind.Anthropic, BaseUrl = "https://api.anthropic.com" },
                new KiProviderConfig { Id = "ollama", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:11434/v1", IsLocal = true, DefaultModel = "llama3" },
            ],
        };

        static InboxJob RoutedJob(string provider = "claude")
        {
            InboxJob j = Inbox("Belege");
            j.Route = new KiRoute { ProviderId = provider };
            return j;
        }

        static void Confirm(JobDefinition j, KiSettings ki)
        {
            j.Preauth = j.Needs(ki);
            j.Preauth.ConfirmedUtc = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);
        }

        [Fact]
        public void Needs_InboxJob_SendsProviderTargetModel()
        {
            KiSettings ki = Ki();
            InboxJob j = RoutedJob();
            JobPreauth n = j.Needs(ki);
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names | KiData.FileList, n.Sends);
            Assert.Equal("claude", n.ProviderId);
            Assert.Equal(ki.Providers[0].TargetKey(), n.Target);
            Assert.Equal("claude-opus-5-5", n.Model);   // Standard der Grundlage
            Assert.False(n.AutoChanges);
            Assert.False(n.Scheduled);

            j.SendPageImages = true;
            j.Filing = FilingMode.AutoSafe;
            j.RunOnAppStart = true;
            j.Route = new KiRoute { ProviderId = "ollama" };
            n = j.Needs(ki);
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names | KiData.FileList | KiData.Images, n.Sends);
            Assert.Equal(("ollama", "llama3", true, true), (n.ProviderId, n.Model, n.AutoChanges, n.Scheduled));
            j.RunOnAppStart = false;
            j.Schedule = new Schedule(ScheduleKind.AtLogon);
            Assert.True(j.Needs(ki).Scheduled);
            j.Route.Model = "qwen3";
            Assert.Equal("qwen3", j.Needs(ki).Model);
        }

        [Fact]
        public void Preauth_NoProvider_NotCovered()
        {
            KiSettings ki = Ki();
            // ohne eigene Route und ohne Route der Funktion in ki.json: kein Anbieter, nichts abgedeckt
            InboxJob j = Inbox("Belege");
            Assert.Equal("", j.Needs(ki).ProviderId);
            Confirm(j, ki);
            Assert.False(j.PreauthCovers(ki));
            // Route auf einen Anbieter, den es nicht (mehr) gibt
            j = RoutedJob("weg");
            Assert.Equal("", j.Needs(ki).ProviderId);
            Confirm(j, ki);
            Assert.False(j.PreauthCovers(ki));
            // ohne Vorautorisierung nie
            j = RoutedJob();
            Assert.False(j.PreauthCovers(ki));
        }

        [Fact]
        public void Preauth_MoreData_NotCovered()
        {
            KiSettings ki = Ki();
            InboxJob j = RoutedJob();
            Confirm(j, ki);
            Assert.True(j.PreauthCovers(ki));
            j.SendPageImages = true;   // Seitenbilder statt nur Text
            Assert.False(j.PreauthCovers(ki));
        }

        [Fact]
        public void Preauth_OtherProvider_NotCovered()
        {
            KiSettings ki = Ki();
            InboxJob j = RoutedJob();
            Confirm(j, ki);
            j.Route!.ProviderId = "ollama";
            Assert.False(j.PreauthCovers(ki));
            // gleicher Anbieter, anderes Modell
            j.Route.ProviderId = "claude";
            Assert.True(j.PreauthCovers(ki));
            j.Route.Model = "claude-sonnet-5-5";
            Assert.False(j.PreauthCovers(ki));
        }

        [Fact]
        public void Preauth_AutoOrScheduleOn_NeedsConfirmation()
        {
            KiSettings ki = Ki();
            InboxJob j = RoutedJob();
            Confirm(j, ki);
            Assert.True(j.PreauthCovers(ki));

            j.Filing = FilingMode.AutoSafe;
            Assert.False(j.PreauthCovers(ki));
            j.Filing = FilingMode.ProposalList;
            foreach (ScheduleKind kind in new[] { ScheduleKind.EveryMinutes, ScheduleKind.DailyAt, ScheduleKind.AtLogon })
            {
                j.Schedule = new Schedule(kind);
                Assert.False(j.PreauthCovers(ki));
            }
            j.Schedule = new Schedule(ScheduleKind.Off);
            j.RunOnAppStart = true;
            Assert.False(j.PreauthCovers(ki));

            // bestätigt mit Automatik und Zeitplan: deckt beides ab
            j.Filing = FilingMode.AutoSafe;
            j.Schedule = new Schedule(ScheduleKind.EveryMinutes, 30);
            Confirm(j, ki);
            Assert.True(j.PreauthCovers(ki));
        }

        [Fact]
        public void Preauth_LessData_StillCovered()
        {
            KiSettings ki = Ki();
            InboxJob j = RoutedJob();
            j.SendPageImages = true;
            j.Filing = FilingMode.AutoSafe;
            j.Schedule = new Schedule(ScheduleKind.DailyAt, At: new TimeOnly(7, 0));
            Confirm(j, ki);
            Assert.True(j.PreauthCovers(ki));

            j.SendPageImages = false;   // nur noch Text
            Assert.True(j.PreauthCovers(ki));
            j.Filing = FilingMode.ProposalList;
            Assert.True(j.PreauthCovers(ki));
            j.Schedule = new Schedule(ScheduleKind.Off);
            Assert.True(j.PreauthCovers(ki));
        }

        [Fact]
        public void Preauth_AskEveryTimeRoute_NeverCovered()
        {
            KiSettings ki = Ki();
            InboxJob j = RoutedJob();
            j.Route!.AskEveryTime = true;
            Confirm(j, ki);
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names | KiData.FileList, j.Preauth!.Sends);
            Assert.False(j.PreauthCovers(ki));
            j.Preauth.Sends = (KiData)0xFF;
            j.Preauth.AutoChanges = true;
            j.Preauth.Scheduled = true;
            Assert.False(j.PreauthCovers(ki));
            j.Route.AskEveryTime = false;
            Assert.True(j.PreauthCovers(ki));
        }

        /// <summary>Ohne eigene Route gilt die Route der Funktion „Belegeingang“ aus ki.json – samt Anbieter, Modell und „Jedes Mal fragen“.</summary>
        [Fact]
        public void InboxJob_EffectiveRoute_FallsBackToKiJson()
        {
            KiSettings ki = Ki();
            InboxJob j = Inbox("Belege");
            Assert.Null(j.EffectiveRoute(ki));

            ki.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "ollama", Model = "qwen3" };
            Assert.Same(ki.Routes[KiFeature.Inbox], j.EffectiveRoute(ki));
            JobPreauth n = j.Needs(ki);
            Assert.Equal(("ollama", ki.Providers[1].TargetKey(), "qwen3"), (n.ProviderId, n.Target, n.Model));
            Confirm(j, ki);
            Assert.True(j.PreauthCovers(ki));
            ki.Routes[KiFeature.Inbox].AskEveryTime = true;
            Assert.False(j.PreauthCovers(ki));

            // die eigene Route geht vor
            j.Route = new KiRoute { ProviderId = "claude" };
            Assert.Same(j.Route, j.EffectiveRoute(ki));
            Assert.Equal("claude", j.Needs(ki).ProviderId);
        }

        [Fact]
        public void Preauth_ProviderTargetChanged_NotCovered()
        {
            KiSettings ki = Ki();
            InboxJob j = RoutedJob();
            Confirm(j, ki);
            // gleiche Anbieter-Id, andere Adresse
            ki.Providers[0].BaseUrl = "https://proxy.example.com/v1";
            Assert.False(j.PreauthCovers(ki));
            // nur anders geschrieben: dasselbe Ziel
            ki.Providers[0].BaseUrl = "HTTPS://api.anthropic.com/";
            Assert.True(j.PreauthCovers(ki));
            // andere Art bei gleicher Adresse
            ki.Providers[0].Kind = KiProviderKind.OpenAiCompatible;
            ki.Providers[0].DefaultModel = "claude-opus-5-5";
            Assert.False(j.PreauthCovers(ki));

            // lokaler Anbieter verliert „lokal“
            InboxJob l = RoutedJob("ollama");
            Confirm(l, ki);
            Assert.True(l.PreauthCovers(ki));
            ki.Providers[1].IsLocal = false;
            Assert.False(l.PreauthCovers(ki));
            // eine ältere Vorautorisierung ohne Ziel deckt nichts ab
            ki.Providers[1].IsLocal = true;
            l.Preauth!.Target = "";
            Assert.False(l.PreauthCovers(ki));
        }
    }
}
