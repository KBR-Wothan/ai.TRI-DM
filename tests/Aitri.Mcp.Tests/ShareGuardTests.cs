using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Aitri.Core.Tests;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Sichtbarkeit nur in Freigaben (Konzept 5.6.3): Anfragen in Anzeigeschreibweise oder als vollständiger Pfad, aufgelöst über
    /// <see cref="IFileSystem.FinalPath"/> – Verknüpfungen, Verzweigungen und Laufwerkszuordnungen hier nachgestellt (<see cref="LinkedFs"/>),
    /// echt unter Windows in Aitri.Platform.Windows.Tests (FinalPathTests).
    /// </summary>
    public sealed class ShareGuardTests
    {
        static McpShare Share(string path, McpAccess access = McpAccess.Read, string name = "") => new() { Path = path, Name = name, Access = access };

        static LinkedFs Archive() => new LinkedFs()
            .File(@"C:\Daten\Archiv\2025\Rechnung.pdf")
            .File(@"C:\Daten\Privat\geheim.txt")
            .File(@"C:\Daten\Archiv2\x.txt");

        [Fact]
        public void Resolve_DisplayForm_InsideShare()
        {
            var g = new ShareGuard(Archive(), [Share(@"C:\Daten\Archiv")]);

            ResolvedPath r = Assert.IsType<ResolvedPath>(g.Resolve("Archiv/2025/Rechnung.pdf", true, McpAccess.Read));
            Assert.Equal(@"C:\Daten\Archiv\2025\Rechnung.pdf", r.FullPath);
            Assert.Equal("Archiv/2025/Rechnung.pdf", r.Display);
            Assert.True(r.Exists);
            Assert.Equal("Archiv", r.Share.Name);

            // \ als Trenner, Freigabename und Pfad ohne Groß/Klein – die Antwort nennt die echte Schreibweise
            Assert.Equal("Archiv/2025/Rechnung.pdf", g.Resolve(@"archiv\2025\RECHNUNG.pdf", true, McpAccess.Read)?.Display);
            // die Freigabe selbst und der vollständige Pfad
            Assert.Equal("Archiv", g.Resolve("Archiv", true, McpAccess.Read)?.Display);
            Assert.Equal("Archiv/2025", g.Resolve(@"C:\Daten\Archiv\2025", true, McpAccess.Read)?.Display);
            Assert.Equal(@"C:\Daten\Archiv", g.Shares[0].Root);
        }

        [Theory]
        [InlineData("Archiv/../Privat/geheim.txt")]
        [InlineData("Archiv/2025/../../Privat/geheim.txt")]
        [InlineData("Archiv/2025/../Rechnung.pdf")]
        [InlineData("Archiv/.")]
        [InlineData("Archiv/./2025")]
        [InlineData("Archiv//2025")]
        [InlineData("Archiv/2025/")]
        [InlineData("../Archiv")]
        [InlineData("/Archiv")]
        [InlineData(".")]
        [InlineData("")]
        [InlineData(@"C:\Daten\Archiv\..\Privat\geheim.txt")]
        [InlineData(@"C:\Daten\Archiv\2025\..\2025\Rechnung.pdf")]
        [InlineData(@"C:\Daten\Archiv\.\2025")]
        [InlineData(@"C:\Daten\Archiv\\2025")]
        public void Resolve_DotDot_AnyPlace_NotFound(string request)
        {
            var g = new ShareGuard(Archive(), [Share(@"C:\Daten\Archiv", McpAccess.Propose)]);
            Assert.Null(g.Resolve(request, true, McpAccess.Read));
            Assert.Null(g.Resolve(request, false, McpAccess.Read));
            Assert.Null(g.Resolve(request, false, McpAccess.Propose));
        }

        [Fact]
        public void Resolve_SymlinkOrJunctionLeavingShare_NotFound()
        {
            LinkedFs fs = Archive()
                .Link(@"C:\Daten\Archiv\Verweis", @"C:\Daten\Privat")             // Verzweigung nach außen
                .Link(@"C:\Daten\Archiv\Kaputt", @"C:\Daten\Privat\fehlt.txt")    // Verknüpfung nach außen, Ziel fehlt
                .Link(@"C:\Daten\Archiv\Kurz", @"C:\Daten\Archiv\2025");         // Verzweigung innerhalb
            var g = new ShareGuard(fs, [Share(@"C:\Daten\Archiv", McpAccess.Propose)]);

            Assert.Null(g.Resolve("Archiv/Verweis/geheim.txt", true, McpAccess.Read));
            Assert.Null(g.Resolve("Archiv/Verweis", true, McpAccess.Read));
            Assert.Null(g.Resolve("Archiv/Verweis/neu.txt", false, McpAccess.Propose));
            Assert.Null(g.Resolve(@"C:\Daten\Archiv\Verweis\geheim.txt", true, McpAccess.Read));
            Assert.Null(g.Display(@"C:\Daten\Archiv\Verweis\geheim.txt"));
            Assert.False(g.IsInside(@"C:\Daten\Archiv\Verweis"));
            // eine Verknüpfung, deren Ziel fehlt, ist kein „neues Ziel“: Anlegen würde ihr nach außen folgen
            Assert.Null(g.Resolve("Archiv/Kaputt", false, McpAccess.Propose));
            Assert.Null(g.Resolve("Archiv/Kaputt", true, McpAccess.Read));

            // innen bleibt innen – genannt wird der aufgelöste Pfad
            ResolvedPath r = Assert.IsType<ResolvedPath>(g.Resolve("Archiv/Kurz/Rechnung.pdf", true, McpAccess.Read));
            Assert.Equal(@"C:\Daten\Archiv\2025\Rechnung.pdf", r.FullPath);
            Assert.Equal("Archiv/2025/Rechnung.pdf", r.Display);
        }

        [Fact]
        public void Resolve_AbsolutePathOutside_NotFound_SameAsMissing()
        {
            var g = new ShareGuard(Archive(), [Share(@"C:\Daten\Archiv", McpAccess.Propose)]);

            ResolvedPath? missing = g.Resolve("Archiv/gibts-nicht.pdf", true, McpAccess.Read);
            ResolvedPath? outside = g.Resolve(@"C:\Daten\Privat\geheim.txt", true, McpAccess.Read);
            Assert.Null(missing);
            Assert.Equal(missing, outside);
            Assert.Null(g.Resolve(@"C:\Daten\Archiv\gibts-nicht.pdf", true, McpAccess.Read));
            Assert.Null(g.Resolve(@"C:\Daten\Privat\neu.txt", false, McpAccess.Propose));
            Assert.Null(g.Resolve(@"C:\Daten\Privat", true, McpAccess.Read));
            Assert.Null(g.Resolve(@"C:\Daten", true, McpAccess.Read));
            Assert.Null(g.Resolve(@"C:\", true, McpAccess.Read));
            // gleicher Anfang, anderer Ordner
            Assert.Null(g.Resolve(@"C:\Daten\Archiv2\x.txt", true, McpAccess.Read));
            Assert.Null(g.Resolve("Archiv2/x.txt", true, McpAccess.Read));
            // unbekannter Freigabename wie fehlende Datei
            Assert.Null(g.Resolve("Privat/geheim.txt", true, McpAccess.Read));
        }

        [Fact]
        public void Guard_RootsAndRequestsResolvedAlike_MappedDriveAndJunction()
        {
            LinkedFs fs = new LinkedFs()
                .File(@"\\server\freigabe\Archiv\a.pdf")
                .File(@"\\server\freigabe\Andere\b.pdf")
                .File(@"D:\Daten\Projekt\p.txt")
                .File(@"D:\Daten\Belege\b.txt")
                .File(@"D:\Daten\Geheim\g.txt")
                .Link(@"Z:\", @"\\server\freigabe")                       // verbundenes Netzlaufwerk
                .Link(@"C:\Links\Projekt", @"D:\Daten\Projekt")          // Verzweigung auf die Freigabe
                .Link(@"C:\Links\Belege", @"D:\Daten\Belege")
                .Link(@"C:\Links\Geheim", @"D:\Daten\Geheim");
            var g = new ShareGuard(fs, [
                Share(@"Z:\Archiv"),                // eingetragen über das Laufwerk
                Share(@"C:\Links\Projekt"),         // eingetragen über die Verzweigung
                Share(@"D:\Daten\Belege"),          // eingetragen über den echten Pfad
            ]);

            Assert.Equal(@"\\server\freigabe\Archiv", g.Shares[0].Root);
            Assert.Equal(@"D:\Daten\Projekt", g.Shares[1].Root);

            // innen bleibt innen – gleich, über welchen Weg die Freigabe oder die Anfrage kommt
            Assert.Equal("Archiv/a.pdf", g.Resolve(@"\\server\freigabe\Archiv\a.pdf", true, McpAccess.Read)?.Display);
            Assert.Equal("Archiv/a.pdf", g.Resolve(@"Z:\Archiv\a.pdf", true, McpAccess.Read)?.Display);
            Assert.Equal("Projekt/p.txt", g.Resolve(@"D:\Daten\Projekt\p.txt", true, McpAccess.Read)?.Display);
            Assert.Equal("Projekt/p.txt", g.Resolve(@"C:\Links\Projekt\p.txt", true, McpAccess.Read)?.Display);
            Assert.Equal("Belege/b.txt", g.Resolve(@"C:\Links\Belege\b.txt", true, McpAccess.Read)?.Display);
            Assert.Equal("Belege/b.txt", g.Display(@"C:\Links\Belege\b.txt"));
            Assert.Equal(@"D:\Daten\Belege\b.txt", g.Resolve(@"C:\Links\Belege\b.txt", true, McpAccess.Read)?.FullPath);

            // außen bleibt „nicht gefunden“ – auch über das Laufwerk oder eine Verzweigung
            Assert.Null(g.Resolve(@"Z:\Andere\b.pdf", true, McpAccess.Read));
            Assert.Null(g.Resolve(@"\\server\freigabe\Andere\b.pdf", true, McpAccess.Read));
            Assert.Null(g.Resolve(@"C:\Links\Geheim\g.txt", true, McpAccess.Read));
            Assert.Null(g.Display(@"D:\Daten\Geheim\g.txt"));
        }

        [Fact]
        public void Shares_SameFolderName_UniqueDisplayNames()
        {
            LinkedFs fs = new LinkedFs()
                .Dir(@"C:\Daten\Archiv").File(@"D:\Alt\Archiv\x.pdf").Dir(@"E:\archiv").Dir(@"E:\Belege").Dir(@"F:\");
            var g = new ShareGuard(fs, [
                Share(@"C:\Daten\Archiv"),
                Share(@"D:\Alt\Archiv"),
                Share(@"E:\archiv"),
                Share(@"E:\Belege", name: "Belege 2025"),
                Share(@"G:\Fehlt"),                          // nicht erreichbar: fehlt, Grund in Problems
                Share(@"C:\Daten\Archiv\Rechnung.pdf"),      // gibt es nicht
                Share(@"F:\"),                               // Laufwerk: Name ohne Trenner
                Share(@"E:\Belege", name: "a/b"),            // Trenner im Namen: Ordnername
            ]);

            Assert.Equal(["Archiv", "Archiv (2)", "archiv (3)", "Belege 2025", "F", "Belege"], g.Shares.Select(s => s.Name));
            Assert.Equal(2, g.Problems.Count);
            Assert.All(g.Problems, p => Assert.False(string.IsNullOrWhiteSpace(p)));
            Assert.Equal(@"D:\Alt\Archiv\x.pdf", g.Resolve("Archiv (2)/x.pdf", true, McpAccess.Read)?.FullPath);
            Assert.Equal("Archiv (2)/x.pdf", g.Display(@"D:\Alt\Archiv\x.pdf"));
            Assert.Null(g.Resolve("Fehlt", true, McpAccess.Read));
        }

        [Fact]
        public void Shares_NameWithColon_StaysAddressable_Unique()
        {
            LinkedFs fs = new LinkedFs().File(@"C:\Daten\Archiv\x.pdf").File(@"D:\Belege\y.pdf").File(@"E:\Post\z.pdf").Dir(@"F:\Alt");
            var g = new ShareGuard(fs, [
                Share(@"C:\Daten\Archiv", name: "C:"),        // sähe aus wie ein Laufwerk
                Share(@"D:\Belege", name: "C"),               // derselbe Name nach dem Bereinigen: eindeutig gemacht
                Share(@"E:\Post", name: "Post:Eingang"),
                Share(@"F:\Alt", name: ":"),                  // nur Doppelpunkt: Ordnername
            ]);

            Assert.Equal(["C", "C (2)", "PostEingang", "Alt"], g.Shares.Select(s => s.Name));
            Assert.All(g.Shares, s => Assert.DoesNotContain(':', s.Name));
            Assert.Equal(@"C:\Daten\Archiv\x.pdf", g.Resolve("C/x.pdf", true, McpAccess.Read)?.FullPath);
            Assert.Equal(@"D:\Belege\y.pdf", g.Resolve("C (2)/y.pdf", true, McpAccess.Read)?.FullPath);
            Assert.Equal(@"E:\Post\z.pdf", g.Resolve("PostEingang/z.pdf", true, McpAccess.Read)?.FullPath);
            Assert.Equal("C/x.pdf", g.Display(@"C:\Daten\Archiv\x.pdf"));
            Assert.Equal("PostEingang/z.pdf", g.Display(@"E:\Post\z.pdf"));
            // jede Freigabe ist über ihren Namen ansprechbar
            Assert.All(g.Shares, s => Assert.Equal(s.Root, g.Resolve(s.Name, true, McpAccess.Read)?.FullPath));
        }

        [Fact]
        public void PlatformWithoutLinkResolution_LinkInShare_NotFound()
        {
            // FakeFileSystem überschreibt FinalPath nicht: die Standard-Umsetzung gilt (wie auf einer neuen Plattform ohne eigene Auflösung)
            var linkDir = new FileEntry { Name = "Verweis", Kind = EntryKind.Directory, IsLink = true };
            var fs = new FakeFileSystem()
                .AddDir(@"C:\", FakeFileSystem.Dir("Daten"))
                .AddDir(@"C:\Daten", FakeFileSystem.File("R-1043.pdf"), linkDir)
                .AddDir(@"C:\Daten\Verweis", FakeFileSystem.File("geheim.pdf"));
            var g = new ShareGuard(fs, [Share(@"C:\Daten")]);
            Assert.Equal(@"C:\Daten\R-1043.pdf", g.Resolve("Daten/R-1043.pdf", true, McpAccess.Read)?.FullPath);
            Assert.Null(g.Resolve("Daten/Verweis", true, McpAccess.Read));
            Assert.Null(g.Resolve("Daten/Verweis/geheim.pdf", true, McpAccess.Read));
            Assert.Null(g.Resolve(@"C:\Daten\Verweis\geheim.pdf", true, McpAccess.Read));
        }

        [Fact]
        public void Resolve_ProposeNeedsProposeShare()
        {
            LinkedFs fs = Archive().Dir(@"C:\Daten\Ablage");
            var g = new ShareGuard(fs, [Share(@"C:\Daten\Archiv"), Share(@"C:\Daten\Ablage", McpAccess.Propose)]);

            Assert.NotNull(g.Resolve("Archiv/2025/Rechnung.pdf", true, McpAccess.Read));
            Assert.Null(g.Resolve("Archiv/2025/Rechnung.pdf", true, McpAccess.Propose));
            Assert.Null(g.Resolve("Archiv/2025/neu.pdf", false, McpAccess.Propose));
            Assert.NotNull(g.Resolve("Ablage/neu.pdf", false, McpAccess.Propose));
            Assert.NotNull(g.Resolve("Ablage", true, McpAccess.Read));

            // verschachtelt: die nur lesbare Freigabe liegt in einer zum Vorschlagen – Vorschlagen gilt über die äußere
            var nested = new ShareGuard(fs, [Share(@"C:\Daten\Archiv"), Share(@"C:\Daten", McpAccess.Propose)]);
            Assert.Equal("Archiv/2025/Rechnung.pdf", nested.Resolve(@"C:\Daten\Archiv\2025\Rechnung.pdf", true, McpAccess.Read)?.Display);
            ResolvedPath p = Assert.IsType<ResolvedPath>(nested.Resolve(@"C:\Daten\Archiv\2025\Rechnung.pdf", true, McpAccess.Propose));
            Assert.Equal("Daten/Archiv/2025/Rechnung.pdf", p.Display);
            Assert.Equal(McpAccess.Propose, p.Share.Share.Access);
        }

        [Fact]
        public void Resolve_NewTarget_ParentResolved_NamesValidated()
        {
            LinkedFs fs = Archive().Link(@"C:\Daten\Archiv\Kurz", @"C:\Daten\Archiv\2025");
            var g = new ShareGuard(fs, [Share(@"C:\Daten\Archiv", McpAccess.Propose)]);

            Assert.Null(g.Resolve("Archiv/neu/CON", false, McpAccess.Propose));
            Assert.Null(g.Resolve("Archiv/neu/a:b.pdf", false, McpAccess.Propose));
            Assert.Null(g.Resolve("Archiv/2025/Rechnung.pdf:strom", false, McpAccess.Propose));
            Assert.Null(g.Resolve("Archiv/2025/Rechnung.pdf/x.pdf", false, McpAccess.Propose));   // „Ordner“ ist eine Datei
            Assert.Null(g.Resolve("Archiv/neu/Rechnung.pdf", true, McpAccess.Read));

            ResolvedPath r = Assert.IsType<ResolvedPath>(g.Resolve("Archiv/neu/Rechnung.pdf", false, McpAccess.Propose));
            Assert.Equal(@"C:\Daten\Archiv\neu\Rechnung.pdf", r.FullPath);
            Assert.Equal("Archiv/neu/Rechnung.pdf", r.Display);
            Assert.False(r.Exists);

            // der vorhandene Elternpfad wird aufgelöst
            ResolvedPath k = Assert.IsType<ResolvedPath>(g.Resolve("Archiv/Kurz/R-1043.pdf", false, McpAccess.Propose));
            Assert.Equal(@"C:\Daten\Archiv\2025\R-1043.pdf", k.FullPath);
            Assert.Equal("Archiv/2025/R-1043.pdf", k.Display);
            Assert.True(g.Resolve("Archiv/2025/Rechnung.pdf", false, McpAccess.Propose)?.Exists);
        }

        [Fact]
        public void Display_Outside_Null()
        {
            var g = new ShareGuard(Archive(), [Share(@"C:\Daten\Archiv")]);

            Assert.Null(g.Display(@"C:\Daten\Privat\geheim.txt"));
            Assert.Null(g.Display(@"C:\Daten\Archiv2\x.txt"));
            Assert.Null(g.Display(@"C:\Daten"));
            Assert.Null(g.Display(@"C:\Daten\Archiv\..\Privat\geheim.txt"));
            Assert.Null(g.Display("Archiv/2025/Rechnung.pdf"));        // kein vollständiger Pfad
            Assert.False(g.IsInside(@"C:\Daten\Privat\geheim.txt"));

            Assert.Equal("Archiv/2025/Rechnung.pdf", g.Display(@"C:\Daten\Archiv\2025\Rechnung.pdf"));
            Assert.Equal("Archiv", g.Display(@"C:\Daten\Archiv"));
            Assert.Equal("Archiv/2025/neu.pdf", g.Display(@"C:\Daten\Archiv\2025\neu.pdf"));
            Assert.True(g.IsInside(@"c:\daten\archiv\2025\rechnung.pdf"));
        }

        /// <summary>
        /// Fremde Rechner und Geräte werden schon am Text abgewiesen – ohne einen einzigen Dateisystemaufruf (sonst meldete sich Windows beim
        /// fremden Rechner mit den Anmeldedaten des Benutzers an oder öffnete eine Pipe), mit derselben Antwort wie „nicht gefunden“.
        /// </summary>
        [Theory]
        [InlineData(@"\\other\x\y")]
        [InlineData(@"\\host@80\x")]
        [InlineData(@"\\host@SSL@443\x\y")]
        [InlineData(@"//other/x/y")]
        [InlineData(@"\\?\GLOBALROOT\Device\NamedPipe\x")]
        [InlineData(@"\\.\pipe\x")]
        [InlineData(@"\\?\UNC\other\x\y")]
        [InlineData(@"\\?\UNC\server\share\Archiv\a.pdf")]   // auch die Freigabe selbst nicht in Namensraumform, wenn sie nicht so eingetragen ist
        [InlineData(@"\\?\C:\Daten\Archiv\2025\Rechnung.pdf")]
        [InlineData(@"\\server")]
        [InlineData(@"\\server\other\x")]
        [InlineData(@"1:\Daten\Archiv")]
        // gemischte Trenner: fremder Rechner, fremde Freigabe, Namensraumform – ebenso ohne Dateisystemaufruf abgewiesen
        [InlineData(@"\\other/x\y")]
        [InlineData(@"/\other\x\y")]
        [InlineData(@"\/other/x\y")]
        [InlineData(@"\\server/other\x")]
        [InlineData(@"//server\other/x")]
        [InlineData(@"\\?/UNC\other\x\y")]
        [InlineData(@"\\?\UNC/server\share/Archiv\a.pdf")]
        [InlineData(@"//?/C:/Daten/Archiv/2025/Rechnung.pdf")]
        [InlineData(@"\\./pipe\x")]
        public void Resolve_ForeignHostOrDevice_NoFileSystemCall_NotFound(string request)
        {
            LinkedFs fs = Archive().File(@"\\server\share\Archiv\a.pdf");
            var g = new ShareGuard(fs, [Share(@"C:\Daten\Archiv", McpAccess.Propose), Share(@"\\server\share\Archiv", McpAccess.Propose)]);
            fs.Calls.Clear();

            Assert.Null(g.Resolve(request, true, McpAccess.Read));
            Assert.Null(g.Resolve(request, false, McpAccess.Propose));
            Assert.Null(g.Display(request));
            Assert.False(g.IsInside(request));
            Assert.Empty(fs.Calls);
        }

        [Fact]
        public void Resolve_UncShare_FullUncRequestInside()
        {
            LinkedFs fs = new LinkedFs().File(@"\\server\share\Archiv\2025\a.pdf").File(@"\\server\share\Privat\b.pdf");
            var g = new ShareGuard(fs, [Share(@"\\server\share\Archiv")]);

            ResolvedPath r = Assert.IsType<ResolvedPath>(g.Resolve(@"\\SERVER\Share\Archiv\2025\a.pdf", true, McpAccess.Read));
            Assert.Equal(@"\\server\share\Archiv\2025\a.pdf", r.FullPath);
            Assert.Equal("Archiv/2025/a.pdf", r.Display);
            Assert.Equal("Archiv/2025/a.pdf", g.Display(@"\\server\share\Archiv\2025\a.pdf"));
            Assert.Null(g.Resolve(@"\\server\share\Privat\b.pdf", true, McpAccess.Read));   // gleicher Rechner, außerhalb: nicht gefunden

            // eingetragen über ein Laufwerk: die aufgelöste UNC-Wurzel zählt; in Namensraumform eingetragen: genau diese Form
            LinkedFs mapped = new LinkedFs().File(@"\\server\share\Archiv\a.pdf").Link(@"Z:\", @"\\server\share");
            Assert.Equal("Archiv/a.pdf", new ShareGuard(mapped, [Share(@"Z:\Archiv")]).Display(@"\\server\share\Archiv\a.pdf"));
            LinkedFs ns = new LinkedFs().File(@"C:\Daten\Archiv\a.pdf").Link(@"\\?\C:\", @"C:\");
            var nsGuard = new ShareGuard(ns, [Share(@"\\?\C:\Daten\Archiv")]);
            Assert.Equal("Archiv/a.pdf", nsGuard.Display(@"\\?\C:\Daten\Archiv\a.pdf"));
            ns.Calls.Clear();
            Assert.Null(nsGuard.Display(@"\\?\C:\Daten\Privat\x.pdf"));
            Assert.Empty(ns.Calls);
        }

        /// <summary>
        /// Gemischte Trenner in einem vollständigen Pfad innerhalb einer Freigabe: geprüft und geöffnet wird dieselbe Schreibweise – das
        /// Dateisystem sieht nur noch den Trenner der Plattform (sonst prüfte der Text „/“ als Trenner, Windows aber nähme in \\?\-Pfaden „/“
        /// als Teil des Namens).
        /// </summary>
        [Theory]
        [InlineData(@"\\server/share\Archiv/2025\a.pdf")]
        [InlineData(@"//server/share/Archiv/2025/a.pdf")]
        [InlineData(@"/\server\share\Archiv\2025\a.pdf")]
        [InlineData(@"\\SERVER\Share/Archiv/2025/a.pdf")]
        public void Resolve_UncShare_MixedSeparators_CheckedTextIsOpenedText(string request)
        {
            LinkedFs fs = new LinkedFs().File(@"\\server\share\Archiv\2025\a.pdf").File(@"\\server\share\Privat\b.pdf");
            var g = new ShareGuard(fs, [Share(@"\\server\share\Archiv")]);
            fs.Calls.Clear();

            ResolvedPath r = Assert.IsType<ResolvedPath>(g.Resolve(request, true, McpAccess.Read));
            Assert.Equal(@"\\server\share\Archiv\2025\a.pdf", r.FullPath);
            Assert.Equal("Archiv/2025/a.pdf", r.Display);
            Assert.Equal("Archiv/2025/a.pdf", g.Display(request));
            Assert.NotEmpty(fs.Calls);
            Assert.All(fs.Calls, c => Assert.DoesNotContain('/', c));
            Assert.Null(g.Resolve(@"\\server/share\Privat/b.pdf", true, McpAccess.Read));   // gleicher Rechner, außerhalb: nicht gefunden
        }

        [Theory]
        [InlineData(@"C:/Daten/Archiv/2025/Rechnung.pdf")]
        [InlineData(@"C:\Daten/Archiv\2025/Rechnung.pdf")]
        public void Resolve_DrivePath_MixedSeparators_CheckedTextIsOpenedText(string request)
        {
            LinkedFs fs = Archive();
            var g = new ShareGuard(fs, [Share(@"C:\Daten\Archiv")]);
            fs.Calls.Clear();

            ResolvedPath r = Assert.IsType<ResolvedPath>(g.Resolve(request, true, McpAccess.Read));
            Assert.Equal(@"C:\Daten\Archiv\2025\Rechnung.pdf", r.FullPath);
            Assert.Equal("Archiv/2025/Rechnung.pdf", r.Display);
            Assert.All(fs.Calls, c => Assert.DoesNotContain('/', c));
            Assert.Null(g.Resolve(@"C:/Daten/Privat/geheim.txt", true, McpAccess.Read));
            Assert.Null(g.Resolve(@"C:/Daten/Archiv/../Privat/geheim.txt", true, McpAccess.Read));
        }

        /// <summary>In Namensraumform eingetragen: auch mit gemischten Trennern nur innerhalb, und das Dateisystem sieht nur „\“.</summary>
        [Fact]
        public void Resolve_NamespaceShare_MixedSeparators_CheckedTextIsOpenedText()
        {
            LinkedFs ns = new LinkedFs().File(@"C:\Daten\Archiv\a.pdf").File(@"C:\Daten\Privat\x.pdf").Link(@"\\?\C:\", @"C:\");
            var g = new ShareGuard(ns, [Share(@"\\?\C:\Daten\Archiv")]);
            ns.Calls.Clear();
            Assert.Equal("Archiv/a.pdf", g.Display(@"\\?\C:\Daten\Archiv/a.pdf"));
            Assert.Equal("Archiv/a.pdf", g.Display(@"//?/C:/Daten/Archiv/a.pdf"));
            Assert.All(ns.Calls, c => Assert.DoesNotContain('/', c));
            ns.Calls.Clear();
            Assert.Null(g.Display(@"\\?\C:\Daten/Privat\x.pdf"));
            Assert.Empty(ns.Calls);
        }
    }

    /// <summary>
    /// Dateisystem im Speicher mit Verknüpfungen: <see cref="FinalPath"/> folgt ihnen (wie Windows bei Verzweigungen, Links und
    /// Netzlaufwerken) und liefert die gespeicherte Schreibweise; eine Verknüpfung mit fehlendem Ziel ist mit <see cref="Stat"/> sichtbar.
    /// Ungültige Namen wie unter Windows: Gerätenamen und „:“.
    /// </summary>
    sealed class LinkedFs : IFileSystem
    {
        readonly Dictionary<string, (string Path, bool IsDir)> _items = new(StringComparer.OrdinalIgnoreCase);
        readonly List<(string Link, string Target)> _links = [];

        /// <summary>Jeder Aufruf mit Pfad oder Name (Methode: Argument) – für „kein Dateisystemaufruf“.</summary>
        public List<string> Calls { get; } = [];

        public StringComparer NameComparer => StringComparer.OrdinalIgnoreCase;

        public LinkedFs Dir(string path)
        {
            for (string? p = FsPath.Normalize(path); p != null; p = FsPath.Parent(p)) _items.TryAdd(p, (p, true));
            return this;
        }

        public LinkedFs File(string path)
        {
            string p = FsPath.Normalize(path);
            Dir(FsPath.Parent(p)!);
            _items[p] = (p, false);
            return this;
        }

        public LinkedFs Link(string link, string target)
        {
            _links.Add((FsPath.Normalize(link), FsPath.Normalize(target)));
            return this;
        }

        string? Follow(string path)
        {
            string p = FsPath.Normalize(path);
            for (int hop = 0; hop < 10; hop++)
            {
                bool moved = false;
                foreach ((string link, string target) in _links)
                {
                    string? rel = FsPath.RelativeTo(link, p, NameComparer);
                    if (rel == null) continue;
                    p = rel.Length == 0 ? target : FsPath.Combine(target, rel);
                    moved = true;
                    break;
                }
                if (!moved) break;
            }
            return _items.TryGetValue(p, out var item) ? item.Path : null;
        }

        public string? FinalPath(string path) { Calls.Add(@"FinalPath: " + path); return Follow(path); }

        public FileEntry? Stat(string path)
        {
            Calls.Add(@"Stat: " + path);
            string? p = Follow(path);
            if (p != null) return new FileEntry { Name = FsPath.Name(p), Kind = _items[p].IsDir ? EntryKind.Directory : EntryKind.File };
            string n = FsPath.Normalize(path);
            return _links.Exists(l => NameComparer.Equals(l.Link, n)) ? new FileEntry { Name = FsPath.Name(n), Kind = EntryKind.File, IsLink = true } : null;
        }

        public string? ValidateName(string name)
        {
            Calls.Add(@"ValidateName: " + name);
            return name.Length == 0 || name.Contains(':') || name.Split('.')[0].Equals("CON", StringComparison.OrdinalIgnoreCase) ? "ungültig" : null;
        }

        public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct) => throw new NotSupportedException();
        public void CreateDirectory(string path) => throw new NotSupportedException();
        public void CreateFile(string path) => throw new NotSupportedException();
        public void Rename(string from, string to, bool replace, bool durable = false) => throw new NotSupportedException();
        public bool IsSameFile(string a, string b) => throw new NotSupportedException();
        public void DeleteFile(string path) => throw new NotSupportedException();
        public void DeleteEmptyDirectory(string path) => throw new NotSupportedException();
        public Stream OpenRead(string path) => throw new NotSupportedException();
        public Stream Create(string path, bool overwrite) => throw new NotSupportedException();
        public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes) => throw new NotSupportedException();
        public long FreeSpace(string dir) { Calls.Add(@"FreeSpace: " + dir); return -1; }
        public bool IsInUse(string path) { Calls.Add(@"IsInUse: " + path); return false; }
        public bool SameVolume(string a, string b) { Calls.Add(@"SameVolume: " + a); return true; }
        public bool IsNetwork(string path) { Calls.Add(@"IsNetwork: " + path); return false; }
        public IReadOnlyList<DriveEntry> Drives() { Calls.Add(@"Drives"); return []; }
    }
}
