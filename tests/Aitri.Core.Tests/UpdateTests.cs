using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Testing;
using Aitri.Updates;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Updates aus dem Programm: Signatur des Manifests (ECDSA P-256), strenges Manifest, Paketprüfung (Prüfsumme, Einträge, Pflichtdateien),
    /// Austausch im Programmordner mit Rücksprung, Abfrage bei GitHub (nur signierte, neuere Versionen, nur vertraute Hosts).
    /// </summary>
    public class UpdateTests : IDisposable
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        readonly TempTree _t = new("aitri-update-");
        readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public void Dispose()
        {
            _key.Dispose();
            _t.Dispose();
        }

        IReadOnlyList<byte[]> Keys => UpdateSignature.ParseKeys(UpdateSignature.PublicKeyText(_key));

        byte[] Sign(byte[] data) =>
            Encoding.ASCII.GetBytes(Convert.ToBase64String(_key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) + "\n");

        static byte[] ManifestFor(string version, byte[] zip) => Encoding.UTF8.GetBytes(
            "{\"product\":\"ai.TRI\",\"rid\":\"win-x64\",\"version\":\"" + version + "\",\"file\":\"ai.TRI-" + version + "-win-x64.zip\",\"size\":"
            + zip.Length + ",\"sha256\":\"" + Convert.ToHexStringLower(SHA256.HashData(zip)) + "\"}");

        static byte[] Zip(params (string Name, string Text)[] entries)
        {
            var ms = new MemoryStream();
            using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
                foreach ((string name, string text) in entries)
                {
                    using Stream s = z.CreateEntry(name).Open();
                    byte[] b = Encoding.UTF8.GetBytes(text);
                    s.Write(b, 0, b.Length);
                }
            return ms.ToArray();
        }

        static byte[] GoodZip(string marker = "neu") => Zip(("ai.TRI/ai.TRI.exe", marker), ("ai.TRI/ai.TRI.dll", marker), ("ai.TRI/aitri-updater.exe", marker),
            ("ai.TRI/tools/rclone.exe", marker), ("ai.TRI/README.md", marker));

        // ---------- Signatur ----------

        [Fact]
        public void Signature_ValidOnlyForExactBytesAndTrustedKey()
        {
            byte[] m = ManifestFor("0.7.0", GoodZip());
            byte[] sig = Sign(m);
            Assert.True(UpdateSignature.Verify(m, sig, Keys));

            byte[] changed = (byte[])m.Clone();
            changed[10] ^= 1;
            Assert.False(UpdateSignature.Verify(changed, sig, Keys));              // ein Bit anders
            using ECDsa other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.False(UpdateSignature.Verify(m, sig, UpdateSignature.ParseKeys(UpdateSignature.PublicKeyText(other))));   // fremder Schlüssel
            Assert.False(UpdateSignature.Verify(m, sig, []));                      // kein Schlüssel
            Assert.False(UpdateSignature.Verify(m, "kein base64!"u8.ToArray(), Keys));
            Assert.False(UpdateSignature.Verify(m, Encoding.ASCII.GetBytes(Convert.ToBase64String(new byte[64])), Keys));
            Assert.False(UpdateSignature.Verify(m, new byte[UpdateSignature.MaxBytes + 1], Keys));
            // zweiter Schlüssel in der Liste (Schlüsselwechsel): einer genügt
            Assert.True(UpdateSignature.Verify(m, sig, UpdateSignature.ParseKeys(UpdateSignature.PublicKeyText(other) + "\n" + UpdateSignature.PublicKeyText(_key))));
        }

        [Fact]
        public void Keys_CommentsAndInvalidLinesIgnored()
        {
            string pub = UpdateSignature.PublicKeyText(_key);
            IReadOnlyList<byte[]> k = UpdateSignature.ParseKeys("# Kommentar\n\n" + pub + "  # ai.TRI Release 1\r\nunsinn\nAAAA\n");
            Assert.Single(k);
            Assert.Equal(64, k[0].Length);
            // ein Punkt, der nicht auf der Kurve liegt, gilt nie
            Assert.False(UpdateSignature.Verify("x"u8.ToArray(), Sign("x"u8.ToArray()), [new byte[64]]));
        }

        /// <summary>Ein Schlüssel, der sich nicht einlesen lässt (Punkt nicht auf der Kurve, beliebige Bytes), bestätigt nichts und wirft nie;
        /// ein gültiger Schlüssel daneben gilt weiter.</summary>
        [Fact]
        public void Verify_BrokenKeys_FailClosed_NoException()
        {
            byte[] m = "Manifest"u8.ToArray();
            byte[] sig = Sign(m);
            byte[] ff = Enumerable.Repeat((byte)0xFF, 64).ToArray();
            byte[] counting = Enumerable.Range(1, 64).Select(i => (byte)i).ToArray();
            Assert.False(UpdateSignature.Verify(m, sig, [new byte[64], ff, counting]));
            Assert.False(UpdateSignature.Verify(m, sig, [new byte[63], new byte[65], []]));
            Assert.True(UpdateSignature.Verify(m, sig, [new byte[64], ff, counting, Keys[0]]));
            Assert.Empty(UpdateSignature.ParseKeys("\u0000ÿ====\n" + Convert.ToBase64String(new byte[63]) + "\n#\n"));
        }

        /// <summary>Die eingebaute Schlüsseldatei lässt sich lesen (leer, solange der Herausgeber keinen Schlüssel eingetragen hat).</summary>
        [Fact]
        public void Keys_EmbeddedResourceReadable()
        {
            Assert.All(UpdateSignature.ReleaseKeys, k => Assert.Equal(64, k.Length));
        }

        // ---------- Manifest und Versionen ----------

        [Fact]
        public void Manifest_Strict()
        {
            byte[] zip = GoodZip();
            UpdateManifest m = UpdateManifest.Parse(ManifestFor("0.7.0", zip));
            Assert.Equal(new Version(0, 7, 0), m.Version);
            Assert.Equal("ai.TRI-0.7.0-win-x64.zip", m.File);
            Assert.Equal(zip.Length, m.Size);

            string ok = Encoding.UTF8.GetString(ManifestFor("0.7.0", zip));
            foreach (string bad in new[]
            {
                ok.Replace("\"ai.TRI\"", "\"anderes\""),
                ok.Replace("win-x64\",", "linux-x64\","),
                ok.Replace("\"0.7.0\"", "\"0.7\""),
                ok.Replace("ai.TRI-0.7.0-win-x64.zip", "ai.TRI-0.6.0-win-x64.zip"),
                ok.Replace("ai.TRI-0.7.0-win-x64.zip", "../ai.TRI-0.7.0-win-x64.zip"),
                ok.Replace("\"size\":" + zip.Length, "\"size\":0"),
                ok.Replace("\"size\":" + zip.Length, "\"size\":\"12\""),
                ok.Replace("\"sha256\":\"", "\"sha256\":\"zz"),
                "[]", "", "{",
            })
                Assert.Throws<UpdateException>(() => UpdateManifest.Parse(Encoding.UTF8.GetBytes(bad)));
        }

        [Theory]
        [InlineData("0.7.0", true)]
        [InlineData("v1.12.3", true)]
        [InlineData("1.2", false)]
        [InlineData("1.2.3.4", false)]
        [InlineData("1.2.x", false)]
        [InlineData("-1.2.3", false)]
        [InlineData("1.2.123456", false)]
        [InlineData("", false)]
        public void Version_Parse(string text, bool valid) => Assert.Equal(valid, UpdateVersion.TryParse(text, out _));

        // ---------- Paket ----------

        [Fact]
        public void Package_VerifyAndExtract()
        {
            byte[] zip = GoodZip();
            UpdateManifest m = UpdateManifest.Parse(ManifestFor("0.7.0", zip));
            string target = Path.Combine(_t.Root, "neu");
            UpdatePackage.VerifyAndExtract(new MemoryStream(zip), m, target);
            Assert.Equal("neu", File.ReadAllText(Path.Combine(target, "ai.TRI.exe")));
            Assert.True(File.Exists(Path.Combine(target, "tools", "rclone.exe")));
            Assert.False(Directory.Exists(Path.Combine(target, "ai.TRI")));
        }

        [Fact]
        public void Package_WrongHashOrSize_Rejected()
        {
            byte[] zip = GoodZip();
            UpdateManifest m = UpdateManifest.Parse(ManifestFor("0.7.0", GoodZip("anders")));
            Assert.Throws<UpdateException>(() => UpdatePackage.VerifyAndExtract(new MemoryStream(zip), m, Path.Combine(_t.Root, "a")));
            Assert.False(Directory.Exists(Path.Combine(_t.Root, "a")));            // nichts entpackt
        }

        public static TheoryData<string> BadEntries => new()
        {
            "ai.TRI/../boese.exe", "ai.TRI/x/../../boese.exe", "anderer/ai.TRI.exe", "/ai.TRI/x", "ai.TRI\\x", "C:/x", "ai.TRI/x:stream",
            "ai.TRI/ordner./x", "ai.TRI/ai.TRI.exe",   // doppelt
        };

        [Theory]
        [MemberData(nameof(BadEntries))]
        public void Package_BadEntries_Rejected(string name)
        {
            byte[] zip = Zip(("ai.TRI/ai.TRI.exe", "x"), ("ai.TRI/ai.TRI.dll", "x"), ("ai.TRI/aitri-updater.exe", "x"), (name, "x"));
            UpdateManifest m = UpdateManifest.Parse(ManifestFor("0.7.0", zip));
            string target = Path.Combine(_t.Root, "b");
            Assert.Throws<UpdateException>(() => UpdatePackage.VerifyAndExtract(new MemoryStream(zip), m, target));
            Assert.False(File.Exists(Path.Combine(_t.Root, "boese.exe")));
        }

        [Fact]
        public void Package_MissingUpdater_Rejected()
        {
            byte[] zip = Zip(("ai.TRI/ai.TRI.exe", "x"), ("ai.TRI/ai.TRI.dll", "x"));
            UpdateManifest m = UpdateManifest.Parse(ManifestFor("0.7.0", zip));
            var e = Assert.Throws<UpdateException>(() => UpdatePackage.VerifyAndExtract(new MemoryStream(zip), m, Path.Combine(_t.Root, "c")));
            Assert.Contains(UpdateNames.UpdaterExe, e.Message);
        }

        // ---------- Austausch ----------

        string ProgramDir()
        {
            string p = _t.Dir("Programm");
            File.WriteAllText(Path.Combine(p, "ai.TRI.exe"), "alt");
            File.WriteAllText(Path.Combine(p, "alt-nur.dll"), "alt");
            Directory.CreateDirectory(Path.Combine(p, "tools"));
            File.WriteAllText(Path.Combine(p, "tools", "rclone.exe"), "alt");
            Directory.CreateDirectory(Path.Combine(p, "Einstellungen"));
            File.WriteAllText(Path.Combine(p, "Einstellungen", "settings.json"), "{}");
            File.WriteAllText(Path.Combine(p, "portable.txt"), "");
            return p;
        }

        [Fact]
        public void Swap_ApplyKeepsSettings_RollbackRestores()
        {
            string p = ProgramDir();
            var swap = new UpdateSwap(p);
            byte[] zip = GoodZip();
            UpdatePackage.VerifyAndExtract(new MemoryStream(zip), UpdateManifest.Parse(ManifestFor("0.7.0", zip)), swap.PrepareNew());

            List<string> added = swap.Apply();

            Assert.Equal("neu", File.ReadAllText(Path.Combine(p, "ai.TRI.exe")));
            Assert.Equal("neu", File.ReadAllText(Path.Combine(p, "tools", "rclone.exe")));
            Assert.False(File.Exists(Path.Combine(p, "alt-nur.dll")));             // alter Rest wandert mit in den vorigen Stand
            Assert.Equal("{}", File.ReadAllText(Path.Combine(p, "Einstellungen", "settings.json")));
            Assert.True(File.Exists(Path.Combine(p, "portable.txt")));
            Assert.Equal("alt", File.ReadAllText(Path.Combine(swap.OldDir, "ai.TRI.exe")));
            Assert.False(Directory.Exists(swap.NewDir));
            Assert.Contains("ai.TRI.exe", added);

            swap.Rollback(added);

            Assert.Equal("alt", File.ReadAllText(Path.Combine(p, "ai.TRI.exe")));
            Assert.Equal("alt", File.ReadAllText(Path.Combine(p, "tools", "rclone.exe")));
            Assert.True(File.Exists(Path.Combine(p, "alt-nur.dll")));
            Assert.False(File.Exists(Path.Combine(p, "README.md")));
            Assert.Equal("{}", File.ReadAllText(Path.Combine(p, "Einstellungen", "settings.json")));

            Assert.True(swap.Cleanup());
            Assert.Empty(Directory.GetDirectories(p, ".update-*"));
            Assert.True(Directory.Exists(Path.Combine(p, "Einstellungen")));
        }

        [Fact]
        public void Swap_WithoutNew_Throws_NothingMoved()
        {
            string p = ProgramDir();
            Assert.Throws<UpdateException>(() => new UpdateSwap(p).Apply());
            Assert.Equal("alt", File.ReadAllText(Path.Combine(p, "ai.TRI.exe")));
        }

        // ---------- Ablauf im Hilfsprozess ----------

        (string Program, string Zip, string Manifest, string Sig) Prepared(string version = "0.7.0", bool signed = true)
        {
            string p = ProgramDir();
            string work = _t.Dir("Update");
            byte[] zip = GoodZip();
            string zipPath = Path.Combine(work, "ai.TRI-" + version + "-win-x64.zip");
            File.WriteAllBytes(zipPath, zip);
            byte[] m = ManifestFor(version, zip);
            string mp = Path.Combine(work, "m.json"), sp = Path.Combine(work, "m.json.sig");
            File.WriteAllBytes(mp, m);
            File.WriteAllBytes(sp, signed ? Sign(m) : Sign("x"u8.ToArray()));
            return (p, zipPath, mp, sp);
        }

        [Fact]
        public void Installer_Success()
        {
            (string p, string zip, string m, string sig) = Prepared();
            bool started = false;
            var inst = new UpdateInstaller(Keys, () => started = File.ReadAllText(Path.Combine(p, "ai.TRI.exe")) == "neu", _ => { });
            Assert.Equal(InstallOutcome.Done, inst.Run(p, zip, m, sig));
            Assert.True(started);
            Assert.Equal("neu", File.ReadAllText(Path.Combine(p, "ai.TRI.exe")));
            Assert.Equal("{}", File.ReadAllText(Path.Combine(p, "Einstellungen", "settings.json")));
        }

        [Fact]
        public void Installer_NewDoesNotStart_RollsBack()
        {
            (string p, string zip, string m, string sig) = Prepared();
            var inst = new UpdateInstaller(Keys, () => false, _ => { });
            Assert.Equal(InstallOutcome.RolledBack, inst.Run(p, zip, m, sig));
            Assert.Equal("alt", File.ReadAllText(Path.Combine(p, "ai.TRI.exe")));
            Assert.True(File.Exists(Path.Combine(p, "alt-nur.dll")));
            Assert.NotNull(inst.Message);
        }

        [Fact]
        public void Installer_BadSignature_NothingTouched()
        {
            (string p, string zip, string m, string sig) = Prepared(signed: false);
            bool started = false;
            var inst = new UpdateInstaller(Keys, () => started = true, _ => { });
            Assert.Equal(InstallOutcome.NotInstalled, inst.Run(p, zip, m, sig));
            Assert.False(started);
            Assert.Equal("alt", File.ReadAllText(Path.Combine(p, "ai.TRI.exe")));
            Assert.Empty(Directory.GetDirectories(p, ".update-*"));
        }

        [Fact]
        public void Installer_TamperedPackage_NothingTouched()
        {
            (string p, string zip, string m, string sig) = Prepared();
            byte[] b = File.ReadAllBytes(zip);
            b[^1] ^= 1;
            File.WriteAllBytes(zip, b);
            var inst = new UpdateInstaller(Keys, () => true, _ => { });
            Assert.Equal(InstallOutcome.NotInstalled, inst.Run(p, zip, m, sig));
            Assert.Equal("alt", File.ReadAllText(Path.Combine(p, "ai.TRI.exe")));
        }

        [Fact]
        public void Installer_PackageNameMustMatchManifest()
        {
            (string p, string zip, string m, string sig) = Prepared();
            string other = Path.Combine(Path.GetDirectoryName(zip)!, "anders.zip");
            File.Move(zip, other);
            Assert.Equal(InstallOutcome.NotInstalled, new UpdateInstaller(Keys, () => true, _ => { }).Run(p, other, m, sig));
        }

        // ---------- Abfrage bei GitHub ----------

        sealed class FakeHandler : HttpMessageHandler
        {
            public readonly Dictionary<string, byte[]> Files = new();
            public Uri? RedirectTo;
            public int Calls;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls++;
                string url = request.RequestUri!.ToString();
                var resp = Files.TryGetValue(url, out byte[]? b)
                    ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(b) }
                    : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) };
                if (RedirectTo != null) request.RequestUri = RedirectTo;
                resp.RequestMessage = request;
                return Task.FromResult(resp);
            }
        }

        const string Dl = "https://github.com/KBR-Wothan/ai.TRI-DM/releases/download/";

        (FakeHandler Handler, byte[] Zip) Release(string version, bool signed = true, string? prefix = null, byte[]? manifestOverride = null)
        {
            var h = new FakeHandler();
            byte[] zip = GoodZip();
            byte[] m = manifestOverride ?? ManifestFor(version, zip);
            string tag = "v" + version, pre = prefix ?? Dl + tag + "/";
            string mn = "ai.TRI-" + version + "-win-x64.manifest.json", zn = "ai.TRI-" + version + "-win-x64.zip";
            string json = "{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false,\"body\":\"Neu: Updates\",\"assets\":["
                + "{\"name\":\"" + zn + "\",\"size\":" + zip.Length + ",\"browser_download_url\":\"" + pre + zn + "\"},"
                + "{\"name\":\"" + mn + "\",\"size\":1,\"browser_download_url\":\"" + pre + mn + "\"},"
                + "{\"name\":\"" + mn + ".sig\",\"size\":1,\"browser_download_url\":\"" + pre + mn + ".sig\"}]}";
            h.Files[UpdateClient.LatestApi.ToString()] = Encoding.UTF8.GetBytes(json);
            h.Files[pre + mn] = m;
            h.Files[pre + mn + ".sig"] = signed ? Sign(m) : Sign("anderes"u8.ToArray());
            h.Files[pre + zn] = zip;
            return (h, zip);
        }

        [Fact]
        public async Task Client_OffersSignedNewerVersion_AndDownloads()
        {
            (FakeHandler h, byte[] zip) = Release("0.7.0");
            var client = new UpdateClient(new HttpClient(h), Keys);
            UpdateOffer? offer = await client.CheckAsync(new Version(0, 6, 1, 0), Ct);
            Assert.NotNull(offer);
            Assert.Equal(new Version(0, 7, 0), offer.Version);
            Assert.Equal("Neu: Updates", offer.Notes);

            string dir = Path.Combine(_t.Root, "dl");
            string path = await client.DownloadAsync(offer, dir, null, Ct);
            Assert.Equal(zip, File.ReadAllBytes(path));
            Assert.True(File.Exists(Path.Combine(dir, "ai.TRI-0.7.0-win-x64.manifest.json")));
            Assert.True(File.Exists(Path.Combine(dir, "ai.TRI-0.7.0-win-x64.manifest.json.sig")));
        }

        [Fact]
        public async Task Client_SameOrOlder_NoOffer()
        {
            (FakeHandler h, _) = Release("0.7.0");
            var client = new UpdateClient(new HttpClient(h), Keys);
            Assert.Null(await client.CheckAsync(new Version(0, 7, 0), Ct));
            Assert.Null(await client.CheckAsync(new Version(0, 8, 0), Ct));
            Assert.Equal(2, h.Calls);   // nur die Abfrage, keine Downloads
        }

        [Fact]
        public async Task Client_BadSignature_Throws()
        {
            (FakeHandler h, _) = Release("0.7.0", signed: false);
            await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(new HttpClient(h), Keys).CheckAsync(new Version(0, 6, 1), Ct));
        }

        [Fact]
        public async Task Client_ManifestOfOtherVersion_Throws()
        {
            // gültig signiert, aber für 0.6.5 – unter dem Tag v0.7.0 (Rückfall auf eine alte, signierte Fassung)
            (FakeHandler h, _) = Release("0.7.0", manifestOverride: ManifestFor("0.6.5", GoodZip()));
            await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(new HttpClient(h), Keys).CheckAsync(new Version(0, 6, 1), Ct));
        }

        [Fact]
        public async Task Client_AssetsOutsideRepository_Ignored()
        {
            (FakeHandler h, _) = Release("0.7.0", prefix: "https://example.com/v0.7.0/");
            await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(new HttpClient(h), Keys).CheckAsync(new Version(0, 6, 1), Ct));
        }

        [Fact]
        public async Task Client_RedirectToForeignHost_Throws()
        {
            (FakeHandler h, _) = Release("0.7.0");
            h.RedirectTo = new Uri("https://evil.example/x");
            await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(new HttpClient(h), Keys).CheckAsync(new Version(0, 6, 1), Ct));
        }

        [Fact]
        public async Task Client_WithoutKeys_Throws()
        {
            (FakeHandler h, _) = Release("0.7.0");
            await Assert.ThrowsAsync<UpdateException>(() => new UpdateClient(new HttpClient(h), []).CheckAsync(new Version(0, 6, 1), Ct));
            Assert.Equal(0, h.Calls);
        }

        [Fact]
        public async Task Client_DownloadWithWrongBytes_LeavesNothing()
        {
            (FakeHandler h, _) = Release("0.7.0");
            var client = new UpdateClient(new HttpClient(h), Keys);
            UpdateOffer offer = (await client.CheckAsync(new Version(0, 6, 1), Ct))!;
            byte[] other = GoodZip("anders");
            h.Files[offer.PackageUrl.ToString()] = other;   // gleiche Länge, anderer Inhalt
            string dir = Path.Combine(_t.Root, "dl2");
            await Assert.ThrowsAsync<UpdateException>(() => client.DownloadAsync(offer, dir, null, Ct));
            Assert.Empty(Directory.GetFiles(dir));
        }

        [Theory]
        [InlineData("github.com", true)]
        [InlineData("api.github.com", true)]
        [InlineData("release-assets.githubusercontent.com", true)]
        [InlineData("objects.githubusercontent.com", true)]
        [InlineData("github.com.evil.example", false)]
        [InlineData("evilgithubusercontent.com", false)]
        public void TrustedHosts(string host, bool trusted) => Assert.Equal(trusted, UpdateClient.TrustedHost(host));
    }
}
