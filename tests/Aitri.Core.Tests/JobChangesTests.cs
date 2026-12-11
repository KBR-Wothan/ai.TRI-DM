using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Folgen beim Speichern eines Jobs (Konzept 5.1 „Folgen für Vorhandenes“, Hauptkonzept 5.6) und die Prüfung der Ordner: Dateien in
    /// bisherigen Ordnern (verschieben oder liegen lassen), neue Archivwurzel, markierte Vorschläge, verschachtelte Ordner. In der
    /// Sprach-Sammlung, weil die Meldungen wörtlich verglichen werden (Minor 5: sonst schaltet ein paralleler Test die Sprache um).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class JobChangesTests
    {
        public JobChangesTests() => L.Init("de");

        static InboxJob Job() => new() { Name = "Belege", InputDir = @"D:\Scan", ArchiveRoot = @"D:\Archiv" };

        static InboxJob Copy(InboxJob j)
            => (InboxJob)JsonSerializer.Deserialize<JobDefinition>(JsonSerializer.Serialize<JobDefinition>(j, JobStore.Json), JobStore.Json)!;

        static FakeFileSystem Fs() => new FakeFileSystem()
            .AddDir(@"D:\Scan", FakeFileSystem.File("a.pdf"), FakeFileSystem.File("b.pdf"), FakeFileSystem.File("c.pdf.aitri-part"),
                FakeFileSystem.Dir("Transfer"), FakeFileSystem.Dir("Fehler"))
            .AddDir(@"D:\Scan\Transfer")
            .AddDir(@"D:\Scan\Fehler", FakeFileSystem.File("kaputt.pdf"), FakeFileSystem.File("kaputt.pdf.txt"));

        static string InputConsequence(int days) => L.F(
            "Der nächste Lauf verarbeitet sie: Nicht-PDFs kommen in den Fehlerordner, PDFs texterkannt in den Transferordner, ihre Originale nach „Originale“ und {0} in den Papierkorb.",
            days == 1 ? L.T("nach 1 Tag") : L.F("nach {0} Tagen", days));

        /// <summary>
        /// I1: Neue Ordner, in denen schon Dateien liegen, nennt das Speichern vorher – mit Zahl und Folge: beim neuen Job, bei geändertem
        /// Eingang, Transfer- oder Originale-Ordner (gezählt im neuen Ordner, nur direkt darin, ohne Teil- und Zwischendateien); ein neuer
        /// Ordner, der sich nicht lesen lässt, ebenso. Leere oder unveränderte Ordner und der Fehlerordner nicht.
        /// </summary>
        [Fact]
        public void Occupied_NewFoldersWithFiles_CountAndConsequence()
        {
            FakeFileSystem fs = Fs()
                .AddDir(@"D:\Belege", FakeFileSystem.File("x.pdf"))
                .AddDir(@"D:\Alt", FakeFileSystem.File("o1.pdf"), FakeFileSystem.File("o2.pdf"), FakeFileSystem.Dir("unter"))
                .AddDir(@"D:\Leer");

            // neuer Job: im Eingang zwei Scans (die Teildatei zählt nicht); Transfer leer, Originale gibt es nicht
            string input = Assert.Single(JobChanges.Occupied(null, Job(), fs));
            Assert.Equal(L.F("Im Eingang „{0}“ liegen schon {1}.", @"D:\Scan", Format.Counts(2, 0)) + " " + InputConsequence(30), input);
            InboxJob oneDay = Job();
            oneDay.KeepDays = 1;
            Assert.EndsWith(InputConsequence(1), Assert.Single(JobChanges.Occupied(null, oneDay, fs)));
            InboxJob noKeep = Job();
            noKeep.KeepOriginals = false;
            Assert.EndsWith(L.T("Der nächste Lauf verarbeitet sie: Nicht-PDFs kommen in den Fehlerordner, PDFs texterkannt in den Transferordner und ihre Originale in den Papierkorb."),
                Assert.Single(JobChanges.Occupied(null, noKeep, fs)));

            // geändert: Transfer und Originale in Ordner mit Dateien (Unterordner zählen nicht); Fehlerordner und unveränderter Eingang nicht
            InboxJob before = Job();
            InboxJob after = Copy(before);
            after.TransferDir = @"D:\Belege";
            after.OriginalsDir = @"D:\Alt";
            after.ErrorDir = @"D:\Scan\Fehler2";
            IReadOnlyList<string> changed = JobChanges.Occupied(before, after, fs);
            Assert.Equal(2, changed.Count);
            Assert.Equal(L.F("Im Transferordner „{0}“ liegen schon {1}.", @"D:\Belege", Format.Counts(1, 0)) + " "
                + L.T("Jede PDF darin kommt in die Vorschlagsliste und wird beim Ablegen ins Archiv verschoben."), changed[0]);
            Assert.Equal(L.F("Im Ordner der Originale „{0}“ liegen schon {1}.", @"D:\Alt", Format.Counts(2, 0)) + " "
                + L.T("Sie bleiben, wo sie sind – in den Papierkorb kommen nur Originale, die der Belegeingang selbst dorthin gebracht hat."), changed[1]);

            // ein neuer, leerer Eingang: nichts zu fragen; nichts geändert: nichts
            after = Copy(before);
            after.InputDir = @"D:\Leer";
            Assert.Empty(JobChanges.Occupied(before, after, fs));
            Assert.Empty(JobChanges.Occupied(before, Copy(before), fs));

            // nicht lesbar: genannt, mit Grund und Folge
            fs.Fail(@"D:\Belege");
            after = Copy(before);
            after.InputDir = @"D:\Belege";
            string unreadable = Assert.Single(JobChanges.Occupied(before, after, fs));
            Assert.StartsWith(L.F("Ob im Eingang „{0}“ schon Dateien liegen, ließ sich nicht prüfen ({1}).", @"D:\Belege", "Fehler " + FsError.AccessDenied), unreadable);
            Assert.EndsWith(InputConsequence(30), unreadable);
        }

        /// <summary>
        /// Kerntest der Meldung beim Speichern: neuer Name, Ordner mit Dateien (Frage „verschieben / liegen lassen“: mit bisherigem und neuem
        /// Ordner), Ordner ohne Dateien (nur Hinweis), neue Archivwurzel (neu einlesen, Gelerntes bleibt), andere Vorlage (Vorschläge
        /// markiert, abgelegte Dateien bleiben), andere Absenderliste, entzogene Erlaubnis, und immer „ab dem nächsten Lauf“.
        /// </summary>
        [Fact]
        public void SaveMessage_ListsConsequences()
        {
            FakeFileSystem fs = Fs();
            var ki = new KiSettings();
            InboxJob before = Job();
            before.Preauth = new JobPreauth { ProviderId = "claude", Sends = KiData.Content, ConfirmedUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) };
            InboxJob after = Copy(before);
            after.Name = "Belege privat";
            after.InputDir = @"D:\Neu";              // Transfer, Fehler, Originale (Vorgaben) wandern mit
            after.ErrorDir = @"D:\Fehler";
            after.ArchiveRoot = @"D:\Archiv2";
            after.Naming.Template = "{Datum:yyyy-MM-dd} {Absender} {Betreff}";
            after.SendersOf = "Belege Firma";
            after.Preauth = null;

            var changes = JobChanges.Describe(before, after, fs, ki);
            string[] messages = changes.Select(c => c.Message).ToArray();

            Assert.Contains(L.F("Der Job heißt künftig „{0}“ – Einstellungsdatei und Ordner des Jobs werden umbenannt.", "Belege privat"), messages);

            // Eingang mit zwei Dateien (die Teildatei zählt nicht): Frage mit bisherigem und neuem Ordner
            JobChange input = Assert.Single(changes, c => c.OldDir == @"D:\Scan");
            Assert.Equal(@"D:\Neu", input.NewDir);
            Assert.Equal(L.F("Im {0} „{1}“ liegen noch {2}.", L.T("bisherigen Eingang"), @"D:\Scan", Format.Counts(2, 0)), input.Message);
            // Fehlerordner mit Datei und Begründung
            JobChange error = Assert.Single(changes, c => c.OldDir == @"D:\Scan\Fehler");
            Assert.Equal(@"D:\Fehler", error.NewDir);
            Assert.Contains(Format.Counts(2, 0), error.Message);
            // Transfer leer, Originale gibt es nicht: nur Hinweis, keine Frage
            Assert.Contains(L.F("{0}: jetzt „{1}“ (bisher „{2}“).", L.T("Transferordner"), @"D:\Neu\Transfer", @"D:\Scan\Transfer"), messages);
            Assert.Contains(L.F("{0}: jetzt „{1}“ (bisher „{2}“).", L.T("Ordner der Originale"), @"D:\Neu\Originale", @"D:\Scan\Originale"), messages);
            Assert.Equal(2, changes.Count(c => c.OldDir != null));

            Assert.Contains(L.T("Archivordner geändert: Der Beispielbestand wird neu eingelesen; Gelerntes mit Zielen außerhalb der neuen Wurzel wird nicht mehr verwendet, aber nicht gelöscht."), messages);
            Assert.Contains(L.T("Vorschläge, die schon in der Vorschlagsliste stehen, bleiben, wie sie sind, und werden als „vor Änderung der Einstellungen erstellt“ markiert; „Neu vorschlagen“ erzeugt sie mit den neuen Einstellungen."), messages);
            Assert.Contains(L.T("Bereits abgelegte Dateien werden nicht nachträglich umbenannt oder verschoben."), messages);
            Assert.Contains(L.F("Absenderliste: Der Job benutzt jetzt die Liste des Jobs „{0}“; seine eigene bleibt erhalten.", "Belege Firma"), messages);
            Assert.Contains(L.T("Die Erlaubnis für Läufe ohne Fenster ist entzogen – ohne Fenster sendet der Job nichts."), messages);
            Assert.Equal(L.T("Änderungen gelten ab dem nächsten Lauf; ein laufender Lauf wird nicht verändert."), messages[^1]);

            // nichts geändert: keine Folgen
            Assert.Empty(JobChanges.Describe(before, Copy(before), fs, ki));

            // nur die Hinweise: Vorschläge markiert, sonst nichts über Ordner oder Archiv
            InboxJob hints = Copy(before);
            hints.Naming.Hints = "MM = Max Mustermann";
            string[] h = JobChanges.Describe(before, hints, fs, ki).Select(c => c.Message).ToArray();
            Assert.Equal(2, h.Length);
            Assert.Contains(L.T("Vorschläge, die schon in der Vorschlagsliste stehen, bleiben, wie sie sind, und werden als „vor Änderung der Einstellungen erstellt“ markiert; „Neu vorschlagen“ erzeugt sie mit den neuen Einstellungen."), h);

            // neuer Job: ein Hinweis, keine Frage
            JobChange created = Assert.Single(JobChanges.Describe(null, after, fs, ki));
            Assert.Null(created.OldDir);

            // bisheriger Ordner nicht lesbar: gefragt wird trotzdem (liegen lassen ist die sichere Wahl)
            fs.Fail(@"D:\Scan\Fehler");
            JobChange unreadable = Assert.Single(JobChanges.Describe(before, after, fs, ki), c => c.OldDir == @"D:\Scan\Fehler");
            Assert.Contains("Fehler AccessDenied", unreadable.Message);
        }

        [Fact]
        public void NeedsReindex_NewJob_Root_Template_Excluded()
        {
            StringComparer names = StringComparer.OrdinalIgnoreCase;
            InboxJob before = Job();
            Assert.True(JobChanges.NeedsReindex(null, before, names));
            Assert.False(JobChanges.NeedsReindex(before, Copy(before), names));
            InboxJob same = Copy(before);
            same.ArchiveRoot = @"d:\archiv\";                 // nur anders geschrieben
            same.Naming.Hints = "anders";
            Assert.False(JobChanges.NeedsReindex(before, same, names));
            InboxJob root = Copy(before);
            root.ArchiveRoot = @"D:\Archiv2";
            Assert.True(JobChanges.NeedsReindex(before, root, names));
            InboxJob template = Copy(before);
            template.Naming.Template = "{Absender} {Betreff}";
            Assert.True(JobChanges.NeedsReindex(before, template, names));
            InboxJob excluded = Copy(before);
            excluded.Excluded.Add("_Bilder");
            Assert.True(JobChanges.NeedsReindex(before, excluded, names));

            // ausgeschlossene Ordner werden mit dem Vergleich des Dateisystems verglichen (M10)
            InboxJob lower = Copy(excluded);
            lower.Excluded[0] = "_bilder";
            Assert.False(JobChanges.NeedsReindex(excluded, lower, StringComparer.OrdinalIgnoreCase));
            Assert.True(JobChanges.NeedsReindex(excluded, lower, StringComparer.Ordinal));
        }

        /// <summary>„Liegen lassen“ vermerkt den bisherigen Ordner seiner Rolle; ist dort schon ein anderer vermerkt, geht nur „verschieben“.</summary>
        [Fact]
        public void KeepOld_SetsLegacy_OnlyWhenFree()
        {
            StringComparer names = StringComparer.OrdinalIgnoreCase;
            InboxJob before = Job();
            InboxJob after = Copy(before);
            after.InputDir = @"D:\Neu";
            var changes = JobChanges.Describe(before, after, Fs(), new KiSettings());
            JobChange input = Assert.Single(changes, c => c.OldDir == @"D:\Scan");
            Assert.True(JobChanges.KeepOld(before, after, input, names));
            Assert.Equal(@"D:\Scan", after.Legacy.Input);
            Assert.Null(after.Legacy.Error);
            JobChange error = Assert.Single(changes, c => c.OldDir == @"D:\Scan\Fehler");
            Assert.True(JobChanges.KeepOld(before, after, error, names));
            Assert.Equal(@"D:\Scan\Fehler", after.Legacy.Error);
            Assert.Null(JobChanges.Validate(after, names));   // bisheriger Eingang samt Vorgabe-Unterordner: kein Widerspruch

            // schon ein anderer bisheriger Eingang vermerkt (noch nicht abgearbeitet): nicht überschreiben
            InboxJob again = Copy(before);
            again.Legacy.Input = @"D:\GanzAlt";
            InboxJob moved = Copy(again);
            moved.InputDir = @"D:\Neu";
            Assert.False(JobChanges.KeepOld(again, moved, input, names));
            Assert.Equal(@"D:\GanzAlt", moved.Legacy.Input);

            // keine Frage (ohne bisherigen Ordner): nichts
            Assert.False(JobChanges.KeepOld(before, after, new JobChange("x", null, null), names));
        }

        /// <summary>
        /// Ruling R37: „Verschieben“ vermerkt den bisherigen Ordner ebenso wie „liegen lassen“, wenn für seine Rolle kein anderer vermerkt ist –
        /// was der Auftrag nicht verschiebt (Konflikt, Fehler, Abbruch), arbeitet der Job dort weiter ab; leer geworden vergisst ihn der Lauf. Ist
        /// schon ein anderer vermerkt, bleibt der Vermerk, und es wird nur verschoben (liegen lassen geht dann nicht). Die Meldung sagt, was gilt.
        /// </summary>
        [Fact]
        public void Decide_MoveAlsoNotesOldFolder_OnlyWhenFree()
        {
            StringComparer names = StringComparer.OrdinalIgnoreCase;
            InboxJob before = Job();
            InboxJob after = Copy(before);
            after.InputDir = @"D:\Neu";
            JobChange input = Assert.Single(JobChanges.Describe(before, after, Fs(), new KiSettings()), c => c.OldDir == @"D:\Scan");

            // verschieben, Platz frei: vermerkt
            InboxJob move = Copy(after);
            Assert.Equal(input.Message + " " + L.F("Die Dateien werden nach „{0}“ verschoben; was dabei liegen bleibt (Konflikt, Fehler, Abbruch), arbeitet der Job im bisherigen Ordner weiter ab, bis er leer ist.", @"D:\Neu"),
                JobChanges.Decide(before, move, input, move: true, names));
            Assert.Equal(@"D:\Scan", move.Legacy.Input);

            // liegen lassen, Platz frei: vermerkt
            InboxJob keep = Copy(after);
            Assert.Equal(input.Message + " " + L.T("Die Dateien bleiben dort; der Job arbeitet sie weiter ab."), JobChanges.Decide(before, keep, input, move: false, names));
            Assert.Equal(@"D:\Scan", keep.Legacy.Input);

            // schon ein anderer bisheriger Eingang vermerkt: verschieben lässt ihn stehen, liegen lassen geht nicht
            InboxJob taken = Copy(before);
            taken.Legacy.Input = @"D:\GanzAlt";
            InboxJob takenMove = Copy(taken);
            takenMove.InputDir = @"D:\Neu";
            Assert.Equal(input.Message + " " + L.F("Die Dateien werden nach „{0}“ verschoben.", @"D:\Neu"), JobChanges.Decide(taken, takenMove, input, move: true, names));
            Assert.Equal(@"D:\GanzAlt", takenMove.Legacy.Input);
            InboxJob takenKeep = Copy(taken);
            takenKeep.InputDir = @"D:\Neu";
            Assert.Null(JobChanges.Decide(taken, takenKeep, input, move: false, names));
            Assert.Equal(@"D:\GanzAlt", takenKeep.Legacy.Input);
            Assert.Equal(L.T("Für diese Rolle ist schon ein früherer Ordner vermerkt, dessen Dateien noch abgearbeitet werden."),
                JobChanges.KeepProblem(taken, takenKeep, input, names));
            Assert.Null(JobChanges.KeepProblem(before, Copy(after), input, names));
        }

        /// <summary>
        /// M6: Der neue Eingang liegt in einem Unterordner des bisherigen. Mit dem bisherigen Eingang als Vermerk lägen die neuen
        /// Vorgabe-Unterordner (Transfer, Fehler, Originale) in ihm – der Job wäre ungültig. Liegen lassen geht dann nicht (Grund vorab, vor der
        /// Frage), verschoben wird ohne Vermerk; der Job bleibt gültig.
        /// </summary>
        [Fact]
        public void Decide_NestedNewInput_KeepNotPossible_MoveWithoutLegacy()
        {
            StringComparer names = StringComparer.OrdinalIgnoreCase;
            InboxJob before = Job();
            InboxJob after = Copy(before);
            after.InputDir = @"D:\Scan\Neu";
            JobChange input = Assert.Single(JobChanges.Describe(before, after, Fs(), new KiSettings()), c => c.OldDir == @"D:\Scan");
            Assert.Null(JobChanges.Validate(after, names));

            string? why = JobChanges.KeepProblem(before, after, input, names);
            Assert.NotNull(why);
            Assert.StartsWith(L.F("Die Ordner des Jobs widersprechen sich: {0}", "").TrimEnd(), why);
            Assert.Null(after.Legacy.Input);   // nur geprüft, nichts vermerkt

            Assert.Null(JobChanges.Decide(before, after, input, move: false, names));
            Assert.Null(after.Legacy.Input);
            Assert.Equal(input.Message + " " + L.F("Die Dateien werden nach „{0}“ verschoben.", @"D:\Scan\Neu"), JobChanges.Decide(before, after, input, move: true, names));
            Assert.Null(after.Legacy.Input);
            Assert.Null(JobChanges.Validate(after, names));
        }

        /// <summary>
        /// M5: „Erlaubnis entziehen“ an einer Stelle im Kern – Vorautorisierung weg, Zeitplan, „Beim Öffnen prüfen“ und automatisches Ablegen
        /// aus; Minuten und Uhrzeit des Zeitplans bleiben (wieder einschalten ohne neu eintippen). Liefert, ob sich etwas geändert hat.
        /// </summary>
        [Fact]
        public void WithdrawPreauth_ClearsPreauthAndUnattendedSwitches()
        {
            InboxJob j = Job();
            j.Schedule = new Schedule(ScheduleKind.DailyAt, 45, new TimeOnly(7, 30));
            j.RunOnAppStart = true;
            j.Filing = FilingMode.AutoSafe;
            j.Preauth = new JobPreauth { ProviderId = "claude", Scheduled = true, AutoChanges = true };
            Assert.True(j.WithdrawPreauth());
            Assert.Null(j.Preauth);
            Assert.Equal(new Schedule(ScheduleKind.Off, 45, new TimeOnly(7, 30)), j.Schedule);
            Assert.False(j.RunOnAppStart);
            Assert.Equal(FilingMode.ProposalList, j.Filing);
            Assert.False(j.WithdrawPreauth());   // nichts mehr zu tun

            // nur die Schalter (ohne die Vorautorisierung), z. B. bei „Jedes Mal fragen“
            InboxJob k = Job();
            k.Filing = FilingMode.AutoSafe;
            k.Preauth = new JobPreauth { ProviderId = "claude" };
            Assert.True(k.SwitchUnattendedOff());
            Assert.NotNull(k.Preauth);
            Assert.Equal(FilingMode.ProposalList, k.Filing);
            Assert.False(k.SwitchUnattendedOff());
        }

        [Fact]
        public void Validate_RequiredAndNestedFolders()
        {
            StringComparer names = StringComparer.OrdinalIgnoreCase;
            Assert.Equal(L.T("Bitte einen Eingangsordner angeben."), JobChanges.Validate(new InboxJob { ArchiveRoot = @"D:\Archiv" }, names));
            Assert.Equal(L.T("Bitte einen Archivordner angeben."), JobChanges.Validate(new InboxJob { InputDir = @"D:\Scan" }, names));
            Assert.Equal(L.F("Die Ordner des Jobs brauchen vollständige Pfade – {0} „{1}“ ist keiner.", L.T("der Eingang"), "Scan"),
                JobChanges.Validate(new InboxJob { InputDir = "Scan", ArchiveRoot = @"D:\Archiv" }, names));
            Assert.Null(JobChanges.Validate(Job(), names));

            InboxJob Bad(Action<InboxJob> change)
            {
                InboxJob j = Job();
                change(j);
                return j;
            }
            // Archiv im Eingang und umgekehrt
            Assert.Equal(L.F("Die Ordner des Jobs widersprechen sich: {0} ({1}) liegt in einem anderen Ordner des Jobs – {2} ({3}).",
                    L.T("der Archivordner"), @"D:\Scan\Archiv", L.T("der Eingang"), @"D:\Scan"),
                JobChanges.Validate(Bad(j => j.ArchiveRoot = @"D:\Scan\Archiv"), names));
            Assert.NotNull(JobChanges.Validate(Bad(j => j.InputDir = @"D:\Archiv\Scan"), names));
            Assert.NotNull(JobChanges.Validate(Bad(j => j.ArchiveRoot = @"d:\scan"), names));
            // Transfer gleich dem Archiv, Fehler im Transfer, eigener Unterordner im Eingang (keine Vorgabe)
            Assert.Equal(L.F("Die Ordner des Jobs widersprechen sich: {0} und {1} sind derselbe Ordner ({2}).", L.T("der Transferordner"), L.T("der Archivordner"), @"D:\Archiv"),
                JobChanges.Validate(Bad(j => j.TransferDir = @"D:\Archiv"), names));
            Assert.NotNull(JobChanges.Validate(Bad(j => { j.TransferDir = @"D:\T"; j.ErrorDir = @"D:\T\F"; }), names));
            Assert.NotNull(JobChanges.Validate(Bad(j => j.TransferDir = @"D:\Scan\Zwischen"), names));
            Assert.NotNull(JobChanges.Validate(Bad(j => j.TransferDir = @"D:\Scan\Fehler"), names));   // Vorgabe einer anderen Rolle
            // Vorgabe-Unterordner, auch ausdrücklich eingetragen, und Ordner daneben: in Ordnung
            Assert.Null(JobChanges.Validate(Bad(j => j.TransferDir = @"D:\Scan\Transfer"), names));
            Assert.Null(JobChanges.Validate(Bad(j => { j.TransferDir = @"D:\T"; j.ErrorDir = @"D:\F"; j.OriginalsDir = @"D:\O"; }), names));
            // ein bisheriger Ordner zählt mit
            Assert.NotNull(JobChanges.Validate(Bad(j => j.Legacy.Input = @"D:\Archiv\Alt"), names));
            Assert.Null(JobChanges.Validate(Bad(j => j.Legacy.Input = @"D:\Scan"), names));   // gleich dem jetzigen: kein Widerspruch
        }
    }
}
