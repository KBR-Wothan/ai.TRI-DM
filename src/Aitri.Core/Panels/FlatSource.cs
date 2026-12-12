using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Flache Ansicht (Konzept 5.4): alle Dateien unter <c>root</c> und seinen Unterordnern als Liste „Flach: {Ordnername}“ – Ordner selbst
    /// erscheinen nicht, die Spalte „Ordner“ steht relativ zu <c>root</c> (<see cref="ListEntry.RelDir"/>). Durchlauf über
    /// <see cref="TreeWalker"/> mit <c>rules</c> (Links und Junctions nie verfolgt, versteckte und Systemordner nach Einstellung), im
    /// Hintergrund; Blöcke zu höchstens <see cref="ChunkSize"/> Einträgen, und spätestens alle <see cref="FlushInterval"/> erscheint, was
    /// gefunden ist – auch wenn das Lesen eines Ordners gerade stockt. Abbruch (Esc): die Teilliste bleibt (<see cref="PanelTab"/>), samt allem,
    /// was bis dahin gefunden war (der Rest des Puffers wird vor dem Ende noch geliefert).
    /// <para>
    /// Ein Unterordner, der sich nicht lesen lässt, wird nicht still übergangen: der Durchlauf geht weiter, am Ende meldet die Quelle die Liste
    /// als unvollständig (<see cref="IListSink.Incomplete"/>, mit dem Ordner bzw. der Zahl der Ordner). Ist schon <c>root</c> nicht lesbar,
    /// scheitert der Lauf mit dessen <see cref="FsException"/>.
    /// </para>
    /// </summary>
    public sealed class FlatSource : ListSource
    {
        /// <summary>Höchstens so viele Einträge je Block.</summary>
        public const int ChunkSize = 2000;

        /// <summary>Spätestens nach dieser Zeit erscheint, was gefunden ist.</summary>
        public static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(100);

        readonly IFileSystem _fs;
        readonly WalkRules _rules;
        readonly string _root;

        public FlatSource(IFileSystem fs, string root, WalkRules rules)
        {
            ArgumentNullException.ThrowIfNull(fs);
            ArgumentException.ThrowIfNullOrEmpty(root);
            ArgumentNullException.ThrowIfNull(rules);
            _fs = fs;
            _rules = rules;
            _root = FsPath.Normalize(root);
        }

        /// <summary>„Flach: {Ordnername}“, bei einem Laufwerk dessen Wurzel.</summary>
        public override string Title => L.F("Flach: {0}", FsPath.Name(_root));

        public override string? BaseDir => _root;

        public override ListKind Kind => ListKind.Flat;

        public override Task RunAsync(IListSink sink, CancellationToken ct)
        {
            ArgumentNullException.ThrowIfNull(sink);
            return Task.Run(() => Run(sink, ct), ct);
        }

        void Run(IListSink sink, CancellationToken ct)
        {
            var gate = new object();
            var buffer = new List<ListEntry>();
            bool open = true;   // unter gate; false: nichts mehr liefern (fertig oder abgebrochen)

            // unter gate: aus dem Durchlauf (voller Block) und aus dem Zeitgeber (stockt das Lesen, erscheint trotzdem, was da ist)
            void Flush()
            {
                if (!open || buffer.Count == 0) return;
                List<ListEntry> chunk = buffer;
                buffer = new List<ListEntry>();
                sink.Add(chunk);
            }

            var unreadable = new List<string>();   // Unterordner, die sich nicht (ganz) lesen ließen
            FsException? rootError = null;
            void OnError(string dir, FsException e)
            {
                if (_fs.NameComparer.Equals(dir, _root)) rootError ??= e;
                else unreadable.Add(dir);
            }

            using (new Timer(_ =>
            {
                lock (gate)
                {
                    if (!ct.IsCancellationRequested) Flush();
                }
            }, null, FlushInterval, FlushInterval))
            {
                bool deliver = false;   // fertig oder abgebrochen: der Rest im Puffer erscheint noch (nicht bei einem Programmfehler)
                try
                {
                    string? lastDir = null, rel = null;
                    foreach (WalkItem item in TreeWalker.Walk(_fs, _root, _rules, includeDirs: false, OnError, ct))
                    {
                        // die Einträge eines Ordners kommen zusammen: der relative Ordner einmal je Ordner
                        if (!string.Equals(item.Dir, lastDir, StringComparison.Ordinal))
                        {
                            lastDir = item.Dir;
                            rel = FsPath.RelativeTo(_root, item.Dir, _fs.NameComparer);
                        }
                        var entry = new ListEntry(item.Dir, item.Entry, rel);
                        lock (gate)
                        {
                            buffer.Add(entry);
                            if (buffer.Count >= ChunkSize) Flush();
                        }
                    }
                    deliver = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    deliver = true;   // Abbruch (Esc): Gefundenes bleibt – auch, was noch auf den nächsten Block wartet
                    throw;
                }
                finally
                {
                    // danach liefert auch ein Zeitgeber, der gerade noch läuft, nichts mehr
                    lock (gate)
                    {
                        if (deliver) Flush();
                        open = false;
                    }
                }
            }

            ct.ThrowIfCancellationRequested();
            if (rootError != null) ExceptionDispatchInfo.Throw(rootError);
            if (unreadable.Count == 1)
                sink.Incomplete(L.F("Nicht lesbar: {0} – Liste unvollständig", FsPath.RelativeTo(_root, unreadable[0], _fs.NameComparer) ?? unreadable[0]));
            else if (unreadable.Count > 1)
                sink.Incomplete(L.F("{0} Ordner nicht lesbar – Liste unvollständig", unreadable.Count));
        }
    }
}
