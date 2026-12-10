using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using Aitri.Platform.Windows;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Bildschirmfotos des Hauptfensters – hell/dunkel, deutsch/englisch – über das kopflose Rendern (nie eine Bildschirmaufnahme).
    /// PNGs entstehen nur, wenn <see cref="Variable"/> auf einen Ordner zeigt (tools\shots.ps1); dann zeichnet die Testanwendung echt
    /// über Skia (<see cref="TestAppBuilder"/>). Ohne die Variable läuft derselbe Aufbau ohne Bilder, und die englischen Fenster werden
    /// auf deutsche Texte geprüft. Gezeigt werden neutrale Beispielordner unter „D:\“ (<see cref="MappedPlatform"/>), nie echte Pfade.
    /// </summary>
    public class ShotTests
    {
        public const string Variable = "AITRI_SHOTS";

        public static string? ShotsDir => Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } d ? d : null;

        [AvaloniaFact]
        [SupportedOSPlatform("windows")]
        public void Shots_RenderMainWindowLightDarkDeEn()
        {
            string? dir = ShotsDir;
            if (dir != null) Directory.CreateDirectory(dir);
            var written = new List<string>();
            try
            {
                foreach (string lang in new[] { "de", "en" })
                {
                    foreach (ThemeMode theme in new[] { ThemeMode.Light, ThemeMode.Dark })
                    {
                        string? file = dir == null ? null : Path.Combine(dir, $"main-{(theme == ThemeMode.Light ? "light" : "dark")}-{lang}.png");
                        Render(lang, theme, file);
                        if (file != null) written.Add(file);
                    }
                }
            }
            finally
            {
                L.Init(L.Detect());
                App.ApplyTheme(ThemeMode.System);
            }

            if (dir == null) return;
            Assert.Equal(4, written.Count);
            foreach (string f in written)
            {
                using var png = File.OpenRead(f);
                var head = new byte[8];
                Assert.Equal(8, png.Read(head));
                Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, head);   // PNG-Signatur
                Assert.True(png.Length > 20_000, f + " ist verdächtig klein");
            }
        }

        /// <summary>Ein Fenster mit Beispielordnern in Sprache und Thema; mit <paramref name="file"/> als PNG gespeichert.</summary>
        [SupportedOSPlatform("windows")]
        static void Render(string lang, ThemeMode theme, string? file)
        {
            using var env = new TestEnv();
            Sample s = lang == "de" ? Sample.German : Sample.English;
            s.Create(env.Data);
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = lang, Theme = theme });
            env.Store.Save(SettingsStore.SessionFile, new SessionState
            {
                Width = 1180, Height = 640,
                LeftTabs = [new TabState { Path = @"D:\" + s.Left }, new TabState { Path = @"D:\" + s.Left + @"\" + s.LeftFolders[1] }],
                RightTabs = [new TabState { Path = @"D:\" + s.Right }],
            });
            var platform = new MappedPlatform(@"D:\", env.Data, s.DriveLabel);
            var rt = env.Start(platform);
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Loaded(rt);

            // Cursor auf die erste Datei, zwei Dateien markieren (Einfg markiert und rückt weiter)
            for (int i = 0; i <= s.LeftFolders.Length; i++) w.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            w.KeyPress(Key.Insert, RawInputModifiers.None, PhysicalKey.Insert, null);
            w.KeyPress(Key.Insert, RawInputModifiers.None, PhysicalKey.Insert, null);
            var sw = Stopwatch.StartNew();
            Pump.Until(() => sw.ElapsedMilliseconds > (file != null ? 1500 : 100));   // Symbole kommen im Hintergrund (nur im Bild zu sehen)
            Assert.Equal(2, rt.Ws.Left.Active.View.Visible.Count(i => i.Marked));

            if (lang == "en") AssertNoGermanTexts(w);
            if (file != null)
            {
                var frame = w.CaptureRenderedFrame();
                Assert.NotNull(frame);
                frame.Save(file, PngBitmapEncoderOptions.Default);
            }
            w.Close();
        }

        /// <summary>Kein sichtbarer Text des Fensters ist ein deutscher Quelltext, für den es eine (andere) Übersetzung gibt.</summary>
        static void AssertNoGermanTexts(Window w)
        {
            var texts = w.GetVisualDescendants().OfType<TextBlock>()
                .Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text))
                .Select(t => t.Text!).Distinct().ToList();
            Assert.NotEmpty(texts);
            foreach (string t in texts) Assert.True(L.T(t) == t, $"„{t}“ ist nicht übersetzt");
        }

        /// <summary>Beispielordner einer Sprache: links ein Projektordner, rechts Fotos.</summary>
        sealed record Sample(string DriveLabel, string Left, string[] LeftFolders, string[] LeftFiles, string Right, string[] RightFolders, string[] RightFiles)
        {
            public static readonly Sample German = new("Daten", "Projekte",
                ["Angebote", "Archiv", "Entwürfe", "Rechnungen"],
                ["Budget 2026.xlsx", "Kickoff-Protokoll.docx", "Logo.png", "Notizen.txt", "Präsentation.pptx", "Projektplan.pdf", "Zeitplan.csv"],
                @"Fotos\2026", ["Sommer", "Winter"],
                ["IMG_0101.jpg", "IMG_0102.jpg", "IMG_0103.jpg", "IMG_0147.jpg", "IMG_0148.jpg", "Panorama.jpg", "Video_Ausflug.mp4"]);

            public static readonly Sample English = new("Data", "Projects",
                ["Archive", "Drafts", "Invoices", "Quotes"],
                ["Budget 2026.xlsx", "Kickoff notes.docx", "Logo.png", "Notes.txt", "Presentation.pptx", "Project plan.pdf", "Schedule.csv"],
                @"Photos\2026", ["Summer", "Winter"],
                ["IMG_0101.jpg", "IMG_0102.jpg", "IMG_0103.jpg", "IMG_0147.jpg", "IMG_0148.jpg", "Panorama.jpg", "Video_trip.mp4"]);

            // Größen in der Reihenfolge der Dateien (für beide Sprachen gleich)
            static readonly long[] LeftSizes = { 24_576, 18_944, 145_408, 2_150, 2_481_152, 364_544, 5_120 };
            static readonly long[] RightSizes = { 3_342_336, 3_178_496, 2_965_504, 4_014_080, 3_801_088, 9_437_184, 48_234_496 };

            /// <summary>Legt die Ordner und Dateien mit festen Größen und Zeiten an.</summary>
            public void Create(string data)
            {
                var stamp = new DateTime(2026, 11, 3, 9, 14, 0, DateTimeKind.Local);
                int n = 0;
                void Folder(string dir, string[] folders, string[] files, long[] sizes)
                {
                    foreach (string f in folders) Directory.SetLastWriteTime(Directory.CreateDirectory(Path.Combine(dir, f)).FullName, stamp.AddDays(-3 * n++).AddMinutes(17 * n));
                    for (int i = 0; i < files.Length; i++)
                    {
                        string p = Path.Combine(dir, files[i]);
                        using (var fs = File.Create(p)) fs.SetLength(sizes[i]);
                        File.SetLastWriteTime(p, stamp.AddDays(-2 * n++).AddMinutes(41 * n));
                    }
                    Directory.SetLastWriteTime(dir, stamp);
                }
                Folder(Directory.CreateDirectory(Path.Combine(data, Left)).FullName, LeftFolders, LeftFiles, LeftSizes);
                Folder(Directory.CreateDirectory(Path.Combine(data, Right)).FullName, RightFolders, RightFiles, RightSizes);
                Folder(Path.Combine(data, Left, LeftFolders[1]), [], LeftFiles.Take(3).ToArray(), LeftSizes);
            }
        }
    }

    /// <summary>
    /// Die Windows-Plattform, aber ein gedachter Ordner (z. B. „D:\“) steht für einen echten Testordner: Bilder und Pfadleiste zeigen
    /// neutrale Pfade. Laufwerksliste und freier Platz sind fest; Programme werden nie gestartet.
    /// </summary>
    [SupportedOSPlatform("windows")]
    sealed class MappedPlatform : IPlatform
    {
        const long Free = 412L * 1024 * 1024 * 1024, Total = 953L * 1024 * 1024 * 1024;
        readonly string _virtual, _real;

        public MappedPlatform(string virtualRoot, string realRoot, string label)
        {
            _virtual = virtualRoot;
            _real = realRoot;
            Fs = new MappedFs(new WinFileSystem(), this, new DriveEntry(virtualRoot, label, DriveKind.Fixed, Free, Total));
            Shell = new MappedShell(new WinShell(), this);
        }

        public IFileSystem Fs { get; }
        public IShell Shell { get; }
        public ISecretStore Secrets { get; } = new MemorySecretStore();
        public IProcessLauncher Processes { get; } = new WinProcessLauncher();

        string Real(string path)
        {
            if (!path.StartsWith(_virtual, StringComparison.OrdinalIgnoreCase)) return path;
            string rest = path.Substring(_virtual.Length).TrimStart('\\');
            return rest.Length == 0 ? _real : Path.Combine(_real, rest);
        }

        sealed class MappedFs(IFileSystem inner, MappedPlatform map, DriveEntry drive) : IFileSystem
        {
            public StringComparer NameComparer => inner.NameComparer;
            public IEnumerable<FileEntry> Enumerate(string dir, CancellationToken ct) => inner.Enumerate(map.Real(dir), ct);
            public FileEntry? Stat(string path) => inner.Stat(map.Real(path));
            public void CreateDirectory(string path) => inner.CreateDirectory(map.Real(path));
            public void CreateFile(string path) => inner.CreateFile(map.Real(path));
            public void Rename(string from, string to, bool replace, bool durable = false) => inner.Rename(map.Real(from), map.Real(to), replace, durable);
            public bool IsSameFile(string a, string b) => inner.IsSameFile(map.Real(a), map.Real(b));
            public void DeleteFile(string path) => inner.DeleteFile(map.Real(path));
            public void DeleteEmptyDirectory(string path) => inner.DeleteEmptyDirectory(map.Real(path));
            public Stream OpenRead(string path) => inner.OpenRead(map.Real(path));
            public Stream Create(string path, bool overwrite) => inner.Create(map.Real(path), overwrite);
            public void SetMetadata(string path, DateTime modifiedUtc, DateTime createdUtc, FileAttributes? attributes)
                => inner.SetMetadata(map.Real(path), modifiedUtc, createdUtc, attributes);
            public long FreeSpace(string dir) => drive.Free;
            public bool SameVolume(string a, string b) => inner.SameVolume(map.Real(a), map.Real(b));
            public bool IsNetwork(string path) => false;
            public IReadOnlyList<DriveEntry> Drives() => [drive];
            public string? ValidateName(string name) => inner.ValidateName(name);
        }

        sealed class MappedShell(IShell inner, MappedPlatform map) : IShell
        {
            public bool CanRecycle(string path) => inner.CanRecycle(map.Real(path));
            public IReadOnlyList<RecycleFailure> Recycle(IReadOnlyList<string> paths) => throw new NotSupportedException("Bildschirmfotos löschen nichts");
            public RecycleFailure? RestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => throw new NotSupportedException("Bildschirmfotos löschen nichts");
            public bool CanRestoreFromRecycleBin(string originalPath, DateTime recycledAfterUtc) => false;
            public void OpenWithDefault(string path) => throw new NotSupportedException("Tests öffnen keine Programme");
            public void EditWithDefault(string path) => throw new NotSupportedException("Tests öffnen keine Programme");
            public void OpenWith(string program, string arguments, string path, string workingDir) => throw new NotSupportedException("Tests öffnen keine Programme");
            public void RunInTerminal(string? command, string workingDir) => throw new NotSupportedException("Tests öffnen keine Programme");
            public byte[]? IconPng(string path, bool isDir, int size) => inner.IconPng(map.Real(path), isDir, size);
            public IReadOnlyList<string> WhoLocks(string path) => inner.WhoLocks(map.Real(path));
            public IDirWatcher Watch(string dir) => inner.Watch(map.Real(dir));
        }
    }
}
