using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Avalonia.Headless;
using Avalonia.Threading;

namespace Aitri.Tests
{
    /// <summary>
    /// Ein Programmordner im Temp-Verzeichnis (beschreibbar, also mit portablem Einstellungsordner daneben) und Testordner unter
    /// <see cref="Data"/>. Startet Laufzeiten über <see cref="Startup.Create"/> und räumt beim Dispose alles weg.
    /// </summary>
    sealed class TestEnv : IDisposable
    {
        readonly List<AppRuntime> _runtimes = new();

        public TestEnv()
        {
            Root = Path.Combine(Path.GetTempPath(), "aitri-ui-" + Guid.NewGuid().ToString("N"));
            ExeDir = Directory.CreateDirectory(Path.Combine(Root, "exe")).FullName;
            Data = Directory.CreateDirectory(Path.Combine(Root, "data")).FullName;
        }

        public string Root { get; }
        public string ExeDir { get; }
        public string Data { get; }
        public string SettingsDir => Path.Combine(ExeDir, SettingsLocation.PortableFolder);

        /// <summary>Schreibt Einstellungsdateien so, wie das Programm sie liest.</summary>
        public SettingsStore Store => new(new SettingsPlace(SettingsDir, true, true, null));

        /// <summary>Legt einen Ordner unter <see cref="Data"/> mit leeren Dateien an und liefert seinen Pfad.</summary>
        public string Folder(string name, params string[] files)
        {
            string dir = Directory.CreateDirectory(Path.Combine(Data, name)).FullName;
            foreach (string f in files) File.WriteAllText(Path.Combine(dir, f), "");
            return dir;
        }

        /// <summary>Sitzung mit je einem Tab links und rechts.</summary>
        public void Session(string left, string right, Side active = Side.Left)
            => Store.Save(SettingsStore.SessionFile, new SessionState
            {
                LeftTabs = [new TabState { Path = left }],
                RightTabs = [new TabState { Path = right }],
                ActiveSide = active,
            });

        /// <summary>
        /// Startet wie das Programm (ohne <paramref name="platform"/> mit der echten). Ohne gespeicherte Sitzung zeigen beide Seiten
        /// <see cref="Data"/> (nie das echte Benutzerverzeichnis).
        /// </summary>
        public AppRuntime Start(IPlatform? platform = null)
        {
            if (!File.Exists(Path.Combine(SettingsDir, SettingsStore.SessionFile))) Session(Data, Data);
            var rt = Startup.Create(ExeDir, platform);
            _runtimes.Add(rt);
            return rt;
        }

        public void Dispose()
        {
            foreach (var rt in _runtimes) rt.Dispose();
            try { Directory.Delete(Root, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    static class Pump
    {
        /// <summary>Arbeitet die Warteschlange des UI-Threads ab (auch Bildwechsel), bis die Bedingung gilt.</summary>
        public static void Until(Func<bool> done, int timeoutMs = 10000)
        {
            var sw = Stopwatch.StartNew();
            while (true)
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                if (done()) return;
                if (sw.ElapsedMilliseconds > timeoutMs) throw new TimeoutException("Bedingung nicht erreicht");
                Thread.Sleep(5);
            }
        }

        /// <summary>Bis alle Tabs beider Seiten fertig geladen sind.</summary>
        public static void Loaded(AppRuntime rt) => Until(() => Done(rt.Ws.Left) && Done(rt.Ws.Right));

        static bool Done(PanelSide side)
        {
            foreach (var t in side.Tabs)
                if (t.State != LoadState.Idle || t.View.Visible.Count == 0) return false;
            return true;
        }
    }
}
