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

        /// <summary>Höchstens so viele wartende Pläne je Programm und insgesamt; darüber lehnt <see cref="Add"/> ab (<see cref="PlanLimitException"/>).</summary>
        public const int MaxWaitingPerClient = 20, MaxWaitingTotal = 50;

        /// <summary>Entschiedene Pläne (erledigt, abgelehnt, teilweise, abgelaufen), die älter sind, löscht <see cref="ExpireAllWaiting"/>.</summary>
        public static readonly TimeSpan KeepFinished = TimeSpan.FromDays(30);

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

        /// <summary>
        /// Legt einen wartenden Plan an (mindestens eine, höchstens <see cref="MaxActions"/> Aktionen) und meldet ihn über <see cref="Added"/>.
        /// Warten schon <see cref="MaxWaitingPerClient"/> Pläne dieses Programms oder <see cref="MaxWaitingTotal"/> insgesamt:
        /// <see cref="PlanLimitException"/>.
        /// </summary>
        public Plan Add(string client, IReadOnlyList<PlanAction> actions)
        {
            ArgumentNullException.ThrowIfNull(client);
            ArgumentNullException.ThrowIfNull(actions);
            if (actions.Count == 0 || actions.Count > MaxActions)
                throw new ArgumentException(L.F("Ein Plan hat 1 bis {0} Aktionen.", MaxActions.ToString(@"N0", CultureInfo.CurrentCulture)), nameof(actions));
            var plan = new Plan { Client = client, CreatedUtc = Now(), State = PlanState.Waiting, Actions = actions.ToList() };
            lock (_sync)
            {
                if (LimitReached(client)) throw new PlanLimitException();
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

        /// <summary>
        /// Die wartenden Pläne, älteste zuerst; abgelaufene werden dabei auf <see cref="PlanState.Expired"/> gesetzt. Liest von jeder Datei zuerst
        /// nur den Kopf (Nummer, Programm, Zeit und Stand stehen vor den Aktionen): entschiedene Pläne werden dabei nie ganz gelesen.
        /// </summary>
        public IReadOnlyList<Plan> Waiting()
        {
            lock (_sync)
            {
                var list = new List<Plan>();
                foreach (Plan p in All(s => s == PlanState.Waiting))
                {
                    ExpireIfDue(p);
                    if (p.State == PlanState.Waiting) list.Add(p);
                }
                return list.OrderBy(p => p.CreatedUtc).ThenBy(p => p.Id, StringComparer.Ordinal).ToList();
            }
        }

        /// <summary>Ist die Grenze der wartenden Pläne für dieses Programm (oder insgesamt) erreicht? Liest nur die Köpfe der Dateien.</summary>
        public bool LimitReached(string client)
        {
            ArgumentNullException.ThrowIfNull(client);
            lock (_sync)
            {
                int total = 0, mine = 0;
                foreach ((string _, PlanHeader h) in Headers())
                {
                    if (h.State != PlanState.Waiting || Now() - h.CreatedUtc >= Expiry) continue;
                    total++;
                    if (string.Equals(h.Client, client, StringComparison.Ordinal)) mine++;
                }
                return total >= MaxWaitingTotal || mine >= MaxWaitingPerClient;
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
                PurgeFinished();
                foreach (Plan p in All(s => s is PlanState.Waiting or PlanState.Running))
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

        /// <summary>Die Plan-Dateien des Ordners (gültige Nummer als Name).</summary>
        IEnumerable<string> Files()
        {
            if (!Directory.Exists(Dir)) yield break;
            foreach (string f in Directory.EnumerateFiles(Dir, Prefix + @"*" + Extension))
                if (IsValidId(Path.GetFileNameWithoutExtension(f))) yield return f;
        }

        /// <summary>
        /// Die lesbaren Pläne des Ordners, deren Stand <paramref name="want"/> erfüllt. Eine Datei, deren Kopf (<see cref="ReadHeader"/>) einen
        /// anderen Stand nennt, wird nicht ganz gelesen; ohne lesbaren Kopf wird sie ganz gelesen und danach geprüft.
        /// </summary>
        List<Plan> All(Func<PlanState, bool> want)
        {
            var list = new List<Plan>();
            foreach (string f in Files())
            {
                string id = Path.GetFileNameWithoutExtension(f);
                if (ReadHeader(f) is { } h && !want(h.State)) continue;
                Plan? p = Read(f);
                if (p != null && want(p.State) && string.Equals(p.Id, id, StringComparison.Ordinal)) list.Add(p);
            }
            return list;
        }

        /// <summary>Die lesbaren Köpfe aller Plan-Dateien (ohne die Aktionen); eine Datei ohne lesbaren Kopf wird ganz gelesen.</summary>
        List<(string File, PlanHeader Header)> Headers()
        {
            var list = new List<(string, PlanHeader)>();
            foreach (string f in Files())
            {
                string id = Path.GetFileNameWithoutExtension(f);
                PlanHeader? h = ReadHeader(f);
                if (h == null && Read(f) is { } p) h = new PlanHeader(p.Id, p.Client, p.CreatedUtc, p.State);
                if (h is { } ok && string.Equals(ok.Id, id, StringComparison.Ordinal)) list.Add((f, ok));
            }
            return list;
        }

        /// <summary>
        /// Löscht die Dateien entschiedener Pläne (erledigt, abgelehnt, teilweise, abgelaufen), die vor mehr als <see cref="KeepFinished"/>
        /// angelegt wurden; <c>get_plan</c> meldet sie danach „nicht gefunden“. Wartende und laufende bleiben, kaputte Dateien auch.
        /// </summary>
        void PurgeFinished()
        {
            foreach ((string file, PlanHeader h) in Headers())
            {
                if (h.State is PlanState.Waiting or PlanState.Running || Now() - h.CreatedUtc < KeepFinished) continue;
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning(@"PlanStore: purge " + e.GetType().Name);
                }
            }
        }

        /// <summary>Nummer, Programm, Zeit und Stand eines Plans – was <see cref="Write"/> vor die Aktionen schreibt.</summary>
        internal readonly record struct PlanHeader(string Id, string Client, DateTime CreatedUtc, PlanState State);

        /// <summary>Größe des Dateianfangs, in dem <see cref="ReadHeader"/> den Kopf sucht.</summary>
        const int HeaderBytes = 4096;

        /// <summary>
        /// Liest nur den Anfang der Datei (<see cref="HeaderBytes"/>) und daraus Nummer, Programm, Zeit und Stand. Null, wenn der Kopf dort
        /// nicht vollständig vor den Aktionen steht (etwa bei anderer Reihenfolge) – dann liest der Aufrufer die ganze Datei; das Format bleibt
        /// also unverändert und frei lesbar.
        /// </summary>
        internal static PlanHeader? ReadHeader(string file)
        {
            byte[] buf = new byte[HeaderBytes];
            int n = 0;
            try
            {
                using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                int r;
                while (n < buf.Length && (r = fs.Read(buf, n, buf.Length - n)) > 0) n += r;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            try
            {
                var reader = new Utf8JsonReader(buf.AsSpan(0, n), isFinalBlock: n < buf.Length, state: default);
                string? id = null, client = null, created = null, state = null;
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
                while (reader.Read())
                {
                    if (reader.TokenType != JsonTokenType.PropertyName || reader.CurrentDepth != 1) return null;
                    string key = reader.GetString()!;
                    if (key == KActions) break;
                    if (!reader.Read()) return null;
                    if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray) return null;
                    if (reader.TokenType != JsonTokenType.String) continue;
                    string v = reader.GetString()!;
                    if (key == KId) id = v;
                    else if (key == KClient) client = v;
                    else if (key == KCreated) created = v;
                    else if (key == KState) state = v;
                }
                if (id == null || client == null || created == null || state == null
                    || !DateTime.TryParse(created, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime utc)
                    || !Enum.TryParse(state, out PlanState st) || !Enum.IsDefined(st))
                    return null;
                return new PlanHeader(id, client, DateTime.SpecifyKind(utc.ToUniversalTime(), DateTimeKind.Utc), st);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException)
            {
                return null;
            }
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

    /// <summary>Zu viele offene Pläne (<see cref="PlanStore.MaxWaitingPerClient"/> je Programm bzw. <see cref="PlanStore.MaxWaitingTotal"/> insgesamt).</summary>
    public sealed class PlanLimitException() : InvalidOperationException(L.T("Zu viele offene Pläne – erst in ai.TRI entscheiden."));
}
