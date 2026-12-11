using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace Aitri
{
    /// <summary>
    /// Ein geprüfter Vorschlag: der Vorschlag (Name mit Endung, Ordner relativ zur Wurzel mit dem Trennzeichen des Systems, „sicher“, „neuer
    /// Ordner“, Problem), die Marken der Prüfung (ohne die der Eingangsprüfung wie <see cref="Marks.RightsRemoved"/>) und der volle Zielpfad
    /// (Wurzel + Ordner + Name; bei <see cref="Marks.AlreadyInArchive"/> die inhaltsgleiche Datei). <see cref="TargetPath"/> ist leer, wenn der
    /// Vorschlag ungültig ist (<see cref="Marks.Invalid"/>) – dann gibt es kein Ziel.
    /// </summary>
    public sealed record CheckedProposal(Proposal Proposal, Marks Marks, string TargetPath);

    /// <summary>
    /// Prüft jeden Vorschlag lokal, bevor etwas abgelegt wird (Konzept 5.5 Nr. 3, 5.7) – den der KI (<see cref="Check"/>) wie eine von Hand
    /// geänderte Zeile (<see cref="Recheck"/>). Was die Prüfung nicht besteht, wird markiert, nie still „repariert“ außer bei unerlaubten Zeichen;
    /// gekürzt wird nie.
    /// <list type="number">
    /// <item>Absender: die Kurzform der Liste (<see cref="SenderList.ShortFor"/>, auch aus der Langform); sonst als neu gemeldet (mit Langform)
    /// → <see cref="Marks.NewSender"/>; sonst (nur beim Vorschlag der KI) → <see cref="Marks.Invalid"/> „Unbekannter Absender ohne
    /// Neu-Markierung“. Von Hand benannt (<see cref="Recheck"/>) ist ein unbekannter Absender immer neu. Kein Absender: keine Marke, aber nie
    /// „sicher“. In die Absenderliste kommt ein neuer Absender erst mit der Freigabe (Konzept 5.6).</item>
    /// <item>Datum: unbekannt → <see cref="Marks.DateMissing"/>, nur das Jahr → <see cref="Marks.DateYearOnly"/>.</item>
    /// <item>Name: nach der Vorlage, mit der Endung der Datei im Transfer, repariert (<see cref="ContentNamer.RepairAndValidate"/> →
    /// <see cref="Marks.CharsReplaced"/>); zu lang → <see cref="Marks.TooLong"/> (nie gekürzt); sonst unbrauchbar → Invalid.</item>
    /// <item>Ordner: leer, absolut, mit Laufwerk oder UNC, mit „.“, „..“ oder leeren Teilen, außerhalb der Wurzel oder über eine Verknüpfung
    /// → Invalid „Ordner außerhalb des Archivs“; in einem ausgeschlossenen Teilbaum, versteckt oder Systemordner → Invalid; eine Datei im
    /// Pfad → Invalid; nicht vorhanden mit genau einer neuen Ebene unter einem vorhandenen Ordner (oder der Wurzel) →
    /// <see cref="Marks.NewFolder"/> (Name repariert), mehr Ebenen → Invalid.</item>
    /// <item>Ziel (nur ohne Invalid, in einem vorhandenen Ordner): belegt von einem Cloud-Platzhalter (nie gelesen), einer Verknüpfung, einem
    /// Ordner oder einer anderen Datei → „ (2)“, „ (3)“ … und <see cref="Marks.Collision"/>; inhaltsgleich (SHA-256) →
    /// <see cref="Marks.AlreadyInArchive"/>. Zielpfad länger als <see cref="InboxJob.MaxPathLength"/> → <see cref="Marks.PathTooLong"/>.</item>
    /// </list>
    /// Liest das Dateisystem (Stat, Inhalte zum Vergleich): nie auf dem UI-Thread. Lässt sich ein Ordner nicht prüfen (Fehler beim Lesen),
    /// kommt die <see cref="FsException"/> durch – der Aufrufer lässt den Eintrag, wie er ist; ein Inhalt, der sich nicht lesen lässt, gilt als
    /// verschieden (Kollision statt „schon im Archiv“).
    /// </summary>
    public static class ProposalCheck
    {
        const int MaxSuffix = 999;
        const string Full = @"full", Year = @"year", FolderField = @"ordner";

        /// <summary>Marken, die „sicher“ nicht ausschließen (Konzept 5.7).</summary>
        const Marks SafeMarks = Marks.CharsReplaced | Marks.RightsRemoved | Marks.Signed | Marks.BlankPages | Marks.EInvoice;

        /// <summary>
        /// Prüft den Vorschlag der KI (Felder aus <see cref="ContentNamer.Parse"/> mit Ordner). <b>Sicher</b> (Konzept 5.7) genau dann: Absender
        /// aus der Liste, Datum vollständig, Ordner vorhanden, die Sicherheit der KI hoch für jedes Feld, das die Vorlage benutzt, und für den
        /// Ordner (R25 – für leere, nicht benutzte Felder meldet die KI „low“; die zählen nicht), mindestens ein Beispiel mit gleichem
        /// Absender im selben Ordner, keine Marke außer <see cref="Marks.CharsReplaced"/>, <see cref="Marks.RightsRemoved"/>,
        /// <see cref="Marks.Signed"/>, <see cref="Marks.BlankPages"/>, <see cref="Marks.EInvoice"/> – und der Archivbestand stammt von der Wurzel
        /// des Jobs (sonst passen die Beispiele nicht). <paramref name="transferFile"/>: die Datei im Transfer (Endung, Inhaltsvergleich).
        /// </summary>
        public static CheckedProposal Check(NamingFields f, InboxJob job, SenderList senders, ArchiveIndex index,
            IReadOnlyList<Example> examples, IFileSystem fs, string transferFile)
        {
            ArgumentNullException.ThrowIfNull(f);
            ArgumentNullException.ThrowIfNull(senders);
            ArgumentNullException.ThrowIfNull(examples);
            var run = new Run(job, index, fs, transferFile);
            var p = new Proposal { Reason = f.Reason ?? "" };

            // Absender: die KI schreibt mitunter die Langform oder meldet einen „neuen“, der schon in der Liste steht
            string? sender = f.Sender;
            string? listed = (sender != null ? senders.ShortFor(sender) : null) ?? (f.NewSenderLong != null ? senders.ShortFor(f.NewSenderLong) : null);
            if (listed != null) sender = listed;
            else if (sender != null && f.NewSenderLong != null)
            {
                run.Marks |= Marks.NewSender;
                p.NewSenderLong = f.NewSenderLong;
                p.NewSenderShort = sender;
            }
            else if (sender != null) run.Invalid(L.T("Unbekannter Absender ohne Neu-Markierung"));

            bool fullDate = f.DatePrecision == Full && f.Date != null;
            if (f.DatePrecision == Year && f.Date != null) run.Marks |= Marks.DateYearOnly;
            else if (!fullDate) run.Marks |= Marks.DateMissing;

            string? name = null;
            try { name = NamingTemplate.Render(run.Naming.Template, f with { Sender = sender }, out _) + run.Extension; }
            catch (FormatException e) { run.Invalid(e.Message); }
            if (name != null) name = run.RepairName(name);

            Folder folder = run.ResolveFolder(f.Folder);
            p.KiFolder = folder.State == FolderState.Outside ? (f.Folder ?? "").Trim() : folder.Path;
            string target = run.Target(p, name, folder);
            p.KiName = p.Name;

            p.Safe = run.Problems.Count == 0
                && (run.Marks & ~SafeMarks) == Marks.None
                && listed != null
                && fullDate
                && folder.State == FolderState.Existing
                && run.IndexFitsRoot
                && Sure(f, run.Naming.Template)
                && examples.Any(e => e != null && run.SameFolder(e.Folder, p.Folder) && SameSender(e.Name, listed, senders, run.Naming.Template));
            return run.Result(p, target);
        }

        /// <summary>
        /// Prüft eine von Hand geänderte oder benannte Zeile (auch ohne Vorschlag der KI, Konzept 5.9) mit denselben Regeln: Name (ohne die
        /// Endung der Datei im Transfer bekommt er sie angehängt), Ordner, Ziel; Absender und Datum per <see cref="SchemaNameParser"/> aus dem
        /// Namen. Ein Absender aus der Liste (Lang- oder Kurzform) gilt wie bisher; einer, den die Liste nicht kennt, ist neu
        /// (<see cref="Marks.NewSender"/>, nie ungültig – R27): Kurzform = der Absender im Namen, Langform = die Langform des Vorschlags, falls
        /// er eine hat (die KI hatte ihn als neu gemeldet, der Nutzer hat die Kurzform korrigiert), sonst die Kurzform. In die Absenderliste
        /// kommt er erst mit der Freigabe (Konzept 5.6). Ungültig nur, wenn die Absenderliste diesen Text gar nicht aufnehmen könnte (z. B. „=“
        /// in der Langform, keine Buchstaben oder Ziffern) – mit ihrem Grund. Kein Absender im Namen: kein neuer. Nie „sicher“ – von Hand
        /// Geprüftes legt nur die Freigabe ab. Ursprünglicher Vorschlag der KI und Begründung bleiben.
        /// </summary>
        public static CheckedProposal Recheck(Proposal edited, InboxJob job, SenderList senders, ArchiveIndex index, IFileSystem fs, string transferFile)
        {
            ArgumentNullException.ThrowIfNull(edited);
            ArgumentNullException.ThrowIfNull(senders);
            var run = new Run(job, index, fs, transferFile);
            var p = new Proposal { KiName = edited.KiName ?? "", KiFolder = edited.KiFolder ?? "", Reason = edited.Reason ?? "" };

            string name = (edited.Name ?? "").Trim();
            if (run.Extension.Length > 0 && !name.EndsWith(run.Extension, StringComparison.OrdinalIgnoreCase)) name += run.Extension;
            string? repaired = run.RepairName(name);

            string stem = repaired == null ? ""
                : run.Extension.Length > 0 && repaired.EndsWith(run.Extension, StringComparison.OrdinalIgnoreCase) ? repaired[..^run.Extension.Length]
                : SchemaNameParser.StripExtension(repaired);
            var (parsed, _, date, yearOnly) = SchemaNameParser.Parse(stem, run.Naming.Template);
            if (parsed != null && senders.ShortFor(parsed) == null)
            {
                // nicht in der Liste: neu – mit der Langform des Vorschlags, wenn er eine hat, sonst Lang- = Kurzform (R27)
                string longForm = string.IsNullOrWhiteSpace(edited.NewSenderLong) ? parsed : edited.NewSenderLong.Trim();
                try
                {
                    new SenderList().Add(longForm, parsed);   // nimmt die Absenderliste ihn auf? (wirft mit übersetzter Meldung)
                    run.Marks |= Marks.NewSender;
                    p.NewSenderLong = longForm;
                    p.NewSenderShort = parsed;
                }
                catch (ArgumentException e) { run.Invalid(e.Message); }
            }
            if (date == null) run.Marks |= Marks.DateMissing;
            else if (yearOnly) run.Marks |= Marks.DateYearOnly;

            Folder folder = run.ResolveFolder(edited.Folder);
            string target = run.Target(p, repaired, folder);
            p.Safe = false;
            return run.Result(p, target);
        }

        /// <summary>
        /// Hohe Sicherheit für jedes Feld, das die Vorlage benutzt, und für den Ordner (immer das Ziel) – R25; ein fehlender Eintrag zählt als
        /// unsicher.
        /// </summary>
        static bool Sure(NamingFields f, string template)
        {
            if (f.Certainty == null) return false;
            foreach (string k in NamingTemplate.UsedFields(template).Append(FolderField).Distinct())
                if (!f.Certainty.TryGetValue(k, out Certainty c) || c != Certainty.High) return false;
            return true;
        }

        /// <summary>Hat ein Beispielname (ohne Endung, zerlegt nach der Vorlage) denselben Absender (Kurzform der Liste)?</summary>
        static bool SameSender(string? exampleName, string listed, SenderList senders, string template)
        {
            string? s = SchemaNameParser.Parse(exampleName ?? "", template).Sender;
            return s != null && SenderSeeding.SenderKey(senders.ShortFor(s) ?? s) == SenderSeeding.SenderKey(listed);
        }

        enum FolderState { Outside, Excluded, Unusable, TooDeep, Existing, New }

        /// <summary>Der geprüfte Ordner: relativ zur Wurzel (Trennzeichen des Systems; leer bei <see cref="FolderState.Outside"/>) und sein Zustand.</summary>
        readonly record struct Folder(string Path, FolderState State);

        /// <summary>Eine Prüfung: Job, Wurzel, Dateisystem, gesammelte Marken und Probleme.</summary>
        sealed class Run
        {
            static readonly char Sep = System.IO.Path.DirectorySeparatorChar;

            readonly InboxJob _job;
            readonly ArchiveIndex _index;
            readonly IFileSystem _fs;
            readonly string _transferFile;
            readonly string _root;
            readonly StringComparer _cmp;
            Dictionary<string, string>? _indexFolders;
            (bool Done, FileEntry? Entry, string? Sha) _transfer;

            public Marks Marks;
            public readonly List<string> Problems = new();
            public NamingProfile Naming { get; }
            /// <summary>Endung der Datei im Transfer (z. B. „.pdf“), leer ohne.</summary>
            public string Extension { get; }
            /// <summary>Stammt der Archivbestand von der Wurzel des Jobs?</summary>
            public bool IndexFitsRoot { get; }

            public Run(InboxJob job, ArchiveIndex index, IFileSystem fs, string transferFile)
            {
                ArgumentNullException.ThrowIfNull(job);
                ArgumentNullException.ThrowIfNull(index);
                ArgumentNullException.ThrowIfNull(fs);
                ArgumentException.ThrowIfNullOrEmpty(transferFile);
                _job = job;
                _index = index;
                _fs = fs;
                _transferFile = transferFile;
                _cmp = fs.NameComparer;
                Naming = job.Naming ?? new NamingProfile();
                Extension = System.IO.Path.GetExtension(FsPath.Name(transferFile)) ?? "";
                string root = (job.ArchiveRoot ?? "").Trim();
                _root = root.Length > 0 && System.IO.Path.IsPathFullyQualified(root) ? FsPath.Normalize(root) : "";
                IndexFitsRoot = _root.Length > 0 && _cmp.Equals(FsPath.Normalize(index.Root ?? ""), _root);
            }

            public void Invalid(string problem)
            {
                Marks |= Marks.Invalid;
                if (!Problems.Contains(problem)) Problems.Add(problem);
            }

            /// <summary>Repariert den Namen (mit Endung) und markiert; null, wenn ohne Endung nichts übrig ist (dann Invalid).</summary>
            public string? RepairName(string name)
            {
                string stem = Extension.Length > 0 && name.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) ? name[..^Extension.Length] : name;
                if (stem.Trim().Length == 0)
                {
                    Invalid(L.T("Kein Name"));
                    return null;
                }
                RenameState state = ContentNamer.RepairAndValidate(name, Naming, _fs, out string repaired, out bool replaced, out string? message);
                if (replaced) Marks |= Marks.CharsReplaced;
                if (state == RenameState.Invalid)
                {
                    if (repaired.Length > Naming.MaxNameLength && FileOps.CheckName(_fs, repaired) == null) Marks |= Marks.TooLong;   // nie kürzen
                    else Invalid(message ?? L.T("Kein Name"));
                }
                return repaired;
            }

            /// <summary>Prüft den Ordner (siehe <see cref="ProposalCheck"/>) und markiert.</summary>
            public Folder ResolveFolder(string? text)
            {
                if (_root.Length == 0)
                {
                    Invalid(L.T("Keine Archivwurzel eingestellt."));
                    return new Folder("", FolderState.Outside);
                }
                string raw = (text ?? "").Trim();
                if (raw.Length == 0 || raw.Any(char.IsControl) || raw.IndexOf(':') >= 0 || raw[0] is '/' or '\\') return Outside();
                string[] segs = raw.Split(['/', '\\']).Select(s => s.Trim()).ToArray();
                if (segs.Any(s => s.TrimEnd('.').Length == 0)) return Outside();   // leer, „.“, „..“, „...“
                string[] names = segs.Select(s => NameRepair.Repair(s, true)).ToArray();
                bool repaired = !names.SequenceEqual(segs, StringComparer.Ordinal);
                string rel = string.Join(Sep, names);
                string full = FsPath.Combine(_root, rel);
                if (FsPath.Root(rel).Length > 0 || !FsPath.IsSameOrInside(_root, full, _cmp) || _cmp.Equals(FsPath.Normalize(full), _root)) return Outside();
                if (IsExcluded(names)) return Bad(rel, FolderState.Excluded, L.T("Ordner ist vom Archiv ausgeschlossen"));

                // Schritt für Schritt: vorhandene Ebenen (nie über eine Verknüpfung, nie versteckt), dann höchstens eine neue
                string cur = _root;
                int existing = 0;
                for (; existing < names.Length; existing++)
                {
                    string next = FsPath.Combine(cur, names[existing]);
                    FileEntry? st = _fs.Stat(next);
                    if (st == null) break;
                    if (st.IsLink) return Outside();
                    if (!st.IsDir) return Bad(rel, FolderState.Unusable, L.T("Im Ordnerpfad liegt eine Datei statt eines Ordners"));
                    if (ArchiveIndex.IsHiddenFolder(names[existing], st)) return Bad(rel, FolderState.Excluded, L.T("Ordner ist vom Archiv ausgeschlossen"));
                    names[existing] = Spelling(names, existing);
                    cur = next;
                }
                rel = string.Join(Sep, names);
                if (repaired) Marks |= Marks.CharsReplaced;
                int missing = names.Length - existing;
                if (missing == 0) return new Folder(rel, FolderState.Existing);
                if (missing > 1) return Bad(rel, FolderState.TooDeep, L.T("Mehr als eine neue Ordnerebene"));
                string created = names[^1];
                if (ArchiveIndex.IsHiddenFolder(created, null)) return Bad(rel, FolderState.Excluded, L.T("Ordner ist vom Archiv ausgeschlossen"));
                if (FileOps.CheckName(_fs, created) is { } invalid) return Bad(rel, FolderState.Unusable, invalid);
                Marks |= Marks.NewFolder;
                return new Folder(rel, FolderState.New);
            }

            Folder Outside()
            {
                Invalid(L.T("Ordner außerhalb des Archivs"));
                return new Folder("", FolderState.Outside);
            }

            Folder Bad(string rel, FolderState state, string problem)
            {
                Invalid(problem);
                return new Folder(rel, state);
            }

            /// <summary>In einem ausgeschlossenen Teilbaum (der Ordner selbst oder darunter)?</summary>
            bool IsExcluded(string[] names)
            {
                foreach (string e in _job.Excluded ?? [])
                {
                    if (e == null) continue;
                    string[] ex = e.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToArray();
                    if (ex.Length == 0 || ex.Length > names.Length) continue;
                    bool inside = true;
                    for (int i = 0; i < ex.Length && inside; i++) inside = _cmp.Equals(ex[i], names[i]);
                    if (inside) return true;
                }
                return false;
            }

            /// <summary>Die Schreibweise der vorhandenen Ebene <paramref name="i"/> wie im Archivbestand (nur, wenn er von dieser Wurzel stammt).</summary>
            string Spelling(string[] names, int i)
            {
                if (!IndexFitsRoot) return names[i];
                if (_indexFolders == null)
                {
                    _indexFolders = new Dictionary<string, string>(_cmp);
                    foreach (string f in _index.Folders) _indexFolders.TryAdd(f, f);
                }
                string key = string.Join(Sep, names.Take(i + 1));
                return _indexFolders.TryGetValue(key, out string? found) ? FsPath.Name(found) : names[i];
            }

            /// <summary>Gleicher Ordner (Trenner „/“ oder „\“, Vergleich wie das Dateisystem)?</summary>
            public bool SameFolder(string? a, string b)
                => _cmp.Equals(string.Join(Sep, (a ?? "").Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)), b);

            /// <summary>
            /// Setzt Name, Ordner und „neuer Ordner“ des Vorschlags und bestimmt das Ziel: ohne Invalid und in einem vorhandenen Ordner mit
            /// Kollisionsprüfung, in einem neuen ohne. Leer, wenn ungültig.
            /// </summary>
            public string Target(Proposal p, string? name, Folder folder)
            {
                p.Name = name ?? "";
                p.Folder = folder.Path;
                p.NewFolder = folder.State == FolderState.New;
                if (name == null || (Marks & Marks.Invalid) != 0 || folder.State is not (FolderState.Existing or FolderState.New)) return "";
                string dir = FsPath.Combine(_root, folder.Path);
                string target = FsPath.Combine(dir, name);
                if (folder.State == FolderState.Existing)
                {
                    string ext = System.IO.Path.GetExtension(name);
                    string stem = name[..^ext.Length];
                    target = "";
                    for (int n = 1; n <= MaxSuffix && target.Length == 0; n++)
                    {
                        string candidate = n == 1 ? name : stem + " (" + n.ToString(CultureInfo.InvariantCulture) + ")" + ext;
                        string path = FsPath.Combine(dir, candidate);
                        FileEntry? st = _fs.Stat(path);
                        if (st != null && !SameContent(path, st)) continue;   // belegt (Platzhalter, Ordner, Verknüpfung, andere Datei)
                        if (st != null) Marks |= Marks.AlreadyInArchive;
                        else if (n > 1) Marks |= Marks.Collision;
                        p.Name = candidate;
                        target = path;
                    }
                    if (target.Length == 0)
                    {
                        Invalid(L.T("Kein freier Name im Zielordner"));
                        return "";
                    }
                }
                if (p.Name.Length > Naming.MaxNameLength) Marks |= Marks.TooLong;
                if (target.Length > _job.MaxPathLength) Marks |= Marks.PathTooLong;
                return target;
            }

            /// <summary>
            /// Gleicher Inhalt wie die Datei im Transfer (SHA-256)? Nie bei Cloud-Platzhaltern (sie würden heruntergeladen), Verknüpfungen und
            /// Ordnern; nur bei gleicher Größe; was sich nicht lesen lässt, gilt als verschieden.
            /// </summary>
            bool SameContent(string path, FileEntry st)
            {
                if (st.IsDir || st.IsLink || st.IsCloudPlaceholder) return false;
                if (!_transfer.Done)
                {
                    FileEntry? t = _fs.Stat(_transferFile);
                    _transfer = (true, t, t == null || t.IsDir || t.IsCloudPlaceholder ? null : Sha(_transferFile));
                }
                if (_transfer.Sha == null || _transfer.Entry == null || _transfer.Entry.Size != st.Size) return false;
                return string.Equals(Sha(path), _transfer.Sha, StringComparison.Ordinal);
            }

            string? Sha(string path)
            {
                try
                {
                    using Stream s = _fs.OpenRead(path);
                    return Convert.ToHexStringLower(SHA256.HashData(s));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
            }

            public CheckedProposal Result(Proposal p, string target)
            {
                p.Problem = Problems.Count == 0 ? null : string.Join("; ", Problems);
                if ((Marks & Marks.Invalid) != 0)
                {
                    p.Safe = false;
                    target = "";
                }
                return new CheckedProposal(p, Marks, target);
            }
        }
    }
}
