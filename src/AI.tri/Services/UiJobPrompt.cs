using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Rückfragen der Aufträge an den Nutzer. Vorläufige Fassung, bis die Dialoge der Dateioperationen da sind: antwortet ohne Dialog
    /// so, dass nie etwas zerstört wird – Konflikt: überspringen, Fehler: Auftrag abbrechen, zu wenig Platz: nicht beginnen.
    /// </summary>
    public sealed class UiJobPrompt : IJobPrompt
    {
        public Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c)
            => Task.FromResult(new ConflictAnswer(ConflictChoice.Skip, ForAll: false));

        public Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e) => Task.FromResult(ErrorAnswer.Abort);

        public Task<bool> AskLowSpaceAsync(Job j, long missingBytes) => Task.FromResult(false);
    }
}
