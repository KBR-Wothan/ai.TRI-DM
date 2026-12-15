using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aitri
{
    /// <summary>Wie die Konfiguration von Claude Desktop zu ai.TRI steht.</summary>
    public enum ClaudeEntryState
    {
        /// <summary>Keine Konfigurationsdatei.</summary>
        NoConfig,
        /// <summary>Datei da, aber ohne Eintrag „ai.TRI“.</summary>
        Missing,
        /// <summary>Der Eintrag zeigt auf diese ai.TRI.exe mit <c>--mcp</c>.</summary>
        Current,
        /// <summary>Der Eintrag zeigt auf eine andere exe (z. B. verschobener portabler Ordner) oder hat kein <c>--mcp</c>.</summary>
        Stale,
        /// <summary>Kein streng gültiges JSON (Kommentare, nachgestellte Kommas, abgeschnitten …) – ai.TRI schreibt die Datei nicht.</summary>
        Unreadable,
    }

    /// <summary>Wohin eingetragen wird: die Konfigurationsdatei und ob es sie schon gibt (sonst wird sie angelegt).</summary>
    public sealed record ClaudeTarget(string File, bool Exists);

    /// <summary>
    /// Der Eintrag „ai.TRI“ in der Konfiguration von Claude Desktop (Konzept 5.6.1): <c>mcpServers["ai.TRI"] = { command: &lt;exe&gt;, args:
    /// ["--mcp"] }</c>. Geschrieben wird nur eine Datei, die streng gültiges JSON ist (keine Kommentare, keine nachgestellten Kommas, keine
    /// doppelten Schlüssel, Wurzel und <c>mcpServers</c> Objekte) – sonst liefern <see cref="WithEntry"/> und <see cref="WithoutEntry"/> null, und
    /// die Oberfläche zeigt den Text zum Einfügen (<see cref="Snippet"/>). Ein BOM am Anfang, andere Server, unbekannte Felder (auch im eigenen
    /// Eintrag) und Zahlen bleiben, wie sie sind. Vor jedem Schreiben entsteht eine Sicherungskopie <c>&lt;Datei&gt;.ai.TRI-yyyyMMdd-HHmmss.bak</c>;
    /// geschrieben wird atomar. Ohne Oberfläche, Dateizugriffe nur in <see cref="Candidates"/>, <see cref="Target"/>, <see cref="ReadText"/> und
    /// <see cref="Write"/> (nie auf dem UI-Thread aufrufen).
    /// </summary>
    public static class ClaudeDesktopConfig
    {
        public const string EntryName = @"ai.TRI";
        public const string FileName = @"claude_desktop_config.json";
        public const string McpArgument = @"--mcp";

        const string KServers = @"mcpServers", KCommand = @"command", KArgs = @"args";
        const char Bom = '\uFEFF';

        static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

        static readonly JsonSerializerOptions WriteOptions = new()
        {
            WriteIndented = true,
            // Umlaute in fremden Feldern bleiben lesbar (nicht ä); " und \ werden wie immer maskiert
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>
        /// Wo Claude Desktop seine Konfiguration hat: <c>&lt;APPDATA&gt;\Claude\claude_desktop_config.json</c> (immer, auch wenn es sie noch nicht
        /// gibt), dazu je Store-Fassung <c>&lt;LOCALAPPDATA&gt;\Packages\*Claude*\LocalCache\Roaming\Claude\…</c> (nur Pakete, die diesen Ordner
        /// haben). Die Ordner kommen als Parameter – Tests geben Temp-Ordner, nie die echten.
        /// </summary>
        public static IReadOnlyList<string> Candidates(string appDataDir, string localAppDataDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(appDataDir);
            ArgumentException.ThrowIfNullOrEmpty(localAppDataDir);
            var list = new List<string> { Path.Combine(appDataDir, @"Claude", FileName) };
            string packages = Path.Combine(localAppDataDir, @"Packages");
            try
            {
                if (Directory.Exists(packages))
                {
                    foreach (string pkg in Directory.EnumerateDirectories(packages, @"*Claude*").Order(StringComparer.OrdinalIgnoreCase))
                    {
                        string dir = Path.Combine(pkg, @"LocalCache", @"Roaming", @"Claude");
                        if (Directory.Exists(dir)) list.Add(Path.Combine(dir, FileName));
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning(@"ClaudeDesktopConfig: packages " + e.GetType().Name);
            }
            return list;
        }

        /// <summary>
        /// Die Datei, in die eingetragen wird: die erste vorhandene der <paramref name="candidates"/>; gibt es keine, die erste, deren Ordner es gibt
        /// (Claude Desktop ist installiert, hat aber noch keine Konfiguration – dann wird sie angelegt). Null: Claude Desktop nicht gefunden.
        /// </summary>
        public static ClaudeTarget? Target(IReadOnlyList<string> candidates)
        {
            ArgumentNullException.ThrowIfNull(candidates);
            foreach (string c in candidates)
                if (File.Exists(c)) return new ClaudeTarget(c, true);
            foreach (string c in candidates)
                if (Path.GetDirectoryName(c) is { } dir && Directory.Exists(dir)) return new ClaudeTarget(c, false);
            return null;
        }

        /// <summary>
        /// Der Text der Datei, ein BOM bleibt als erstes Zeichen erhalten; null, wenn es sie nicht gibt. Kein gültiges UTF-8:
        /// <see cref="InvalidDataException"/> (dann nie schreiben – die Datei könnte anders kodiert sein).
        /// </summary>
        public static string? ReadText(string file)
        {
            ArgumentException.ThrowIfNullOrEmpty(file);
            byte[] bytes;
            try { bytes = File.ReadAllBytes(file); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            try { return StrictUtf8.GetString(bytes); }   // GetString entfernt kein BOM: es bleibt als U+FEFF im Text
            catch (DecoderFallbackException e) { throw new InvalidDataException(e.Message, e); }
        }

        /// <summary>
        /// Schreibt <paramref name="text"/> atomar (erst „.tmp“ daneben, dann darüber verschieben); gibt es die Datei schon, vorher die
        /// Sicherungskopie <c>&lt;Datei&gt;.ai.TRI-&lt;yyyyMMdd-HHmmss&gt;.bak</c> (in derselben Sekunde schon vorhanden: „-2“, „-3“ … davor). Liefert
        /// den Pfad der Sicherung, ohne vorhandene Datei null. Fehler beim Sichern verhindern das Schreiben.
        /// </summary>
        public static string? Write(string file, string text, DateTime now)
        {
            ArgumentException.ThrowIfNullOrEmpty(file);
            ArgumentNullException.ThrowIfNull(text);
            string dir = Path.GetDirectoryName(Path.GetFullPath(file)) ?? throw new ArgumentException(file, nameof(file));
            Directory.CreateDirectory(dir);
            string? backup = null;
            if (File.Exists(file))
            {
                string stem = file + @".ai.TRI-" + now.ToString(@"yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                backup = stem + @".bak";
                for (int n = 2; File.Exists(backup); n++) backup = stem + @"-" + n.ToString(CultureInfo.InvariantCulture) + @".bak";
                File.Copy(file, backup, overwrite: false);
            }
            string tmp = file + @".ai.TRI.tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = StrictUtf8.GetBytes(text);   // ein BOM im Text wird zu EF BB BF
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                File.Move(tmp, file, overwrite: true);
            }
            catch
            {
                try { File.Delete(tmp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
            return backup;
        }

        /// <summary>Der Stand des Eintrags in <paramref name="json"/> (null = keine Datei) für <paramref name="exePath"/>.</summary>
        public static ClaudeEntryState Inspect(string? json, string exePath)
        {
            ArgumentException.ThrowIfNullOrEmpty(exePath);
            if (json == null) return ClaudeEntryState.NoConfig;
            if (!TryParse(json, out JsonObject? root, out _)) return ClaudeEntryState.Unreadable;
            if (root?[KServers] is not JsonObject servers || !servers.TryGetPropertyValue(EntryName, out JsonNode? node)) return ClaudeEntryState.Missing;
            JsonObject entry = (JsonObject)node!;   // TryParse prüft: der eigene Eintrag ist ein Objekt
            bool sameExe = entry[KCommand] is JsonValue v && v.TryGetValue(out string? cmd) && SameExe(cmd, exePath);
            bool mcp = entry[KArgs] is JsonArray args && args.Any(a => a is JsonValue av && av.TryGetValue(out string? s) && s == McpArgument);
            return sameExe && mcp ? ClaudeEntryState.Current : ClaudeEntryState.Stale;
        }

        /// <summary>
        /// Derselbe Pfad, auch anders geschrieben: von Hand eingetragen oft mit „/“ (in JSON üblich) oder mit „.\“ bzw. „..\“. Beide vollständig:
        /// über <see cref="Path.GetFullPath(string)"/> verglichen (Trenner vereinheitlicht, ohne Groß/Klein); lässt sich ein Pfad so nicht
        /// lesen, oder ist einer nicht vollständig, nur als Text.
        /// </summary>
        static bool SameExe(string command, string exePath)
        {
            string a = command.Trim(), b = exePath.Trim();
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (!FsPath.IsFullyQualified(a) || !FsPath.IsFullyQualified(b)) return false;   // relativ: hängt vom Ordner ab, in dem Claude startet
            try
            {
                return string.Equals(FsPath.Normalize(Path.GetFullPath(FsPath.UnifySeparators(a))), FsPath.Normalize(Path.GetFullPath(FsPath.UnifySeparators(b))),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return false;
            }
        }

        /// <summary>
        /// <paramref name="json"/> mit dem Eintrag für <paramref name="exePath"/> (null oder leer: eine neue, minimale Konfiguration). Andere
        /// Server und Felder bleiben, ebenso unbekannte Felder im eigenen Eintrag; <c>command</c> und <c>args</c> werden gesetzt. Null: nicht
        /// streng lesbar – nicht schreiben.
        /// </summary>
        public static string? WithEntry(string? json, string exePath)
        {
            ArgumentException.ThrowIfNullOrEmpty(exePath);
            if (!TryParse(json ?? "", out JsonObject? root, out bool bom)) return null;
            root ??= new JsonObject();
            if (root[KServers] is not JsonObject servers)
            {
                servers = new JsonObject();
                root[KServers] = servers;
            }
            if (servers[EntryName] is not JsonObject entry)
            {
                entry = new JsonObject();
                servers[EntryName] = entry;
            }
            entry[KCommand] = exePath;
            entry[KArgs] = new JsonArray(McpArgument);
            return Text(root, bom);
        }

        /// <summary><paramref name="json"/> ohne den Eintrag „ai.TRI“ (alles andere bleibt); null: nicht streng lesbar – nicht schreiben.</summary>
        public static string? WithoutEntry(string json)
        {
            ArgumentNullException.ThrowIfNull(json);
            if (!TryParse(json, out JsonObject? root, out bool bom) || root == null) return null;
            if (root[KServers] is JsonObject servers) servers.Remove(EntryName);
            return Text(root, bom);
        }

        /// <summary>Der Text zum Einfügen von Hand: eine vollständige, minimale Konfiguration mit dem Eintrag.</summary>
        public static string Snippet(string exePath) => WithEntry(null, exePath)!;

        /// <summary>Die Befehlszeile für Claude Code: <c>claude mcp add ai-tri -- "&lt;exe&gt;" --mcp</c> (Anführungszeichen im Pfad mit \ maskiert).</summary>
        public static string ClaudeCodeLine(string exePath)
        {
            ArgumentException.ThrowIfNullOrEmpty(exePath);
            return @"claude mcp add ai-tri -- """ + exePath.Replace(@"""", @"\""", StringComparison.Ordinal) + @""" " + McpArgument;
        }

        static string Text(JsonObject root, bool bom) => (bom ? Bom.ToString() : "") + root.ToJsonString(WriteOptions) + Environment.NewLine;

        /// <summary>
        /// Streng lesen: Standard-JSON ohne Kommentare und nachgestellte Kommas, keine doppelten Schlüssel, Wurzel ein Objekt, <c>mcpServers</c>
        /// (falls vorhanden) ein Objekt, darin „ai.TRI“ (falls vorhanden) ein Objekt. Leerer Text: gültig, <paramref name="root"/> null.
        /// </summary>
        static bool TryParse(string json, out JsonObject? root, out bool bom)
        {
            root = null;
            bom = json.Length > 0 && json[0] == Bom;
            string body = bom ? json[1..] : json;
            if (body.Trim().Length == 0) return true;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(body))
                {
                    if (doc.RootElement.ValueKind != JsonValueKind.Object || !UniqueKeys(doc.RootElement)) return false;
                    if (doc.RootElement.TryGetProperty(KServers, out JsonElement servers))
                    {
                        if (servers.ValueKind != JsonValueKind.Object) return false;
                        if (servers.TryGetProperty(EntryName, out JsonElement own) && own.ValueKind != JsonValueKind.Object) return false;
                    }
                }
                root = JsonNode.Parse(body)?.AsObject();
                return root != null;
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
            {
                return false;
            }
        }

        static bool UniqueKeys(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (JsonProperty p in e.EnumerateObject())
                        if (!seen.Add(p.Name) || !UniqueKeys(p.Value)) return false;
                    return true;
                case JsonValueKind.Array:
                    foreach (JsonElement x in e.EnumerateArray())
                        if (!UniqueKeys(x)) return false;
                    return true;
                default:
                    return true;
            }
        }
    }
}
