using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Regeln der Vorschlagsliste (Konzept 5.8) ohne Oberfläche: welche Einträge sie zeigt, welche vorbelegt sind, was eine von Hand geprüfte
    /// Zeile am Eintrag ändert, „Im Transfer lassen“ und die Zeile zum Ablegen. Geschrieben wird über <see cref="TransferStore.Update"/> auf dem
    /// frisch gelesenen Stand (ein Lauf im Infobereich kann gleichzeitig schreiben); Dateizugriffe: nie auf dem UI-Thread.
    /// </summary>
    public static class InboxList
    {
        /// <summary>Zeigt die Liste den Eintrag? Alles außer abgelegten; was gerade abgelegt wird (<see cref="TransferState.Filing"/>) erscheint, lässt sich aber nicht wählen.</summary>
        public static bool Shows(TransferEntry e) => e.State != TransferState.Filed;

        /// <summary>Lässt sich die Zeile bearbeiten, freigeben, zurückstellen, neu vorschlagen oder verwerfen (nicht während sie abgelegt wird)?</summary>
        public static bool IsOpen(TransferEntry e)
            => e.State is TransferState.New or TransferState.Proposed or TransferState.Deferred or TransferState.AlreadyInArchive;

        /// <summary>
        /// Vor einer Änderung der Einstellungen erstellt: mit <see cref="Marks.OldSettings"/> – oder ein Vorschlag der KI mit einer anderen Fassung
        /// als <paramref name="version"/> (<see cref="InboxJob.SettingsVersion"/>), den der nächste Lauf erst noch markiert. Von Hand geprüfte
        /// Vorschläge haben keine Fassung.
        /// </summary>
        public static bool IsOld(TransferEntry e, string version)
        {
            ArgumentNullException.ThrowIfNull(e);
            return (e.Marks & Marks.OldSettings) != 0
                || (e.Proposal != null && e.SettingsVersion != null && !string.Equals(e.SettingsVersion, version, StringComparison.Ordinal));
        }

        /// <summary>
        /// Vorbelegt (angekreuzt beim Öffnen, Konzept 5.8): ein sicherer Vorschlag ohne <see cref="Marks.OldSettings"/> (<see cref="IsOld"/>), nicht
        /// ungültig und nicht zurückgestellt (<see cref="TransferState.Deferred"/> wird nie vorbelegt).
        /// </summary>
        public static bool Preselected(TransferEntry e, string version)
        {
            ArgumentNullException.ThrowIfNull(e);
            return e.State == TransferState.Proposed && e.Proposal is { Safe: true } && (e.Marks & Marks.Invalid) == 0 && !IsOld(e, version);
        }

        /// <summary>
        /// Von Hand geändert und lokal geprüft, gültig und offen für die Freigabe (Strg+A „alle sicheren“ nimmt sie mit): ein
        /// <see cref="Proposal.Manual"/>-Vorschlag im Zustand <see cref="TransferState.Proposed"/>, nicht ungültig – und nicht aus dem Archiv
        /// zurückgeholt (<see cref="Marks.Returned"/>: erst nach einem Blick darauf) und nicht „vor Änderung der Einstellungen erstellt“.
        /// </summary>
        public static bool CheckedByHand(TransferEntry e)
        {
            ArgumentNullException.ThrowIfNull(e);
            return e.State == TransferState.Proposed && e.Proposal is { Manual: true }
                && (e.Marks & (Marks.Invalid | Marks.Returned | Marks.OldSettings)) == 0;
        }

        /// <summary>
        /// Die Zeile zum Ablegen (Freigabe): Name und Ordner des Vorschlags, „neuer Ordner“ und ein neuer Absender (Lang-, Kurzform). Null mit
        /// übersetztem Grund in <paramref name="why"/>, wenn es nichts abzulegen gibt: kein Vorschlag (erst benennen), ungültig, gerade in Arbeit.
        /// </summary>
        public static FileRow? RowFor(TransferEntry e, out string? why)
        {
            ArgumentNullException.ThrowIfNull(e);
            why = null;
            if (!IsOpen(e)) why = L.T("wird gerade abgelegt");
            else if (e.Proposal is not { Name.Length: > 0, Folder.Length: > 0 } p) why = L.T("noch kein Name oder Ziel – erst benennen (F2) bzw. ein Ziel wählen (Strg+O)");
            else if ((e.Marks & Marks.Invalid) != 0) why = p.Problem is { Length: > 0 } problem ? problem : L.T("ungültig");
            if (why != null) return null;
            Proposal q = e.Proposal!;
            (string Long, string Short)? sender = (e.Marks & Marks.NewSender) != 0 && q.NewSenderShort is { Length: > 0 } s
                ? (string.IsNullOrWhiteSpace(q.NewSenderLong) ? s : q.NewSenderLong!, s)
                : null;
            return new FileRow(e, q.Name, q.Folder, q.NewFolder, sender);
        }

        /// <summary>
        /// Übernimmt eine von Hand geänderte und lokal geprüfte Zeile (<see cref="ProposalCheck.Recheck"/>, ohne KI) auf dem frisch gelesenen Stand –
        /// nur, wenn der Eintrag noch derselbe ist (Datei, SHA-256) und offen. Vorschlag (eine Kopie, vermerkt als <see cref="Proposal.Manual"/>) und
        /// Marken aus der Prüfung; die Marken der Eingangsprüfung
        /// und „zurückgeholt“ bleiben (wie beim Vorschlag der KI). Der Eintrag wird <see cref="TransferState.Proposed"/>, ohne Fassung (von Hand
        /// Geprüftes ist nie „sicher“ und nie „alte Einstellungen“); die Zahl der KI-Versuche beginnt neu, eine Notiz verschwindet (außer
        /// „zurückgeholt“). Gibt den gespeicherten Eintrag zurück oder null (inzwischen abgelegt, entfernt …). Liste gesperrt: IOException.
        /// </summary>
        public static TransferEntry? ApplyManual(string jobDir, TransferEntry e, CheckedProposal c, StringComparer names)
        {
            ArgumentNullException.ThrowIfNull(e);
            ArgumentNullException.ThrowIfNull(c);
            ArgumentNullException.ThrowIfNull(names);
            TransferEntry? stored = null;
            new TransferStore(jobDir).Update(list =>
            {
                stored = null;
                if (list.FirstOrDefault(x => Same(x, e, names) && IsOpen(x)) is not { } x) return;
                Marks marks = (x.Marks & InboxRunner.KeptMarks) | c.Marks;
                Proposal p = c.Proposal.Copy();   // die Prüfung des Aufrufers bleibt, wie sie ist
                p.Safe = false;
                p.Manual = true;
                x.Proposal = p;
                x.Marks = marks;
                x.SettingsVersion = null;
                x.KiAttempts = 0;
                x.State = TransferState.Proposed;
                if ((marks & Marks.Returned) == 0) x.Note = null;
                stored = x;
            });
            return stored;
        }

        /// <summary>
        /// „Im Transfer lassen“ (Konzept 5.8): die offenen Einträge werden <see cref="TransferState.Deferred"/> – nicht vorbelegt, nie automatisch
        /// abgelegt, bis man sie freigibt, neu vorschlägt oder von Hand ändert. Gibt die Zahl der geänderten zurück. Liste gesperrt: IOException.
        /// </summary>
        public static int Defer(string jobDir, IReadOnlyList<TransferEntry> entries, StringComparer names)
        {
            ArgumentNullException.ThrowIfNull(entries);
            ArgumentNullException.ThrowIfNull(names);
            int n = 0;
            new TransferStore(jobDir).Update(list =>
            {
                n = 0;
                foreach (TransferEntry x in list.Where(x => IsOpen(x) && x.State != TransferState.Deferred && entries.Any(e => Same(x, e, names))))
                {
                    x.State = TransferState.Deferred;
                    n++;
                }
            });
            return n;
        }

        /// <summary>Derselbe Eintrag: gleicher Pfad im Transfer (verglichen wie das Dateisystem) und gleiche SHA-256.</summary>
        public static bool Same(TransferEntry a, TransferEntry b, StringComparer names)
            => names.Equals(FsPath.Normalize(a.File ?? ""), FsPath.Normalize(b.File ?? ""))
               && !string.IsNullOrEmpty(a.Sha) && string.Equals(a.Sha, b.Sha, StringComparison.OrdinalIgnoreCase);
    }
}
