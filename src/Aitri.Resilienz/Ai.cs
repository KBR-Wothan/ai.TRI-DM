using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta;
using Anthropic.Models.Beta.Messages;

namespace Aitri.Resilienz
{
    /// <summary>
    /// KI-Vorschläge für das Kürzen von Namen. Ablauf in zwei Durchgängen:
    /// 1. Sammeln: Die Planung läuft mit Collecting = true; jeder Name, den die Regeln hart abschneiden müssten, landet in Pending.
    /// 2. Nach dem Abruf (Claude.Shorten) läuft die Planung erneut; Get liefert dann den geprüften KI-Vorschlag.
    /// </summary>
    public sealed class AiNames
    {
        public sealed class Item { public int Id; public string Name, Folder; public int Max; }

        public bool Collecting = true;
        public readonly List<Item> Pending = new List<Item>();
        readonly Dictionary<string, Item> byName = new Dictionary<string, Item>(StringComparer.Ordinal);
        readonly Dictionary<string, KeyValuePair<string, string>> results = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.Ordinal);
        /// <summary>Nach Rules.Shorten: Begründung der KI, wenn ihr Vorschlag verwendet wurde, sonst null.</summary>
        public string Hit;
        public int Answered { get { return results.Count; } }

        public static string Tag(string note)
        {
            return string.IsNullOrEmpty(note) ? L.T("Vorschlag der KI") : L.T("Vorschlag der KI") + ": " + note;
        }

        public string Get(string stem, int max, string parent)
        {
            if (Collecting)
            {
                Item it;
                if (byName.TryGetValue(stem, out it)) { if (max < it.Max) it.Max = max; }
                else
                {
                    it = new Item { Id = Pending.Count + 1, Name = stem, Max = max, Folder = parent ?? "" };
                    byName[stem] = it;
                    Pending.Add(it);
                }
                return null;
            }
            KeyValuePair<string, string> r;
            if (!results.TryGetValue(stem, out r) || r.Key.Length > max) return null;
            Hit = r.Value ?? "";
            return r.Key;
        }

        /// <summary>Übernimmt eine Antwort nur, wenn sie als Name taugt; sonst bleibt es beim Ergebnis der Regeln.</summary>
        internal void Set(int id, string name, string note)
        {
            Item it = Pending.FirstOrDefault(x => x.Id == id);
            if (it == null || name == null) return;
            name = name.Trim();
            if (name.Length == 0 || name.Length > it.Max || name.Length >= it.Name.Length) return;
            if (Rules.RepairName(name, true) != name) return;
            results[it.Name] = new KeyValuePair<string, string>(name, (note ?? "").Trim());
        }
    }

    /// <summary>Anbindung an Claude (Anthropic) über das offizielle SDK.</summary>
    public static class Claude
    {
        public const string DefaultModel = "claude-opus-5-5";
        public static readonly string[] Models = { "claude-opus-5-5", "claude-sonnet-5-5", "claude-haiku-5-5" };
        const int BatchSize = 60;
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CSS ArchiveManager");

        public static string Model { get { return Settings.Get("KIModell", DefaultModel); } }

        /// <summary>Gespeicherter Schlüssel (verschlüsselt für den angemeldeten Windows-Benutzer), sonst ANTHROPIC_API_KEY.</summary>
        public static string Key()
        {
            string enc = Settings.Get("KISchluessel", "");
            if (enc.Length > 0)
            {
                try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(enc), Entropy, DataProtectionScope.CurrentUser)); }
                catch (Exception) { }
            }
            string env = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
        }

        public static bool KeyFromEnvironment { get { return Settings.Get("KISchluessel", "").Length == 0 && Key() != null; } }

        public static void SaveKey(string key)
        {
            key = (key ?? "").Trim();
            Settings.Set("KISchluessel", key.Length == 0 ? "" :
                Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser)));
        }

        /// <summary>Ergebnis einer Schlüsselprüfung. Offline: Anthropic war nicht erreichbar, der Schlüssel ist also weder bestätigt noch abgelehnt.</summary>
        public sealed class KeyCheck
        {
            public bool Ok, Offline;
            public string Message;
        }

        /// <summary>Prüft die Form des Schlüssels ohne Verbindung. final = vollständig eingegeben (beim Prüfen/Speichern). null = in Ordnung.</summary>
        public static string FormatProblem(string key, bool final)
        {
            key = (key ?? "").Trim();
            if (key.Length == 0) return final ? L.T("Kein API-Schlüssel eingegeben.") : null;
            if (key.Any(char.IsWhiteSpace)) return L.T("Der Schlüssel enthält Leerzeichen oder Zeilenumbrüche – bitte nur den Schlüssel selbst einfügen.");
            if (key.Length >= 7 && !key.StartsWith("sk-ant-", StringComparison.Ordinal))
                return L.T("Das ist kein API-Schlüssel von Anthropic – er beginnt mit „sk-ant-“.");
            if (key.StartsWith("sk-ant-admin", StringComparison.Ordinal))
                return L.T("Das ist ein Admin-Schlüssel. Für die KI-Kürzung wird ein normaler API-Schlüssel gebraucht (beginnt mit „sk-ant-api“).");
            if (final && key.Length < 40) return L.T("Der Schlüssel ist zu kurz – bitte vollständig einfügen.");
            return null;
        }

        /// <summary>Prüft den Schlüssel bei Anthropic: Abruf der Angaben zum gewählten Modell (kostenlos, kein Text wird gesendet).</summary>
        public static KeyCheck CheckKey(string key, string model)
        {
            string fmt = FormatProblem(key, true);
            if (fmt != null) return new KeyCheck { Message = fmt };
            try
            {
                var client = new AnthropicClient { ApiKey = key.Trim(), Timeout = TimeSpan.FromSeconds(20), MaxRetries = 1 };
                client.Models.Retrieve(model).GetAwaiter().GetResult();
                return new KeyCheck { Ok = true, Message = L.F("Schlüssel gültig – Modell {0} ist verfügbar.", model) };
            }
            catch (AnthropicUnauthorizedException) { return new KeyCheck { Message = L.T("Anthropic hat den Schlüssel abgelehnt – er ist ungültig, unvollständig oder wurde widerrufen.") }; }
            catch (AnthropicForbiddenException) { return new KeyCheck { Message = L.F("Der Schlüssel hat keine Berechtigung für das Modell {0}.", model) }; }
            catch (AnthropicNotFoundException) { return new KeyCheck { Message = L.F("Der Schlüssel ist gültig, aber das Modell {0} steht für dieses Konto nicht zur Verfügung. Bitte ein anderes Modell wählen.", model) }; }
            catch (AnthropicRateLimitException) { return new KeyCheck { Ok = true, Message = L.T("Schlüssel gültig (Anthropic meldet gerade viele Anfragen).") }; }
            catch (AnthropicApiException ex) { return new KeyCheck { Offline = true, Message = L.T("Anthropic meldet einen Fehler:") + " " + ex.Message }; }
            catch (Exception ex) { return new KeyCheck { Offline = true, Message = L.T("Keine Verbindung zu Anthropic:") + " " + ex.Message }; }
        }

        /// <summary>Vor jeder Übertragung an Claude nachfragen (Einstellung je Programminstallation, ab Werk an).</summary>
        public static bool AskFirst { get { return Settings.GetBool("KIRueckfrage", true); } }

        internal const string Instructions =
            "You shorten file and folder names so that they fit a maximum length, for archiving in the cloud or on a NAS.\n" +
            "Rules:\n" +
            "- Each new name must have at most \"max\" characters. The names are given without file extension; do not add one.\n" +
            "- Keep the meaning recognisable for a person searching the archive later. Keep dates, years, numbers, versions, customer, project and document identifiers.\n" +
            "- Keep the language of the name. Use common, widely understood abbreviations of that language (for German e.g. AB, Rg, Ang, Prot, Bespr, GF, MA, Doku). Drop filler words, articles and redundant words, especially words already contained in the folder name.\n" +
            "- Use the same abbreviation for the same word across all names in the request.\n" +
            "- If \"abbreviations\" are given, use exactly these short forms for these words wherever they occur; an empty short form means the word may be dropped.\n" +
            "- Do not invent content. Do not use the characters \\ / : * ? \" < > |, and do not end a name with a space or a dot.\n" +
            "- \"note\": a very short explanation of what you changed (at most 60 characters), written in the language given as \"note_language\".\n" +
            "Return one entry per input id.";

        static readonly Dictionary<string, JsonElement> Schema = new Dictionary<string, JsonElement>
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["properties"] = JsonSerializer.SerializeToElement(new
            {
                items = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new { id = new { type = "integer" }, name = new { type = "string" }, note = new { type = "string" } },
                        required = new[] { "id", "name", "note" },
                        additionalProperties = false,
                    },
                },
            }),
            ["required"] = JsonSerializer.SerializeToElement(new[] { "items" }),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
        };

        /// <summary>Inhalt einer Anfrage: Sprache der Notizen, eingeschaltete Abkürzungsliste (falls vorhanden) und die Namen.</summary>
        internal static string ShortenInput(IEnumerable<AiNames.Item> items, string noteLanguage, List<KeyValuePair<string, string>> abbr)
        {
            var o = new Dictionary<string, object>();
            o["note_language"] = noteLanguage;
            if (abbr != null && abbr.Count > 0) o["abbreviations"] = abbr.Select(kv => new { @long = kv.Key, @short = kv.Value }).ToList();
            o["names"] = items.Select(x => new { id = x.Id, name = x.Name, max = x.Max, folder = x.Folder }).ToList();
            return JsonSerializer.Serialize(o);
        }

        /// <summary>Holt Vorschläge für alle gesammelten Namen. Liefert null bei Erfolg, sonst eine Fehlermeldung für den Benutzer.</summary>
        /// <param name="abbr">eingeschaltete Einträge der Abkürzungsliste (Wörter zum Weglassen mit leerem Wert); Claude soll sie verwenden</param>
        public static string Shorten(AiNames ai, string noteLanguage, List<KeyValuePair<string, string>> abbr, Progress p)
        {
            string key = Key();
            if (key == null) return L.T("Kein API-Schlüssel für Claude hinterlegt. Bitte unter dem Zahnrad eintragen oder die Umgebungsvariable ANTHROPIC_API_KEY setzen.");
            var client = new AnthropicClient { ApiKey = key };
            int done = 0;
            foreach (var batch in ai.Pending.Select((x, i) => new { x, i }).GroupBy(t => t.i / BatchSize, t => t.x))
            {
                if (p.Cancel) break;
                p.Text = L.F("Frage Claude nach Vorschlägen … {0} von {1}", done.ToString("N0"), ai.Pending.Count.ToString("N0"));
                string input = ShortenInput(batch, noteLanguage, abbr);
                try
                {
                    BetaMessage msg = client.Beta.Messages.Create(new MessageCreateParams
                    {
                        Model = Model,
                        MaxTokens = 16000,
                        Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                        Fallbacks = new Default(),
                        System = Instructions,
                        OutputConfig = new BetaOutputConfig
                        {
                            Effort = Effort.Medium,
                            Format = new BetaJsonOutputFormat { Schema = Schema },
                        },
                        Messages = [new BetaUserMessageParam { Content = input }],
                    }).GetAwaiter().GetResult();
                    if (msg.StopReason == BetaStopReason.Refusal) { done += batch.Count(); continue; }
                    string json = string.Concat(msg.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
                    using (JsonDocument doc = JsonDocument.Parse(json))
                        foreach (JsonElement e in doc.RootElement.GetProperty("items").EnumerateArray())
                            ai.Set(e.GetProperty("id").GetInt32(), e.GetProperty("name").GetString(), e.GetProperty("note").GetString());
                }
                catch (AnthropicUnauthorizedException) { return L.T("Claude hat den API-Schlüssel abgelehnt. Bitte den Schlüssel unter dem Zahnrad prüfen."); }
                catch (AnthropicForbiddenException) { return L.T("Der API-Schlüssel hat keine Berechtigung für dieses Modell."); }
                catch (AnthropicRateLimitException) { return L.T("Claude meldet zu viele Anfragen. Bitte später erneut versuchen."); }
                catch (AnthropicApiException ex) { return L.T("Claude meldet einen Fehler:") + " " + ex.Message; }
                catch (AnthropicIOException ex) { return L.T("Keine Verbindung zu Claude:") + " " + ex.Message; }
                catch (JsonException) { /* unbrauchbare Antwort: für dieses Paket bleibt es bei den Regeln */ }
                done += batch.Count();
            }
            return null;
        }

        // ---------- Ideenspeicher: Abkürzungen für einzelne Wörter vorschlagen ----------

        internal const string SuggestInstructions =
            "You suggest abbreviations for long words that occur in file and folder names. The abbreviations go into a list that is used to shorten names for archiving in the cloud or on a NAS.\n" +
            "Rules:\n" +
            "- For each word in \"words\", give one short form that a person searching the archive later still understands, in the language of the word. Prefer common, widely understood abbreviations (for German e.g. Rg for Rechnung, Bespr for Besprechung, GF for Geschaeftsfuehrung).\n" +
            "- The short form must be clearly shorter than the word. Do not use the characters \\ / : * ? \" < > | = and do not start or end it with a space.\n" +
            "- If \"abbreviations\" are given, they are the existing list: follow their style and do not reuse one of their short forms for a different word.\n" +
            "- \"note\": a very short explanation (at most 60 characters), written in the language given as \"note_language\".\n" +
            "Return one entry per input word, with the word exactly as given.";

        static readonly Dictionary<string, JsonElement> SuggestSchema = new Dictionary<string, JsonElement>
        {
            ["type"] = JsonSerializer.SerializeToElement("object"),
            ["properties"] = JsonSerializer.SerializeToElement(new
            {
                items = new
                {
                    type = "array",
                    items = new
                    {
                        type = "object",
                        properties = new { word = new { type = "string" }, @short = new { type = "string" }, note = new { type = "string" } },
                        required = new[] { "word", "short", "note" },
                        additionalProperties = false,
                    },
                },
            }),
            ["required"] = JsonSerializer.SerializeToElement(new[] { "items" }),
            ["additionalProperties"] = JsonSerializer.SerializeToElement(false),
        };

        /// <summary>Inhalt einer Anfrage: nur die Wörter (keine Namen, keine Pfade), die vorhandenen Abkürzungen als Vorbild, Sprache der Notizen.</summary>
        internal static string SuggestInput(IEnumerable<string> words, List<KeyValuePair<string, string>> abbr, string noteLanguage)
        {
            var o = new Dictionary<string, object>();
            o["note_language"] = noteLanguage;
            List<KeyValuePair<string, string>> style = (abbr ?? new List<KeyValuePair<string, string>>()).Where(kv => kv.Value.Length > 0).ToList();
            if (style.Count > 0) o["abbreviations"] = style.Select(kv => new { @long = kv.Key, @short = kv.Value }).ToList();
            o["words"] = words.ToList();
            return JsonSerializer.Serialize(o);
        }

        /// <summary>Wertet eine Antwort aus: nur angefragte Wörter mit gültiger Kurzform (Prüfung wie in der Liste). Wort → (Kurzform, Notiz).</summary>
        internal static Dictionary<string, KeyValuePair<string, string>> ParseSuggestions(string json, ICollection<string> words, List<AbbrEntry> list)
        {
            var result = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);
            var asked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string w in words) asked[w] = w;
            try
            {
                using (JsonDocument doc = JsonDocument.Parse(json))
                    foreach (JsonElement e in doc.RootElement.GetProperty("items").EnumerateArray())
                    {
                        string word = e.GetProperty("word").GetString() ?? "", shrt = (e.GetProperty("short").GetString() ?? "").Trim();
                        string note = e.TryGetProperty("note", out JsonElement n) ? n.GetString() ?? "" : "";
                        string key;
                        if (!asked.TryGetValue(word.Trim(), out key) || result.ContainsKey(key) || shrt.Length == 0) continue;
                        if (Abbr.Check(list, new AbbrEntry { Long = key, Short = shrt }) != null) continue;
                        result[key] = new KeyValuePair<string, string>(shrt, note.Trim());
                    }
            }
            catch (JsonException) { }
            catch (InvalidOperationException) { }
            catch (KeyNotFoundException) { }
            return result;
        }

        /// <summary>
        /// Fragt Claude nach Abkürzungen für die Wörter (in Paketen wie beim Kürzen). Gesendet werden nur die Wörter und die eingeschalteten Abkürzungen.
        /// Liefert null bei Erfolg, sonst eine Fehlermeldung für den Benutzer; result enthält die gültigen Vorschläge.
        /// </summary>
        public static string SuggestAbbr(List<string> words, string noteLanguage, Progress p, out Dictionary<string, KeyValuePair<string, string>> result)
        {
            result = new Dictionary<string, KeyValuePair<string, string>>(StringComparer.OrdinalIgnoreCase);
            string key = Key();
            if (key == null) return L.T("Kein API-Schlüssel für Claude hinterlegt. Bitte unter dem Zahnrad eintragen oder die Umgebungsvariable ANTHROPIC_API_KEY setzen.");
            var client = new AnthropicClient { ApiKey = key };
            List<KeyValuePair<string, string>> abbr = Abbr.Active();
            List<AbbrEntry> list = Abbr.Load();
            int done = 0;
            foreach (var batch in words.Select((x, i) => new { x, i }).GroupBy(t => t.i / BatchSize, t => t.x))
            {
                if (p.Cancel) break;
                p.Text = L.F("Frage Claude nach Abkürzungen … {0} von {1}", done.ToString("N0"), words.Count.ToString("N0"));
                List<string> part = batch.ToList();
                try
                {
                    BetaMessage msg = client.Beta.Messages.Create(new MessageCreateParams
                    {
                        Model = Model,
                        MaxTokens = 16000,
                        Betas = [AnthropicBeta.ServerSideFallback2026_07_01],
                        Fallbacks = new Default(),
                        System = SuggestInstructions,
                        OutputConfig = new BetaOutputConfig
                        {
                            Effort = Effort.Medium,
                            Format = new BetaJsonOutputFormat { Schema = SuggestSchema },
                        },
                        Messages = [new BetaUserMessageParam { Content = SuggestInput(part, abbr, noteLanguage) }],
                    }).GetAwaiter().GetResult();
                    if (msg.StopReason != BetaStopReason.Refusal)
                    {
                        string json = string.Concat(msg.Content.Select(b => b.Value).OfType<BetaTextBlock>().Select(t => t.Text));
                        foreach (var kv in ParseSuggestions(json, part, list)) result[kv.Key] = kv.Value;
                    }
                }
                catch (AnthropicUnauthorizedException) { return L.T("Claude hat den API-Schlüssel abgelehnt. Bitte den Schlüssel unter dem Zahnrad prüfen."); }
                catch (AnthropicForbiddenException) { return L.T("Der API-Schlüssel hat keine Berechtigung für dieses Modell."); }
                catch (AnthropicRateLimitException) { return L.T("Claude meldet zu viele Anfragen. Bitte später erneut versuchen."); }
                catch (AnthropicApiException ex) { return L.T("Claude meldet einen Fehler:") + " " + ex.Message; }
                catch (AnthropicIOException ex) { return L.T("Keine Verbindung zu Claude:") + " " + ex.Message; }
                done += part.Count;
            }
            return null;
        }
    }
}
