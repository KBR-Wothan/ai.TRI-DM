using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Der MCP-Gastgeber im Infobereich-Prozess (Konzept 5.6.2): liest mcp.json vor jeder Anfrage – neu nur, wenn sich die Datei geändert hat
    /// (Zeitstempel, Größe) –, führt den Verlauf im Einstellungsort und baut die Werkzeuge erst beim ersten Bedarf (Index, Leser und Datenbank
    /// hängen an den Werkzeugen und entstehen erst bei deren erstem Aufruf; Tasks 13–16 füllen die Liste). Anlegen kostet nichts: der Start des
    /// Infobereichs bleibt, wie er war. Für mehrere Threads.
    /// </summary>
    internal sealed class TrayMcp : IMcpHost, IDisposable
    {
        readonly string _settingsDir;
        readonly Func<IReadOnlyList<IMcpTool>> _buildTools;
        readonly object _sync = new();
        McpSettings? _settings;
        (bool Exists, DateTime Written, DateTime Created, long Length) _stamp;
        IReadOnlyList<IMcpTool>? _tools;

        /// <param name="settingsDir">Der Einstellungsort (mcp.json, MCP-Verlauf).</param>
        /// <param name="buildTools">Baut die Werkzeuge (einmal, beim ersten Bedarf); ohne: noch keine.</param>
        public TrayMcp(string settingsDir, Func<IReadOnlyList<IMcpTool>>? buildTools = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            _settingsDir = settingsDir;
            _buildTools = buildTools ?? (() => []);
            History = new McpHistory(settingsDir, () => DateTime.UtcNow);
        }

        public McpHistory History { get; }

        /// <summary>Für Tests: so oft wurde mcp.json wirklich gelesen.</summary>
        internal int SettingsReads { get; private set; }

        /// <summary>Für Tests: die Werkzeuge sind gebaut.</summary>
        internal bool ToolsBuilt
        {
            get { lock (_sync) return _tools != null; }
        }

        /// <summary>Die Einstellungen – gelesen, wenn sich mcp.json seit dem letzten Lesen geändert hat (auch: entstanden, gelöscht).</summary>
        public McpSettings LoadSettings()
        {
            var file = new FileInfo(Path.Combine(_settingsDir, McpSettings.FileName));
            (bool, DateTime, DateTime, long) stamp = file.Exists ? (true, file.LastWriteTimeUtc, file.CreationTimeUtc, file.Length) : (false, default, default, 0);
            lock (_sync)
            {
                if (_settings != null && stamp == _stamp) return _settings;
            }
            McpSettings s = McpSettings.Load(_settingsDir);
            lock (_sync)
            {
                _settings = s;
                _stamp = stamp;
                SettingsReads++;
                return s;
            }
        }

        public IReadOnlyList<IMcpTool> Tools(McpSettings s)
        {
            lock (_sync) return _tools ??= _buildTools();
        }

        /// <summary>Eine Sitzung für eine Verbindung der Pipe.</summary>
        public McpSession NewSession(Func<string, Task> sendLine) => new(this, sendLine);

        /// <summary>Gibt frei, was die Werkzeuge an Index, Lesern und Datenbank halten.</summary>
        public void Dispose()
        {
            IReadOnlyList<IMcpTool>? tools;
            lock (_sync)
            {
                tools = _tools;
                _tools = [];
            }
            if (tools == null) return;
            foreach (IMcpTool t in tools) (t as IDisposable)?.Dispose();
        }
    }
}
