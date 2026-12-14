using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Stand eines Plans (Konzept 5.6.5): wartet auf Bestätigung, läuft, ausgeführt (alle gewählten Aktionen erledigt), teilweise, abgelehnt,
    /// abgelaufen (24 h oder Ende des Infobereichs).
    /// </summary>
    public enum PlanState { Waiting, Running, Done, Partial, Rejected, Expired }

    /// <summary>Ergebnis einer Aktion: offen, ausgeführt, übersprungen (mit Grund), abgewählt, fehlgeschlagen (Grund ohne vollständige Pfade).</summary>
    public enum ActionOutcome { Pending, Done, Skipped, Deselected, Failed }

    /// <summary>
    /// Eine Aktion eines Plans: ihre Art (<see cref="IPlanActionKind.Kind"/>), ihre Daten (nur die Art liest sie; technische Schlüssel),
    /// ob sie im Planfenster angehakt ist, und ihr Ergebnis.
    /// </summary>
    public sealed class PlanAction
    {
        public string Kind = "";
        public JsonObject Data = new();
        public bool Selected = true;
        public ActionOutcome Outcome;
        public string? Reason;
    }

    /// <summary>Ein Plan eines KI-Programms: Nummer (<c>P-</c> + 6 Zeichen), Programm aus der Anmeldung, Zeit des Vorschlags, Stand, Aktionen.</summary>
    public sealed class Plan
    {
        public string Id = "";
        public string Client = "";
        public DateTime CreatedUtc;
        public PlanState State;
        public List<PlanAction> Actions = [];
    }

    /// <summary>
    /// Eine Aktion zum Anzeigen (Planfenster, <c>get_plan</c>): Art, Quelle, Ziel und eine Zusatzangabe (z. B. die Operation) – nur in
    /// Anzeigeschreibweise, nie vollständige Pfade.
    /// </summary>
    public sealed record PlanActionView(string Kind, string Source, string? Target, string? Detail);

    /// <summary>
    /// Was Prüfung und Ausführung brauchen – je Aufruf frisch (aus den eben gelesenen Einstellungen): die Freigaben, die Plattform, die eigenen
    /// Übersichten (null = keine) und die Einstellungen (Belegdaten, Schalter „Übersichten über MCP“).
    /// </summary>
    public sealed record PlanContext(ShareGuard Guard, IPlatform Platform, OverviewStore? Overviews, McpSettings Settings);

    /// <summary>
    /// Eine Art von Aktionen (Konzept 5.6.6): Stand 5 liefert „Datei“ (<see cref="FilePlanKind"/>) und „eigene Übersicht“
    /// (<see cref="OverviewPlanKind"/>); Ausbaustufe C fügt nur weitere Arten hinzu – <see cref="PlanRunner"/>, <see cref="PlanStore"/> und
    /// <c>get_plan</c> kennen keine Art im Einzelnen.
    /// </summary>
    public interface IPlanActionKind
    {
        string Kind { get; }

        /// <summary>
        /// Prüft eine Aktion – beim Vorschlag und erneut vor dem Ausführen (dann auch gegen den Stand des Vorschlags). Übersetzter Grund ohne
        /// vollständige Pfade, oder null = in Ordnung. Wirft nicht.
        /// </summary>
        string? Check(PlanAction a, PlanContext ctx);

        /// <summary>
        /// Nach bestandener Prüfung beim Vorschlag: hält in <see cref="PlanAction.Data"/> fest, wogegen später geprüft wird (aufgelöste Pfade,
        /// Stempel, Stand einer Übersicht). Standard: nichts.
        /// </summary>
        void Prepare(PlanAction a, PlanContext ctx)
        {
        }

        PlanActionView Describe(PlanAction a, PlanContext ctx);

        /// <summary>Führt die gewählten Aktionen dieser Art aus und setzt je Aktion <see cref="PlanAction.Outcome"/> und <see cref="PlanAction.Reason"/>.</summary>
        Task ExecuteAsync(Plan plan, IReadOnlyList<PlanAction> chosen, PlanContext ctx, CancellationToken ct);
    }

    /// <summary>Gemeinsame Texte und Namen der Pläne.</summary>
    internal static class PlanText
    {
        /// <summary>Herkunft im Rückgängig-Journal und im Verlauf der Übersichten: „MCP: {Programm}“ (technisch, nicht übersetzt).</summary>
        public static string Origin(string client) => @"MCP: " + client;

        public static string Changed => L.T("Seit dem Vorschlag geändert");

        public static string TargetTaken => L.T("Ziel ist belegt – nichts überschrieben");

        public static string Cancelled => L.T("Abgebrochen – nicht ausgeführt");

        public static string State(PlanState s) => s switch
        {
            PlanState.Waiting => @"waiting",
            PlanState.Running => @"running",
            PlanState.Done => @"done",
            PlanState.Partial => @"partial",
            PlanState.Rejected => @"rejected",
            _ => @"expired",
        };

        public static string Outcome(ActionOutcome o) => o switch
        {
            ActionOutcome.Done => @"done",
            ActionOutcome.Skipped => @"skipped",
            ActionOutcome.Deselected => @"deselected",
            ActionOutcome.Failed => @"failed",
            _ => @"pending",
        };

        /// <summary>Text eines Datenfelds (null, wenn es fehlt oder kein Text ist).</summary>
        public static string? Str(JsonObject data, string key)
            => data[key] is JsonValue v && v.TryGetValue(out string? s) ? s : null;
    }
}
