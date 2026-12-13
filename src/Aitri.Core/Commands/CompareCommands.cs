using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der Ordnervergleich (Konzept 5.5) als Befehl. <c>compare.folders</c> „Ordner vergleichen“ (Commander Umschalt+F2, Mac Cmd+Umschalt+K):
    /// vergleicht die Ordner der aktiven Tabs beider Panels – nur, wenn beide Ordner-Tabs sind. Erst das Optionen-Overlay mit den gemerkten
    /// Optionen (<see cref="IUiHost.AskCompareAsync"/>, merkt die Wahl in <see cref="AppSettings.Compare"/>), dann die Vergleichsansicht über
    /// beiden Panels (<see cref="IUiHost.ShowCompareAsync"/>); der Befehl wartet nicht auf das Ende des Vergleichs.
    /// </summary>
    public static class CompareCommands
    {
        const string CompareCat = "Vergleich";

        public static void Register(CommandRegistry r)
        {
            r.Add(new CommandDef(@"compare.folders", "Ordner vergleichen", CompareCat, Keywords: "vergleich unterschiede abgleich synchron differenz"),
                c => WhyNot(c) == null, RunAsync, WhyNot);
        }

        /// <summary>Null = geht; sonst der Grund (nur Speicher).</summary>
        public static string? WhyNot(CommandContext c)
            => c.Ws.Left.Active.IsList || c.Ws.Right.Active.IsList ? L.T("Vergleichen geht nur mit zwei Ordnern.") : null;

        static async Task RunAsync(CommandContext c)
        {
            string left = c.Ws.Left.Active.Path, right = c.Ws.Right.Active.Path;
            AppSettings settings = c.Services.Settings;
            if (await c.Ui.AskCompareAsync(settings.Compare ?? new CompareSettings()) is not { } o) return;
            await c.Ui.ShowCompareAsync(left, right, o);
        }
    }
}
