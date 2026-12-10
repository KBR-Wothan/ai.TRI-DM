using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Benennt mehrere Einträge gemeinsam um (je Paar From → To im selben Ordner) – auch Tausch (a→b, b→a), Ringe (a→b→c→a), Ketten und
    /// reine Groß-/Kleinschreibung. Ablauf: Einträge, deren jetziger Name das Ziel eines <b>anderen</b> ist, bekommen zuerst einen eindeutigen
    /// Zwischennamen „.&lt;Name&gt;.&lt;8 hex&gt;.aitri-ren“ im selben Ordner; danach geht jeder auf sein Ziel. Nichts wird ersetzt.
    /// <para>
    /// Scheitert ein Schritt oder wird abgebrochen, werden alle erfolgten Umbenennungen in umgekehrter Reihenfolge zurückgenommen – alle
    /// Einträge haben dann wieder ihren Ursprungsnamen. Gelingt auch das für einen Eintrag nicht, bleibt er, wo er ist (Zwischenname oder Ziel),
    /// und <see cref="StrandedIssues"/> nennt ihn mit seinem Ursprungsnamen; verloren geht nichts.
    /// </para>
    /// Benutzt von <see cref="RenameJob"/> und von <see cref="UndoJob"/> (alle Renamed-Schritte einer Aktion gemeinsam).
    /// Greift auf das Dateisystem zu – nicht auf dem UI-Thread.
    /// </summary>
    internal sealed class RenameBatch
    {
        /// <summary>Ende der Zwischennamen (technisch, nicht übersetzt).</summary>
        internal const string TempSuffix = ".aitri-ren";

        const int MaxNameLength = 255;
        const int TempOverhead = 1 + 1 + 8;   // „.“ vorn, „.“ vor der Kennung, 8 hex – dazu TempSuffix

        readonly IFileSystem _fs;
        readonly (string From, string To)[] _pairs;
        readonly string[] _current;

        public RenameBatch(IFileSystem fs, IReadOnlyList<(string From, string To)> pairs)
        {
            _fs = fs;
            _pairs = pairs.ToArray();
            _current = _pairs.Select(p => p.From).ToArray();
        }

        public int Count => _pairs.Length;

        /// <summary>Wo der Eintrag <paramref name="i"/> jetzt liegt.</summary>
        public string Current(int i) => _current[i];

        /// <summary>Steht der Eintrag <paramref name="i"/> an seinem Ziel?</summary>
        public bool Arrived(int i) => string.Equals(_current[i], _pairs[i].To, StringComparison.Ordinal);

        /// <summary>Liegt nach einem gescheiterten Lauf noch ein Eintrag woanders als an seinem Ursprungsort?</summary>
        public bool AnyStranded => Enumerable.Range(0, _pairs.Length).Any(i => !string.Equals(_current[i], _pairs[i].From, StringComparison.Ordinal));

        /// <summary>Je Eintrag, der nicht an seinem Ursprungsort liegt: wo er ist, mit seinem Ursprungsnamen.</summary>
        public IEnumerable<JobIssue> StrandedIssues()
        {
            for (int i = 0; i < _pairs.Length; i++)
            {
                if (string.Equals(_current[i], _pairs[i].From, StringComparison.Ordinal)) continue;
                yield return new JobIssue(_current[i], L.F("Konnte nicht zurückbenannt werden – ursprünglicher Name: {0}", FsPath.Name(_pairs[i].From)));
            }
        }

        /// <summary>
        /// Ein Durchgang. Null = alle am Ziel. Sonst der Fehler, mit dem Pfad, an dem der Eintrag vor dem Durchgang lag; alles Erfolgte ist dann
        /// zurückgenommen (soweit möglich, siehe <see cref="AnyStranded"/>). Abbruch über <paramref name="ct"/> zwischen zwei Schritten: erst
        /// zurücknehmen, dann <see cref="OperationCanceledException"/>. <paramref name="arrived"/> zählt die am Ziel angekommenen Einträge.
        /// </summary>
        public FsException? TryRun(CancellationToken ct, Action<int>? arrived = null)
        {
            if (AnyStranded) throw new InvalidOperationException(nameof(AnyStranded));      // nur von vorn, nie nach liegengebliebenen Einträgen
            var log = new List<(int Index, string From, string To)>();
            int at = 0;
            try
            {
                // Ziele, die jetzt noch ein anderer Eintrag der Liste belegt: dieser bekommt zuerst einen Zwischennamen
                var wanted = new Dictionary<string, int>(_fs.NameComparer);
                for (int i = 0; i < _pairs.Length; i++) wanted[FsPath.Normalize(_pairs[i].To)] = i;
                for (int i = 0; i < _pairs.Length; i++)
                {
                    if (!wanted.TryGetValue(FsPath.Normalize(_pairs[i].From), out int other) || other == i) continue;
                    at = i;
                    Step(i, FreeTempPath(_pairs[i].From), log, ct);
                }
                int count = 0;
                for (int i = 0; i < _pairs.Length; i++)
                {
                    at = i;
                    Step(i, _pairs[i].To, log, ct);
                    arrived?.Invoke(++count);
                }
                return null;
            }
            catch (Exception e)
            {
                Rollback(log);
                if (e is OperationCanceledException) throw;
                string where = _pairs.Length > 0 ? _pairs[at].From : "";
                if (JobErrors.Classify(e, where) is { } fe) return new FsException(fe.Error, where, fe.Message);
                throw;
            }
        }

        /// <summary>
        /// Im Auftrag: ein Durchgang; scheitert er (alles zurückgenommen), die übliche Rückfrage – Wiederholen beginnt neu, Überspringen
        /// lässt alle Einträge, wie sie sind (Issue), Abbrechen beendet den Auftrag. Blieb beim Zurücknehmen etwas liegen, wird nicht gefragt:
        /// Fehler und liegengebliebene Einträge stehen in den Issues (liegengebliebene auch bei Abbruch oder einer unerwarteten Ausnahme,
        /// die danach weitergegeben wird). True = alle am Ziel.
        /// </summary>
        public async Task<bool> RunAsync(Job job, JobContext ctx, JobErrors errors, Action<int>? arrived = null)
        {
            while (true)
            {
                FsException? failure;
                try
                {
                    failure = TryRun(ctx.Token, arrived);
                }
                catch (Exception)
                {
                    // Abbruch oder unerwarteter Fehler: liegengebliebene Einträge trotzdem nennen
                    foreach (JobIssue issue in StrandedIssues()) job.AddIssue(issue);
                    throw;
                }
                if (failure == null) return true;
                if (AnyStranded)
                {
                    job.AddIssue(new JobIssue(failure.Path, failure.Message));
                    foreach (JobIssue issue in StrandedIssues()) job.AddIssue(issue);
                    return false;
                }
                if (!await errors.HandleAsync(failure.Path, failure).ConfigureAwait(false)) return false;
            }
        }

        /// <summary>Ein Schritt: nie über einen vorhandenen Eintrag (außer sich selbst bei anderer Groß-/Kleinschreibung).</summary>
        void Step(int i, string to, List<(int Index, string From, string To)> log, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            string from = _current[i];
            if (!_fs.NameComparer.Equals(FsPath.Normalize(from), FsPath.Normalize(to)) && _fs.Stat(to) != null) throw JobErrors.AlreadyExists(to);
            _fs.Rename(from, to, replace: false);
            _current[i] = to;
            log.Add((i, from, to));
        }

        /// <summary>
        /// Nimmt die erfolgten Schritte rückwärts zurück. Ein Schritt, der scheitert (gleich womit), lässt seinen Eintrag liegen; dessen frühere
        /// Schritte werden dann übersprungen (er liegt nicht mehr dort, wo sie ihn hingebracht hatten), alle anderen trotzdem versucht. Die erste
        /// Ausnahme, die kein Dateifehler ist, wird erst danach weitergegeben.
        /// </summary>
        void Rollback(List<(int Index, string From, string To)> log)
        {
            Exception? unexpected = null;
            for (int k = log.Count - 1; k >= 0; k--)
            {
                var (i, from, to) = log[k];
                if (!string.Equals(_current[i], to, StringComparison.Ordinal)) continue;
                try
                {
                    _fs.Rename(to, from, replace: false);
                    _current[i] = from;
                }
                catch (Exception e)
                {
                    // bleibt, wo er ist – StrandedIssues nennt ihn
                    if (JobErrors.Classify(e, to) == null) unexpected ??= e;
                }
            }
            if (unexpected != null) ExceptionDispatchInfo.Capture(unexpected).Throw();
        }

        /// <summary>Freier Zwischenname „.&lt;Name&gt;.&lt;8 hex&gt;.aitri-ren“ neben <paramref name="path"/> (ein zu langer Name wird gekürzt).</summary>
        string FreeTempPath(string path)
        {
            string dir = FsPath.Parent(path) ?? throw new FsException(FsError.Other, path, L.T("Ein Laufwerk kann nicht umbenannt werden."));
            string name = FsPath.Name(path);
            int room = MaxNameLength - TempOverhead - TempSuffix.Length;
            if (name.Length > room) name = name.Substring(0, char.IsHighSurrogate(name[room - 1]) ? room - 1 : room);
            for (int attempt = 0; ; attempt++)
            {
                string temp = FsPath.Combine(dir, "." + name + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + TempSuffix);
                if (_fs.Stat(temp) == null) return temp;
                if (attempt == 10) throw JobErrors.AlreadyExists(temp);
            }
        }
    }
}
