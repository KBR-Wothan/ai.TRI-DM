using System;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Aitri.Updates
{
    /// <summary>
    /// Das Manifest eines Release (<c>ai.TRI-&lt;Version&gt;-win-x64.manifest.json</c>, erzeugt und signiert von <c>tools\release.ps1</c>): welches
    /// Paket zu welcher Version gehört, wie groß es ist und welche SHA-256 es hat. Die Signatur (<see cref="UpdateSignature"/>) gilt den Bytes der
    /// Datei, wie sie geladen wurden – gelesen wird erst danach. Beispiel:
    /// <code>{"product":"ai.TRI","rid":"win-x64","version":"0.7.0","file":"ai.TRI-0.7.0-win-x64.zip","size":12345,"sha256":"…64 Hex…"}</code>
    /// </summary>
    public sealed class UpdateManifest
    {
        public const string Product = @"ai.TRI";
        public const string Rid = @"win-x64";

        /// <summary>Höchstgröße der Manifestdatei in Bytes.</summary>
        public const int MaxBytes = 16 * 1024;

        /// <summary>Höchstgröße eines Pakets (Schutz vor einem Manifest, das beliebig viel herunterladen ließe).</summary>
        public const long MaxPackageSize = 1024L * 1024 * 1024;

        public Version Version { get; }
        public string File { get; }
        public long Size { get; }
        /// <summary>SHA-256 des Pakets, 64 Zeichen Hex, klein geschrieben.</summary>
        public string Sha256 { get; }

        UpdateManifest(Version version, string file, long size, string sha256)
        {
            Version = version;
            File = file;
            Size = size;
            Sha256 = sha256;
        }

        /// <summary>Name der Manifestdatei zu einer Version.</summary>
        public static string ManifestName(Version v) => @"ai.TRI-" + UpdateVersion.Format(v) + @"-" + Rid + @".manifest.json";

        /// <summary>Name der Signaturdatei zu einer Version.</summary>
        public static string SignatureName(Version v) => ManifestName(v) + @".sig";

        /// <summary>Name des Pakets zu einer Version.</summary>
        public static string PackageName(Version v) => @"ai.TRI-" + UpdateVersion.Format(v) + @"-" + Rid + @".zip";

        /// <summary>
        /// Liest ein (schon geprüftes) Manifest streng: Produkt und Plattform müssen stimmen, die Version hat drei Teile, der Dateiname ist genau
        /// <see cref="PackageName"/> der Version, Größe 1 … <see cref="MaxPackageSize"/>, SHA-256 als 64 Hex-Zeichen. Sonst <see cref="UpdateException"/>.
        /// </summary>
        public static UpdateManifest Parse(byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(bytes);
            if (bytes.Length == 0 || bytes.Length > MaxBytes) throw new UpdateException(L.T("Das Manifest des Updates hat eine ungültige Größe."));
            try
            {
                string text = new UTF8Encoding(false, true).GetString(bytes);
                using JsonDocument doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 4 });
                JsonElement r = doc.RootElement;
                if (r.ValueKind != JsonValueKind.Object) throw Bad();
                if (Str(r, @"product") != Product || Str(r, @"rid") != Rid) throw Bad();
                if (!UpdateVersion.TryParse(Str(r, @"version"), out Version? v)) throw Bad();
                string file = Str(r, @"file") ?? throw Bad();
                if (!string.Equals(file, PackageName(v!), StringComparison.Ordinal)) throw Bad();
                if (!r.TryGetProperty(@"size", out JsonElement s) || s.ValueKind != JsonValueKind.Number || !s.TryGetInt64(out long size)
                    || size <= 0 || size > MaxPackageSize) throw Bad();
                string sha = Str(r, @"sha256") ?? throw Bad();
                if (sha.Length != 64 || !IsHex(sha)) throw Bad();
                return new UpdateManifest(v!, file, size, sha.ToLowerInvariant());
            }
            catch (Exception e) when (e is JsonException or DecoderFallbackException or ArgumentException)
            {
                throw Bad();
            }

            static UpdateException Bad() => new(L.T("Das Manifest des Updates ist ungültig."));
        }

        static string? Str(JsonElement r, string name) =>
            r.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

        static bool IsHex(string s)
        {
            foreach (char c in s)
                if (!char.IsAsciiHexDigit(c)) return false;
            return true;
        }
    }

    /// <summary>Versionen als Major.Minor.Build (wie <c>AppInfo.Version</c> und die Release-Tags „v0.7.0“).</summary>
    public static class UpdateVersion
    {
        /// <summary>„0.7.0“ oder „v0.7.0“ → Version; genau drei Teile aus Ziffern, je höchstens 5 Ziffern.</summary>
        public static bool TryParse(string? text, out Version? version)
        {
            version = null;
            if (string.IsNullOrEmpty(text)) return false;
            if (text[0] == 'v') text = text[1..];
            string[] parts = text.Split('.');
            if (parts.Length != 3) return false;
            int[] n = new int[3];
            for (int i = 0; i < 3; i++)
            {
                string p = parts[i];
                if (p.Length == 0 || p.Length > 5) return false;
                foreach (char c in p)
                    if (!char.IsAsciiDigit(c)) return false;
                n[i] = int.Parse(p, NumberStyles.None, CultureInfo.InvariantCulture);
            }
            version = new Version(n[0], n[1], n[2]);
            return true;
        }

        public static string Format(Version v) =>
            v.Major.ToString(CultureInfo.InvariantCulture) + @"." + v.Minor.ToString(CultureInfo.InvariantCulture) + @"."
            + Math.Max(0, v.Build).ToString(CultureInfo.InvariantCulture);

        /// <summary>Nur die drei Teile zählen (eine Assembly-Version hat vier).</summary>
        public static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
    }

    /// <summary>Ein Update ist nicht möglich oder nicht vertrauenswürdig; die Meldung ist für den Nutzer bestimmt.</summary>
    public sealed class UpdateException(string message, Exception? inner = null) : Exception(message, inner);
}
