using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Belegeingang, Anfrage an die KI (<see cref="InboxNamer"/>) und der Text „Was gesendet wird“ (<see cref="InboxPrivacy"/>): die Anfrage
    /// ist die von „Namen aus dem Inhalt“ mit Ordner, als Funktion <see cref="KiFeature.Inbox"/> samt Dateiliste, dazu Beispiele, Ordnerliste,
    /// Höchstlängen, Ordnerregeln und der Hinweis des Autors – nie ein vollständiger Pfad.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class InboxNamerTests
    {
        static readonly string Root = Path.Combine(@"X:\", "Archiv", "Privat");

        public InboxNamerTests() => L.Init("de");

        static InboxJob Job(bool images = false) => new()
        {
            Name = "Belege",
            InputDir = Path.Combine(@"X:\", "Scans"),
            ArchiveRoot = Root,
            SendPageImages = images,
        };

        static SenderList Senders()
        {
            var s = new SenderList();
            s.Add("Finanzamt Musterstadt", "FA Musterstadt");
            s.Add("Stadtwerke Musterstadt GmbH", "Stadtwerke Musterstadt");
            return s;
        }

        static DocumentContent Text(string text = "Stadtwerke Musterstadt GmbH\nAbrechnung Strom 2026") => new(text, [], 2, false);

        static string Sent(KiRequest r) => r.System + "\n" + string.Join("\n", r.Parts.OfType<KiText>().Select(t => t.Text));

        static string Rel(params string[] parts) => string.Join(Path.DirectorySeparatorChar, parts);

        [Fact]
        public void Request_HasExamplesFoldersLimits_NoAbsolutePaths()
        {
            InboxJob job = Job();
            Example[] examples =
            [
                new("Stadtwerke Musterstadt - Abrechnung Strom - 251204", Rel("Haus", "Energie", "Strom"), false),
                new("FA Musterstadt - Bescheid Grundsteuer - 230101", Rel("Steuern", "Grundsteuer"), true),
                new("Fremd - Absolut - 240101", Path.Combine(Root, "Steuern"), false),          // vollständiger Pfad: nie gesendet
                new("Fremd - Oben - 240101", Rel("..", "Anderswo"), false),                    // „..“: nie gesendet
                new("Fremd - Laufwerk - 240101", @"D:Steuern", false),                         // Laufwerk: nie gesendet
            ];
            string[] folders = [Rel("Haus"), Rel("Haus", "Energie"), Rel("Haus", "Energie", "Strom"), Rel("Steuern"), Rel("Steuern", "Grundsteuer"),
                @"\\server\freigabe\geheim", Path.Combine(Root, "Versteckt")];

            KiRequest r = InboxNamer.BuildRequest(job, Senders(), Text(), examples, folders, Path.Combine(@"X:\", "Scans", "Scan_0001.pdf"), null);
            string sent = Sent(r);

            // Beispiele „Name → Ordner“ mit „\“ als Trenner, Ordnerliste
            Assert.Contains("Stadtwerke Musterstadt - Abrechnung Strom - 251204", sent);
            Assert.Contains(JsonSerializer.Serialize(@"Haus\Energie\Strom"), sent);
            Assert.Contains(JsonSerializer.Serialize(@"Steuern\Grundsteuer"), sent);
            Assert.Contains("FA Musterstadt - Bescheid Grundsteuer - 230101", sent);
            // Höchstlängen: Name 94 − „.pdf“ = 90; Ordner + Name relativ 255 − Länge der Wurzel − 1
            Assert.Contains("90", sent);
            Assert.Contains((255 - Root.Length - 1).ToString(), sent);
            // Ordnerregeln
            Assert.Contains("existing folder", r.System);
            Assert.Contains("at most one new level", r.System);
            Assert.Contains("\"ordner\"", r.System);
            // nur der Scan-Name, nie ein vollständiger Pfad, nie die Wurzel, nie „..“, nie ein Laufwerk oder UNC
            Assert.Contains("Scan_0001.pdf", sent);
            Assert.DoesNotContain("X:", sent);
            Assert.DoesNotContain("Scans" + Path.DirectorySeparatorChar, sent);
            Assert.DoesNotContain("Privat", sent);
            Assert.DoesNotContain("Absolut", sent);
            Assert.DoesNotContain("Anderswo", sent);
            Assert.DoesNotContain("Laufwerk", sent);
            Assert.DoesNotContain("D:", sent);
            Assert.DoesNotContain("server", sent);
            Assert.DoesNotContain("Versteckt", sent);
            // das Dokument steht am Ende
            Assert.Contains("<document>", ((KiText)r.Parts[^1]).Text);
        }

        /// <summary>Ein ausgeschlossener Teilbaum geht auch dann nicht mit, wenn ein Aufrufer ihn in Beispiele oder Ordnerliste steckt.</summary>
        [Fact]
        public void Request_ExcludedFoldersAndRootExamples_NotSent()
        {
            InboxJob job = Job();
            job.Excluded.Add("Intern/Personal");
            Example[] examples =
            [
                new("Arzt - Befund - 250101", Rel("Intern", "Personal", "Befunde"), false),
                new("Wurzel - Datei - 250101", "", false),
                new("FA Musterstadt - Bescheid - 230101", Rel("Steuern"), false),
            ];
            string[] folders = [Rel("Intern"), Rel("Intern", "Personal"), Rel("Intern", "Personal", "Befunde"), Rel("Steuern")];

            string sent = Sent(InboxNamer.BuildRequest(job, Senders(), Text(), examples, folders, "Scan.pdf", null));

            Assert.DoesNotContain("Personal", sent);
            Assert.DoesNotContain("Befund", sent);
            Assert.DoesNotContain("Wurzel - Datei", sent);
            Assert.Contains("FA Musterstadt - Bescheid - 230101", sent);
            Assert.Contains(JsonSerializer.Serialize("Intern"), sent);
        }

        [Fact]
        public void Request_FeatureInbox_SendsFileList()
        {
            KiRequest r = InboxNamer.BuildRequest(Job(), Senders(), Text(), [], [], "Scan.pdf", null);
            Assert.Equal(KiFeature.Inbox, r.Feature);
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names | KiData.FileList, r.Sends);
            // Schema mit Ordner
            Assert.True(r.Schema.GetProperty("properties").TryGetProperty("ordner", out _));
            Assert.Empty(r.Parts.OfType<KiImage>());
        }

        /// <summary>Seitenbilder gehen nur mit „Seitenbilder senden“ mit – auch wenn ein Aufrufer sie liefert; dann steht Images in Sends.</summary>
        [Fact]
        public void Request_ImagesOnlyWhenEnabled_SendsFlag()
        {
            byte[] page = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];
            var scan = new DocumentContent("Stadtwerke Musterstadt GmbH", [page], 1, false);

            KiRequest off = InboxNamer.BuildRequest(Job(images: false), Senders(), scan, [], [], "Scan.pdf", null);
            Assert.Empty(off.Parts.OfType<KiImage>());
            Assert.Equal(KiData.None, off.Sends & KiData.Images);

            KiRequest on = InboxNamer.BuildRequest(Job(images: true), Senders(), scan, [], [], "Scan.pdf", null);
            Assert.Same(page, Assert.Single(on.Parts.OfType<KiImage>()).Png);
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names | KiData.FileList | KiData.Images, on.Sends);

            // eingeschaltet, aber keine Bilder geliefert: kein Images in Sends
            Assert.Equal(KiData.None, InboxNamer.BuildRequest(Job(images: true), Senders(), Text(), [], [], "Scan.pdf", null).Sends & KiData.Images);
        }

        [Fact]
        public void Request_ImageOverMaxBytes_NeverSent()
        {
            var huge = new DocumentContent("", [new byte[IDocumentReader.MaxImageBytes + 1]], 1, true);
            Assert.Throws<ArgumentException>(() => InboxNamer.BuildRequest(Job(images: true), Senders(), huge, [], [], "Scan.pdf", null));
        }

        [Fact]
        public void Request_UserHintIncluded()
        {
            InboxJob job = Job();
            job.Naming.Hints = "Personenkürzel: MM = Max Mustermann";
            string without = Sent(InboxNamer.BuildRequest(job, Senders(), Text(), [], [], "Scan.pdf", null));
            Assert.Contains("Personenkürzel: MM = Max Mustermann", without);   // Hinweise des Jobs
            Assert.DoesNotContain("Mahnung", without);

            KiRequest r = InboxNamer.BuildRequest(job, Senders(), Text(), [], [], "Scan.pdf", "  ist eine Mahnung, kein Bescheid  ");
            string sent = Sent(r);
            Assert.Contains("ist eine Mahnung, kein Bescheid", sent);
            Assert.Contains("Personenkürzel: MM = Max Mustermann", sent);
            Assert.Equal(KiData.Content | KiData.Hints | KiData.Names | KiData.FileList, r.Sends);
            // leerer Hinweis: kein eigener Teil
            Assert.Equal(InboxNamer.BuildRequest(job, Senders(), Text(), [], [], "Scan.pdf", null).Parts.Count,
                InboxNamer.BuildRequest(job, Senders(), Text(), [], [], "Scan.pdf", "   ").Parts.Count);
        }

        const string Remote5 = "An Claude (Anthropic) gehen: Text der gescannten Dokumente (höchstens 5 Seiten) bzw. Seitenbilder, die Absenderliste, "
            + "Ihre Hinweise für die KI, Namen und Ordnerpfade aus dem Archiv (relativ zur Wurzel). Darunter können Arztbriefe, Gehalts- und "
            + "Steuerunterlagen sein.";

        [Fact]
        public void Privacy_RemoteAndLocal_ExactText()
        {
            Assert.Equal(Remote5, InboxPrivacy.Describe("Claude (Anthropic)", false, 5, true));
            // ohne Seitenbilder nennt der Text sie nicht
            Assert.Equal(Remote5.Replace(" bzw. Seitenbilder", ""), InboxPrivacy.Describe("Claude (Anthropic)", false, 5, false));
            Assert.Contains("(höchstens 1 Seite)", InboxPrivacy.Describe("Claude (Anthropic)", false, 1, false));

            string local = InboxPrivacy.Describe("Ollama", true, 3, false);
            Assert.StartsWith("An Ollama gehen: Text der gescannten Dokumente (höchstens 3 Seiten), die Absenderliste", local);
            Assert.EndsWith("Ollama ist als lokal eingerichtet – die Daten bleiben im eigenen Rechner bzw. Netz.", local);
        }

        /// <summary>„Lokal“ sagt der Text nur, wenn der Anbieter wirklich lokal ist (<see cref="KiProviderConfig.StaysLocal"/>), nie nach IsLocal allein.</summary>
        [Fact]
        public void Privacy_LocalOnlyWithStaysLocal()
        {
            const string Local = "ist als lokal eingerichtet";
            var lan = new KiProviderConfig { Id = "lan", Name = "Im Netz", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://192.168.1.20:1234/v1", IsLocal = true };
            var fake = new KiProviderConfig { Id = "fern", Name = "Fern", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "https://example.invalid/v1", IsLocal = true };
            var unmarked = new KiProviderConfig { Id = "ollama", Name = "Ollama", Kind = KiProviderKind.OpenAiCompatible, BaseUrl = "http://localhost:11434/v1" };
            var claude = new KiProviderConfig { Id = "claude", Name = "", Kind = KiProviderKind.Anthropic, IsLocal = true };

            Assert.EndsWith("Im Netz ist als lokal eingerichtet – die Daten bleiben im eigenen Rechner bzw. Netz.", InboxPrivacy.Describe(lan, 5, false));
            Assert.DoesNotContain(Local, InboxPrivacy.Describe(fake, 5, false));
            Assert.DoesNotContain(Local, InboxPrivacy.Describe(unmarked, 5, false));
            Assert.DoesNotContain(Local, InboxPrivacy.Describe(claude, 5, false));
            Assert.StartsWith("An claude gehen:", InboxPrivacy.Describe(claude, 5, false));   // ohne Namen: die Id
        }
    }
}
