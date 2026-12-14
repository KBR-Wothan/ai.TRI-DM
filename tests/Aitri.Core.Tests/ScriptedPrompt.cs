using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Rückfragen für Auftragstests: zeichnet jede Frage auf und antwortet nach Skript. Ohne Skript gilt eine Frage als
    /// unerwartet und wirft – der Auftrag endet dann als Failed, was der Test bemerkt.
    /// </summary>
    public sealed class ScriptedPrompt : IJobPrompt
    {
        readonly object _lock = new();
        readonly List<ConflictInfo> _conflicts = new();
        readonly List<ErrorInfo> _errors = new();
        readonly List<long> _lowSpace = new();
        readonly List<JobQuestion> _questions = new();

        public Func<ConflictInfo, Task<ConflictAnswer>> OnConflict { get; set; } = c => throw new InvalidOperationException("Unerwartete Konfliktfrage: " + c.TargetPath);
        public Func<ErrorInfo, Task<ErrorAnswer>> OnError { get; set; } = e => throw new InvalidOperationException("Unerwartete Fehlerfrage: " + e.Path + " " + e.Message);
        public Func<long, Task<bool>> OnLowSpace { get; set; } = m => throw new InvalidOperationException("Unerwartete Platzfrage: " + m);
        public Func<JobQuestion, Task<bool>> OnQuestion { get; set; } = q => throw new InvalidOperationException("Unerwartete Frage: " + q.Message);

        public IReadOnlyList<ConflictInfo> Conflicts { get { lock (_lock) return _conflicts.ToArray(); } }
        public IReadOnlyList<ErrorInfo> Errors { get { lock (_lock) return _errors.ToArray(); } }
        public IReadOnlyList<long> LowSpace { get { lock (_lock) return _lowSpace.ToArray(); } }
        public IReadOnlyList<JobQuestion> Questions { get { lock (_lock) return _questions.ToArray(); } }

        public ScriptedPrompt Conflict(ConflictChoice choice, bool forAll = false, string? newName = null)
        {
            OnConflict = _ => Task.FromResult(new ConflictAnswer(choice, forAll, newName));
            return this;
        }

        /// <summary>Antworten der Reihe nach; die letzte gilt für alle weiteren Fehler.</summary>
        public ScriptedPrompt Error(params ErrorAnswer[] answers)
        {
            int i = 0;
            OnError = _ => Task.FromResult(answers[Math.Min(i++, answers.Length - 1)]);
            return this;
        }

        public ScriptedPrompt Space(bool go)
        {
            OnLowSpace = _ => Task.FromResult(go);
            return this;
        }

        public ScriptedPrompt Question(bool yes)
        {
            OnQuestion = _ => Task.FromResult(yes);
            return this;
        }

        public Task<ConflictAnswer> AskConflictAsync(Job j, ConflictInfo c)
        {
            lock (_lock) _conflicts.Add(c);
            return OnConflict(c);
        }

        public Task<ErrorAnswer> AskErrorAsync(Job j, ErrorInfo e)
        {
            lock (_lock) _errors.Add(e);
            return OnError(e);
        }

        public Task<bool> AskLowSpaceAsync(Job j, long missingBytes)
        {
            lock (_lock) _lowSpace.Add(missingBytes);
            return OnLowSpace(missingBytes);
        }

        public Task<bool> AskYesNoAsync(Job j, JobQuestion q)
        {
            lock (_lock) _questions.Add(q);
            return OnQuestion(q);
        }
    }
}
