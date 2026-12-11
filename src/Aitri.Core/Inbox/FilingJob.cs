using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Freigabe in der Vorschlagsliste als Auftrag der Warteschlange (Konzept 5.8): legt die Zeilen über <see cref="Filer"/> ab – eine
    /// Rückgängig-Aktion mit dem Jobnamen als Herkunft, Strg+Z im Hauptfenster. Zeilen, die nicht abgelegt wurden (oder schon im Archiv
    /// liegen), stehen in den Issues; alle Ergebnisse in <see cref="Outcomes"/>. Fragt nichts nach: eine Zeile, die scheitert, bleibt in der
    /// Vorschlagsliste, die anderen laufen weiter.
    /// </summary>
    public sealed class FilingJob : Job
    {
        readonly Filer _filer;
        readonly FileRow[] _rows;
        readonly string _jobName;
        IReadOnlyList<FileOutcome> _outcomes = Array.Empty<FileOutcome>();

        public FilingJob(Filer f, IReadOnlyList<FileRow> rows, string jobName)
        {
            ArgumentNullException.ThrowIfNull(f);
            ArgumentNullException.ThrowIfNull(rows);
            ArgumentNullException.ThrowIfNull(jobName);
            _filer = f;
            _rows = rows.ToArray();
            _jobName = jobName;
        }

        /// <summary>„{Job}: 1 Beleg ablegen“ bzw. „{Job}: {n} Belege ablegen“ (Einzahl und Mehrzahl als eigene Texte, wie R47).</summary>
        public override string Title => _rows.Length == 1 ? L.F("{0}: 1 Beleg ablegen", _jobName) : L.F("{0}: {1} Belege ablegen", _jobName, _rows.Length);

        /// <summary>Ein Ergebnis je Zeile, sobald der Auftrag fertig ist (vorher leer).</summary>
        public IReadOnlyList<FileOutcome> Outcomes => Volatile.Read(ref _outcomes);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IReadOnlyList<FileOutcome> result = await _filer.FileAsync(_rows, _jobName, ctx, ctx.Token).ConfigureAwait(false);
            Volatile.Write(ref _outcomes, result);
            foreach (FileOutcome o in result)
            {
                if (o.AlreadyInArchive) AddIssue(new JobIssue(o.Entry.File, L.F("Bereits im Archiv: {0}", o.FinalPath ?? "")));
                else if (o.Problem != null) AddIssue(new JobIssue(o.FinalPath ?? o.Entry.File, o.Problem));
            }
        }
    }
}
