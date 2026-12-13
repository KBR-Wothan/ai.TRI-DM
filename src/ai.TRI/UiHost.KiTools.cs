using System;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Oberfläche, Teil KI-Werkzeuge von Stand 4.1 (Konzept 5.7a): Zusammenfassen, Ordner aufräumen, Fehler erklären – gestartet über die
    /// Befehle aus <see cref="KiCommands"/>. Ablauf, Rückfrage (nur über <see cref="KiUi.SendAsync"/>) und Dialoge folgen in den nächsten Schritten.
    /// </summary>
    public sealed partial class UiHost
    {
        /// <summary>Führt ein KI-Werkzeug aus (UI-Thread); Datei- und Netzzugriffe nur im Hintergrund.</summary>
        public Task RunKiToolAsync(KiTool tool) => tool switch
        {
            KiTool.Summarize => SummarizeAsync(),
            KiTool.Organize => OrganizeAsync(),
            KiTool.ExplainError => ExplainLastErrorAsync(),
            _ => throw new ArgumentOutOfRangeException(nameof(tool)),
        };

        // Platzhalter: Zusammenfassen (Task 2), Ordner aufräumen (Task 5), Fehler erklären (Task 6)
        Task SummarizeAsync() => throw new NotImplementedException(@"ki.summarize");
        Task OrganizeAsync() => throw new NotImplementedException(@"ki.organize");
        Task ExplainLastErrorAsync() => throw new NotImplementedException(@"ki.explainError");
    }
}
