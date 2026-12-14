using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aitri
{
    /// <summary>
    /// Was das Planfenster zeigt, im Hintergrund zusammengestellt (Dateien, Einstellungen, Belegdaten – nie auf dem UI-Thread): die wartenden
    /// Pläne, der gezeigte Plan mit seinem <see cref="PlanStore.Fingerprint"/>, je Aktion Art, „Quelle → Ziel“ (Anzeigeschreibweise, über
    /// <see cref="PlanRunner.Describe"/>) und bei eigenen Übersichten die Vorschau der Tabelle (<see cref="CustomOverviews.Build"/> auf den
    /// Belegdaten der freigegebenen Mandanten) und „Was sich ändert“ (Bausteine alt/neu). Alles, was von einem KI-Programm kommt, erscheint nur
    /// bereinigt (<see cref="DisplayText.Visible"/>).
    /// </summary>
    public sealed partial class PlanWindow
    {
        /// <summary>Ein wartender Plan der Liste links.</summary>
        internal sealed record PlanItem(string Id, string Client, DateTime CreatedUtc, int Count)
        {
            public string Line => L.F("{0} · {1} · {2} Aktionen", Client, Time(CreatedUtc), Count);
        }

        /// <summary>
        /// Eine Zeile der Aktionen: Nummer im Plan, Art, Quelle → Ziel (dazu Quelle und Ziel einzeln für die Zeile unter der Liste), gewählt,
        /// Ergebnis und Vorschau (nur eigene Übersichten).
        /// </summary>
        internal sealed class ActionRow
        {
            public int Index;
            public string Art = "", What = "", Source = "";
            public string? Target;
            public bool Selected = true;
            public ActionOutcome Outcome;
            public string? Reason;
            public OverviewPreview? Preview;
        }

        /// <summary>Vorschau einer Übersicht-Aktion: die Tabelle (oder warum es keine gibt) und die geänderten Bausteine (Baustein, vorher, nachher).</summary>
        internal sealed record OverviewPreview(OverviewResult? Result, string? Missing, IReadOnlyList<string[]> Diff);

        /// <summary>Der gezeigte Plan: Nummer, Programm, Zeit, Stand, Fingerabdruck und Zeilen.</summary>
        internal sealed class Shown
        {
            public string Id = "", Client = "", Fingerprint = "";
            public DateTime CreatedUtc;
            public PlanState State;
            public List<ActionRow> Rows = [];
        }

        /// <summary>Ergebnis eines Lesens: die wartenden Pläne, der gezeigte (null = keiner) und die Hinweise auf inzwischen abgelaufene.</summary>
        internal sealed record Snapshot(IReadOnlyList<PlanItem> Waiting, Shown? Plan, IReadOnlyList<string> Expired);

        static string Time(DateTime utc) => Format.Date(utc, Aitri.Controls.FileColumns.Culture);

        /// <summary>
        /// Liest die wartenden Pläne (abgelaufene werden dabei „abgelaufen“) und stellt <paramref name="want"/> (sonst den ersten) zusammen;
        /// für <paramref name="known"/>, die nicht mehr warten und abgelaufen sind, je ein Hinweis. Thread-Pool.
        /// </summary>
        internal static Snapshot Load(PlanStore store, PlanRunner runner, Func<PlanContext> ctx, Func<Overviews.Data?> data, string? want,
            IReadOnlyList<PlanItem> known)
        {
            IReadOnlyList<Plan> waiting = store.Waiting();
            var items = waiting.Select(p => new PlanItem(p.Id, DisplayText.Visible(p.Client), p.CreatedUtc, p.Actions.Count)).ToList();
            var expired = new List<string>();
            foreach (PlanItem k in known)
            {
                if (items.Any(i => i.Id == k.Id)) continue;
                if (store.Get(k.Id) is { State: PlanState.Expired })
                    expired.Add(L.F("Plan von {0} ({1}) ist abgelaufen und wurde entfernt.", k.Client, Time(k.CreatedUtc)));
            }
            Plan? plan = (want != null ? waiting.FirstOrDefault(p => p.Id == want) : null) ?? waiting.FirstOrDefault();
            return new Snapshot(items, plan == null ? null : Build(plan, runner, ctx, data), expired);
        }

        /// <summary>Den Plan zum Anzeigen: Zeilen über die Aktionsarten, dazu die Vorschau eigener Übersichten. Thread-Pool.</summary>
        internal static Shown Build(Plan plan, PlanRunner runner, Func<PlanContext> ctx, Func<Overviews.Data?> data)
        {
            var shown = new Shown
            {
                Id = plan.Id, Client = DisplayText.Visible(plan.Client), CreatedUtc = plan.CreatedUtc, State = plan.State,
                Fingerprint = PlanStore.Fingerprint(plan),
            };
            PlanContext context = ctx();
            Lazy<(Overviews.Data? Data, string? Missing)> docs = new(() => ReadData(data));
            for (int i = 0; i < plan.Actions.Count; i++)
            {
                PlanAction a = plan.Actions[i];
                PlanActionView v = runner.Describe(a, context);
                string op = Str(a.Data, @"op") ?? v.Detail ?? "";
                string source = DisplayText.Visible(v.Source), target = DisplayText.Visible(v.Target);
                var row = new ActionRow
                {
                    Index = i,
                    Art = Art(a.Kind, op),
                    What = v.Target != null && target.Length > 0 ? source + @" → " + target : source,
                    Source = source,
                    Target = v.Target != null && target.Length > 0 ? target : null,
                    Selected = plan.State != PlanState.Waiting ? a.Selected : true,
                    Outcome = a.Outcome,
                    Reason = a.Reason,
                };
                if (a.Kind == OverviewPlanKind.Name) row.Preview = Preview(a, op, context, docs);
                shown.Rows.Add(row);
            }
            return shown;
        }

        /// <summary>Die Art einer Aktion in Worten (Kopieren, Verschieben, …, Übersicht anlegen/ändern/umbenennen/löschen).</summary>
        static string Art(string kind, string op) => (kind, op) switch
        {
            (FilePlanKind.Name, FilePlanKind.Copy) => L.T("Kopieren"),
            (FilePlanKind.Name, FilePlanKind.Move) => L.T("Verschieben"),
            (FilePlanKind.Name, FilePlanKind.RenameOp) => L.T("Umbenennen"),
            (FilePlanKind.Name, FilePlanKind.Mkdir) => L.T("Ordner anlegen"),
            (FilePlanKind.Name, FilePlanKind.Trash) => L.T("In den Papierkorb"),
            (OverviewPlanKind.Name, OverviewPlanKind.Create) => L.T("Übersicht anlegen"),
            (OverviewPlanKind.Name, OverviewPlanKind.Change) => L.T("Übersicht ändern"),
            (OverviewPlanKind.Name, OverviewPlanKind.RenameOp) => L.T("Übersicht umbenennen"),
            (OverviewPlanKind.Name, OverviewPlanKind.Delete) => L.T("Übersicht löschen"),
            _ => DisplayText.Visible((kind + @" " + op).Trim()),
        };

        static (Overviews.Data?, string?) ReadData(Func<Overviews.Data?> data)
        {
            try
            {
                Overviews.Data? d = data();
                return d == null ? (null, L.T("Ohne freigegebene Belegdaten gibt es keine Vorschau.")) : (d, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Trace.TraceWarning(@"PlanWindow: data " + e.GetType().Name);
                return (null, L.T("Die Belegdaten ließen sich nicht lesen – keine Vorschau."));
            }
        }

        /// <summary>
        /// Vorschau einer Übersicht-Aktion: anlegen/ändern rechnen die vorgeschlagene Beschreibung, umbenennen die vorhandene; ändern und
        /// umbenennen zeigen dazu die geänderten Bausteine; löschen hat keine Vorschau.
        /// </summary>
        static OverviewPreview? Preview(PlanAction a, string op, PlanContext context, Lazy<(Overviews.Data? Data, string? Missing)> docs)
        {
            if (op == OverviewPlanKind.Delete) return null;
            string name = (Str(a.Data, @"name") ?? "").Trim();
            string? newName = Str(a.Data, @"newName")?.Trim();
            OverviewDef? existing = null;
            try
            {
                existing = context.Overviews?.LoadAll().FirstOrDefault(o => o.Def != null && string.Equals(o.Def.Name.Trim(), name, StringComparison.OrdinalIgnoreCase))?.Def;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning(@"PlanWindow: overviews " + e.GetType().Name);
            }
            OverviewDef? def;
            if (op == OverviewPlanKind.RenameOp)
            {
                if (existing == null) return new OverviewPreview(null, L.T("Die Übersicht gibt es nicht mehr."), []);
                def = OverviewStore.Parse(OverviewStore.Serialize(existing), out _);
                if (def != null) def.Name = newName ?? def.Name;
            }
            else
            {
                if (a.Data[@"definition"] is not JsonObject definition) return new OverviewPreview(null, L.T("Die Beschreibung fehlt."), []);
                def = OverviewStore.Parse(definition.ToJsonString(), out string? error);
                if (def == null) return new OverviewPreview(null, error ?? L.T("Die Datei ist keine gültige Übersicht."), []);
                def.Name = op == OverviewPlanKind.Create ? name : newName is { Length: > 0 } ? newName : existing?.Name.Trim() ?? name;
            }
            if (def == null) return null;
            IReadOnlyList<string[]> diff = op != OverviewPlanKind.Create && existing != null ? Diff(existing, def) : [];
            (Overviews.Data? d, string? missing) = docs.Value;
            if (d == null) return new OverviewPreview(null, missing, diff);
            DateOnly today = DateOnly.FromDateTime(DateTime.Today);
            return new OverviewPreview(CustomOverviews.Build(def, d, null, today), null, diff);
        }

        static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>„Was sich ändert“: je Baustein der Beschreibung, der sich unterscheidet, eine Zeile (Baustein, vorher, nachher).</summary>
        internal static IReadOnlyList<string[]> Diff(OverviewDef old, OverviewDef neu)
        {
            if (JsonNode.Parse(OverviewStore.Serialize(old)) is not JsonObject o || JsonNode.Parse(OverviewStore.Serialize(neu)) is not JsonObject n) return [];
            var keys = n.Select(kv => kv.Key).Concat(o.Select(kv => kv.Key)).Distinct(StringComparer.Ordinal);
            var rows = new List<string[]>();
            foreach (string key in keys)
            {
                JsonNode? a = o[key], b = n[key];
                if (JsonNode.DeepEquals(a, b)) continue;
                rows.Add([Block(key), Value(a), Value(b)]);
            }
            return rows;
        }

        /// <summary>Der Name eines Bausteins (JSON-Schlüssel der Beschreibung) in Worten; unbekannt: der Schlüssel selbst.</summary>
        static string Block(string key) => key switch
        {
            @"name" => L.T("Name"),
            @"description" => L.T("Beschreibung"),
            @"source" => L.T("Quelle"),
            @"types" => L.T("Belegtypen"),
            @"clients" => L.T("Mandanten"),
            @"period" => L.T("Zeitraum"),
            @"filters" => L.T("Filter"),
            @"layout" => L.T("Darstellung"),
            @"columns" => L.T("Spalten"),
            @"groupBy" => L.T("Gruppierung"),
            @"columnsBy" => L.T("Spalten nach"),
            @"measures" => L.T("Kennzahlen"),
            @"sort" => L.T("Sortierung"),
            @"totals" => L.T("Summen zeigen"),
            @"format" => L.T("Format"),
            _ => DisplayText.Visible(key),
        };

        const int MaxValue = 300;

        static string Value(JsonNode? v)
        {
            if (v == null) return @"—";
            string text = v is JsonValue jv && jv.TryGetValue(out string? s) ? s : v.ToJsonString(Relaxed);
            text = DisplayText.Visible(text);
            return text.Length <= MaxValue ? text : text.Substring(0, MaxValue - 1) + @"…";
        }

        static string? Str(JsonObject data, string key) => data[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;

        /// <summary>Das Ergebnis einer Aktion in Worten (vor dem Ausführen: leer bzw. „abgewählt“; während: „läuft …“).</summary>
        internal static string StateText(ActionRow r, bool running)
        {
            string reason = DisplayText.Visible(r.Reason);
            return r.Outcome switch
            {
                ActionOutcome.Done => L.T("ausgeführt"),
                ActionOutcome.Skipped => reason.Length > 0 ? L.F("übersprungen: {0}", reason) : L.T("übersprungen"),
                ActionOutcome.Failed => reason.Length > 0 ? L.F("fehlgeschlagen: {0}", reason) : L.T("fehlgeschlagen"),
                ActionOutcome.Deselected => L.T("abgewählt"),
                _ => !r.Selected ? L.T("abgewählt") : running ? L.T("läuft …") : "",
            };
        }
    }
}
