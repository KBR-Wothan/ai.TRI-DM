using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace Aitri.Core.Tests
{
    public class SettingsTests : IDisposable
    {
        readonly string _tmp = Path.Combine(Path.GetTempPath(), "aitri-settings-" + Guid.NewGuid().ToString("N"));

        public SettingsTests() => Directory.CreateDirectory(_tmp);

        public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

        string Sub(string name) { var d = Path.Combine(_tmp, name); Directory.CreateDirectory(d); return d; }

        static SettingsPlace Place(string dir, bool canSave = true) => new(dir, false, canSave, null);

        // ---- Ort ----

        [Fact]
        public void Resolve_ExeDirWritable_PortableEinstellungen()
        {
            string exe = Sub("exe"), data = Sub("appdata");
            var p = SettingsLocation.Resolve(exe, data, _ => true);
            Assert.Equal(Path.Combine(exe, "Einstellungen"), p.Dir);
            Assert.True(p.Portable);
            Assert.True(p.CanSave);
            Assert.Null(p.Warning);
        }

        [Fact]
        public void AppFolder_IsExactlyAiTri()
        {
            // Windows unterscheidet Groß-/Kleinschreibung nicht; der Name soll aber genau so geschrieben sein
            Assert.Equal("ai.TRI", SettingsLocation.AppFolder);
        }

        [Fact]
        public void Resolve_ExeDirReadOnly_UsesAppDataAitri()
        {
            string exe = Sub("exe"), data = Sub("appdata");
            string portableDir = Path.Combine(exe, "Einstellungen");
            var p = SettingsLocation.Resolve(exe, data, dir => dir != portableDir);
            Assert.Equal(Path.Combine(data, "ai.TRI"), p.Dir);
            Assert.False(p.Portable);
            Assert.True(p.CanSave);
            Assert.Null(p.Warning);
        }

        [Fact]
        public void Resolve_PortableTxt_ReadOnly_WarnsAndCannotSave()
        {
            string exe = Sub("exe"), data = Sub("appdata");
            File.WriteAllText(Path.Combine(exe, "portable.txt"), "");
            var checkedDirs = new System.Collections.Generic.List<string>();
            var p = SettingsLocation.Resolve(exe, data, d => { checkedDirs.Add(d); return false; });
            Assert.Equal(Path.Combine(exe, "Einstellungen"), p.Dir);
            Assert.True(p.Portable);
            Assert.False(p.CanSave);
            Assert.False(string.IsNullOrWhiteSpace(p.Warning));
            Assert.DoesNotContain(Path.Combine(data, "ai.TRI"), checkedDirs);   // AppData wird bei portable.txt nie angefasst
        }

        [Fact]
        public void Resolve_PortableTxt_Writable_IsPortableWithoutWarning()
        {
            string exe = Sub("exe"), data = Sub("appdata");
            File.WriteAllText(Path.Combine(exe, "portable.txt"), "");
            var p = SettingsLocation.Resolve(exe, data, _ => true);
            Assert.True(p.Portable);
            Assert.True(p.CanSave);
            Assert.Null(p.Warning);
        }

        [Fact]
        public void Resolve_NothingWritable_CannotSaveWithWarning()
        {
            string exe = Sub("exe"), data = Sub("appdata");
            var p = SettingsLocation.Resolve(exe, data, _ => false);
            Assert.Equal(Path.Combine(data, "ai.TRI"), p.Dir);
            Assert.False(p.CanSave);
            Assert.False(string.IsNullOrWhiteSpace(p.Warning));
        }

        // ---- Laden / Speichern ----

        [Fact]
        public void Load_Missing_ReturnsDefaults()
        {
            var s = new SettingsStore(Place(Path.Combine(_tmp, "gibtsnicht")));
            var a = s.Load<AppSettings>("settings.json");
            Assert.Equal("", a.Language);
            Assert.Equal(13, a.FontSize);
            Assert.True(a.ConfirmRecycle);
            Assert.Equal(new[] { "name", "ext", "size", "modified" }, a.Columns);
            Assert.True(a.Copy.KeepTimes);
        }

        [Fact]
        public void Load_Corrupt_KeepsCopyAndReturnsDefaults()
        {
            string dir = Sub("cfg");
            File.WriteAllText(Path.Combine(dir, "settings.json"), "{ das ist kein json");
            var s = new SettingsStore(Place(dir));
            var a = s.Load<AppSettings>("settings.json");
            Assert.Equal(13, a.FontSize);
            Assert.Equal("{ das ist kein json", File.ReadAllText(Path.Combine(dir, "settings.defekt.json")));
            Assert.Empty(s.Unreadable);                                    // gesichert: darf beim Speichern ersetzt werden
        }

        /// <summary>Jede kaputte Fassung bleibt erhalten: "settings.defekt.json", "settings.defekt-2.json" … – nie wird eine ältere überschrieben.</summary>
        [Fact]
        public void Load_CorruptAgain_KeepsEveryCopy_Numbered()
        {
            string dir = Sub("cfg");
            for (int i = 1; i <= 3; i++)
            {
                File.WriteAllText(Path.Combine(dir, "settings.json"), "{ kaputt " + i);
                File.WriteAllText(Path.Combine(dir, "keys.json"), "[ kaputt " + i);
                var s = new SettingsStore(Place(dir));
                Assert.Equal(13, s.Load<AppSettings>("settings.json").FontSize);
                s.LoadKeys();
            }
            Assert.Equal("{ kaputt 1", File.ReadAllText(Path.Combine(dir, "settings.defekt.json")));
            Assert.Equal("{ kaputt 2", File.ReadAllText(Path.Combine(dir, "settings.defekt-2.json")));
            Assert.Equal("{ kaputt 3", File.ReadAllText(Path.Combine(dir, "settings.defekt-3.json")));
            Assert.Equal("[ kaputt 1", File.ReadAllText(Path.Combine(dir, "keys.defekt.json")));
            Assert.Equal("[ kaputt 3", File.ReadAllText(Path.Combine(dir, "keys.defekt-3.json")));
        }

        /// <summary>
        /// Lässt sich die kaputte Datei nicht sichern (hier: im Ordner dürfen keine Dateien entstehen), gilt sie als nicht lesbar – sie
        /// könnte das einzige Exemplar der Einstellungen sein: Speichern lässt sie in dieser Sitzung unangetastet.
        /// </summary>
        [Fact]
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        public void Load_Corrupt_BackupFails_ListedUnreadable_SaveKeepsOriginal()
        {
            string dir = Sub("cfg");
            string path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{ kaputt, aber das einzige Exemplar");
            byte[] original = File.ReadAllBytes(path);
            var s = new SettingsStore(Place(dir));
            var info = new DirectoryInfo(dir);
            var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
                System.Security.AccessControl.FileSystemRights.CreateFiles | System.Security.AccessControl.FileSystemRights.CreateDirectories,
                System.Security.AccessControl.AccessControlType.Deny);
            var acl = info.GetAccessControl();
            acl.AddAccessRule(deny);
            info.SetAccessControl(acl);
            try
            {
                Assert.Equal(13, s.Load<AppSettings>("settings.json").FontSize);
                Assert.Empty(Directory.GetFiles(dir, "*defekt*"));
                Assert.Contains("settings.json", s.Unreadable);
                s.Save("settings.json", new AppSettings { FontSize = 15 });
            }
            finally
            {
                acl = info.GetAccessControl();
                acl.RemoveAccessRule(deny);
                info.SetAccessControl(acl);
            }
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }

        [Fact]
        public void Load_Corrupt_CannotSave_DoesNotWriteCopy()
        {
            string dir = Sub("cfg");
            File.WriteAllText(Path.Combine(dir, "settings.json"), "kaputt");
            var s = new SettingsStore(Place(dir, canSave: false));
            Assert.Equal(13, s.Load<AppSettings>("settings.json").FontSize);
            Assert.False(File.Exists(Path.Combine(dir, "settings.defekt.json")));
        }

        [Fact]
        public void Save_IsAtomic_NoTmpLeft()
        {
            string dir = Path.Combine(_tmp, "neu");   // wird beim Speichern angelegt
            var s = new SettingsStore(Place(dir));
            s.Save("settings.json", new AppSettings { FontSize = 17 });
            s.Save("settings.json", new AppSettings { FontSize = 19, Theme = ThemeMode.Dark });
            Assert.Equal(new[] { "settings.json" }, Directory.GetFiles(dir).Select(Path.GetFileName).ToArray());
            var back = s.Load<AppSettings>("settings.json");
            Assert.Equal(19, back.FontSize);
            Assert.Equal(ThemeMode.Dark, back.Theme);
        }

        /// <summary>Markierung (B6): Vorgabe Akzentfarbe; der Wert wird als Text gespeichert; eine alte Datei ohne das Feld ergibt Akzent.</summary>
        [Fact]
        public void Settings_MarkStyle_DefaultAccent_RoundTrips()
        {
            Assert.Equal(MarkStyle.Accent, new AppSettings().Mark);
            string dir = Sub("cfg");
            var s = new SettingsStore(Place(dir));
            s.Save("settings.json", new AppSettings { Mark = MarkStyle.Red });
            Assert.Contains("\"Mark\": \"Red\"", File.ReadAllText(Path.Combine(dir, "settings.json")));
            Assert.Equal(MarkStyle.Red, s.Load<AppSettings>("settings.json").Mark);
            Assert.Equal(MarkStyle.Red, new AppSettings { Mark = MarkStyle.Red }.Clone().Mark);

            File.WriteAllText(Path.Combine(dir, "settings.json"), "{ \"FontSize\": 15, \"Theme\": \"Dark\" }");   // Fassung vor 0.3.1
            var old = new SettingsStore(Place(dir)).Load<AppSettings>("settings.json");
            Assert.Equal(15, old.FontSize);
            Assert.Equal(MarkStyle.Accent, old.Mark);
        }

        /// <summary>
        /// Stand 4: Einstellungen der Suche (Suchorte mit Ausschlüssen, versteckte Ordner überspringen, einmaliger Archiv-Hinweis) – Vorgaben,
        /// Speichern und Laden, eine alte settings.json ohne „Search“ bekommt die Vorgaben.
        /// </summary>
        [Fact]
        public void Settings_Search_DefaultsAndRoundTrip()
        {
            var fresh = new AppSettings();
            Assert.NotNull(fresh.Search);
            Assert.Empty(fresh.Search.Locations);
            Assert.True(fresh.Search.SkipHidden);
            Assert.False(fresh.Search.ArchiveHintShown);
            Assert.True(fresh.Search.UseEverything);
            Assert.Equal("", new SearchLocation().Path);
            Assert.Empty(new SearchLocation().Excluded);

            string dir = Sub("cfg-search");
            var store = new SettingsStore(Place(dir));
            var s = new AppSettings();
            s.Search.Locations.Add(new SearchLocation { Path = @"D:\Archiv", Excluded = [@"D:\Archiv\Alt", @"D:\Archiv\Kopie"] });
            s.Search.Locations.Add(new SearchLocation { Path = @"E:\Rechnungen" });
            s.Search.SkipHidden = false;
            s.Search.ArchiveHintShown = true;
            s.Search.UseEverything = false;
            store.Save(SettingsStore.SettingsFile, s);

            AppSettings back = store.Load<AppSettings>(SettingsStore.SettingsFile);
            Assert.Equal(2, back.Search.Locations.Count);
            Assert.Equal(@"D:\Archiv", back.Search.Locations[0].Path);
            Assert.Equal(new[] { @"D:\Archiv\Alt", @"D:\Archiv\Kopie" }, back.Search.Locations[0].Excluded);
            Assert.Equal(@"E:\Rechnungen", back.Search.Locations[1].Path);
            Assert.Empty(back.Search.Locations[1].Excluded);
            Assert.False(back.Search.SkipHidden);
            Assert.True(back.Search.ArchiveHintShown);
            Assert.False(back.Search.UseEverything);

            File.WriteAllText(Path.Combine(dir, SettingsStore.SettingsFile), "{ \"FontSize\": 15 }");   // Fassung vor Stand 4
            AppSettings old = new SettingsStore(Place(dir)).Load<AppSettings>(SettingsStore.SettingsFile);
            Assert.Empty(old.Search.Locations);
            Assert.True(old.Search.SkipHidden);
            Assert.False(old.Search.ArchiveHintShown);
            Assert.True(old.Search.UseEverything);
        }

        /// <summary>F9: die Kopie zum Speichern im Hintergrund teilt keine Liste der Suche (auch nicht die Ausschlüsse eines Suchorts).</summary>
        [Fact]
        public void Settings_Search_CloneIndependent()
        {
            var s = new AppSettings();
            s.Search.Locations.Add(new SearchLocation { Path = @"D:\Archiv", Excluded = [@"D:\Archiv\Alt"] });

            AppSettings c = s.Clone();
            Assert.NotSame(s.Search, c.Search);
            Assert.NotSame(s.Search.Locations, c.Search.Locations);
            Assert.NotSame(s.Search.Locations[0], c.Search.Locations[0]);
            Assert.NotSame(s.Search.Locations[0].Excluded, c.Search.Locations[0].Excluded);
            Assert.Equal(@"D:\Archiv", c.Search.Locations[0].Path);
            Assert.Equal(new[] { @"D:\Archiv\Alt" }, c.Search.Locations[0].Excluded);

            c.Search.SkipHidden = false;
            c.Search.ArchiveHintShown = true;
            c.Search.Locations[0].Path = @"D:\Anders";
            c.Search.Locations[0].Excluded.Add(@"D:\Archiv\Neu");
            c.Search.Locations.Add(new SearchLocation { Path = @"E:\Rechnungen" });

            Assert.True(s.Search.SkipHidden);
            Assert.False(s.Search.ArchiveHintShown);
            Assert.Equal(@"D:\Archiv", Assert.Single(s.Search.Locations).Path);
            Assert.Equal(new[] { @"D:\Archiv\Alt" }, s.Search.Locations[0].Excluded);
        }

        /// <summary>
        /// Task 11: Vorgaben des Ordnervergleichs (rekursiv, Verschobene an, Inhalt und Stundenversatz aus, Ausschlüsse Thumbs.db, desktop.ini,
        /// ~$*), Speichern und Laden; eine alte settings.json ohne „Compare“ bekommt die Vorgaben.
        /// </summary>
        [Fact]
        public void Settings_Compare_DefaultsAndRoundTrip()
        {
            var fresh = new AppSettings();
            Assert.True(fresh.Compare.Recursive);
            Assert.True(fresh.Compare.DetectMoved);
            Assert.False(fresh.Compare.Content);
            Assert.False(fresh.Compare.IgnoreHourOffset);
            Assert.Equal(new[] { "Thumbs.db", "desktop.ini", "~$*" }, fresh.Compare.Excludes);
            CompareOptions o = CompareOptions.From(fresh.Compare);
            Assert.True(o.Recursive);
            Assert.True(o.DetectMoved);
            Assert.False(o.Content);
            Assert.False(o.IgnoreHourOffset);
            Assert.Equal(new[] { "Thumbs.db", "desktop.ini", "~$*" }, o.Excludes);
            Assert.Equal(fresh.Compare.Excludes, o.Excludes);
            Assert.NotSame(fresh.Compare.Excludes, o.Excludes);
            Assert.Equal(TimeSpan.FromSeconds(2), CompareOptions.Tolerance);

            string dir = Sub("cfg-compare");
            var store = new SettingsStore(Place(dir));
            var s = new AppSettings();
            s.Compare.Recursive = false;
            s.Compare.Content = true;
            s.Compare.IgnoreHourOffset = true;
            s.Compare.DetectMoved = false;
            s.Compare.Excludes = ["*.tmp"];
            store.Save(SettingsStore.SettingsFile, s);
            AppSettings back = store.Load<AppSettings>(SettingsStore.SettingsFile);
            Assert.False(back.Compare.Recursive);
            Assert.True(back.Compare.Content);
            Assert.True(back.Compare.IgnoreHourOffset);
            Assert.False(back.Compare.DetectMoved);
            Assert.Equal(new[] { "*.tmp" }, back.Compare.Excludes);

            File.WriteAllText(Path.Combine(dir, SettingsStore.SettingsFile), "{ \"FontSize\": 15 }");   // Fassung vor Stand 4
            AppSettings old = new SettingsStore(Place(dir)).Load<AppSettings>(SettingsStore.SettingsFile);
            Assert.True(old.Compare.Recursive);
            Assert.True(old.Compare.DetectMoved);
            Assert.Equal(new[] { "Thumbs.db", "desktop.ini", "~$*" }, old.Compare.Excludes);
        }

        /// <summary>F9: die Kopie zum Speichern im Hintergrund teilt die Ausschlüsse des Vergleichs nicht.</summary>
        [Fact]
        public void Settings_Compare_CloneIndependent()
        {
            var s = new AppSettings();
            AppSettings c = s.Clone();
            Assert.NotSame(s.Compare, c.Compare);
            Assert.NotSame(s.Compare.Excludes, c.Compare.Excludes);
            c.Compare.Excludes.Add("*.bak");
            c.Compare.Content = true;
            Assert.Equal(new[] { "Thumbs.db", "desktop.ini", "~$*" }, s.Compare.Excludes);
            Assert.False(s.Compare.Content);
        }

        /// <summary>
        /// Konzept 5.2 (Datenschutz): Der Suchindex steht nie in settings.json – er liegt in eigenem Ordner <c>Index</c>, wird nicht mit den
        /// Einstellungen exportiert und nie gesendet. Geprüft an den Typen (kein Feld der Einstellungen hat einen Typ des Index) und an der
        /// gespeicherten Datei: das Speichern legt nichts außer settings.json an, kein Schlüssel heißt wie Indexdaten (genau, nicht als
        /// Wortteil – „TabIndex“ oder „ContextMenu“ wären harmlos), und kein Wert nennt die Datenbank oder den Ordner des Index.
        /// </summary>
        [Fact]
        public void Settings_NeverContainIndexData()
        {
            var indexTypes = new HashSet<Type>
            {
                typeof(ISearchIndex), typeof(IndexedFile), typeof(IndexRoot), typeof(IndexPlace), typeof(IndexText), typeof(TextState),
            };
            var seen = new HashSet<Type>();
            void Walk(Type t, string where)
            {
                if (!seen.Add(t)) return;
                Assert.False(indexTypes.Contains(t), $"{where} hat den Typ {t.Name} des Suchindex");
                if (t.IsGenericType) foreach (Type a in t.GetGenericArguments()) Walk(a, where);
                if (t.IsArray) Walk(t.GetElementType()!, where);
                if (t.Namespace != typeof(AppSettings).Namespace) return;
                foreach (var f in t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)) Walk(f.FieldType, t.Name + "." + f.Name);
                foreach (var p in t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)) Walk(p.PropertyType, t.Name + "." + p.Name);
            }
            Walk(typeof(AppSettings), nameof(AppSettings));

            string dir = Sub("cfg-index");
            var s = new AppSettings();
            s.Search.Locations.Add(new SearchLocation { Path = @"D:\Archiv", Excluded = [@"D:\Archiv\Alt"] });
            new SettingsStore(Place(dir)).Save(SettingsStore.SettingsFile, s);
            Assert.Equal(new[] { SettingsStore.SettingsFile }, Directory.GetFileSystemEntries(dir).Select(Path.GetFileName));
            string json = File.ReadAllText(Path.Combine(dir, SettingsStore.SettingsFile));
            var keys = new List<string>();
            var values = new List<string>();
            void WalkJson(System.Text.Json.JsonElement e)
            {
                if (e.ValueKind == System.Text.Json.JsonValueKind.Object)
                    foreach (var p in e.EnumerateObject()) { keys.Add(p.Name); WalkJson(p.Value); }
                else if (e.ValueKind == System.Text.Json.JsonValueKind.Array)
                    foreach (var i in e.EnumerateArray()) WalkJson(i);
                else if (e.ValueKind == System.Text.Json.JsonValueKind.String)
                    values.Add(e.GetString()!);
            }
            using (var doc = System.Text.Json.JsonDocument.Parse(json)) WalkJson(doc.RootElement);
            Assert.Contains("Locations", keys);
            Assert.Contains(@"D:\Archiv\Alt", values);

            // Schlüssel, unter denen Indexzeilen, Seitentext oder der Ort der Datenbank stünden – genau so geschrieben
            var indexKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Index", "SearchIndex", "IndexPlace", "IndexDir", "DbFile", "OcrDir", "Roots", "Files", "Pages", "PageTexts", "Text", "Texts",
                "Sha", "Ocr", "Fts",
            };
            Assert.DoesNotContain(keys, indexKeys.Contains);
            // kein Wert nennt die Datenbank oder einen Pfad im Ordner des Index (der läge neben settings.json)
            IndexPlace place = IndexPlace.Resolve(dir, new FakeFileSystem(), dir);
            Assert.Equal(Path.Combine(dir, "Index"), place.Dir);
            foreach (string v in values)
            {
                Assert.DoesNotContain("index.db", v, StringComparison.OrdinalIgnoreCase);
                Assert.False(FsPath.IsSameOrInside(place.Dir, v, StringComparer.OrdinalIgnoreCase), $"Wert {v} liegt im Ordner des Index");
            }
        }

        [Fact]
        public void Save_Failure_LeavesNoTmpAndKeepsNothingBroken()
        {
            string dir = Sub("cfg");
            Directory.CreateDirectory(Path.Combine(dir, "settings.json"));   // Ziel ist ein Ordner: Ersetzen schlägt fehl
            var s = new SettingsStore(Place(dir));
            Assert.ThrowsAny<Exception>(() => s.Save("settings.json", new AppSettings()));
            Assert.Empty(Directory.GetFiles(dir));
        }

        [Fact]
        public void Save_WhenCannotSave_WritesNothing()
        {
            string dir = Path.Combine(_tmp, "nein");
            var s = new SettingsStore(Place(dir, canSave: false));
            s.Save("settings.json", new AppSettings());
            Assert.False(Directory.Exists(dir));
        }

        [Fact]
        public void Save_IsHumanReadable_EnumsAsText_FieldsIncluded()
        {
            string dir = Sub("cfg");
            new SettingsStore(Place(dir)).Save("settings.json", new AppSettings { Theme = ThemeMode.Dark });
            string text = File.ReadAllText(Path.Combine(dir, "settings.json"));
            Assert.Contains("\"Theme\": \"Dark\"", text);
            Assert.Contains("\"FontSize\": 13", text);
            Assert.Contains("\n", text);
        }

        // ---- Sitzung ----

        [Fact]
        public void Session_RoundTrip()
        {
            string dir = Sub("cfg");
            var s = new SettingsStore(Place(dir));
            var sess = new SessionState
            {
                X = 10, Y = 20, Width = 900, Height = 600, Maximized = true,
                LeftTabs = { new TabState { Path = "A", Sort = SortKey.Size, Descending = true }, new TabState { Path = "B" } },
                RightTabs = { new TabState { Path = "C", Sort = SortKey.Modified } },
                LeftActive = 1, RightActive = 0, ActiveSide = Side.Right,
                ColumnWidths = { ["name"] = 321.5 }, Area = "files",
            };
            s.Save("session.json", sess);
            var back = s.Load<SessionState>("session.json");
            Assert.Equal(10, back.X);
            Assert.Equal(900, back.Width);
            Assert.True(back.Maximized);
            Assert.Equal(new[] { "A", "B" }, back.LeftTabs.Select(t => t.Path));
            Assert.Equal(SortKey.Size, back.LeftTabs[0].Sort);
            Assert.True(back.LeftTabs[0].Descending);
            Assert.Equal(SortKey.Modified, back.RightTabs[0].Sort);
            Assert.Equal(1, back.LeftActive);
            Assert.Equal(Side.Right, back.ActiveSide);
            Assert.Equal(321.5, back.ColumnWidths["name"]);
            Assert.Equal("files", back.Area);
            Assert.Contains("\"ActiveSide\": \"Right\"", File.ReadAllText(Path.Combine(dir, "session.json")));
        }

        [Fact]
        public void Session_Defaults()
        {
            var d = new SessionState();
            Assert.Equal(1200, d.Width);
            Assert.Equal(760, d.Height);
            Assert.Equal("files", d.Area);
            Assert.Empty(d.LeftTabs);
        }

        [Fact]
        public void Session_MissingTabPath_FallsBackToParent()
        {
            string root = Path.Combine(Path.GetTempPath(), "aitri-sess-root");
            string home = Path.Combine(Path.GetTempPath(), "aitri-sess-home");
            string alive = FsPath.Combine(root, "daten");
            bool Exists(string p) => FsPath.Normalize(p) == FsPath.Normalize(alive) || FsPath.Normalize(p) == FsPath.Normalize(home);

            var t = new TabState { Path = FsPath.Combine(FsPath.Combine(alive, "weg"), "auch weg") };
            Assert.Equal(FsPath.Normalize(alive), t.Resolve(Exists, home));

            var present = new TabState { Path = alive };
            Assert.Equal(alive, present.Resolve(Exists, home));

            var nowhere = new TabState { Path = FsPath.Combine(FsPath.Combine(root, "x"), "y") };
            Assert.Equal(home, nowhere.Resolve(Exists, home));

            Assert.Equal(home, new TabState { Path = "" }.Resolve(Exists, home));

            // von Hand eingetragenes "D:" bzw. "D:Daten": Wurzel des Laufwerks, kein Zeichen geht verloren
            Assert.Equal(@"D:\", new TabState { Path = "D:" }.Resolve(_ => true, home));
            Assert.Equal(@"D:\Daten", new TabState { Path = "D:Daten" }.Resolve(_ => true, home));
        }

        [Fact]
        public void Load_LockedFile_ReturnsDefaults_ListsUnreadable_SaveKeepsOriginal()
        {
            string dir = Sub("cfg");
            string path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, "{ \"FontSize\": 21 }");
            byte[] original = File.ReadAllBytes(path);
            var s = new SettingsStore(Place(dir));
            IReadOnlyCollection<string> whileLocked;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Equal(13, s.Load<AppSettings>("settings.json").FontSize);
                Assert.Contains("settings.json", s.Unreadable);
                whileLocked = s.Unreadable;
                s.Save("settings.json", new AppSettings());
                s.SaveKeys(KeyMap.FromTemplate("commander"));   // andere Datei bleibt speicherbar
            }
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
            Assert.Equal(21, s.Load<AppSettings>("settings.json").FontSize);   // später lesbar: wieder frei
            Assert.DoesNotContain("settings.json", s.Unreadable);
            // Unreadable ist eine Momentaufnahme (der Speicher-Thread ändert die Menge unter einer Sperre, ein Leser sieht das nicht mittendrin)
            Assert.Contains("settings.json", whileLocked);
            s.Save("settings.json", new AppSettings { FontSize = 15 });
            Assert.Equal(15, s.Load<AppSettings>("settings.json").FontSize);
        }

        [Fact]
        public void Load_Missing_NotUnreadable_SaveWrites()
        {
            string dir = Sub("cfg");
            var s = new SettingsStore(Place(dir));
            s.Load<AppSettings>("settings.json");
            Assert.Empty(s.Unreadable);
            s.Save("settings.json", new AppSettings { FontSize = 16 });
            Assert.Equal(16, s.Load<AppSettings>("settings.json").FontSize);
        }

        // ---- Besuche, Favoriten, Tasten ----

        [Fact]
        public void Visits_RoundTrip_EachEntryOnce()
        {
            string dir = Sub("cfg");
            var s = new SettingsStore(Place(dir));
            var v = new VisitStore();
            var now = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            v.Record(FsPath.Combine(Path.GetTempPath(), "a"), now);
            v.Record(FsPath.Combine(Path.GetTempPath(), "a"), now.AddDays(1));
            v.Record(FsPath.Combine(Path.GetTempPath(), "b"), now);
            s.Save("visits.json", v);
            string text = File.ReadAllText(Path.Combine(dir, "visits.json"));
            Assert.Equal(2, text.Split("\"Count\"").Length - 1);   // je Eintrag einmal
            var back = s.Load<VisitStore>("visits.json");
            Assert.Equal(2, back.All.Count);
            Assert.Equal(2, back.Items.First(i => i.Path.EndsWith("a")).Count);
            Assert.Equal(now.AddDays(1), back.Items.First(i => i.Path.EndsWith("a")).LastUtc);
        }

        [Fact]
        public void Favorites_RoundTrip()
        {
            var s = new SettingsStore(Place(Sub("cfg")));
            var f = new Favorites();
            f.Items.Add(new Favorite("Daten", FsPath.Combine(Path.GetTempPath(), "d"), 1));
            f.Items.Add(new Favorite("Ohne Taste", FsPath.Combine(Path.GetTempPath(), "e"), null));
            s.Save("favorites.json", f);
            var back = s.Load<Favorites>("favorites.json");
            Assert.Equal(2, back.Items.Count);
            Assert.Equal(1, back.ByKey(1)?.Key);
            Assert.Equal("Ohne Taste", back.Items[1].Name);
            Assert.Null(back.Items[1].Key);
        }

        [Fact]
        public void Keys_RoundTrip_OnlyOverrides()
        {
            string dir = Sub("cfg");
            var s = new SettingsStore(Place(dir));
            var k = KeyMap.FromTemplate("commander");
            k.Set("nav.refresh", new[] { KeyChord.Parse("F9") });
            s.SaveKeys(k);
            Assert.Contains("\"overrides\"", File.ReadAllText(Path.Combine(dir, "keys.json")));
            var back = s.LoadKeys();
            Assert.Equal("commander", back.Template);
            Assert.Equal(new[] { KeyChord.Parse("F9") }, back.For("nav.refresh"));
        }

        [Fact]
        public void Keys_MissingOrCorrupt_FallBackToCommander()
        {
            string dir = Sub("cfg");
            var s = new SettingsStore(Place(dir));
            Assert.Equal("commander", s.LoadKeys().Template);
            File.WriteAllText(Path.Combine(dir, "keys.json"), "[1,2");
            Assert.Equal("commander", s.LoadKeys().Template);
            Assert.True(File.Exists(Path.Combine(dir, "keys.defekt.json")));
        }

        // ---- view.hidden hält die Einstellung synchron ----

        [Fact]
        public async Task ViewHidden_KeepsSettingsShowHiddenInSync()
        {
            string dir = Path.Combine(Path.GetTempPath(), "aitri-set-h");
            var hidden = new FileEntry { Name = ".versteckt", Kind = EntryKind.File, IsHidden = true };
            var fs = new FakeFileSystem().AddDir(dir, FakeFileSystem.File("a.txt"), hidden);
            var p = new FakePlatform(fs);
            var ws = new Workspace(p, dir);
            // Ohne Dispatcher laden die Tabs auf dem Thread-Pool. Erst fertig laden lassen, sonst ändert das Laden die Einträge, während
            // view.hidden sie neu aufbaut (der Befehl scheiterte dann, bevor er die Einstellung setzte). Erneutes Navigieren löst das
            // nicht abwartbare erste Laden ab; dessen späte Rückmeldungen verfallen, danach ändert niemand mehr die Ansichten.
            await ws.Left.Active.NavigateAsync(dir);
            await ws.Right.Active.NavigateAsync(dir);
            Assert.Equal(LoadState.Idle, ws.Left.Active.State);
            Assert.Equal(LoadState.Idle, ws.Right.Active.State);
            var ui = new FakeUiHost();
            var services = new AppServices { Visits = new VisitStore(), Favorites = new Favorites(), Keys = KeyMap.FromTemplate("commander") };
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            var c = new CommandContext { Ws = ws, Platform = p, Ui = ui, Services = services };
            bool Shows(PanelSide s) => s.Active.View.Visible.Any(i => i.Entry.Name == hidden.Name);

            Assert.False(services.Settings.ShowHidden);
            Assert.True(await r.ExecuteAsync("view.hidden", c));
            Assert.True(services.Settings.ShowHidden);
            Assert.True(Shows(ws.Left) && Shows(ws.Right));
            Assert.True(await r.ExecuteAsync("view.hidden", c));
            Assert.False(services.Settings.ShowHidden);
            Assert.False(Shows(ws.Left) || Shows(ws.Right));
            Assert.Empty(ui.Notes);                                    // kein Fehler gemeldet
        }
    }
}
