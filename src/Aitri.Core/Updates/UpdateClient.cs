using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Updates
{
    /// <summary>Eine neuere, geprüfte Version: Manifest und Signatur sind gültig, die Version passt zum Release.</summary>
    public sealed record UpdateOffer(Version Version, string Notes, byte[] ManifestBytes, byte[] SignatureBytes, UpdateManifest Manifest, Uri PackageUrl);

    /// <summary>
    /// Fragt die Veröffentlichungen auf GitHub ab und lädt ein Paket. Nur HTTPS, nur dieses Repository, nur das jüngste vollständige Release
    /// (kein Entwurf, keine Vorabversion). Übermittelt wird nur die übliche Anfrage mit der Kennung „ai.TRI/&lt;Version&gt;“ (GitHub verlangt
    /// eine Kennung), nichts über den Nutzer. Vertraut wird nichts davon ohne die Signatur des Manifests (<see cref="UpdateSignature"/>).
    /// </summary>
    public sealed class UpdateClient
    {
        public const string Owner = @"KBR-Wothan", Repo = @"ai.TRI-DM";
        public static readonly Uri LatestApi = new(@"https://api.github.com/repos/" + Owner + @"/" + Repo + @"/releases/latest");
        public const string DownloadPrefix = @"https://github.com/" + Owner + @"/" + Repo + @"/releases/download/";

        const int MaxApiBytes = 1024 * 1024;
        static readonly TimeSpan SmallTimeout = TimeSpan.FromSeconds(30);

        readonly HttpClient _http;
        readonly IReadOnlyList<byte[]> _keys;

        /// <param name="http">Ohne eigene Zeitgrenze (<see cref="Timeout.InfiniteTimeSpan"/>); die Abfragen setzen ihre eigene.</param>
        /// <param name="keys">Die vertrauten Schlüssel, im Programm <see cref="UpdateSignature.ReleaseKeys"/>.</param>
        public UpdateClient(HttpClient http, IReadOnlyList<byte[]> keys)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _keys = keys ?? throw new ArgumentNullException(nameof(keys));
        }

        /// <summary>Ein HttpClient für Updates: Weiterleitungen nur innerhalb von HTTPS, keine eigene Zeitgrenze.</summary>
        public static HttpClient CreateHttp(string appVersion)
        {
            var h = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5 }) { Timeout = Timeout.InfiniteTimeSpan };
            h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(@"ai.TRI", appVersion));
            return h;
        }

        /// <summary>
        /// Gibt es eine neuere Version als <paramref name="current"/>? null = nein. Eine neuere Version ohne gültige Signatur, mit falscher Version
        /// im Manifest oder ohne passendes Paket ist ein Fehler (<see cref="UpdateException"/>), keine „aktuelle“ Antwort.
        /// </summary>
        public async Task<UpdateOffer?> CheckAsync(Version current, CancellationToken ct)
        {
            if (_keys.Count == 0) throw new UpdateException(L.T("Diese Fassung kann sich nicht selbst aktualisieren (kein Prüfschlüssel eingebaut)."));
            current = UpdateVersion.Normalize(current);
            byte[] json = await GetSmallAsync(LatestApi, MaxApiBytes, @"application/vnd.github+json", ct).ConfigureAwait(false);
            Release rel = ParseRelease(json);
            if (rel.Version <= current) return null;
            string manifestName = UpdateManifest.ManifestName(rel.Version), sigName = UpdateManifest.SignatureName(rel.Version),
                packageName = UpdateManifest.PackageName(rel.Version);
            if (!rel.Assets.TryGetValue(manifestName, out Asset? ma) || !rel.Assets.TryGetValue(sigName, out Asset? sa)
                || !rel.Assets.TryGetValue(packageName, out Asset? pa))
                throw new UpdateException(L.F("Version {0} ist erschienen, aber ohne signiertes Manifest. Sie lässt sich nur von Hand installieren.",
                    UpdateVersion.Format(rel.Version)));
            byte[] manifest = await GetSmallAsync(ma.Url, UpdateManifest.MaxBytes, null, ct).ConfigureAwait(false);
            byte[] sig = await GetSmallAsync(sa.Url, UpdateSignature.MaxBytes, null, ct).ConfigureAwait(false);
            if (!UpdateSignature.Verify(manifest, sig, _keys))
                throw new UpdateException(L.F("Die Signatur von Version {0} ist ungültig. Das Update wird nicht angeboten.", UpdateVersion.Format(rel.Version)));
            UpdateManifest m = UpdateManifest.Parse(manifest);
            if (m.Version != rel.Version || pa.Size != m.Size)
                throw new UpdateException(L.T("Release und signiertes Manifest passen nicht zusammen. Das Update wird nicht angeboten."));
            return new UpdateOffer(m.Version, rel.Notes, manifest, sig, m, pa.Url);
        }

        /// <summary>
        /// Lädt das Paket nach <paramref name="dir"/> (Name aus dem Manifest; Manifest und Signatur daneben) und prüft Größe und SHA-256. Gibt den
        /// Pfad des Pakets zurück. Nie mehr als die Größe aus dem Manifest; ein Abbruch oder Fehler lässt keine halbe Datei zurück.
        /// </summary>
        public async Task<string> DownloadAsync(UpdateOffer offer, string dir, IProgress<double>? progress, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(offer);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, offer.Manifest.File);
            string tmp = path + @".part";
            try
            {
                using (HttpResponseMessage resp = await SendAsync(offer.PackageUrl, null, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (resp.Content.Headers.ContentLength is long len && len != offer.Manifest.Size)
                        throw new UpdateException(L.T("Das heruntergeladene Paket hat nicht die erwartete Größe."));
                    await using Stream src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    await using var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None);
                    byte[] buf = new byte[81920];
                    long total = 0;
                    int n;
                    while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                    {
                        total += n;
                        if (total > offer.Manifest.Size) throw new UpdateException(L.T("Das heruntergeladene Paket hat nicht die erwartete Größe."));
                        await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                        progress?.Report((double)total / offer.Manifest.Size);
                    }
                }
                File.Move(tmp, path, overwrite: true);
                using (FileStream fs = UpdatePackage.OpenLocked(path)) UpdatePackage.VerifyHash(fs, offer.Manifest);
                await File.WriteAllBytesAsync(Path.Combine(dir, UpdateManifest.ManifestName(offer.Version)), offer.ManifestBytes, ct).ConfigureAwait(false);
                await File.WriteAllBytesAsync(Path.Combine(dir, UpdateManifest.SignatureName(offer.Version)), offer.SignatureBytes, ct).ConfigureAwait(false);
                return path;
            }
            catch
            {
                TryDelete(tmp);
                TryDelete(path);
                throw;
            }
        }

        static void TryDelete(string p)
        {
            try { File.Delete(p); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        async Task<byte[]> GetSmallAsync(Uri url, int max, string? accept, CancellationToken ct)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(SmallTimeout);
            try
            {
                using HttpResponseMessage resp = await SendAsync(url, accept, HttpCompletionOption.ResponseHeadersRead, cts.Token).ConfigureAwait(false);
                if (resp.Content.Headers.ContentLength > max) throw TooBig();
                await using Stream s = await resp.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
                var ms = new MemoryStream();
                byte[] buf = new byte[16384];
                int n;
                while ((n = await s.ReadAsync(buf, cts.Token).ConfigureAwait(false)) > 0)
                {
                    if (ms.Length + n > max) throw TooBig();
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new UpdateException(L.T("GitHub antwortet nicht rechtzeitig."));
            }

            static UpdateException TooBig() => new(L.T("Die Antwort von GitHub ist unerwartet groß."));
        }

        async Task<HttpResponseMessage> SendAsync(Uri url, string? accept, HttpCompletionOption opt, CancellationToken ct)
        {
            if (url.Scheme != Uri.UriSchemeHttps) throw new UpdateException(L.T("Updates werden nur über HTTPS geladen."));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (accept != null) req.Headers.Accept.ParseAdd(accept);
            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(req, opt, ct).ConfigureAwait(false);
            }
            catch (HttpRequestException e)
            {
                throw new UpdateException(L.F("GitHub ist nicht erreichbar: {0}", e.Message), e);
            }
            Uri final = resp.RequestMessage?.RequestUri ?? url;
            if (final.Scheme != Uri.UriSchemeHttps || !TrustedHost(final.Host))
            {
                resp.Dispose();
                throw new UpdateException(L.T("Der Download wurde an eine unerwartete Adresse umgeleitet."));
            }
            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                resp.Dispose();
                throw new UpdateException(L.F("GitHub antwortet mit Fehler {0}.", code));
            }
            return resp;
        }

        /// <summary>GitHub selbst und sein Downloadhost (Pakete werden dorthin weitergeleitet).</summary>
        internal static bool TrustedHost(string host) =>
            host.Equals(@"github.com", StringComparison.OrdinalIgnoreCase) || host.Equals(@"api.github.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(@".githubusercontent.com", StringComparison.OrdinalIgnoreCase);

        internal sealed record Asset(Uri Url, long Size);

        internal sealed record Release(Version Version, string Notes, Dictionary<string, Asset> Assets);

        /// <summary>Antwort von „releases/latest“; nur Assets mit einer Adresse unter <see cref="DownloadPrefix"/> + Tag zählen.</summary>
        internal static Release ParseRelease(byte[] json)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
                JsonElement r = doc.RootElement;
                string? tag = r.TryGetProperty(@"tag_name", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                if (!UpdateVersion.TryParse(tag, out Version? v)) throw new UpdateException(L.T("Das jüngste Release hat keine gültige Versionsnummer."));
                if (Flag(r, @"draft") || Flag(r, @"prerelease")) throw new UpdateException(L.T("Das jüngste Release ist keine fertige Version."));
                string notes = r.TryGetProperty(@"body", out JsonElement b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : "";
                if (notes.Length > 20000) notes = notes[..20000];
                var assets = new Dictionary<string, Asset>(StringComparer.Ordinal);
                string prefix = DownloadPrefix + Uri.EscapeDataString(tag!) + @"/";
                if (r.TryGetProperty(@"assets", out JsonElement a) && a.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement e in a.EnumerateArray())
                    {
                        if (e.ValueKind != JsonValueKind.Object) continue;
                        string? name = e.TryGetProperty(@"name", out JsonElement n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;
                        string? url = e.TryGetProperty(@"browser_download_url", out JsonElement u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                        long size = e.TryGetProperty(@"size", out JsonElement s) && s.TryGetInt64(out long z) ? z : -1;
                        if (name == null || url == null || !url.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)) continue;
                        assets[name] = new Asset(uri, size);
                    }
                }
                return new Release(v!, notes, assets);
            }
            catch (JsonException e)
            {
                throw new UpdateException(L.T("Die Antwort von GitHub ist unlesbar."), e);
            }

            static bool Flag(JsonElement r, string name) => r.TryGetProperty(name, out JsonElement f) && f.ValueKind == JsonValueKind.True;
        }
    }
}
