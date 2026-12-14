using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aitri
{
    /// <summary>
    /// Die Pläne im Einstellungsort (Festlegung 9 des Bauplans): <c>&lt;Einstellungsort&gt;\MCP-Plaene\&lt;Nummer&gt;.json</c>, je Plan eine Datei
    /// (UTF-8, atomar über <c>.tmp</c> geschrieben), damit „abgelaufen“ einen Neustart übersteht. Nummer <c>P-</c> + 6 Zeichen aus
    /// <see cref="Alphabet"/>; eine Nummer in anderer Form wird nie zu einem Dateinamen (kein Pfad aus einer Anfrage). Offene Pläne verfallen nach
    /// <see cref="Expiry"/> (beim Lesen geprüft) und beim Start und Beenden des Infobereichs (<see cref="ExpireAllWaiting"/>); jeder Ablauf steht
    /// im Verlauf. Kaputte Dateien werden übergangen, nie gelöscht. Für mehrere Threads eines Prozesses (der Infobereich ist der einzige Schreiber).
    /// Greift auf Dateien zu – nie auf dem UI-Thread.
    /// </summary>
    public sealed class PlanStore(string settingsDir, IClock clock, McpHistory? history = null)
    {
        public const string Folder = @"MCP-Plaene";
        public const int MaxActions = 10_000;
        public static readonly TimeSpan Expiry = TimeSpan.FromHours(24);

        /// <summary>Zeichen der Nummern (ohne 0/O, 1/I/L – lesbar und diktierbar).</summary>
        public const string Alphabet = @"23456789ABCDEFGHJKMNPQRSTUVWXYZ";

        /// <summary>Werkzeugname der Einträge, die Entscheidungen festhalten (Ablauf, Ausführen, Ablehnen).</summary>
        public const string LogTool = @"plan";

        const string Prefix = @"P-", Extension = @".json";
        const string KId = @"id", KClient = @"client", KCreated = @"created", KState = @"state", KActions = @"actions", KKind = @"kind",
            KData = @"data", KSelected = @"selected", KOutcome = @"outcome", KReason = @"reason";

        static readonly UTF8Encoding Utf8 = new(false);

        readonly object _sync = new();

        public string Dir => Path.Combine(settingsDir, Folder);

        /// <summary>Ein neuer Plan ist gespeichert (Thread des Vorschlags) – das Planfenster zeigt ihn.</summary>
        public event Action<Plan>? Added;

        /// <summary>Hat <paramref name="id"/> die Form einer Plan-Nummer (<c>P-</c> + 6 Zeichen aus <see cref="Alphabet"/>)?</summary>
        public static bool IsValidId(string? id)
            => id != null && id.Length == Prefix.Length + 6 && id.StartsWith(Prefix, StringComparison.Ordinal)
               && id.Skip(Prefix.Length).All(c => Alphabet.Contains(c, StringComparison.Ordinal));

        /// <summary>
        /// Fingerabdruck dessen, was ein Plan vorschlägt (SHA-256, Hex): Nummer, Programm, Zeit und je Aktion Art und Daten – nicht Auswahl,
        /// Ergebnis und Stand. Das Planfenster hält ihn beim Anzeigen fest; <see cref="PlanRunner.ExecuteAsync"/> führt nur aus, was gezeigt wurde.
        /// </summary>
        public static string Fingerprint(Plan p)
        {
            ArgumentNullException.ThrowIfNull(p);
            var actions = new JsonArray();
            foreach (PlanAction a in p.Actions) actions.Add(new JsonObject { [KKind] = a.Kind, [KData] = a.Data.DeepClone() });
            var root = new JsonObject
            {
                [KId] = p.Id,
                [KClient] = p.Client,
                [KCreated] = DateTime.SpecifyKind(p.CreatedUtc, DateTimeKind.Utc).ToString(@"O", CultureInfo.InvariantCulture),
                [KActions] = actions,
            };
            return Convert.ToHexString(SHA256.HashData(Utf8.GetBytes(root.ToJsonString())));
        }

        /// <summary>Legt einen wartenden Plan an (mindestens eine, höchstens <see cref="MaxActions"/> Aktionen) und meldet ihn über <see cref="Added"/>.</summary>
        public Plan Add(string client, IReadOnlyList<PlanAction> actions)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(actions);
            if (actions.Count == 0 || actions.Count > MaxActions)
                throw new ArgumentException(L.F("Ein Plan hat 1 bis {0} Aktionen.", MaxActions.ToString(@"N0", CultureInfo.CurrentCulture)), nameof(actions));
            var plan = new Plan { Client = client, CreatedUtc = Now(), State = PlanState.Waiting, Actions = actions.ToList() };
            lock (_sync)
            {
                Directory.CreateDirectory(Dir);
                do plan.Id = NewId();
                while (File.Exists(FileOf(plan.Id)));
                Write(plan);
            }
            Added?.Invoke(plan);
            return plan;
        }

        /// <summary>Der Plan mit dieser Nummer; ein abgelaufener wartender wird dabei auf <see cref="PlanState.Expired"/> gesetzt. Null = gibt es nicht.</summary>
        public Plan? Get(string id)
        {
            if (!IsValidId(id)) return null;
            lock (_sync)
            {
                Plan? p = Read(FileOf(id));
                if (p == null || !string.Equals(p.Id, id, StringComparison.Ordinal)) return null;
                ExpireIfDue(p);
                return p;
            }
        }

        /// <summary>Speichert den Plan (atomar).</summary>
        public void Save(Plan p)
        {
            ArgumentNullException.ThrowIfNull(p);
            if (!IsValidId(p.Id)) throw new ArgumentException(null, nameof(p));
            lock (_sync)
            {
                Directory.CreateDirectory(Dir);
                Write(p);
            }
        }

        /// <summary>Die wartenden Pläne, älteste zuerst; abgelaufene werden dabei auf <see cref="PlanState.Expired"/> gesetzt.</summary>
        public IReadOnlyList<Plan> Waiting()
        {
            lock (_sync)
            {
                var list = new List<Plan>();
                foreach (Plan p in All())
                {
                    ExpireIfDue(p);
                    if (p.State == PlanState.Waiting) list.Add(p);
                }
                return list.OrderBy(p => p.CreatedUtc).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
            }
        }

        /// <summary>
        /// Start und Beenden des Infobereichs: alle wartenden Pläne sind abgelaufen; ein Plan, der noch „läuft“, wurde unterbrochen (der Prozess
        /// endete) – er wird „teilweise“, seine offenen Aktionen „fehlgeschlagen“.
        /// </summary>
        public void ExpireAllWaiting()
        {
            lock (_sync)
            {
                foreach (Plan p in All())
                {
                    if (p.State == PlanState.Waiting) Expire(p);
                    else if (p.State == PlanState.Running)
                    {
                        foreach (PlanAction a in p.Actions)
                        {
                            if (a.Outcome != ActionOutcome.Pending) continue;
                            a.Outcome = a.Selected ? ActionOutcome.Failed : ActionOutcome.Deselected;
                            if (a.Selected) a.Reason = PlanText.Cancelled;
                        }
                        p.State = PlanState.Partial;
                        TryWrite(p);
                        Log(p, PlanText.State(p.State));
                    }
                }
            }
        }

        /// <summary>Eine Entscheidung im Verlauf (ohne Inhalte): Programm des Plans, Nummer, Entscheidung, Zahl der Aktionen.</summary>
        internal void Log(Plan p, string decision)
        {
            if (history == null) return;
            try
            {
                history.Append(new McpLogEntry(Now(), p.Client, LogTool, [], null, p.Actions.Count, 0, McpLogEntry.Ok, p.Id, decision));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"PlanStore: log " + e.GetType().Name);
            }
        }

        DateTime Now() => DateTime.SpecifyKind(clock.UtcNow, DateTimeKind.Utc);

        void ExpireIfDue(Plan p)
        {
            if (p.State == PlanState.Waiting && Now() - p.CreatedUtc >= Expiry) Expire(p);
        }

        void Expire(Plan p)
        {
            p.State = PlanState.Expired;
            TryWrite(p);
            Log(p, PlanText.State(p.State));
        }

        void TryWrite(Plan p)
        {
            try { Write(p); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"PlanStore: write " + e.GetType().Name);
            }
        }

        string FileOf(string id) => Path.Combine(Dir, id + Extension);

        static string NewId()
        {
            Span<char> c = stackalloc char[6];
            for (int i = 0; i < c.Length; i++) c[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
            return Prefix + new string(c);
        }

        /// <summary>Alle lesbaren Pläne des Ordners (Dateien mit gültiger Nummer als Name).</summary>
        List<Plan> All()
        {
            var list = new List<Plan>();
            if (!Directory.Exists(Dir)) return list;
            foreach (string f in Directory.EnumerateFiles(Dir, Prefix + @"*" + Extension))
            {
                string id = Path.GetFileNameWithoutExtension(f);
                if (!IsValidId(id)) continue;
                Plan? p = Read(f);
                if (p != null && string.Equals(p.Id, id, StringComparison.Ordinal)) list.Add(p);
            }
            return list;
        }

        void Write(Plan p)
        {
            var actions = new JsonArray();
            foreach (PlanAction a in p.Actions)
            {
                var o = new JsonObject
                {
                    [KKind] = a.Kind,
                    [KData] = a.Data.DeepClone(),
                    [KSelected] = a.Selected,
                    [KOutcome] = a.Outcome.ToString(),
                };
                if (a.Reason != null) o[KReason] = a.Reason;
                actions.Add(o);
            }
            var root = new JsonObject
            {
                [KId] = p.Id,
                [KClient] = p.Client,
                [KCreated] = DateTime.SpecifyKind(p.CreatedUtc, DateTimeKind.Utc).ToString(@"O", CultureInfo.InvariantCulture),
                [KState] = p.State.ToString(),
                [KActions] = actions,
            };
            string file = FileOf(p.Id);
            string tmp = file + @".tmp";
            File.WriteAllText(tmp, McpProtocol.Line(root), Utf8);
            File.Move(tmp, file, overwrite: true);
        }

        /// <summary>Ein Plan aus einer Datei; null, wenn sie fehlt, nicht lesbar oder kein vollständiger Plan ist.</summary>
        static Plan? Read(string file)
        {
            string text;
            try
            {
                if (!File.Exists(file)) return null;
                text = File.ReadAllText(file, Utf8);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"PlanStore: read " + e.GetType().Name);
                return null;
            }
            try
            {
                if (JsonNode.Parse(text, documentOptions: McpProtocol.ParseOptions) is not JsonObject root) return null;
                if (PlanText.Str(root, KId) is not { } id || PlanText.Str(root, KClient) is not { } client
                    || PlanText.Str(root, KCreated) is not { } created
                    || !DateTime.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime utc)
                    || !Enum.TryParse(PlanText.Str(root, KState), out PlanState state) || !Enum.IsDefined(state)
                    || root[KActions] is not JsonArray actions)
                    return null;
                var plan = new Plan { Id = id, Client = client, CreatedUtc = DateTime.SpecifyKind(utc.ToUniversalTime(), DateTimeKind.Utc), State = state };
                foreach (JsonNode? n in actions)
                {
                    if (n is not JsonObject o || PlanText.Str(o, KKind) is not { } kind || o[KData] is not JsonObject data
                        || !Enum.TryParse(PlanText.Str(o, KOutcome), out ActionOutcome outcome) || !Enum.IsDefined(outcome))
                        return null;
                    plan.Actions.Add(new PlanAction
                    {
                        Kind = kind,
                        Data = (JsonObject)data.DeepClone(),
                        Selected = o[KSelected] is not JsonValue sel || !sel.TryGetValue(out bool b) || b,
                        Outcome = outcome,
                        Reason = PlanText.Str(o, KReason),
                    });
                }
                return plan.Actions.Count == 0 ? null : plan;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                return null;
            }
        }
    }
}
