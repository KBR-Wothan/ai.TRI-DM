using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.XUnit;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// Strg+C / Strg+X (Anti-Freeze): ob ein Pfad Datei oder Ordner ist, fragt das Dateisystem – das geschieht nie auf dem UI-Thread, und ein
    /// hängender Pfad (Netzlaufwerk) endet nach einer Zeitgrenze mit einem Hinweis statt mit einem eingefrorenen Fenster.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class ClipboardUiTests : IDisposable
    {
        public ClipboardUiTests() => L.Init("de");
        public void Dispose() => L.Init(L.Detect());

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt);
        }

        [AvaloniaFact]
        public void SetFileClipboard_ResolvesPathsOffUiThread()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "Notiz.txt"), b = env.Folder("b");
            string sub = env.Folder(Path.Combine("a", "Rechnungen"));
            var (w, _) = Open(env, a, b);
            var seen = new ConcurrentQueue<(string Path, bool OnUi)>();
            w.Host.ClipboardItemOf = p =>
            {
                seen.Enqueue((p, Dispatcher.UIThread.CheckAccess()));
                return Task.FromResult<IStorageItem?>(null);
            };
            Task set = w.Host.SetFileClipboardAsync([Path.Combine(a, "Notiz.txt"), sub], cut: false);
            Pump.Until(() => set.IsCompleted);
            Assert.Equal(new[] { Path.Combine(a, "Notiz.txt"), sub }, seen.Select(s => s.Path));
            Assert.All(seen, s => Assert.False(s.OnUi, s.Path + " auf dem UI-Thread aufgelöst"));
            // nichts aufgelöst: Hinweis statt leerer Zwischenablage
            Assert.Equal("Die Zwischenablage ist nicht erreichbar.", Assert.IsType<InvalidOperationException>(set.Exception?.GetBaseException()).Message);
            w.Close();
        }

        [AvaloniaFact]
        public void SetFileClipboard_HangingPath_TimeLimitHint_WindowResponsive()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "Notiz.txt"), b = env.Folder("b");
            var (w, _) = Open(env, a, b);
            using var gate = new ManualResetEventSlim(false);
            TimeSpan before = UiHost.ClipboardResolveLimit;
            UiHost.ClipboardResolveLimit = TimeSpan.FromMilliseconds(300);
            try
            {
                w.Host.ClipboardItemOf = p =>
                {
                    gate.Wait(10000);   // wie ein Pfad auf einem hängenden Netzlaufwerk
                    return Task.FromResult<IStorageItem?>(null);
                };
                var sw = System.Diagnostics.Stopwatch.StartNew();
                Task set = w.Host.SetFileClipboardAsync([Path.Combine(a, "Notiz.txt")], cut: true);
                Assert.True(sw.ElapsedMilliseconds < 2000, "der Aufruf blockiert den UI-Thread");
                Pump.Until(() => set.IsCompleted, 5000);
                Assert.True(sw.ElapsedMilliseconds < 5000, $"erst nach {sw.ElapsedMilliseconds} ms");
                Assert.Equal("Die Einträge antworten nicht – nichts in die Zwischenablage gelegt.",
                    Assert.IsType<InvalidOperationException>(set.Exception?.GetBaseException()).Message);
            }
            finally
            {
                gate.Set();
                UiHost.ClipboardResolveLimit = before;
            }
            w.Close();
        }
    }
}
