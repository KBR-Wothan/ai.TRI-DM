using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Aitri;
using Aitri.Testing;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>Stufe D: Bestandsauswertung – Suche, Dubletten, Schätzung, Anfrage, Lauf in Häppchen, eigene Zustimmung, Prüfliste.</summary>
    [Collection(LanguageCollection.Name)]   // setzt die Sprache (L.Init): nicht parallel zu den anderen Sprachtests
    public sealed class BestandTests : IDisposable
    {
        readonly TempTree _t = new("aitri-bestand-");
        readonly CultureInfo _culture = CultureInfo.CurrentCulture;
        readonly FakeKiProvider _ki = new();
        readonly MemorySecretStore _secrets = new();
        readonly KiSettings _settings;
        readonly KiUsageLedger _ledger;
        readonly KiGate _gate;
        readonly KiService _service;
        readonly DocStore _store;
        readonly InboxJob _job;
        readonly SenderList _senders = new();
        readonly Reader _reader = new();
        readonly string _settingsDir;

        /// <summary>Dokumentleser: der Inhalt der Datei ist der Text; „SCAN“ = keine Textebene; zählt die Aufrufe.</summary>
        sealed class Reader : IDocumentReader
        {
            public int Calls;
            public bool ImagesAsked;

            public Task<DocumentContent> ReadAsync(string path, int maxPages, int maxChars, bool imagesIfNoText, CancellationToken ct)
            {
                Interlocked.Increment(ref Calls);
                ImagesAsked |= imagesIfNoText;
                string text = File.ReadAllText(path);
                if (text.StartsWith("KAPUTT", StringComparison.Ordinal)) throw new FsException(FsError.Other, path, "Datei beschädigt");
                return Task.FromResult(text.StartsWith("SCAN", StringComparison.Ordinal)
                    ? new DocumentContent("", imagesIfNoText ? [new byte[] { 1, 2, 3 }] : [], 2, true)
                    : new DocumentContent(text, [], 1, false));
            }
        }

        public BestandTests()
        {
            L.Init("de");
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            _settingsDir = _t.Dir("Einstellungen");
            _settings = new KiSettings { Providers = { new KiProviderConfig { Id = "claude", Name = "Claude (Anthropic)", Kind = KiProviderKind.Anthropic } } };
            _settings.Routes[KiFeature.Inbox] = new KiRoute { ProviderId = "claude" };
            _secrets.Set(KiService.KeyName("claude"), "sk-test");
            _ledger = new KiUsageLedger(_settingsDir, () => new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc));
            _gate = new KiGate(_settings, new SettingsStore(new SettingsPlace(_settingsDir, false, true, null)), _ledger);
            _service = new KiService(_settings, _gate, _ledger, _ => _ki, _secrets);
            _store = new DocStore(_settingsDir);
            _job = new InboxJob { Name = "Belege", InputDir = _t.Dir("Eingang"), ArchiveRoot = _t.Dir("Archiv"), Excluded = ["Privat/Geheim"] };
            _senders.Add("Stadtwerke Musterstadt GmbH", "Stadtwerke");
        }

        public void Dispose()
        {
            CultureInfo.CurrentCulture = _culture;
            _t.Dispose();
        }

        void Consent() => _gate.Confirm(new KiConsent(KiFeature.Inbox, "claude", BestandRequest.Sends(_job.SendPageImages), DateTime.UtcNow, BestandRunner.ConsentId(_job)));

        BestandRunner Runner() => new(_service, _store, _reader, _job, _senders);

        async Task<BestandMergeResult> ScanAsync()
        {
            IReadOnlyList<BestandFound> found = await BestandScan.ScanAsync(_job.ArchiveRoot, _job.Excluded, _reader, 2, _store.BestandGet,
                sha => _store.Get(sha) != null, null, CancellationToken.None);
            return _store.BestandMerge(found);
        }

        /// <summary>Archiv: zwei Rechnungen, eine Dublette, ein Scan, eine Textdatei, ein ausgeschlossener Ordner.</summary>
        void Archive()
        {
            _t.File("Archiv/Haus/Strom/2024 Stadtwerke.pdf", "Stadtwerke Musterstadt GmbH Jahresabrechnung Strom 2024");
            _t.File("Archiv/Haus/Strom/Kopie/2024 Stadtwerke.pdf", "Stadtwerke Musterstadt GmbH Jahresabrechnung Strom 2024");
            _t.File("Archiv/Handwerker/Rechnung Maler.pdf", "Malerbetrieb Rechnung 1234 Brutto 119,00");
            _t.File("Archiv/Scans/Alt.pdf", "SCAN");
            _t.File("Archiv/Notizen.txt", "keine PDF");
            _t.File("Archiv/Privat/Geheim/Tagebuch.pdf", "geheim");
        }

        static string Answer(string sender, string type, string fields, string kind = "person")
            => "{\"absender\":\"" + sender + "\",\"beleg\":{\"typ\":\"" + type + "\",\"adressat\":\"Max Muster\",\"adressatArt\":\"" + kind + "\",\"felder\":[" + fields + "]}}";

        static string F(string name, string value, string certainty = "high")
            => "{\"name\":\"" + name + "\",\"wert\":\"" + value + "\",\"sicherheit\":\"" + certainty + "\",\"seite\":1,\"fundstelle\":\"x\"}";

        static readonly string Strom = Answer("Stadtwerke Musterstadt GmbH", "versorgerabrechnung", string.Join(",",
            F("belegdatum", "2025-01-15"), F("zaehlernummer", "1APA 123"), F("zaehlerstandAlt", "1000"), F("ablesedatumAlt", "2023-12-31"),
            F("zaehlerstandNeu", "3500"), F("ablesedatumNeu", "2024-12-31"), F("verbrauch", "2500"), F("einheit", "kWh"), F("brutto", "900.00")));

        static readonly string Maler = Answer("Malerbetrieb Pinsel", "rechnung", string.Join(",",
            F("belegdatum", "2024-05-02"), F("netto", "100.00"), F("ust", "19.00"), F("brutto", "119.00"), F("faelligAm", "2024-05-16", "medium")));

        // --- Suche und Dubletten ---

        [Fact]
        public async Task Scan_FindsPdfs_GroupsDuplicates_SkipsExcluded()
        {
            Archive();
            BestandMergeResult m = await ScanAsync();
            IReadOnlyList<BestandEntry> all = _store.Bestand();
            Assert.Equal(3, all.Count);   // Strom (mit Dublette), Maler, Scan – keine .txt, nichts aus Privat/Geheim
            Assert.Equal(3, m.Added);
            Assert.Equal(1, m.DuplicateGroups);
            BestandEntry strom = all.Single(e => e.Others.Count > 0);
            Assert.EndsWith(Path.Combine("Haus", "Strom", "2024 Stadtwerke.pdf"), strom.Path);
            Assert.Single(strom.Others);
            Assert.Equal(BestandState.NoText, all.Single(e => e.Path.EndsWith("Alt.pdf")).State);
            Assert.Equal(2, all.Count(e => e.State == BestandState.Open));
            Assert.Equal(3, _reader.Calls);   // je Inhalt einmal gelesen
            Assert.DoesNotContain(all, e => e.Path.Contains("Geheim"));
        }

        [Fact]
        public async Task Scan_Again_KeepsResults_ReadsNothingKnown()
        {
            Archive();
            await ScanAsync();
            BestandEntry maler = _store.Bestand().Single(e => e.Path.EndsWith("Maler.pdf"));
            _store.BestandResult(maler.Sha, BestandState.Proposed, "", "Maler", new DocData { Type = "rechnung" }, false, 0.01m);
            int calls = _reader.Calls;
            BestandMergeResult m = await ScanAsync();
            Assert.Equal(0, m.Added);
            Assert.Equal(3, m.Updated);
            Assert.Equal(calls, _reader.Calls);
            Assert.Equal(BestandState.Proposed, _store.BestandGet(maler.Sha)!.State);
        }

        [Fact]
        public async Task Scan_AlreadyInDocStore_IsKnown()
        {
            Archive();
            string path = _t.P("Archiv/Handwerker/Rechnung Maler.pdf");
            string sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
            _store.Save(sha, path, new DocData { Type = "rechnung" }, "Maler", "Belege");
            BestandMergeResult m = await ScanAsync();
            Assert.Equal(1, m.Known);
            Assert.Equal(BestandState.Known, _store.BestandGet(sha)!.State);
        }

        [Fact]
        public Task Scan_MissingRoot_Throws()
            => Assert.ThrowsAsync<DirectoryNotFoundException>(() => BestandScan.ScanAsync(_t.P("fehlt"), null, _reader, 1, null, null, null, CancellationToken.None));

        // --- Schätzung ---

        [Fact]
        public async Task Estimate_CountsOpenDocs_PricesAndLimit()
        {
            Archive();
            await ScanAsync();
            BestandEstimate e = Runner().Estimate();
            Assert.Equal(2, e.Docs);
            Assert.Equal(1, e.Skipped);
            Assert.Equal("claude-opus-5-5", e.Model);
            Assert.True(e.InputTokens > 2 * BestandRequest.OverheadChars(_senders) / 4);
            Assert.Equal(2 * BestandEstimate.OutputPerDoc, e.OutputTokens);
            Assert.NotNull(e.CostUsd);
            Assert.Equal(KiPrices.Cost(_settings.Prices, "claude-opus-5-5", new KiUsage(e.InputTokens, e.OutputTokens, 0)), e.CostUsd);
            Assert.Equal(2, e.FitsInLimit);
            Assert.Contains("2 Dokumente zu senden", e.Describe());
            Assert.Contains("Kein Monatslimit", e.Describe());
        }

        [Fact]
        public void Estimate_Limit_FitsOnlyPart_ImagesCountScans()
        {
            DateTime t = DateTime.UtcNow;
            var entries = new List<BestandEntry>
            {
                new("a", "a.pdf", [], 1, 30000, 1, BestandState.Open, "", null, null, false, null, t),
                new("b", "b.pdf", [], 1, 30000, 1, BestandState.Open, "", null, null, false, null, t),
                new("c", "c.pdf", [], 1, 0, 5, BestandState.NoText, "", null, null, false, null, t),
                new("d", "d.pdf", [], 1, 100, 1, BestandState.Taken, "", null, null, false, null, t),
            };
            var prices = KiPrices.Defaults();
            // je Text-Dokument: 20.000 Zeichen (gekappt) / 3 + 0 ≈ 6.667 Tokens → 0,02667 + 0,016 = 0,0427 USD
            BestandEstimate e = BestandEstimate.For(entries, 0, false, 2, "claude-opus-5-5", prices, 0.95m, 1.00m);
            Assert.Equal(2, e.Docs);
            Assert.Equal(1, e.FitsInLimit);
            BestandEstimate withImages = BestandEstimate.For(entries, 0, true, 2, "claude-opus-5-5", prices, 0m, null);
            Assert.Equal(3, withImages.Docs);
            Assert.Equal(2 * 6667 + 2 * BestandEstimate.TokensPerImage, withImages.InputTokens);
            BestandEstimate unpriced = BestandEstimate.For(entries, 0, false, 2, "unbekannt-1", prices, 0m, null);
            Assert.Null(unpriced.CostUsd);
            Assert.Contains("Kosten unbekannt", unpriced.Describe());
        }

        // --- Anfrage ---

        [Fact]
        public void Request_SendsTextNameSenders_NotFolderOrPath()
        {
            KiRequest r = BestandRequest.Build(_senders, new DocumentContent("Rechnung 1", [], 1, false), _t.P("Archiv/Haus/2024 Stadtwerke.pdf"));
            Assert.Equal(KiFeature.Inbox, r.Feature);
            Assert.Equal(KiData.Content | KiData.Names | KiData.Hints, r.Sends);
            string all = r.System + string.Join("\n", r.Parts.OfType<KiText>().Select(p => p.Text));
            Assert.Contains("\"2024 Stadtwerke.pdf\"", all);
            Assert.DoesNotContain(_t.Root, all);
            Assert.Contains("Stadtwerke Musterstadt GmbH", all);
            Assert.Contains("<document>\nRechnung 1\n</document>", all);
            Assert.Contains("\"beleg\"", all);
            var props = r.Schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(["absender", "beleg"], props);
            Assert.True(BestandRequest.OverheadChars(_senders) > 2000);
        }

        [Fact]
        public void Request_Images_OnlyWhenGiven()
        {
            KiRequest r = BestandRequest.Build(_senders, new DocumentContent("", [new byte[] { 1 }], 2, true), "Scan.pdf");
            Assert.True(r.Sends.HasFlag(KiData.Images));
            Assert.Single(r.Parts.OfType<KiImage>());
            Assert.Throws<ArgumentException>(() => BestandRequest.Build(_senders,
                new DocumentContent("", [new byte[IDocumentReader.MaxImageBytes + 1]], 1, true), "x.pdf"));
        }

        [Fact]
        public void Parse_MapsSenderToShortForm_ChecksData()
        {
            using JsonDocument d = JsonDocument.Parse(Strom);
            var p = BestandRequest.Parse(d.RootElement, _senders, out string? problem);
            Assert.Null(problem);
            Assert.Equal("Stadtwerke", p!.Value.Sender);
            Assert.Equal("versorgerabrechnung", p.Value.Data.Type);
            Assert.False(p.Value.Data.NeedsReview);
            Assert.True(BestandRequest.Safe(p.Value.Sender, p.Value.Data));

            using JsonDocument m = JsonDocument.Parse(Maler);
            var q = BestandRequest.Parse(m.RootElement, _senders, out _);
            Assert.Equal("Malerbetrieb Pinsel", q!.Value.Sender);   // nicht in der Liste: wie geschrieben
            Assert.False(BestandRequest.Safe(q.Value.Sender, q.Value.Data));   // ein Feld nur „medium“

            using JsonDocument bad = JsonDocument.Parse("{\"absender\":\"x\"}");
            Assert.Null(BestandRequest.Parse(bad.RootElement, _senders, out string? why));
            Assert.Contains("beleg", why);
            using JsonDocument extra = JsonDocument.Parse("{\"absender\":\"x\",\"beleg\":{},\"ordner\":\"a\"}");
            Assert.Null(BestandRequest.Parse(extra.RootElement, _senders, out _));
        }

        [Fact]
        public void Safe_FirmAddressee_IsNeverSafe()
        {
            using JsonDocument d = JsonDocument.Parse(Answer("Stadtwerke", "rechnung", F("brutto", "10.00"), kind: "firma"));
            var p = BestandRequest.Parse(d.RootElement, _senders, out _);
            Assert.True(p!.Value.Data.NeedsReview);
            Assert.False(BestandRequest.Safe(p.Value.Sender, p.Value.Data));
        }

        // --- Lauf ---

        [Fact]
        public async Task Run_WithoutOwnConsent_SendsNothing()
        {
            Archive();
            await ScanAsync();
            // die Zustimmung des Belegeingangs (Kennung des Jobs) deckt die Archivtexte nicht
            _gate.Confirm(new KiConsent(KiFeature.Inbox, "claude", KiData.Content | KiData.Names | KiData.Hints | KiData.FileList, DateTime.UtcNow, _job.Id.ToString("N")));
            BestandRunner r = Runner();
            Assert.Equal(KiGateResult.Denied, r.Check());
            BestandRunResult res = await r.RunAsync(10, null, null, CancellationToken.None);
            Assert.Empty(_ki.Calls);
            Assert.NotNull(res.Stop);
            Assert.Equal(0, res.Proposed);
            Assert.Equal(2, res.Remaining);
            Assert.Equal(2, _store.Bestand(BestandState.Open).Count);
        }

        [Fact]
        public async Task Run_InChunks_StoresProposalsAndCosts_Resumes()
        {
            Archive();
            await ScanAsync();
            Consent();
            Assert.Equal(KiGateResult.Allowed, Runner().Check());
            _ki.Reply(Strom, new KiUsage(1000, 500, 0));   // nach Pfad: zuerst Handwerker/Rechnung Maler.pdf
            BestandRunResult first = await Runner().RunAsync(1, null, null, CancellationToken.None);
            Assert.Equal(1, first.Proposed);
            Assert.Equal(1, first.Remaining);
            Assert.Null(first.Stop);
            Assert.Equal(0.014m, first.CostUsd);   // 1000 × 4 + 500 × 20 pro Mio.

            _ki.Reply(Maler);
            BestandRunResult second = await Runner().RunAsync(10, null, null, CancellationToken.None);
            Assert.Equal(1, second.Proposed);
            Assert.Equal(0, second.Remaining);
            Assert.Equal(2, _ki.Calls.Count);
            Assert.All(_ki.Calls, c => Assert.Equal(KiFeature.Inbox, c.Request.Feature));
            IReadOnlyList<BestandEntry> proposals = _store.Bestand(BestandState.Proposed);
            Assert.Equal(2, proposals.Count);
            Assert.Equal(0.014m, proposals.Single(p => p.Path.EndsWith("Maler.pdf")).CostUsd);
            Assert.Empty(_store.All());   // nichts direkt in die Belegdaten
            Assert.False(_reader.ImagesAsked);
        }

        [Fact]
        public async Task Run_BadAnswer_Refusal_MarkFailed_AndContinue()
        {
            Archive();
            await ScanAsync();
            Consent();
            _ki.Reply("{\"absender\":\"x\"}").Refuse("nein", category: "cyber");
            BestandRunResult res = await Runner().RunAsync(10, null, null, CancellationToken.None);
            Assert.Equal(2, res.Failed);
            Assert.Equal(2, _store.Bestand(BestandState.Failed).Count);
            Assert.All(_store.Bestand(BestandState.Failed), e => Assert.NotEmpty(e.Message));
            // erneut versuchen: wieder offen
            BestandEntry f = _store.Bestand(BestandState.Failed)[0];
            Assert.True(_store.BestandSetState(f.Sha, BestandState.Open));
            Assert.Single(_store.Bestand(BestandState.Open));
        }

        [Fact]
        public async Task Run_NetworkError_StopsRest()
        {
            Archive();
            await ScanAsync();
            Consent();
            _ki.Fail(new System.Net.Http.HttpRequestException("kein Netz"));
            BestandRunResult res = await Runner().RunAsync(10, null, null, CancellationToken.None);
            Assert.NotNull(res.Stop);
            Assert.Single(_ki.Calls);
            Assert.Equal(2, res.Remaining);
        }

        [Fact]
        public async Task Run_Budget_StopsAfterReached()
        {
            Archive();
            await ScanAsync();
            Consent();
            _ki.Reply(Strom, new KiUsage(100000, 1000, 0));   // 0,42 USD
            BestandRunResult res = await Runner().RunAsync(10, 0.10m, null, CancellationToken.None);
            Assert.Equal(1, res.Proposed);
            Assert.Contains("Budget", res.Stop);
            Assert.Equal(1, res.Remaining);
        }

        [Fact]
        public async Task Run_Cancelled_KeepsRestOpen()
        {
            Archive();
            await ScanAsync();
            Consent();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            BestandRunResult res = await Runner().RunAsync(10, null, null, cts.Token);
            Assert.Equal("angehalten", res.Stop);
            Assert.Empty(_ki.Calls);
            Assert.Equal(2, res.Remaining);
        }

        [Fact]
        public async Task Run_MonthlyLimit_Blocks()
        {
            Archive();
            await ScanAsync();
            Consent();
            _settings.MonthlyLimitUsd = 0m;
            BestandRunResult res = await Runner().RunAsync(10, null, null, CancellationToken.None);
            Assert.Contains("Monatslimit", res.Stop);
            Assert.Empty(_ki.Calls);
        }

        [Fact]
        public async Task Run_PageImages_SendsScans()
        {
            _job.SendPageImages = true;
            _t.File("Archiv/Scans/Alt.pdf", "SCAN");
            await ScanAsync();
            Consent();
            _ki.Reply(Maler);
            BestandRunResult res = await Runner().RunAsync(10, null, null, CancellationToken.None);
            Assert.Equal(1, res.Proposed);
            Assert.True(_ki.Calls[0].Request.Sends.HasFlag(KiData.Images));
            Assert.True(_reader.ImagesAsked);
        }

        [Fact]
        public async Task Run_FileGone_Failed_UsesDuplicateIfThere()
        {
            Archive();
            await ScanAsync();
            Consent();
            File.Delete(_t.P("Archiv/Haus/Strom/2024 Stadtwerke.pdf"));   // die Dublette liegt noch da
            File.Delete(_t.P("Archiv/Handwerker/Rechnung Maler.pdf"));
            _ki.Reply(Strom);
            BestandRunResult res = await Runner().RunAsync(10, null, null, CancellationToken.None);
            Assert.Equal(1, res.Proposed);
            Assert.Equal(1, res.Failed);
            Assert.Contains("nicht gefunden", _store.Bestand(BestandState.Failed).Single().Message);
        }

        // --- Prüfliste und Übernahme ---

        [Fact]
        public async Task Take_SavesWithSourceBestand_Locations_ReadingsAndTasks()
        {
            Archive();
            await ScanAsync();
            Consent();
            _ki.Reply(Maler).Reply(Strom);
            await Runner().RunAsync(10, null, null, CancellationToken.None);
            BestandEntry strom = _store.Bestand(BestandState.Proposed).Single(e => e.Others.Count > 0);
            BestandEntry maler = _store.Bestand(BestandState.Proposed).Single(e => e.Others.Count == 0);
            Assert.True(strom.Safe);
            Assert.False(maler.Safe);

            Assert.Equal(1, BestandRunner.TakeAllSafe(_store, "Belege"));
            DocRecord rec = _store.Get(strom.Sha)!;
            Assert.Equal(DocStore.BestandSource, rec.Source);
            Assert.Equal("Stadtwerke", rec.Sender);
            Assert.Equal(2, _store.Locations(strom.Sha).Count);
            Assert.Equal(BestandState.Taken, _store.BestandGet(strom.Sha)!.State);
            // Zählerstände der Versorgerabrechnung stehen in den Übersichten
            List<MeterReading> readings = Overviews.AllReadings(_store.All(), _store.Readings(), _store.Meters(), null);
            Assert.Contains(readings, r => r.Value == 3500m);

            // einzeln übernehmen (mit Änderung), dann ist er weg aus der Prüfliste
            DocData changed = maler.Data!.Copy();
            changed.Fields.Single(f => f.Name == "faelligAm").Certainty = Certainty.High;
            Assert.True(_store.BestandTake(maler.Sha, "Belege", changed, "Maler"));
            Assert.Equal("Maler", _store.Get(maler.Sha)!.Sender);
            Assert.Contains(_store.Tasks(), t => t.Rule == "zahlung");
            Assert.Empty(_store.Bestand(BestandState.Proposed));
            Assert.False(_store.BestandTake(maler.Sha, "Belege"));   // kein Vorschlag mehr
        }

        [Fact]
        public async Task Reject_RemovesFromList()
        {
            Archive();
            await ScanAsync();
            Consent();
            _ki.Reply(Maler).Reply(Strom);
            await Runner().RunAsync(10, null, null, CancellationToken.None);
            BestandEntry e = _store.Bestand(BestandState.Proposed)[0];
            Assert.True(_store.BestandSetState(e.Sha, BestandState.Rejected));
            Assert.Single(_store.Bestand(BestandState.Proposed));
            Assert.False(_store.BestandTake(e.Sha, "Belege"));
        }

        [Fact]
        public async Task Duplicates_Table()
        {
            Archive();
            await ScanAsync();
            ReportTable t = BestandRunner.Duplicates(_store.Bestand());
            ReportRow row = Assert.Single(t.Rows);
            Assert.Equal("2", row.Cells[1]);
            Assert.Contains(" | ", row.Cells[2]);
            Assert.Contains("Kopie", TableFiles.Csv(t));
        }

        [Fact]
        public void DataJson_RoundTrip()
        {
            var d = new DocData { Type = "rechnung", Client = "firma", Addressee = "A", AddresseeKind = "person", NeedsReview = true, Notes = ["n"], Findings = ["f"] };
            d.Fields.Add(new DocField { Name = "brutto", Value = "1.00", Certainty = Certainty.Medium, Page = 2, Excerpt = "e" });
            DocData back = DocStore.DataFromJson(DocStore.DataToJson(d))!;
            Assert.Equal(DocStore.DataToJson(d), DocStore.DataToJson(back));
            Assert.Null(DocStore.DataFromJson("{kaputt"));
        }
    }
}
