using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Layout;

namespace Aitri.Views
{
    /// <summary>
    /// Notfallblatt (Spec 4.6): erzeugt das Blatt für die verschlüsselten Ziele des gespeicherten Jobs (im Hintergrund – es fragt restic nach
    /// seiner Version), lässt es speichern (der Nutzer wählt den Ort, ai.TRI behält keine Kopie) und zum Drucken öffnen. Nach dem Speichern
    /// lässt es sich bestätigen: „Ich habe das Notfallblatt gedruckt oder sicher abgelegt.“ – „Fertig“ bestätigt dann jedes verschlüsselte Ziel
    /// mit dem Fingerabdruck, den das Blatt beschreibt (<see cref="TargetJob.Confirm"/>, <see cref="JobStore.Update"/>), nur wenn er noch gilt.
    /// Neu erzeugen ändert keine Bestätigung. Kennwort und Blatt bleiben nur im Speicher, solange der Dialog offen ist.
    /// </summary>
    public sealed class EmergencySheetDialog : Window
    {
        readonly IBackupHost _backup;
        readonly ITargetJobHost _host;
        readonly Guid _jobId;
        string? _password;
        string? _html;
        string _jobName = "";
        string? _saved;
        // je verschlüsseltem Ziel (Id) der Fingerabdruck, den das Blatt beschreibt
        readonly Dictionary<string, string> _fingerprints = new(StringComparer.OrdinalIgnoreCase);
        readonly CancellationTokenSource _cts = new();
        readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 18 };
        readonly TextBlock _intro = new() { TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        readonly Button _save = new() { Content = L.T("Notfallblatt _speichern …"), IsEnabled = false };
        readonly Button _open = new() { Content = L.T("Blatt zum _Drucken öffnen"), IsEnabled = false };
        readonly CheckBox _confirmed = new() { Content = L.T("_Ich habe das Notfallblatt gedruckt oder sicher abgelegt."), IsEnabled = false };
        readonly Button _done = new() { Content = L.T("_Fertig"), IsDefault = true, Classes = { "accent" } };
        readonly Button _cancel = new() { Content = L.T("Ab_brechen"), IsCancel = true };
        bool _busy;

        /// <summary>
        /// <paramref name="password"/>: das Kennwort des Jobs (z. B. eben neu gewählt), null = das abgelegte lesen. <paramref name="intro"/>: ein
        /// Satz vorweg (z. B. was ein Kennwortwechsel bewirkt hat).
        /// </summary>
        public EmergencySheetDialog(IBackupHost backup, ITargetJobHost host, Guid jobId, string? password, string? intro = null)
        {
            _backup = backup ?? throw new ArgumentNullException(nameof(backup));
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _jobId = jobId;
            _password = password;
            Title = L.T("Notfallblatt");
            EncryptionUi.Dress(this, 620, 480);

            var p = new StackPanel { Spacing = 8, Margin = new Thickness(16) };
            _intro.Text = intro ?? "";
            _intro.IsVisible = !string.IsNullOrWhiteSpace(intro);
            p.Children.Add(_intro);
            p.Children.Add(EncryptionUi.Text(L.T("Das Notfallblatt enthält das Kennwort und je verschlüsseltem Ziel die Befehle, mit denen sich die Sicherung auch ohne ai.TRI zurückholen lässt. Ohne Kennwort ist die Sicherung verloren.")));
            p.Children.Add(EncryptionUi.Hint(L.T("Bitte ausdrucken oder an einem sicheren Ort ablegen – nicht nur in einem Ordner, der allein in dieses verschlüsselte Ziel gesichert wird. ai.TRI behält keine Kopie.")));
            p.Children.Add(EncryptionUi.Hint(L.T("Bis das Blatt bestätigt ist, sichert der Job nicht in seine verschlüsselten Ziele.")));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(_save);
            row.Children.Add(_open);
            p.Children.Add(row);
            p.Children.Add(_confirmed);
            p.Children.Add(_message);
            ToolTip.SetTip(_open, L.T("Öffnet das gespeicherte Blatt mit dem zugeordneten Programm (zum Drucken)."));
            _save.Click += async (_, _) => await SaveAsync();
            _open.Click += (_, _) => { if (_saved != null) _host.Open(_saved); };
            _done.Click += async (_, _) => await DoneAsync();
            _cancel.Click += (_, _) => Close(false);

            var buttons = EncryptionUi.Buttons(_done, _cancel);
            buttons.Margin = new Thickness(16, 0, 16, 16);
            var dock = new DockPanel();
            DockPanel.SetDock(buttons, Dock.Bottom);
            dock.Children.Add(buttons);
            dock.Children.Add(new ScrollViewer { Content = p });
            Content = dock;
            Opened += async (_, _) => await LoadAsync();
            Closed += (_, _) =>
            {
                _cts.Cancel();
                _html = null;
                _password = null;
            };
        }

        /// <summary>Nur für Tests: ist das Blatt erzeugt?</summary>
        internal bool Ready => _html != null;

        /// <summary>Nur für Tests: die Bedienelemente.</summary>
        internal (TextBlock Message, TextBlock Intro, Button Save, Button Open, CheckBox Confirmed, Button Done, Button Cancel) Parts
            => (_message, _intro, _save, _open, _confirmed, _done, _cancel);

        /// <summary>Job frisch lesen, Kennwort lesen (wenn nicht übergeben), Blatt erzeugen – alles im Hintergrund, abbrechbar.</summary>
        async Task LoadAsync()
        {
            _message.Text = L.T("Das Notfallblatt wird erzeugt …");
            CancellationToken ct = _cts.Token;
            try
            {
                JobStore store = _host.Jobs;
                BackupJobDefinition? job = await Task.Run(() => store.All().OfType<BackupJobDefinition>().FirstOrDefault(j => j.Id == _jobId), ct).WaitAsync(ct);
                if (job == null || !job.HasEncrypted)
                {
                    _message.Text = job == null ? L.T("Den Job gibt es nicht mehr.") : L.T("Der Job hat kein verschlüsseltes Ziel.");
                    return;
                }
                _jobName = job.Name;
                string? pw = _password;
                if (pw == null)
                {
                    JobSecret s = await _backup.ReadSecretAsync(_jobId).WaitAsync(ct);
                    if (s.State != SecretState.Ok || string.IsNullOrEmpty(s.Value))
                    {
                        _message.Text = L.T("Das Kennwort des Jobs fehlt auf diesem Rechner oder ist nicht lesbar. Erst im Fenster „Daten sichern“ mit „Kennwort eingeben …“ das Kennwort vom Notfallblatt eingeben.");
                        return;
                    }
                    pw = s.Value;
                    // zwischen Job und Kennwort könnte ein Kennwortwechsel liegen: dann gehörte das Kennwort nicht zum gelesenen Kennwortstand
                    BackupJobDefinition? again = await Task.Run(() => store.All().OfType<BackupJobDefinition>().FirstOrDefault(j => j.Id == _jobId), ct).WaitAsync(ct);
                    if (again == null || !string.Equals(again.SecretStamp, job.SecretStamp, StringComparison.Ordinal))
                    {
                        _message.Text = L.T("Das Kennwort wurde gerade geändert. Bitte das Notfallblatt noch einmal erzeugen.");
                        return;
                    }
                }
                string html = await _backup.SheetHtmlAsync(job, pw, ct).WaitAsync(ct);
                _password = null;
                foreach (JobTarget t in job.Targets.Where(t => t.Store == TargetStore.Encrypted)) _fingerprints[t.Id] = job.Fingerprint(t);
                _html = html;
                _save.IsEnabled = true;
                _message.Text = L.T("Das Notfallblatt ist bereit – bitte speichern.");
            }
            catch (OperationCanceledException) { /* Dialog geschlossen */ }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception)
            {
                _message.Text = L.F("Das Notfallblatt ließ sich nicht erzeugen: {0}", e.Message);
            }
        }

        async Task SaveAsync()
        {
            if (_html is not { } html || _busy) return;
            _busy = true;
            _save.IsEnabled = false;
            try
            {
                string? path = await _backup.PickSavePathAsync(this, SuggestedName(_jobName));
                if (path == null || _html == null) return;
                await _backup.SaveSheetAsync(path, html);
                _saved = path;
                _open.IsEnabled = true;
                _confirmed.IsEnabled = true;
                _message.Text = L.F("Gespeichert: {0}. Jetzt ausdrucken oder sicher ablegen, dann bestätigen.", path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                _message.Text = L.F("Das Notfallblatt ließ sich nicht speichern: {0}", e.Message);
            }
            finally
            {
                _busy = false;
                _save.IsEnabled = _html != null;
            }
        }

        /// <summary>Vorschlag für den Dateinamen: „Notfallblatt {Job}.html“, ohne Zeichen, die im Dateinamen nicht gehen.</summary>
        internal static string SuggestedName(string jobName)
        {
            var bad = new HashSet<char>(Path.GetInvalidFileNameChars()) { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
            string name = new(jobName.Select(c => bad.Contains(c) ? '_' : c).ToArray());
            return L.F("Notfallblatt {0}", name.Trim()).Trim() + @".html";
        }

        /// <summary>
        /// „Fertig“: mit Haken die verschlüsselten Ziele bestätigen, deren Fingerabdruck noch dem des Blatts entspricht (frisch gelesen); hat sich
        /// Ort oder Kennwort seither geändert, bleibt das Ziel unbestätigt und der Dialog sagt es.
        /// </summary>
        async Task DoneAsync()
        {
            if (_busy) return;
            if (_confirmed.IsChecked != true || _saved == null)
            {
                Close(false);
                return;
            }
            _busy = true;
            _done.IsEnabled = false;
            JobStore store = _host.Jobs;
            var prints = new Dictionary<string, string>(_fingerprints, StringComparer.OrdinalIgnoreCase);
            Guid id = _jobId;
            List<string> stale = [];
            string? error = null;
            try
            {
                await Task.Run(() => store.Update(id, j =>
                {
                    bool changed = false;
                    stale.Clear();
                    if (j is not BackupJobDefinition b) return false;
                    foreach (JobTarget t in b.Targets.Where(t => t.Store == TargetStore.Encrypted))
                    {
                        if (!prints.TryGetValue(t.Id, out string? fp) || !string.Equals(b.Fingerprint(t), fp, StringComparison.Ordinal))
                        {
                            stale.Add(TargetJob.DisplayName(t));
                            continue;
                        }
                        if (!string.Equals(t.Confirmed, fp, StringComparison.Ordinal)) changed |= b.Confirm(t.Id, fp);
                    }
                    return changed;
                }));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException
                or InvalidOperationException)
            {
                // auch eine beschädigte Job-Datei: Grund im Blatt statt einer Ausnahme aus dem Klick (Schlussprüfung B-M8)
                error = L.F("Die Bestätigung ließ sich nicht speichern: {0}", e.Message);
            }
            finally
            {
                _busy = false;
                _done.IsEnabled = true;
            }
            if (error != null)
            {
                _message.Text = error;
                return;
            }
            if (stale.Count > 0)
            {
                _message.Text = L.F("Seit dem Erzeugen haben sich Ort oder Kennwort von {0} geändert – dieses Blatt gilt dafür nicht. Bitte das Notfallblatt neu erzeugen.",
                    string.Join(", ", stale.Select(n => "„" + n + "“")));
                _confirmed.IsChecked = false;
                return;
            }
            Close(true);
        }
    }
}
