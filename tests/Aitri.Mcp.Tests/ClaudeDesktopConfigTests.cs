using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aitri.Core.Tests;
using Xunit;

namespace Aitri.Mcp.Tests
{
    /// <summary>
    /// Der Eintrag „ai.TRI“ in der Konfiguration von Claude Desktop (Konzept 5.6.1, Review Focus 2): nur streng lesbares JSON wird geschrieben,
    /// BOM, andere Server und unbekannte Felder bleiben; sonst kein Schreiben, sondern der Text zum Einfügen. Nur Temp-Ordner, nie die echte
    /// Konfiguration dieses Rechners.
    /// </summary>
    public sealed class ClaudeDesktopConfigTests : IDisposable
    {
        const string Exe = @"C:\Programme\ai.TRI\ai.TRI.exe";
        const string Bom = "\uFEFF";

        readonly TempTree _dir = new("aitri-claude-config-");

        public void Dispose() => _dir.Dispose();

        static JsonNode Parse(string json) => JsonNode.Parse(json.StartsWith(Bom, StringComparison.Ordinal) ? json[1..] : json)!;

        static JsonObject Entry(string json) => Parse(json)["mcpServers"]![ClaudeDesktopConfig.EntryName]!.AsObject();

        [Fact]
        public void ClaudeConfig_NoFile_CreatesMinimal()
        {
            string? json = ClaudeDesktopConfig.WithEntry(null, Exe);
            Assert.NotNull(json);
            JsonObject root = Parse(json).AsObject();
            Assert.Equal(["mcpServers"], root.Select(p => p.Key));
            JsonObject servers = root["mcpServers"]!.AsObject();
            Assert.Equal([ClaudeDesktopConfig.EntryName], servers.Select(p => p.Key));
            Assert.Equal(Exe, (string?)Entry(json)["command"]);
            Assert.Equal(["--mcp"], Entry(json)["args"]!.AsArray().Select(a => (string?)a));
            Assert.Equal(ClaudeEntryState.Current, ClaudeDesktopConfig.Inspect(json, Exe));
            // leere Datei wie keine
            Assert.NotNull(ClaudeDesktopConfig.WithEntry("  \r\n", Exe));
            Assert.Equal(ClaudeEntryState.NoConfig, ClaudeDesktopConfig.Inspect(null, Exe));
        }

        [Fact]
        public void ClaudeConfig_AddEntry_KeepsOthers()
        {
            const string json = """
                {
                  "mcpServers": {
                    "filesystem": { "command": "npx", "args": ["-y", "server-filesystem", "C:\\Daten"] }
                  }
                }
                """;
            string? next = ClaudeDesktopConfig.WithEntry(json, Exe);
            Assert.NotNull(next);
            JsonObject servers = Parse(next)["mcpServers"]!.AsObject();
            Assert.Equal(["filesystem", ClaudeDesktopConfig.EntryName], servers.Select(p => p.Key));
            Assert.True(JsonNode.DeepEquals(Parse(json)["mcpServers"]!["filesystem"], servers["filesystem"]));
            Assert.Equal(Exe, (string?)servers[ClaudeDesktopConfig.EntryName]!["command"]);
        }

        /// <summary>Review Focus 2: BOM, unbekannte Felder (auch im eigenen Eintrag) und ein zweiter Server – nach dem Eintragen alles gleich außer ai.TRI.</summary>
        [Fact]
        public void ClaudeConfig_OtherServersBomAndFields_Kept()
        {
            string json = Bom + """
                {
                  "globalShortcut": "Ctrl+Space",
                  "mcpServers": {
                    "notes": { "command": "C:\\Tools\\notes.exe", "args": [], "env": { "NOTES_DIR": "D:\\Notizen" } },
                    "ai.TRI": { "command": "D:\\alt\\ai.TRI.exe", "args": ["--mcp"], "env": { "X": "1" } },
                    "zeta": { "command": "zeta", "disabled": true, "timeout": 12.50 }
                  },
                  "theme": { "dark": true, "größe": 1e3, "liste": [1, 2.0, null, "ä"] }
                }
                """;
            Assert.Equal(ClaudeEntryState.Stale, ClaudeDesktopConfig.Inspect(json, Exe));
            string? next = ClaudeDesktopConfig.WithEntry(json, Exe);
            Assert.NotNull(next);
            Assert.StartsWith(Bom + "{", next, StringComparison.Ordinal);
            Assert.Equal(1, next.Count(c => c == '\uFEFF'));
            Assert.Equal(ClaudeEntryState.Current, ClaudeDesktopConfig.Inspect(next, Exe));

            JsonObject before = Parse(json).AsObject(), after = Parse(next).AsObject();
            Assert.Equal(before.Select(p => p.Key), after.Select(p => p.Key));
            Assert.True(JsonNode.DeepEquals(before["globalShortcut"], after["globalShortcut"]));
            Assert.True(JsonNode.DeepEquals(before["theme"], after["theme"]));
            Assert.Contains("12.50", next, StringComparison.Ordinal);   // Zahlen wie geschrieben
            Assert.Contains("1e3", next, StringComparison.Ordinal);
            Assert.Contains("größe", next, StringComparison.Ordinal);    // nicht als \u00F6 umgeschrieben
            JsonObject sb = before["mcpServers"]!.AsObject(), sa = after["mcpServers"]!.AsObject();
            Assert.Equal(sb.Select(p => p.Key), sa.Select(p => p.Key));
            Assert.True(JsonNode.DeepEquals(sb["notes"], sa["notes"]));
            Assert.True(JsonNode.DeepEquals(sb["zeta"], sa["zeta"]));
            JsonObject own = sa[ClaudeDesktopConfig.EntryName]!.AsObject();
            Assert.Equal(Exe, (string?)own["command"]);
            Assert.Equal(["--mcp"], own["args"]!.AsArray().Select(a => (string?)a));
            Assert.Equal("1", (string?)own["env"]!["X"]);   // unbekanntes Feld im eigenen Eintrag bleibt

            // ohne BOM bleibt es ohne
            string? plain = ClaudeDesktopConfig.WithEntry(json[1..], Exe);
            Assert.NotNull(plain);
            Assert.DoesNotContain('\uFEFF', plain);
        }

        /// <summary>Review Focus 2: Kommentar, nachgestelltes Komma, abgeschnittenes oder ungültiges JSON → nie geschrieben; der Text zum Einfügen steht bereit.</summary>
        [Theory]
        [InlineData("{\n  // Kommentar\n  \"mcpServers\": {}\n}")]
        [InlineData("{ \"mcpServers\": { \"a\": { \"command\": \"x\" }, } }")]
        [InlineData("{ \"mcpServers\": { \"a\": { \"command\": \"x\" }")]
        [InlineData("{ \"mcpServers\": [] }")]
        [InlineData("[1, 2]")]
        [InlineData("{ \"a\": 1, \"a\": 2 }")]
        [InlineData("nicht json")]
        [InlineData("{ \"mcpServers\": { \"ai.TRI\": \"x\" } }")]
        public void ClaudeConfig_Unparseable_NotWritten_SnippetOffered(string json)
        {
            Assert.Null(ClaudeDesktopConfig.WithEntry(json, Exe));
            Assert.Null(ClaudeDesktopConfig.WithoutEntry(json));
            Assert.Equal(ClaudeEntryState.Unreadable, ClaudeDesktopConfig.Inspect(json, Exe));
            Assert.Null(ClaudeDesktopConfig.WithEntry(Bom + json, Exe));

            string snippet = ClaudeDesktopConfig.Snippet(Exe);
            Assert.Equal(Exe, (string?)Entry(snippet)["command"]);
            Assert.Equal(ClaudeEntryState.Current, ClaudeDesktopConfig.Inspect(snippet, Exe));
        }

        [Fact]
        public void ClaudeConfig_Inspect_MissingCurrentStale()
        {
            Assert.Equal(ClaudeEntryState.NoConfig, ClaudeDesktopConfig.Inspect(null, Exe));
            Assert.Equal(ClaudeEntryState.Missing, ClaudeDesktopConfig.Inspect("{}", Exe));
            Assert.Equal(ClaudeEntryState.Missing, ClaudeDesktopConfig.Inspect("""{ "mcpServers": { "x": { "command": "y" } } }""", Exe));
            Assert.Equal(ClaudeEntryState.Missing, ClaudeDesktopConfig.Inspect(" ", Exe));
            string current = ClaudeDesktopConfig.WithEntry("{}", Exe)!;
            Assert.Equal(ClaudeEntryState.Current, ClaudeDesktopConfig.Inspect(current, Exe));
            // Groß/Kleinschreibung des Pfads zählt nicht (Windows)
            Assert.Equal(ClaudeEntryState.Current, ClaudeDesktopConfig.Inspect(current, Exe.ToUpperInvariant()));
            Assert.Equal(ClaudeEntryState.Stale, ClaudeDesktopConfig.Inspect(current, @"E:\portabel\ai.TRI.exe"));
            // richtiger Pfad, aber ohne --mcp: veraltet
            Assert.Equal(ClaudeEntryState.Stale,
                ClaudeDesktopConfig.Inspect("{ \"mcpServers\": { \"ai.TRI\": { \"command\": " + JsonSerializer.Serialize(Exe) + " } } }", Exe));
        }

        /// <summary>
        /// Von Hand geschrieben (in JSON üblich mit „/“) oder mit „.\“: derselbe Pfad zählt als aktuell, sonst fragte der Start jedes Mal nach.
        /// Ein relativer Pfad ist nie derselbe.
        /// </summary>
        [Theory]
        [InlineData("C:/Programme/ai.TRI/ai.TRI.exe", ClaudeEntryState.Current)]
        [InlineData(@"C:\Programme\.\ai.TRI\ai.TRI.exe", ClaudeEntryState.Current)]
        [InlineData(@"C:\Programme\x\..\ai.TRI\ai.TRI.exe", ClaudeEntryState.Current)]
        [InlineData(@"c:/programme\AI.TRI/ai.tri.exe", ClaudeEntryState.Current)]
        [InlineData("ai.TRI.exe", ClaudeEntryState.Stale)]
        [InlineData(@"D:\Programme\ai.TRI\ai.TRI.exe", ClaudeEntryState.Stale)]
        public void ClaudeConfig_Inspect_SamePathOtherSpelling(string command, ClaudeEntryState expected)
        {
            string json = "{ \"mcpServers\": { \"ai.TRI\": { \"command\": " + JsonSerializer.Serialize(command) + ", \"args\": [\"--mcp\"] } } }";
            Assert.Equal(expected, ClaudeDesktopConfig.Inspect(json, Exe));
        }

        [Fact]
        public void ClaudeConfig_Remove_OnlyOwnEntry()
        {
            string json = Bom + """
                { "x": 1, "mcpServers": { "a": { "command": "a" }, "ai.TRI": { "command": "C:\\ai.TRI.exe", "args": ["--mcp"] }, "b": { "command": "b" } } }
                """;
            string? next = ClaudeDesktopConfig.WithoutEntry(json);
            Assert.NotNull(next);
            Assert.StartsWith(Bom, next, StringComparison.Ordinal);
            JsonObject root = Parse(next).AsObject();
            Assert.Equal(1, (int)root["x"]!);
            Assert.Equal(["a", "b"], root["mcpServers"]!.AsObject().Select(p => p.Key));
            Assert.Equal(ClaudeEntryState.Missing, ClaudeDesktopConfig.Inspect(next, Exe));
            // ohne eigenen Eintrag: inhaltlich unverändert
            string? same = ClaudeDesktopConfig.WithoutEntry("""{ "mcpServers": { "a": { "command": "a" } } }""");
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{ "mcpServers": { "a": { "command": "a" } } }"""), JsonNode.Parse(same!)));
        }

        [Fact]
        public void ClaudeConfig_PathWithSpacesAndQuotes_EscapedJson()
        {
            const string odd = "D:\\Mein \"Werkzeug\" Ordner\\ä\\ai.TRI.exe";
            string? json = ClaudeDesktopConfig.WithEntry(null, odd);
            Assert.NotNull(json);
            Assert.Contains("\\\\Mein \\\"Werkzeug\\\" Ordner\\\\", json, StringComparison.Ordinal);
            using JsonDocument strict = JsonDocument.Parse(json);   // streng gültig
            Assert.Equal(odd, (string?)Entry(json)["command"]);
            Assert.Equal(odd, (string?)Entry(ClaudeDesktopConfig.Snippet(odd))["command"]);
            Assert.Equal(ClaudeEntryState.Current, ClaudeDesktopConfig.Inspect(json, odd));
        }

        [Fact]
        public void ClaudeCodeLine_Quoted()
        {
            Assert.Equal("claude mcp add ai-tri -- \"C:\\Program Files\\ai.TRI\\ai.TRI.exe\" --mcp",
                ClaudeDesktopConfig.ClaudeCodeLine(@"C:\Program Files\ai.TRI\ai.TRI.exe"));
            // ein " im Pfad (unter Windows nicht erlaubt, aber nie ein offenes Argument): als \" maskiert
            Assert.Equal("claude mcp add ai-tri -- \"D:\\a\\\\\"b\\ai.TRI.exe\" --mcp", ClaudeDesktopConfig.ClaudeCodeLine("D:\\a\\\"b\\ai.TRI.exe"));
        }

        [Fact]
        public void Candidates_AppDataAndStorePackage()
        {
            string appData = Directory.CreateDirectory(Path.Combine(_dir.Root, "Roaming")).FullName;
            string local = Directory.CreateDirectory(Path.Combine(_dir.Root, "Local")).FullName;

            // ohne Store-Fassung: nur der Ort unter APPDATA (auch wenn es ihn noch nicht gibt)
            Assert.Equal([Path.Combine(appData, "Claude", ClaudeDesktopConfig.FileName)], ClaudeDesktopConfig.Candidates(appData, local));

            string store = Path.Combine(local, "Packages", "Claude_pzs8sxrjxfjjc");
            Directory.CreateDirectory(Path.Combine(store, "LocalCache", "Roaming", "Claude"));
            Directory.CreateDirectory(Path.Combine(local, "Packages", "Microsoft.Other_123"));
            Directory.CreateDirectory(Path.Combine(local, "Packages", "AnthropicPBC.ClaudeBeta_x", "Settings"));   // ohne LocalCache: kein Kandidat
            IReadOnlyList<string> c = ClaudeDesktopConfig.Candidates(appData, local);
            Assert.Equal([Path.Combine(appData, "Claude", ClaudeDesktopConfig.FileName),
                Path.Combine(store, "LocalCache", "Roaming", "Claude", ClaudeDesktopConfig.FileName)], c);

            // die Store-Fassung zuerst, wenn nur dort eine Datei liegt
            File.WriteAllText(c[1], "{}");
            Assert.Equal(c[1], ClaudeDesktopConfig.Target(c)?.File);
            Assert.True(ClaudeDesktopConfig.Target(c)!.Exists);
            // gibt es keine Datei, aber den Ordner von Claude: dort anlegen; ganz ohne: nicht gefunden
            File.Delete(c[1]);
            Assert.Equal(c[1], ClaudeDesktopConfig.Target(c)?.File);
            Assert.False(ClaudeDesktopConfig.Target(c)!.Exists);
            Directory.Delete(Path.GetDirectoryName(c[1])!);
            Assert.Null(ClaudeDesktopConfig.Target(c));
            Directory.CreateDirectory(Path.Combine(appData, "Claude"));
            Assert.Equal(c[0], ClaudeDesktopConfig.Target(c)?.File);

            // ohne Ordner: leer statt Ausnahme
            Assert.Equal([Path.Combine(_dir.Root, "fehlt", "Claude", ClaudeDesktopConfig.FileName)],
                ClaudeDesktopConfig.Candidates(Path.Combine(_dir.Root, "fehlt"), Path.Combine(_dir.Root, "fehlt2")));
        }

        /// <summary>Lesen und Schreiben: BOM bleibt im Text, Sicherungskopie vor jedem Schreiben, atomar (keine .tmp-Reste).</summary>
        [Fact]
        public void ClaudeConfig_Write_BackupFirst_Atomic_BomKept()
        {
            string dir = Directory.CreateDirectory(Path.Combine(_dir.Root, "Claude")).FullName;
            string file = Path.Combine(dir, ClaudeDesktopConfig.FileName);
            byte[] original = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("{ \"mcpServers\": {} }")];
            File.WriteAllBytes(file, original);

            string? text = ClaudeDesktopConfig.ReadText(file);
            Assert.StartsWith(Bom, text, StringComparison.Ordinal);
            var now = new DateTime(2026, 12, 14, 9, 5, 7);
            string backup = ClaudeDesktopConfig.Write(file, ClaudeDesktopConfig.WithEntry(text, Exe)!, now)!;
            Assert.Equal(file + ".ai.TRI-20261214-090507.bak", backup);
            Assert.Equal(original, File.ReadAllBytes(backup));
            byte[] written = File.ReadAllBytes(file);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, written.Take(3));
            Assert.Equal(ClaudeEntryState.Current, ClaudeDesktopConfig.Inspect(ClaudeDesktopConfig.ReadText(file), Exe));

            // zweites Mal in derselben Sekunde: eigene Sicherung, die erste bleibt
            string backup2 = ClaudeDesktopConfig.Write(file, ClaudeDesktopConfig.WithoutEntry(ClaudeDesktopConfig.ReadText(file)!)!, now)!;
            Assert.NotEqual(backup, backup2);
            Assert.Equal(original, File.ReadAllBytes(backup));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

            // neue Datei: keine Sicherung
            string fresh = Path.Combine(dir, "neu.json");
            Assert.Null(ClaudeDesktopConfig.Write(fresh, ClaudeDesktopConfig.WithEntry(null, Exe)!, now));
            Assert.Null(ClaudeDesktopConfig.ReadText(Path.Combine(dir, "fehlt.json")));
        }
    }
}
