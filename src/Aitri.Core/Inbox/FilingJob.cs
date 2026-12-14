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
        IReadOnlyList<PathChange> _changes = Array.Empty<PathChange>();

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

        /// <summary>
        /// Nach dem Lauf: je abgelegter Beleg der Pfad im Transferordner → endgültiger Pfad im Archiv, damit offene Listen-Tabs folgen; ein
        /// Beleg, der schon im Archiv lag, ist im Transferordner weg (<c>To</c> = null). Auch ein abgelegter Beleg, dessen Vermerk nicht ganz gelang („Abgelegt, aber nicht alles vermerkt“), steht darin – die Datei ist schon verschoben. Zeilen ohne Ziel (nicht abgelegt) fehlen.
        /// </summary>
        public override IReadOnlyList<PathChange> PathChanges => Volatile.Read(ref _changes);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IReadOnlyList<FileOutcome> result = await _filer.FileAsync(_rows, _jobName, ctx, ctx.Token).ConfigureAwait(false);
            Volatile.Write(ref _outcomes, result);
            var changes = new List<PathChange>();
            foreach (FileOutcome o in result)
            {
                if (o.AlreadyInArchive) changes.Add(new PathChange(o.Entry.File, null));
                else if (o.FinalPath != null) changes.Add(new PathChange(o.Entry.File, o.FinalPath));
            }
            Volatile.Write(ref _changes, changes);
            foreach (FileOutcome o in result)
            {
                if (o.AlreadyInArchive) AddIssue(new JobIssue(o.Entry.File, L.F("Bereits im Archiv: {0}", o.FinalPath ?? "")));
                else if (o.Problem != null) AddIssue(new JobIssue(o.FinalPath ?? o.Entry.File, o.Problem));
            }
        }
    }
}
