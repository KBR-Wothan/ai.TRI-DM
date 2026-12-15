using System;
using System.IO;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// „KI-Programme (MCP)“, Teil Claude Desktop (Konzept 5.6.1): Stand des Eintrags „ai.TRI“ zeigen, eintragen und austragen (Rückfrage nennt die
    /// Datei, Sicherungskopie, andere Einträge bleiben), sonst der Text zum Einfügen; Befehlszeile und JSON-Eintrag kopieren. Suchen, Lesen und
    /// Schreiben im Hintergrund (<see cref="ClaudeDesktopConfig"/>).
    /// </summary>
    public sealed partial class McpSettingsWindow
    {
        // ---- Claude Desktop ----

        /// <summary>Sucht die Konfiguration von Claude Desktop und zeigt den Stand des Eintrags (alles im Hintergrund).</summary>
        async Task RefreshClaudeAsync()
        {
            if (_host is not { } host) return;
            string exe = host.ExePath;
            ClaudeTarget? target;
            ClaudeEntryState? state;
            string? problem = null;
            try
            {
                target = await host.FindClaudeAsync();
                state = target == null ? null : await Task.Run(() => ClaudeDesktopConfig.Inspect(ClaudeDesktopConfig.ReadText(target.File), exe));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                target = null;
                state = null;
                problem = e.Message;
            }
            if (IsClosed) return;
            _target = target;
            _state = state;
            ShowClaude(problem);
        }

        void ShowClaude(string? problem = null)
        {
            string file = _target?.File ?? "";
            _claudeState.Text = problem != null ? L.F("Die Konfiguration von Claude Desktop ließ sich nicht lesen: {0}", problem)
                : _target == null ? L.T("Claude Desktop wurde nicht gefunden.")
                : _state switch
                {
                    ClaudeEntryState.NoConfig => L.F("Claude Desktop hat noch keine Konfiguration – „Eintragen“ legt sie an: {0}", file),
                    ClaudeEntryState.Missing => L.F("In Claude Desktop nicht eingetragen ({0}).", file),
                    ClaudeEntryState.Current => L.F("In Claude Desktop eingetragen ({0}).", file),
                    ClaudeEntryState.Stale => L.F("Der Eintrag in Claude Desktop zeigt auf eine andere ai.TRI.exe – „Eintragen“ korrigiert ihn ({0}).", file),
                    ClaudeEntryState.Unreadable => L.F("Die Konfiguration von Claude Desktop ist kein streng gültiges JSON – ai.TRI ändert sie nicht ({0}).", file),
                    _ => "",
                };
            bool manual = problem != null || _target == null || _state == ClaudeEntryState.Unreadable;
            ShowSnippet(manual ? (_target == null && problem == null
                ? L.T("Ist Claude Desktop installiert, diesen Text in seine Konfiguration (claude_desktop_config.json) einfügen:")
                : L.T("Diesen Text von Hand in die Konfiguration von Claude Desktop einfügen (ai.TRI ändert die Datei nicht):")) : null);
            ShowButtons();
        }

        void ShowSnippet(string? hint)
        {
            _snippetHint.Text = hint ?? "";
            _snippetHint.IsVisible = _snippet.IsVisible = _copySnippet.IsVisible = hint != null;
        }

        /// <summary>„In Claude Desktop eintragen“: Rückfrage mit der Datei, Sicherungskopie, andere Einträge bleiben; sonst der Text zum Einfügen.</summary>
        async Task RegisterAsync()
        {
            if (_host is not { } host || _busy) return;
            await ClaudeLoading;
            if (IsClosed) return;
            if (_target is not { } target)
            {
                ShowClaude();
                Status(L.T("Claude Desktop wurde nicht gefunden – nichts geschrieben. Den Text zum Einfügen von Hand eintragen."), error: true);
                return;
            }
            if (_state == ClaudeEntryState.Unreadable)
            {
                Status(L.T("Die Konfiguration ist kein streng gültiges JSON – nichts geschrieben. Den Text zum Einfügen von Hand eintragen."), error: true);
                return;
            }
            string question = target.Exists
                ? L.F("ai.TRI in Claude Desktop eintragen?\nDatei: {0}\nVorher entsteht eine Sicherungskopie daneben; andere Einträge und Einstellungen bleiben unverändert.", target.File)
                : L.F("ai.TRI in Claude Desktop eintragen?\nDie Datei wird neu angelegt: {0}", target.File);
            if (!await host.ConfirmAsync(question, L.T("_Eintragen"), L.T("Abbrechen")) || IsClosed) return;
            await WriteClaudeAsync(target, text => ClaudeDesktopConfig.WithEntry(text, host.ExePath), L.T("In Claude Desktop eingetragen – Claude Desktop neu starten, damit der Eintrag gilt."));
        }

        /// <summary>„Austragen“: Rückfrage mit der Datei; entfernt nur den eigenen Eintrag (Sicherungskopie vorher).</summary>
        async Task UnregisterAsync()
        {
            if (_host is not { } host || _busy || _target is not { Exists: true } target) return;
            if (!await host.ConfirmAsync(L.F("ai.TRI aus Claude Desktop austragen?\nDatei: {0}\nNur der Eintrag „ai.TRI“ wird entfernt; vorher entsteht eine Sicherungskopie daneben.", target.File),
                    L.T("_Austragen"), L.T("Abbrechen")) || IsClosed) return;
            await WriteClaudeAsync(target, text => text == null ? null : ClaudeDesktopConfig.WithoutEntry(text), L.T("Aus Claude Desktop ausgetragen – Claude Desktop neu starten, damit es gilt."));
        }

        /// <summary>Nur für Tests: Schreiben mit einer eigenen Änderung (z. B. einer, die unerwartet scheitert) an die gefundene Datei.</summary>
        internal Task WriteClaudeForTestAsync(Func<string?, string?> edit) => WriteClaudeAsync(_target!, edit, L.T("In Claude Desktop eingetragen – Claude Desktop neu starten, damit der Eintrag gilt."));

        /// <summary>Liest die Datei frisch, ändert sie mit <paramref name="edit"/> (null: nicht streng lesbar – nichts schreiben) und schreibt im Hintergrund.</summary>
        async Task WriteClaudeAsync(ClaudeTarget target, Func<string?, string?> edit, string done)
        {
            _busy = true;
            ShowButtons();
            var run = WriteClaudeCoreAsync(target, edit, done);
            Working = run;
            await run;
        }

        async Task WriteClaudeCoreAsync(ClaudeTarget target, Func<string?, string?> edit, string done)
        {
            (bool Written, string? Backup, string? Error) r;
            try
            {
                r = await Task.Run<(bool, string?, string?)>(() =>
                {
                    string? next = edit(ClaudeDesktopConfig.ReadText(target.File));
                    if (next == null) return (false, null, null);
                    return (true, ClaudeDesktopConfig.Write(target.File, next, DateTime.Now), null);
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                r = (false, null, e.Message);
            }
            catch (Exception e)
            {
                // bewusst jede weitere Ausnahme: sonst blieben die Knöpfe gesperrt (_busy) und nichts sagte, was geschah
                System.Diagnostics.Trace.TraceError(@"McpSettingsWindow: write " + e.GetType().Name);
                r = (false, null, e.Message);
            }
            finally
            {
                _busy = false;
            }
            if (IsClosed) return;
            if (r.Error != null) Status(L.F("Die Konfiguration von Claude Desktop ließ sich nicht schreiben: {0}", r.Error), error: true);
            else if (!r.Written) Status(L.T("Die Konfiguration ist kein streng gültiges JSON – nichts geschrieben. Den Text zum Einfügen von Hand eintragen."), error: true);
            else Status(r.Backup == null ? done : done + " " + L.F("Sicherungskopie: {0}", r.Backup));
            string status = _status.Text ?? "";
            bool error = _status.Classes.Contains(@"error");
            ClaudeLoading = RefreshClaudeAsync();
            await ClaudeLoading;
            if (!IsClosed) Status(status, error);
        }

        async Task CopyAsync(string text, string done)
        {
            if (_host is not { } host) return;
            try
            {
                await host.CopyTextAsync(text);
                if (!IsClosed) Status(done);
            }
            catch (Exception e) when (e is InvalidOperationException or IOException)
            {
                if (!IsClosed) Status(e.Message, error: true);
            }
        }
    }
}
