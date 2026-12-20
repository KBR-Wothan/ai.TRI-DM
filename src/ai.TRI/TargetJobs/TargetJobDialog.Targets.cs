using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Controls;

namespace Aitri.Views
{
    /// <summary>Job-Dialog: Quellen und Ziele – Listen, Hinzufügen, Ort ändern, Ablage (U12), Konten, Hinweise und Wirkung beim Speichern.</summary>
    public sealed partial class TargetJobDialog
    {
        void ShowLists()
        {
            _sources.ItemsSource = _draft.Sources.Select(s => L.F("{0}  ←  {1}", s.Name, s.Path)).ToList();
            _targets.ItemsSource = _draft.Targets.Select(TargetLine).ToList();
            UpdateTargetButtons();
            UpdateHints();
            UpdateEffects();
        }

        /// <summary>
        /// Zeile eines Ziels im Dialog. Spiegel (R4): bestätigt bzw. nicht bestätigt (ein neues Ziel oder ein geänderter Ort bzw. geänderte Quellen
        /// brauchen vor dem nächsten echten Lauf eine Bestätigung). „sichern“: die Ablage, bei verschlüsselten Zielen ein nicht bestätigtes
        /// Notfallblatt.
        /// </summary>
        string TargetLine(JobTarget t)
        {
            if (!_texts.IsBackup)
                return _draft.IsConfirmed(t) ? L.F("{0} – bestätigt", TargetText(t)) : L.F("{0} – nicht bestätigt", TargetText(t));
            string line = L.F("{0} – {1}", TargetText(t), TargetJobTexts.StoreText(t.Store));
            return _draft.IsConfirmed(t) ? line : L.F("{0} – Notfallblatt nicht bestätigt", line);
        }

        /// <summary>Anzeige eines Ziels: Name, Art und Ort.</summary>
        internal static string TargetText(JobTarget t) => t.IsCloud
            ? L.F("{0} ({1}: {2})", t.Name, KindText(t.Kind), t.Path.Length == 0 ? "/" : t.Path)
            : L.F("{0} ({1}: {2})", t.Name, KindText(t.Kind), t.Path);

        internal static string KindText(JobTargetKind k) => k switch
        {
            JobTargetKind.Network => L.T("Netz"),
            JobTargetKind.Dropbox => @"Dropbox",
            JobTargetKind.OneDrive => @"OneDrive",
            JobTargetKind.GoogleDrive => @"Google Drive",
            _ => L.T("Ordner"),
        };

        /// <summary>Hinweise: Infobereich beim Einschalten von „Beim Anstecken“, Prüfsumme bei verschlüsselten Zielen.</summary>
        void UpdateHints()
        {
            _driveHint.IsVisible = _texts.IsBackup && _drive.IsChecked == true;
            _hashHint.IsVisible = _texts.IsBackup && _draft.Targets.Any(t => t.Store == TargetStore.Encrypted);
        }

        /// <summary>„Ort ändern“ und „Neues Ziel mit anderer Ablage“ gehören zum gewählten Ziel.</summary>
        void UpdateTargetButtons()
        {
            bool one = _targets.SelectedIndex >= 0 && _targets.SelectedIndex < _draft.Targets.Count;
            _relocate.IsEnabled = _otherStore.IsEnabled = one && !_working;
            // „Marke der Stände …“: nur ein gespeichertes verschlüsseltes Ziel an seinem gespeicherten Ort (die Marke gehört zur Sicherung dort)
            JobTarget? t = one ? _draft.Targets[_targets.SelectedIndex] : null;
            string? why = t == null || t.Store != TargetStore.Encrypted ? L.T("Die Marke der Stände gibt es nur bei verschlüsselten Zielen.")
                : !Stored(t) ? L.T("Die Marke der Stände lässt sich wählen, sobald das Ziel gespeichert ist und einmal gesichert hat.")
                : Moved(t) ? L.T("Erst speichern: Der Ort des Ziels ist geändert.")
                : null;
            _tag.IsEnabled = why == null && !_working && !_saving;
            ToolTip.SetTip(_tag, why ?? L.T("Wählt, welche Stände einer verbundenen Sicherung dieser Job fortsetzt (wenn sich mehrere Jobs eine Sicherung teilen)."));
        }

        /// <summary>Was das Speichern mit Vorhandenem macht (nur „sichern“, Spec 4.2), aus dem Stand beim Öffnen und den jetzigen Eingaben.</summary>
        void UpdateEffects()
        {
            if (!_filled || !_texts.IsBackup) return;
            Take();
            _effects.Text = string.Join(Environment.NewLine, TargetJobTexts.Effects(_original, _draft));
            UpdateSecretButtons();
        }

        async Task LoadAccountsAsync()
        {
            string? before = _account.SelectedIndex >= 0 && _account.SelectedIndex < _accounts.Count ? _accounts[_account.SelectedIndex].Remote : null;
            var old = _accounts.Select(a => a.Remote).ToHashSet(StringComparer.OrdinalIgnoreCase);
            try { _accounts = await Task.Run(_host.Accounts); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { _accounts = []; }
            // ein eben eingerichtetes Konto vorwählen, sonst das bisher gewählte
            int keep = _accounts.ToList().FindIndex(a => !old.Contains(a.Remote));
            if (keep < 0 && before != null) keep = _accounts.ToList().FindIndex(a => string.Equals(a.Remote, before, StringComparison.OrdinalIgnoreCase));
            _account.ItemsSource = _accounts.Select(a => L.F("{0} ({1})", a.Name, KindText(a.Kind))).ToList();
            if (_accounts.Count > 0) _account.SelectedIndex = keep >= 0 ? keep : 0;
            bool any = _accounts.Count > 0;
            _account.IsEnabled = _cloudPath.IsEnabled = _addCloud.IsEnabled = any;
            ToolTip.SetTip(_addCloud, any ? L.T("Das gewählte Konto mit dem Ordner beim Anbieter als Ziel") : L.T("Noch kein Cloud-Konto eingerichtet – über „Konten …“ anmelden."));
        }

        async Task AddSourceAsync()
        {
            string? path = await _host.PickFolderAsync(this, L.T("Quelle wählen"));
            if (string.IsNullOrWhiteSpace(path)) return;
            if (_draft.Sources.Any(s => string.Equals(s.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                ShowError(L.F("Die Quelle „{0}“ ist schon eingetragen.", path));
                return;
            }
            _draft.Sources.Add(new JobSource { Path = path, Name = _host.SourceName(path, _draft.Sources.Select(s => s.Name)) });
            ShowLists();
            _sources.SelectedIndex = _draft.Sources.Count - 1;
            ShowError(null);
        }

        /// <summary>Ablage eines neu hinzugefügten Ziels: bei „sichern“ die Wahl „Ablage neuer Ziele“, sonst die Vorgabe.</summary>
        TargetStore NewStore() => _texts.IsBackup && _storeEncrypted.IsChecked == true && _host.Backup != null ? TargetStore.Encrypted : TargetStore.TimeTravel;

        async Task AddFolderTargetAsync(TargetStore store)
        {
            if (_working) return;
            string? path = await _host.PickFolderAsync(this, L.T("Zielordner wählen"));
            if (string.IsNullOrWhiteSpace(path)) return;
            var t = new JobTarget { Name = TargetName(path), Kind = FolderKind(path), Path = path, Store = store };
            if (store == TargetStore.Encrypted) await AddEncryptedAsync(t, null);
            else AddTarget(t);
        }

        static JobTargetKind FolderKind(string path) =>
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ? JobTargetKind.Network : JobTargetKind.Local;

        /// <summary>Das gewählte Konto mit dem Ordner beim Anbieter; null = kein Konto gewählt.</summary>
        (CloudAccount Account, string Path)? CloudChoice()
        {
            if (_account.SelectedIndex < 0 || _account.SelectedIndex >= _accounts.Count) return null;
            return (_accounts[_account.SelectedIndex], (_cloudPath.Text ?? "").Trim().Replace('\\', '/').Trim('/'));
        }

        async Task AddCloudTargetAsync()
        {
            if (_working || CloudChoice() is not { } choice) return;
            var (a, path) = choice;
            var t = new JobTarget { Name = a.Name, Kind = a.Kind, Remote = a.Remote, Path = path, Store = NewStore() };
            _cloudPath.Text = "";
            if (t.Store == TargetStore.Encrypted) await AddEncryptedAsync(t, null);
            else AddTarget(t);
        }

        void AddTarget(JobTarget t)
        {
            var taken = _draft.Targets.Select(x => x.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
            string name = t.Name.Length > 0 ? t.Name : L.T("Ziel");
            for (int n = 2; taken.Contains(name); n++) name = L.F("{0} ({1})", t.Name, n);
            t.Name = name;
            _draft.Targets.Add(t);
            ShowLists();
            _targets.SelectedIndex = _draft.Targets.Count - 1;
            ShowError(null);
        }

        /// <summary>
        /// Ort des gewählten Ziels ändern („Jobs immer änderbar“): ein Ordnerziel bekommt einen anderen Ordner, ein Cloud-Ziel Konto und Ordner aus
        /// den Feldern darunter. Die Id bleibt (Verlauf und Zustand gehören zum Ziel); was das bewirkt, sagt der Dialog (Spec 4.2). Ein gespeichertes
        /// verschlüsseltes Ziel: „Speichern“ prüft, dass am neuen Ort dieselbe Sicherung liegt; ein eben erst hinzugefügtes wird am neuen Ort neu
        /// geprüft wie beim Hinzufügen.
        /// </summary>
        async Task RelocateAsync()
        {
            int i = _targets.SelectedIndex;
            if (_working || i < 0 || i >= _draft.Targets.Count) return;
            JobTarget t = _draft.Targets[i];
            // der neue Ort, zunächst auf einer Kopie
            var n = new JobTarget { Id = t.Id, Name = t.Name, Kind = t.Kind, Remote = t.Remote, Path = t.Path, Store = t.Store, Confirmed = t.Confirmed };
            if (t.IsCloud)
            {
                if (CloudChoice() is not { } choice)
                {
                    ShowError(L.T("Bitte zuerst unten ein Cloud-Konto wählen und den Ordner beim Anbieter eintragen."));
                    return;
                }
                // ein leeres Feld hieße still „oberste Ebene des Kontos“ – das muss ausdrücklich „/“ sein
                if (string.IsNullOrWhiteSpace(_cloudPath.Text))
                {
                    ShowError(L.T("Bitte unten den neuen Ordner beim Anbieter eintragen („/“ = oberste Ebene des Kontos)."));
                    return;
                }
                (n.Kind, n.Remote, n.Path) = (choice.Account.Kind, choice.Account.Remote, choice.Path);
                _cloudPath.Text = "";
            }
            else
            {
                string? path = await _host.PickFolderAsync(this, L.T("Zielordner wählen"));
                if (string.IsNullOrWhiteSpace(path)) return;
                (n.Kind, n.Path) = (FolderKind(path), path);
            }
            if (t.Store == TargetStore.Encrypted && !Stored(t))
            {
                await AddEncryptedAsync(n, i);
                return;
            }
            (t.Kind, t.Remote, t.Path) = (n.Kind, n.Remote, n.Path);
            ShowLists();
            _targets.SelectedIndex = i;
            ShowError(null);
        }

        /// <summary>Gehört das Ziel (Id, gleiche Ablage) schon zum gespeicherten Job?</summary>
        bool Stored(JobTarget t) => _original?.Targets.Any(o => string.Equals(o.Id, t.Id, StringComparison.OrdinalIgnoreCase) && o.Store == t.Store) == true;

        /// <summary>
        /// U12: Die Ablage eines vorhandenen Ziels lässt sich nicht umschalten – stattdessen ein neues Ziel (neue Id) mit der anderen Ablage:
        /// „Ablage neuer Ziele“ wechselt, bei einem Ordnerziel geht gleich die Ordnerwahl auf, bei einem Cloud-Ziel wird das Cloud-Ziel darunter
        /// angelegt.
        /// </summary>
        async Task OtherStoreAsync()
        {
            int i = _targets.SelectedIndex;
            if (_working || i < 0 || i >= _draft.Targets.Count) return;
            JobTarget t = _draft.Targets[i];
            TargetStore other = t.Store == TargetStore.Encrypted ? TargetStore.TimeTravel : TargetStore.Encrypted;
            if (other == TargetStore.Encrypted && _host.Backup == null)
            {
                ShowError(L.T("Verschlüsselte Ziele gehen hier nicht: Es gibt keinen geschützten Ort für das Kennwort."));
                return;
            }
            (other == TargetStore.Encrypted ? _storeEncrypted : _storeTime).IsChecked = true;
            if (t.IsCloud)
            {
                ShowError(L.F("Ablage neuer Ziele: {0} – jetzt unten Konto und Ordner wählen und „Cloud-Ziel hinzufügen“.", TargetJobTexts.StoreText(other)));
                return;
            }
            await AddFolderTargetAsync(other);
        }

        /// <summary>Name eines Ordnerziels: der Ordnername, bei einer Laufwerkswurzel das Laufwerk.</summary>
        internal static string TargetName(string path)
        {
            string trimmed = path.TrimEnd('\\', '/');
            string name = Path.GetFileName(trimmed);
            return name.Length > 0 ? name : trimmed.Length > 0 ? trimmed : path;
        }

        void Remove<T>(ListBox box, List<T> list)
        {
            int i = box.SelectedIndex;
            if (i < 0 || i >= list.Count) return;
            list.RemoveAt(i);
            ShowLists();
            box.SelectedIndex = Math.Min(i, list.Count - 1);
        }
    }
}
