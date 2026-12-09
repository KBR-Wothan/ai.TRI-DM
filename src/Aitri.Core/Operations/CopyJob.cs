using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Kopiert Dateien und Ordner in einen Zielordner: prüfen (<see cref="OpChecks"/>), planen, Platz prüfen, dann je Datei über
    /// <see cref="FileCopier"/> (Teildatei, Konflikte, Fehler, Prüfsumme). Ein Ordner am Ziel wird zusammengeführt, Konflikte
    /// gibt es nur je Datei. <see cref="CopyRequest.Move"/> wird hier nicht beachtet – Verschieben ist ein eigener Auftrag.
    /// </summary>
    public sealed class CopyJob : Job
    {
        readonly IPlatform _platform;

        public CopyJob(IPlatform p, CopyRequest r)
        {
            _platform = p;
            Request = r;
        }

        public CopyRequest Request { get; }

        public override string Title => L.F("Kopieren nach {0}", Request.TargetDir);

        protected internal override async Task RunAsync(JobContext ctx)
        {
            IFileSystem fs = _platform.Fs;
            // auch hier, nicht nur im Befehl: ein Auftrag, der in sich selbst kopieren würde, fasst nichts an
            string? invalid = OpChecks.Validate(Request.Sources, Request.TargetDir, fs.NameComparer);
            if (invalid != null)
            {
                AddIssue(new JobIssue(Request.TargetDir, invalid));
                throw new JobAbortedException();
            }
            var errors = new JobErrors(this, ctx, _platform.Shell);
            CopyPlan plan = await CopyPlan.BuildAsync(fs, ctx, errors, this, Request.Sources).ConfigureAwait(false);
            if (!await plan.ConfirmSpaceAsync(fs, ctx, this, Request.TargetDir).ConfigureAwait(false)) ctx.CancelSelf();
            var copier = new FileCopier(fs, this, ctx, errors, Request.Options);
            await copier.ExecuteAsync(plan, Request.TargetDir).ConfigureAwait(false);
        }
    }
}
