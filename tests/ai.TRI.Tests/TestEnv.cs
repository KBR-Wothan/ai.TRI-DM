using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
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

        /// <summary>Ersatz für APPDATA bzw. LOCALAPPDATA (Konfiguration von Claude Desktop); Ordner entstehen erst, wenn ein Test sie anlegt.</summary>
        public string AppDataDir => Path.Combine(Root, "appdata");
        public string LocalAppDataDir => Path.Combine(Root, "localappdata");

        /// <summary>Schreibt Einstellungsdateien so, wie das Programm sie liest.</summary>
        public SettingsStore Store => new(new SettingsPlace(SettingsDir, true, true, null));

        static readonly JsonSerializerOptions PeekOptions = new() { IncludeFields = true, Converters = { new JsonStringEnumConverter() } };

        /// <summary>
        /// Text einer Einstellungsdatei zum wiederholten Nachsehen, während das Programm im Hintergrund speichert: gelesen wird nur, wenn
        /// gerade kein Speichern läuft oder wartet (<see cref="SettingsSaver.Pending"/>) – ein Leser hielte sonst die Datei offen, und das
        /// atomare Ersetzen des Programms scheiterte („Zugriff verweigert“). Sonst, oder wenn sie fehlt: "".
        /// </summary>
        public string PeekText(string file)
        {
            foreach (AppRuntime rt in _runtimes)
                if (rt.Saver.Pending > 0) return "";   // beim nächsten Nachsehen wieder
            try
            {
                using var fs = new FileStream(Path.Combine(SettingsDir, file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var r = new StreamReader(fs);
                return r.ReadToEnd();
            }
            catch (IOException) { return ""; }   // fehlt (oder ausnahmsweise nicht lesbar): beim nächsten Nachsehen wieder
        }

        /// <summary>Wie <see cref="PeekText"/>, gelesen wie das Programm es tut; fehlt die Datei oder ist sie kein JSON: neues T.</summary>
        public T Peek<T>(string file) where T : new()
        {
            string text = PeekText(file);
            try { return text.Length == 0 ? new T() : JsonSerializer.Deserialize<T>(text, PeekOptions) ?? new T(); }
            catch (JsonException) { return new T(); }
        }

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

        /// <summary>Den einmaligen Hinweis auf Belegarchive beim Start zeigen lassen (sonst gilt er als schon gezeigt).</summary>
        public bool ArchiveHint { get; set; }

        /// <summary>
        /// Startet wie das Programm (ohne <paramref name="platform"/> mit der echten; mit <paramref name="selfTest"/> wie
        /// <c>--selftest</c>). Ohne gespeicherte Sitzung zeigen beide Seiten <see cref="Data"/> (nie das echte Benutzerverzeichnis).
        /// <paramref name="kiProviders"/> ersetzt die KI-Anbieter (Tests senden nie über das Netz).
        /// </summary>
        public AppRuntime Start(IPlatform? platform = null, SelfTestRequest? selfTest = null,
            Func<KiProviderConfig, ISecretStore, IKiProvider>? kiProviders = null)
        {
            if (!File.Exists(Path.Combine(SettingsDir, SettingsStore.SessionFile))) Session(Data, Data);
            var rt = App.CreateRuntime(ExeDir, selfTest, platform, kiProviders);
            // der einmalige Hinweis auf Belegarchive (Task 14) käme sonst in jedem Test mit einem Belegeingang-Job als Dialog dazwischen: nur, wer
            // ihn prüft, schaltet ihn ein (vor dem Hauptfenster, nur im Speicher)
            if (!ArchiveHint) rt.Services.Settings.Search.ArchiveHintShown = true;
            // Claude Desktop (MCP-Einstellungen, Start-Hook): nur Temp-Ordner, nie die echte Konfiguration dieses Rechners
            rt.ClaudeDirs = (AppDataDir, LocalAppDataDir);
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
