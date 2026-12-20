#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri.Resilienz
{
    /// <summary>
    /// Abbildung eines Eintrags des Zielvergleichs (<see cref="CompareEntry"/>) auf eine Zeile der Vergleichsansicht (Spec 4.10): gleich → Equal,
    /// nur Quelle → LeftOnly, nur Ziel → RightOnly, verschieden → Different, Quelle nicht lesbar → Unreadable, ausgeschlossen → RightOnly mit
    /// Hinweis „ausgeschlossen – bleibt am Ziel“, nur online → LeftOnly mit Hinweis „nur online – nicht gelesen“.
    /// </summary>
    public static class TargetCompareMap
    {
        /// <summary>Hinweis zu Einträgen, die nur am Ziel liegen und vom Job ausgeschlossen sind (bleiben dort, AN-06).</summary>
        public static string ExcludedNote => L.T("ausgeschlossen – bleibt am Ziel");

        /// <summary>Hinweis zu Nur-online-Platzhaltern der Quelle.</summary>
        public static string OnlineNote => L.T("nur online – nicht gelesen");

        /// <summary>Hinweis zu Einträgen am Ziel in einem Ordner, der sich in der Quelle nicht lesen ließ.</summary>
        public static string UnreadNote => L.T("Quelle: nicht lesbar – nicht verglichen");

        /// <summary>
        /// Die Zeile zu <paramref name="e"/>: <paramref name="leftRel"/>/<paramref name="rightRel"/> sind die Pfade auf der Seite der Quelle bzw.
        /// des Ziels (null = dort nichts); Größe und Zeit aus dem Eintrag. Ohne Kindzeilen (die bildet der Aufrufer).
        /// </summary>
        public static CompareRow ToRow(CompareEntry e, string? leftRel, string? rightRel)
        {
            if (e == null) throw new ArgumentNullException(nameof(e));
            CompareState state;
            string? note = null;
            switch (e.State)
            {
                case TargetCompareState.Same: state = CompareState.Equal; break;
                case TargetCompareState.OnlySource: state = CompareState.LeftOnly; break;
                case TargetCompareState.OnlyTarget: state = CompareState.RightOnly; break;
                case TargetCompareState.Different: state = CompareState.Different; break;
                case TargetCompareState.Unread: state = CompareState.Unreadable; note = UnreadNote; break;
                case TargetCompareState.Excluded: state = CompareState.RightOnly; note = ExcludedNote; break;
                case TargetCompareState.OnlineOnly: state = CompareState.LeftOnly; note = OnlineNote; break;
                default: throw new ArgumentOutOfRangeException(nameof(e), e.State, null);
            }
            return new CompareRow(state, leftRel, rightRel, leftRel == null ? null : Entry(e, e.SrcSize, e.SrcTime),
                rightRel == null ? null : Entry(e, e.DstSize, e.DstTime), e.IsDir, note, Array.Empty<CompareRow>());
        }

        static FileEntry Entry(CompareEntry e, long size, long fileTime)
        {
            DateTime modified = default;
            if (!e.IsDir && fileTime > 0)
                try { modified = DateTime.FromFileTimeUtc(fileTime); }
                catch (ArgumentOutOfRangeException) { modified = default; }
            return new FileEntry { Name = e.Name, Kind = e.IsDir ? EntryKind.Directory : EntryKind.File, Size = e.IsDir ? 0 : size, ModifiedUtc = modified };
        }

        /// <summary>Alle Zeilen eines Ergebnisses: je Quelle ein Ordner (oberste Ebene), darunter sein Inhalt als Kindzeilen.</summary>
        public static IReadOnlyList<CompareRow> Rows(CompareResult r)
        {
            if (r == null) throw new ArgumentNullException(nameof(r));
            return r.Dir("").Select(e => Row(r, e)).ToList();
        }

        static CompareRow Row(CompareResult r, CompareEntry e)
        {
            // eine Seite ohne den Eintrag bleibt leer; ein Ordner, den es nirgends gibt (leere Quelle, am Ziel nichts), steht links
            string? left = e.InSource || !e.InTarget ? e.Rel : null;
            string? right = e.InTarget ? e.Rel : null;
            CompareRow row = ToRow(e, left, right);
            if (!e.IsDir) return row;
            List<CompareRow> kids = r.Dir(e.Rel).Select(k => Row(r, k)).ToList();
            return kids.Count == 0 ? row : row with { Children = kids };
        }
    }

    /// <summary>
    /// Der Zielvergleich des Sicherungskerns für die Vergleichsansicht (Spec 4.10): <see cref="TargetCompare.Run"/>, <see cref="TargetCompare.CheckFetchDir"/>
    /// und <see cref="TargetCompare.Fetch"/> für ein Ziel eines Jobs mit Zielen („spiegeln“ oder „sichern“). Job und Ziel werden vor jedem Laden,
    /// Prüfen und Holen neu aus dem <see cref="JobStore"/> gelesen (<see cref="TargetCompare.Stored"/>): ein inzwischen entfernter
    /// Job oder ein entferntes Ziel wird mit Meldung abgelehnt, ein inzwischen verschlüsseltes ebenso. Verschlüsselte Ziele lassen sich nicht
    /// vergleichen: der Konstruktor lehnt sie ab (<see cref="ArgumentException"/>).
    /// </summary>
    public sealed class TargetCompareSource : ITargetCompareSource
    {
        /// <summary>Warum ein verschlüsseltes Ziel nicht verglichen wird, mit dem Weg dorthin (dieselben Worte wie im Fenster).</summary>
        public static string EncryptedText => L.T("Verschlüsselte Ziele lassen sich nicht vergleichen – Wiederherstellen … holt einen Stand in einen eigenen Ordner.");

        /// <summary>Das Ziel wurde aus dem Job entfernt, während die Vergleichsansicht offen war.</summary>
        public static string TargetGoneText => L.T("Das Ziel gibt es nicht mehr.");

        /// <summary>Der Job wurde gelöscht, während die Vergleichsansicht offen war.</summary>
        public static string JobGoneText => L.T("Den Job gibt es nicht mehr.");

        /// <summary>So oft geht der Fortschritt des Kerns an die Ansicht bzw. die Warteschlange.</summary>
        static readonly TimeSpan ProgressEvery = TimeSpan.FromMilliseconds(250);

        string[] _warnings = [];

        /// <inheritdoc/>
        public IReadOnlyList<string> Warnings => Volatile.Read(ref _warnings);

        readonly JobStore _store;
        readonly Guid _jobId;
        readonly string _targetId;

        /// <summary>Liest Job und Ziel (Dateien: nicht auf dem UI-Thread). Gibt es sie nicht: <see cref="InvalidOperationException"/>; verschlüsselt: <see cref="ArgumentException"/>.</summary>
        public TargetCompareSource(JobStore store, Guid jobId, string targetId)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _jobId = jobId;
            _targetId = targetId ?? throw new ArgumentNullException(nameof(targetId));
            (BackupJob job, BackupTarget t) = Fresh(encryptedAsArgument: true);
            LeftTitle = string.Join(@", ", job.Sources.Select(s => (s.Path ?? "").TrimEnd('\\', '/')));
            RightTitle = TargetCompare.Place(job, t, "", true);
        }

        public string LeftTitle { get; }

        public string RightTitle { get; }

        /// <summary>Job und Ziel, wie sie jetzt gespeichert sind, im Kern. Fehlen sie oder ist das Ziel verschlüsselt: Ausnahme mit fertigem Text.</summary>
        (BackupJob Job, BackupTarget Target) Fresh(bool encryptedAsArgument = false)
        {
            bool jobFound = false;
            string id = _jobId.ToString(@"N");
            BackupJob? job = TargetCompare.Stored(x =>
            {
                TargetJob? j = _store.All().OfType<TargetJob>().FirstOrDefault(s => string.Equals(s.Id.ToString(@"N"), x, StringComparison.OrdinalIgnoreCase));
                if (j == null) return null!;
                jobFound = true;
                return TargetJobRunner.ToBackupJob(j);
            }, id, _targetId, out BackupTarget? target);
            if (job == null || target == null) throw new InvalidOperationException(jobFound ? TargetGoneText : JobGoneText);
            if (target.Mode == StoreMode.Encrypted)
            {
                if (encryptedAsArgument) throw new ArgumentException(EncryptedText);
                throw new InvalidOperationException(EncryptedText);
            }
            return (job, target);
        }

        public Task<IReadOnlyList<CompareRow>> LoadAsync(IProgress<string>? progress, CancellationToken ct) => Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            (BackupJob job, BackupTarget t) = Fresh();
            var p = new Progress();
            using (ct.Register(() => p.Cancel = true))
            using (Forward(p, progress == null ? null : () => progress.Report(p.Text ?? "")))
            {
                CompareResult r;
                try { r = TargetCompare.Run(job, t, p); }
                catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
                catch (TargetException) when (p.Cancel) { throw new OperationCanceledException(ct); }
                if (p.Cancel) throw new OperationCanceledException(ct);
                Volatile.Write(ref _warnings, (r.Warnings ?? new List<string>()).ToArray());
                return TargetCompareMap.Rows(r);
            }
        }, ct);

        public string? FetchProblem(string localDir)
        {
            BackupJob job;
            BackupTarget t;
            try { (job, t) = Fresh(); }
            catch (InvalidOperationException e) { return e.Message; }
            return TargetCompare.CheckFetchDir(job, t, localDir);
        }

        public Task<int> FetchAsync(string baseRel, IReadOnlyList<string> rels, string localDir, IProgress<JobRunProgress>? progress, CancellationToken ct)
        {
            if (rels == null) throw new ArgumentNullException(nameof(rels));
            string[] items = rels.ToArray();
            return Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                // vor dem Holen frisch: ein inzwischen entferntes (oder verschlüsselt gewordenes) Ziel wird abgelehnt, nichts geholt
                (BackupJob job, BackupTarget t) = Fresh();
                var p = new Progress();
                using (ct.Register(() => p.Cancel = true))
                using (Forward(p, progress == null ? null : () =>
                {
                    ProgressAmounts a = p.Amounts();
                    progress.Report(new JobRunProgress(RightTitle, 1, 1, p.Text ?? "", a.Known ? a.Done : 0, a.Known ? a.Total : 0,
                        a.Known ? a.Remaining : null, false));
                }))
                {
                    int n;
                    try { n = TargetCompare.Fetch(job, t, baseRel ?? "", items, localDir, p); }
                    catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
                    catch (TargetException) when (p.Cancel) { throw new OperationCanceledException(ct); }
                    return n;
                }
            }, ct);
        }

        /// <summary>Gibt den Fortschritt des Kerns regelmäßig weiter (bis Dispose); ohne Empfänger nichts.</summary>
        static IDisposable Forward(Progress p, Action? send)
        {
            if (send == null) return new Timer(_ => { });
            var gate = new object();
            bool done = false;
            var timer = new Timer(_ =>
            {
                lock (gate)
                    if (!done && (p.Text ?? "").Length > 0) send();
            }, null, ProgressEvery, ProgressEvery);
            return new Stop(() =>
            {
                lock (gate) done = true;
                timer.Dispose();
            });
        }

        sealed class Stop(Action stop) : IDisposable
        {
            public void Dispose() => stop();
        }
    }
}
