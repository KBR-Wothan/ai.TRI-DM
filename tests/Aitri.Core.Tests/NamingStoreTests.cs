using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// naming.json und Absender.txt über Prozesse (Konzept 5.6, Pflichtpunkt „Sperre“ aus Stand 2): Zugänge unter <see cref="FileLock"/> auf
    /// dem frisch gelesenen Stand, Bearbeiten der ganzen Liste dreifach zusammengeführt.
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class NamingStoreTests : IDisposable
    {
        readonly TempTree _t = new("aitri-naming-");

        public NamingStoreTests() => L.Init("de");

        public void Dispose() => _t.Dispose();

        string Dir => _t.P("Einstellungen");

        NamingStore Store(bool canSave = true) => new(new SettingsStore(new SettingsPlace(Dir, true, canSave, null)));

        static SenderList List(params (string Long, string Short)[] e)
        {
            var s = new SenderList();
            foreach (var (l, sh) in e) s.Add(l, sh);
            return s;
        }

        static string[] Longs(SenderList s) => s.Entries.Select(e => e.Long).OrderBy(x => x, StringComparer.Ordinal).ToArray();

        // ---------- naming.json ----------

        [Fact]
        public void NamingStore_TwoWriters_NoTornFile_NoLostAdd()
        {
            NamingStore a = Store(), b = Store();
            Task.WaitAll(
                Task.Run(() => { for (int i = 0; i < 100; i++) a.AddSender("Absender A" + i + " GmbH", "A" + i); }),
                Task.Run(() => { for (int i = 0; i < 100; i++) b.AddSender("Absender B" + i + " GmbH", "B" + i); }));

            string text = File.ReadAllText(Path.Combine(Dir, NamingStore.FileName));
            using (JsonDocument.Parse(text)) { }   // keine halbe Datei
            var (_, senders) = Store().Load();
            Assert.Equal(200, senders.Entries.Count);
            Assert.Empty(Directory.GetFiles(Dir, "*.tmp"));
            Assert.Empty(Directory.GetFiles(Dir, "naming.json.defekt*"));
        }

        [Fact]
        public void NamingStore_AddSender_ReplacesSameLongForm_KeepsProfile()
        {
            NamingStore s = Store();
            var (p, list) = s.Load();
            p.Hints = "MM = Max Mustermann";
            s.Save(p, list);
            s.AddSender("Musterbank AG", "Musterbank");
            s.AddSender("musterbank ag", "MB");
            var (p2, l2) = Store().Load();
            Assert.Equal("MM = Max Mustermann", p2.Hints);
            Assert.Equal(new[] { ("musterbank ag", "MB") }, l2.Entries.ToArray());
        }

        [Fact]
        public void NamingStore_DialogSave_KeepsOthersAdds_AppliesOwnDeletes()
        {
            NamingStore mine = Store(), other = Store();
            mine.AddSender("Finanzamt Musterstadt", "FA Musterstadt");
            mine.AddSender("Musterbank AG", "Musterbank");
            mine.AddSender("Musterversicherung a.G.", "Musterversicherung");
            mine.AddSender("Notar Dr. Beispiel", "Notar Beispiel");

            // der Dialog öffnet: Grundlage = Stand beim Öffnen
            var (profile, senders) = mine.Load();
            NamingFile baseline = mine.LastLoaded();
            SenderList edited = senders.Clone();
            edited.Remove("Musterbank AG");                                            // eigene Löschung
            edited.Add("Musterversicherung a.G.", "MV");                               // eigene Änderung
            edited.Add("Landeshauptstadt Musterstadt", "LH Musterstadt");              // eigener Zugang
            profile.Template = "{Absender} {Betreff}";

            // inzwischen: ein anderer Prozess legt einen Absender ab, ändert die Kurzform eines unberührten Eintrags und schreibt ins Profil
            other.AddSender("Stadtwerke Musterstadt", "Stadtwerke");
            other.AddSender("Notar Dr. Beispiel", "Notar B.");
            var (op, _) = other.Load();
            op.Hints = "von anderswo";
            op.MaxPages = 9;
            other.Save(op, other.Load().Senders);

            mine.Save(profile, edited, baseline);

            var (p2, s2) = Store().Load();
            Assert.Equal(new[] { "Finanzamt Musterstadt", "Landeshauptstadt Musterstadt", "Musterversicherung a.G.", "Notar Dr. Beispiel", "Stadtwerke Musterstadt" }, Longs(s2));
            Assert.DoesNotContain("Musterbank AG", Longs(s2));                          // eigene Löschung gilt
            Assert.Equal("MV", s2.ShortFor("Musterversicherung a.G."));                 // eigene Änderung gilt
            Assert.Equal("Stadtwerke", s2.ShortFor("Stadtwerke Musterstadt"));          // Zugang des anderen bleibt
            Assert.Equal("Notar B.", s2.ShortFor("Notar Dr. Beispiel"));                // vom anderen geändert, von mir unberührt
            // Profil feldweise: selbst Geändertes gewinnt, sonst der Stand der Datei
            Assert.Equal(("{Absender} {Betreff}", "von anderswo", 9), (p2.Template, p2.Hints, p2.MaxPages));
        }

        [Fact]
        public void NamingStore_DialogSave_OwnChangeBeatsOthersChange_OthersDeleteOfUntouchedApplies()
        {
            NamingStore mine = Store(), other = Store();
            mine.AddSender("Finanzamt Musterstadt", "FA Musterstadt");
            mine.AddSender("Musterbank AG", "Musterbank");
            var (p, senders) = mine.Load();
            NamingFile baseline = mine.LastLoaded();

            var theirs = other.Load().Senders;
            theirs.Remove("Musterbank AG");
            theirs.Add("Finanzamt Musterstadt", "FA anders");
            var (op, _) = other.Load();
            other.Save(op, theirs);

            var edited = senders.Clone();
            edited.Add("Finanzamt Musterstadt", "FA Meins");
            mine.Save(p, edited, baseline);

            var s2 = Store().Load().Senders;
            Assert.Equal(new[] { ("Finanzamt Musterstadt", "FA Meins") }, s2.Entries.ToArray());
        }

        [Fact]
        public void NamingStore_Save_TwoArguments_UsesLastLoaded_AndWorksWithoutLoad()
        {
            NamingStore a = Store();
            a.AddSender("Musterbank AG", "Musterbank");

            // Stand-2-Aufrufer: laden, ändern, speichern
            var (p, s) = a.Load();
            s.Add("Notar Dr. Beispiel", "Notar Beispiel");
            // ein anderer Prozess legt dazwischen etwas ab
            Store().AddSender("Stadtwerke Musterstadt", "Stadtwerke");
            a.Save(p, s);
            Assert.Equal(new[] { "Musterbank AG", "Notar Dr. Beispiel", "Stadtwerke Musterstadt" }, Longs(Store().Load().Senders));

            // frischer Store ohne Laden: wie bisher ersetzt der eigene Stand den der Datei
            NamingStore fresh = Store();
            fresh.Save(new NamingProfile(), List(("Eigene AG", "Eigene")));
            Assert.Equal(new[] { "Eigene AG" }, Longs(Store().Load().Senders));

            // nach dem Speichern gilt der gespeicherte Stand als Grundlage: eine Löschung beim nächsten Speichern wirkt
            var (p2, s2) = a.Load();
            s2.Add("Zwei AG", "Zwei");
            a.Save(p2, s2);
            s2.Remove("Eigene AG");
            a.Save(p2, s2);
            Assert.Equal(new[] { "Zwei AG" }, Longs(Store().Load().Senders));
        }


        [Fact]
        public void NamingStore_SecondSaveOfSameDialog_KeepsOthersAddsAndProfileChanges()
        {
            NamingStore mine = Store(), other = Store();
            mine.AddSender("Finanzamt Musterstadt", "FA Musterstadt");
            var (p, s) = mine.Load();                      // Dialog öffnet: Grundlage {A}

            other.AddSender("Stadtwerke Musterstadt", "Stadtwerke");   // X von einem anderen Fenster
            var (op, os) = other.Load();
            op.MaxPages = 9;                                // und eine Profiländerung
            other.Save(op, os);

            s.Add("Musterbank AG", "Musterbank");           // erstes Speichern (Y)
            mine.Save(p, s);
            s.Add("Notar Dr. Beispiel", "Notar Beispiel");  // zweites Speichern (Z)
            mine.Save(p, s);

            var (p2, s2) = Store().Load();
            Assert.Equal(new[] { "Finanzamt Musterstadt", "Musterbank AG", "Notar Dr. Beispiel", "Stadtwerke Musterstadt" }, Longs(s2));
            Assert.Equal(9, p2.MaxPages);
        }

        [Fact]
        public void NamingStore_CannotSave_WritesNothing()
        {
            NamingStore ro = Store(canSave: false);
            ro.AddSender("Musterbank AG", "Musterbank");
            var (p, s) = ro.Load();
            ro.Save(p, s);
            Assert.False(Directory.Exists(Dir) && Directory.GetFiles(Dir).Length > 0);
        }

        // ---------- Absender.txt eines Jobs ----------

        [Fact]
        public void JobSenders_AddDuringDialog_Kept()
        {
            string jobDir = _t.P("Jobs/Belege");
            var dialog = new JobSenders(jobDir);
            var elsewhere = new JobSenders(jobDir);
            dialog.Add("Finanzamt Musterstadt", "FA Musterstadt");
            dialog.Add("Musterbank AG", "Musterbank");

            SenderList baseline = dialog.Load();
            SenderList edited = baseline.Clone();
            edited.Remove("Finanzamt Musterstadt");
            edited.Add("Musterbank AG", "MB");

            elsewhere.Add("Notar Dr. Beispiel", "Notar Beispiel");   // ein Lauf legt währenddessen ab
            dialog.Save(edited, baseline);

            SenderList result = new JobSenders(jobDir).Load();
            Assert.Equal(new[] { ("Musterbank AG", "MB"), ("Notar Dr. Beispiel", "Notar Beispiel") }, result.Entries.OrderBy(e => e.Long, StringComparer.Ordinal).ToArray());
        }

        [Fact]
        public void JobSenders_Missing_Empty_NothingCreated_TwoWriters_NoLostAdd()
        {
            string jobDir = _t.P("Jobs/Belege");
            Assert.Empty(new JobSenders(jobDir).Load().Entries);
            Assert.False(Directory.Exists(jobDir));
            JobSenders a = new(jobDir), b = new(jobDir);
            Task.WaitAll(
                Task.Run(() => { for (int i = 0; i < 50; i++) a.Add("Absender A" + i, "A" + i); }),
                Task.Run(() => { for (int i = 0; i < 50; i++) b.Add("Absender B" + i, "B" + i); }));
            Assert.Equal(100, new JobSenders(jobDir).Load().Entries.Count);
            Assert.Empty(Directory.GetFiles(jobDir, "*.tmp"));
        }


        [Fact]
        public void JobSenders_CommentLines_SurviveAddAndSave()
        {
            string jobDir = _t.Dir("Jobs/Belege");
            File.WriteAllText(Path.Combine(jobDir, "Absender.txt"), "# Meine Liste\nMusterbank AG=Musterbank\n# Stand 2026\n");
            var js = new JobSenders(jobDir);
            js.Add("Notar Dr. Beispiel", "Notar Beispiel");
            SenderList baseline = js.Load();
            SenderList edited = baseline.Clone();
            edited.Remove("Musterbank AG");
            js.Save(edited, baseline);

            string text = File.ReadAllText(Path.Combine(jobDir, "Absender.txt"));
            Assert.Contains("# Meine Liste", text);
            Assert.Contains("# Stand 2026", text);
            Assert.Equal(new[] { "Notar Dr. Beispiel" }, Longs(js.Load()));
            Assert.Empty(Directory.GetFiles(jobDir, "Absender.txt.defekt-*"));   // Kommentare sind keine Fehler
        }

        [Fact]
        public void JobSenders_ManuallyEditedFile_BadLinesKeptAside_BeforeRewrite()
        {
            string jobDir = _t.Dir("Jobs/Belege");
            File.WriteAllText(Path.Combine(jobDir, "Absender.txt"), "Musterbank AG=Musterbank\nkaputte Zeile ohne Gleichheitszeichen\n");
            var js = new JobSenders(jobDir);
            Assert.Single(js.Load().Entries);
            js.Add("Notar Dr. Beispiel", "Notar Beispiel");
            Assert.Equal(2, js.Load().Entries.Count);
            string kept = Assert.Single(Directory.GetFiles(jobDir, "Absender.txt.defekt-*"));
            Assert.Contains("kaputte Zeile", File.ReadAllText(kept));
        }

        // ---------- SenderList ----------

        [Fact]
        public void SenderList_RenameShort_Merges()
        {
            SenderList s = List(("Finanzamt Musterstadt", "FA Musterstadt"), ("FA Musterstadt, Stelle 2", "Finanzamt Stelle"), ("Musterbank AG", "Musterbank"), ("Finanzamt Musterstadt Land", "Finanzamt Stelle"));

            s.RenameShort("finanzamt stelle", "FA Musterstadt");   // wie bei der Suche: ohne Groß/Klein

            Assert.Equal(new[] { "FA Musterstadt", "FA Musterstadt", "Musterbank", "FA Musterstadt" }, s.Entries.Select(e => e.Short));
            Assert.Equal("FA Musterstadt", s.ShortFor("Finanzamt Musterstadt Land"));
            Assert.Equal(4, s.Entries.Count);                        // nichts verloren, Reihenfolge bleibt

            s.RenameShort("Gibt es nicht", "Egal");                   // nichts zu tun
            Assert.Equal(4, s.Entries.Count);
            Assert.Throws<ArgumentException>(() => s.RenameShort("Musterbank", ""));
            Assert.Throws<ArgumentException>(() => s.RenameShort("Musterbank", "a/b"));
            Assert.Equal("Musterbank", s.ShortFor("Musterbank AG"));
        }
    }
}
