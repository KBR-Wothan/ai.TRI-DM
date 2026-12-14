using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Ein Auftrag, der wissen will, welche Dateifehler <see cref="AutoSkipPrompt"/> für ihn übersprungen hat (z. B. um seinem Ergebnis einen
    /// Grund ohne Pfad zu geben – <see cref="ErrorInfo.Error"/> statt der Meldung des Systems, die Pfade nennt). Läuft auf dem Thread des Auftrags.
    /// </summary>
    public interface ISkippedErrors
    {
        void Skipped(ErrorInfo e);
    }

    /// <summary>
    /// Rückfragen ohne Nutzer (Warteschlange der MCP-Pläne im Infobereich, Konzept 5.6.2): ein Konflikt wird übersprungen (nie überschrieben,
    /// nie umbenannt), ein Fehler übersprungen (nur diese Datei; ein <see cref="ISkippedErrors"/>-Auftrag erfährt ihn), zu wenig Platz heißt
    /// „nicht beginnen“, Ja/Nein-Fragen werden mit Nein beantwortet.
    /// </summary>
    public sealed class AutoSkipPrompt : IJobPrompt
    {
        public Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c) => Task.FromResult(new ConflictAnswer(ConflictChoice.Skip, false));

        public Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e)
        {
            (j as ISkippedErrors)?.Skipped(e);
            return Task.FromResult(ErrorAnswer.Skip);
        }

        public Task<bool> AskLowSpaceAsync(Job j, long missingBytes) => Task.FromResult(false);

        public Task<bool> AskYesNoAsync(Job j, JobQuestion q) => Task.FromResult(false);
    }
}
