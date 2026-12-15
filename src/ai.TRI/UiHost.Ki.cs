using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Aitri.Dialogs;

namespace Aitri
{
    /// <summary>
    /// Oberfläche, KI-Teil: die Rückfrage vor dem Senden (<see cref="KiConsentDialog"/> im eigenen Fenster – eine offene Überlagerung wie die
    /// Palette bleibt dahinter stehen), der Sendeweg der Oberfläche (<see cref="KiUi"/>), die Befehlspalette in Alltagssprache (Anfrage, Prüfung,
    /// Ausführen des Plans) und was die Gruppe „KI“ der Einstellungen braucht (<see cref="IKiSettingsHost"/>). Schlüssel gehen nur in die geschützte Ablage und nur im Hintergrund; nie erscheint einer in einer Meldung
    /// oder im Protokoll. Bearbeitete KI-Einstellungen gelten nach dem Speichern; was einschränkt, gilt sofort – auch wenn das Speichern scheitert.
    /// </summary>
    public sealed partial class UiHost : IKiSettingsHost
    {
        /// <summary>
        /// Der zuletzt in den Einstellungen bearbeitete Stand der KI (UI-Thread; null: noch nichts bearbeitet). Ihn zeigt das Einstellungsfenster
        /// beim nächsten Öffnen, auch wenn er noch nicht – oder nicht – gespeichert ist; der Dienst arbeitet mit dem gespeicherten Stand und allen
        /// Einschränkungen daraus (<see cref="KiSettings.RestrictedBy"/>).
        /// </summary>
        KiSettings? _kiEdited;

        /// <summary>Die KI der Oberfläche: Verfügbarkeit je Funktion und der Sendeweg mit Rückfrage.</summary>
        internal KiUi Ki { get; }

        /// <summary>Rückfrage vor dem Senden (<see cref="KiConsentDialog"/>); geschlossen ohne Wahl heißt Abbrechen.</summary>
        public Task<KiConsentChoice> ConfirmKiSendAsync(KiFeature f, KiData sends, string description, KiLimit? limitReached, bool canRemember)
            => ConfirmKiSendAsync(_window, f, description, limitReached, canRemember, CancellationToken.None);

        /// <summary>
        /// Dieselbe Rückfrage, modal zu <paramref name="owner"/> (z. B. dem Prüffenster: dort sperrt sie das Fenster, Esc heißt Abbrechen).
        /// <paramref name="ct"/> (der Aufrufer bricht ab, etwa Esc im Fenster oder Schließen) schließt sie als Abbrechen.
        /// </summary>
        internal static async Task<KiConsentChoice> ConfirmKiSendAsync(Avalonia.Controls.Window owner, KiFeature f, string description, KiLimit? limitReached,
            bool canRemember, CancellationToken ct)
        {
            var dialog = new KiConsentDialog(f, description, limitReached, canRemember);
            using CancellationTokenRegistration reg = ct.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(dialog.Cancel));
            return await OverlayWindow.ShowAsync(owner, dialog) is KiConsentChoice c && !ct.IsCancellationRequested ? c : KiConsentChoice.Cancel;
        }

        // ---- Befehlspalette in Alltagssprache ----

        /// <summary>
        /// „Mit KI: …“ in der Palette: Anfrage bauen (nur der Satz, dazu Spaltennamen, Befehle der Palette und das Datum –
        /// <see cref="PaletteTranslator.BuildRequest"/>), über <see cref="KiUi"/> senden (Rückfrage, Wartehinweis, Meldungen) und die Antwort
        /// streng prüfen. Unbrauchbar: Meldung, kein Plan. Vom UI-Thread; nichts davon greift aufs Dateisystem zu.
        /// </summary>
        async Task<PaletteKiAnswer> AskPaletteKiAsync(string sentence, CancellationToken ct)
        {
            KiRequest r = PaletteTranslator.BuildRequest(sentence, _rt.Commands.All, DateTime.Now);
            string? failed = null;
            KiResult? res = await Ki.SendAsync(r, ct, m => failed = m);
            if (ct.IsCancellationRequested) return new PaletteKiAnswer(null, null);   // inzwischen abgebrochen: keine Meldung mehr
            if (res?.Json is not { } json) return new PaletteKiAnswer(null, failed);
            PalettePlan? plan = PaletteTranslator.Parse(json, _rt.Commands, out string? problem, FileColumns.Culture);
            if (plan != null) return new PaletteKiAnswer(plan, null);
            Notify(problem!, error: true);
            return new PaletteKiAnswer(null, problem);
        }

        /// <summary>
        /// Führt einen in der Vorschau bestätigten Plan im aktiven Panel aus, der Reihe nach: Filtern, Markieren und Sortieren sofort; ein Befehl
        /// (immer zuletzt) über die Registry wie aus der Palette – außer reinen Lese- und Auswahlbefehlen erst nach einer Rückfrage.
        /// </summary>
        async Task RunPalettePlanAsync(PalettePlan plan)
        {
            DirectoryView view = _rt.Ws.Active.Active.View;
            foreach (PaletteAction a in plan.Actions)
            {
                switch (a)
                {
                    case FilterAction f:
                        view.SetCriteria(f.Criteria);
                        break;
                    case MarkAction m:
                        view.MarkCriteria(m.Criteria, m.Mark);
                        break;
                    case SortAction s:
                        view.SetSort(s.Key, s.Descending);
                        break;
                    case CommandAction c:
                        await RunPaletteCommandAsync(c.CommandId);
                        break;
                }
            }
        }

        /// <summary>
        /// Der Befehl eines Plans: erst prüfen, ob er jetzt ausführbar ist (sonst Meldung, keine Rückfrage); nur reine Lese- und
        /// Auswahlbefehle (<see cref="CommandDef.KiDirect"/>) laufen direkt, alle anderen erst nach einer Rückfrage mit dem Ziel
        /// (Standard: Abbrechen) – fail-closed: ein Befehl ohne Kennzeichnung fragt.
        /// </summary>
        async Task RunPaletteCommandAsync(string id)
        {
            if (_rt.Commands.All.FirstOrDefault(d => d.Id == id) is not { } def) return;
            string name = L.T(def.Name);
            _window.SyncPanels();   // was der Plan bis hier getan hat (Filter, Markierung), steht schon da – auch für Prüfung und Rückfrage
            if (!CanRun()) return;
            if (!def.KiDirect)
            {
                string what = PaletteTarget(id) is { } target ? L.F("„{0}“ für {1}", name, target) : @"„" + name + @"“";
                string question = def.ModifiesFiles
                    ? L.F("Die KI schlägt {0} vor – das ändert Dateien. Jetzt ausführen?", what)
                    : L.F("Die KI schlägt {0} vor. Jetzt ausführen?", what);
                if (!await ConfirmAsync(question, L.T("_Ausführen"), L.T("Abbrechen"), yesIsDefault: false)) return;
                if (!CanRun()) return;   // während der Rückfrage kann sich etwas geändert haben (z. B. ein Auftrag)
            }
            _window.Execute(id);

            bool CanRun()
            {
                if (_rt.Commands.CanExecute(id, _window.NewContext())) return true;
                Notify(L.F("„{0}“ ist gerade nicht ausführbar.", name), error: true);
                return false;
            }
        }

        /// <summary>
        /// Worauf ein Befehl der Palette wirkt, für die Rückfrage: der Eintrag unter dem Cursor (Öffnen, Ansehen, Bearbeiten, Umbenennen), die
        /// Markierten bzw. der Eintrag unter dem Cursor (Kopieren, Verschieben, Löschen, Mehrfach-Umbenennen) oder der Ordner (Neuer Ordner,
        /// Neue Datei); null = kein bestimmtes Ziel.
        /// </summary>
        string? PaletteTarget(string id)
        {
            PanelTab tab = _rt.Ws.Active.Active;
            DirectoryView v = tab.View;
            static string Quoted(string s) => @"„" + s + @"“";
            switch (id)
            {
                // gleiche Namen aus verschiedenen Ordnern (Listen-Tab): mit dem Ordner, damit klar ist, welcher Eintrag gemeint ist
                case @"nav.open" or @"file.openDefault" or @"edit.file" or @"view.file" or @"file.rename":
                    return v.Current is { IsParent: false } cur ? Quoted(CommandSelection.DisplayName(tab, cur)) : null;
                case @"file.copy" or @"file.move" or @"file.delete" or @"file.deletePermanent" or @"file.multiRename":
                    IReadOnlyList<FileItem> items = v.MarkedOrCurrent();
                    return items.Count switch
                    {
                        0 => null,
                        1 => Quoted(CommandSelection.DisplayName(tab, items[0])),
                        _ => L.F("{0} Einträge", items.Count),
                    };
                case @"file.mkdir" or @"file.newFile":
                    return Quoted(FsPath.Name(tab.Path) is { Length: > 0 } folder ? folder : tab.Path);
                default:
                    return null;
            }
        }

        // ---- Gruppe „KI“ der Einstellungen ----

        /// <summary>Der zuletzt bearbeitete Stand (auch ungespeichert), sonst der geltende – als Kopie.</summary>
        KiSettings IKiSettingsHost.Current() => (_kiEdited ?? _rt.Services.Ki?.Settings ?? new KiSettings()).Clone();

        /// <summary>Nur mit beschreibbarem Einstellungsort und lesbarer ki.json (sonst gingen Änderungen still verloren).</summary>
        bool IKiSettingsHost.CanSave
            => _rt.Services.Ki != null && _rt.Store.Place.CanSave && !_rt.Store.Unreadable.Contains(KiSettings.FileName);

        Task<IReadOnlyDictionary<string, bool>> IKiSettingsHost.KeysStoredAsync(IReadOnlyList<string> providerIds)
        {
            ISecretStore secrets = _rt.Platform.Secrets;
            string[] ids = providerIds.Distinct(StringComparer.Ordinal).ToArray();
            return Task.Run<IReadOnlyDictionary<string, bool>>(() =>
                ids.ToDictionary(id => id, id => !string.IsNullOrEmpty(secrets.Get(KiService.KeyName(id))), StringComparer.Ordinal));
        }

        /// <summary>
        /// Ein bearbeiteter Stand: merken (das Fenster zeigt ihn auch nach Schließen und Öffnen), was einschränkt – Funktion aus oder umgestellt,
        /// „jedes Mal fragen“, ein niedrigeres Limit, Anbieter entfernt oder mit anderem Ziel, „lokal“ aus – sofort an den Dienst geben, auch wenn
        /// das Speichern danach scheitert, und speichern. Den ganzen Stand übernimmt der Dienst erst nach dem Speichern.
        /// </summary>
        void IKiSettingsHost.Changed(KiSettings snapshot)
        {
            _kiEdited = snapshot;
            if (_rt.Services.Ki is { } ki && ki.Settings.RestrictedBy(snapshot) is { } restricted)
            {
                ki.UpdateSettings(restricted);
                _ = Ki.RefreshAvailabilityAsync();
            }
            _ = SaveKiAsync(snapshot);
        }

        /// <summary>
        /// ki.json im Hintergrund (der Reihe nach mit den übrigen Einstellungsdateien); erst danach gilt der ganze Stand für Anfragen und
        /// Verfügbarkeit – samt den Einschränkungen eines neueren, noch nicht gespeicherten Stands. Gescheitert (Meldung über
        /// <see cref="SettingsSaver.Failed"/>) oder von einem neueren Stand abgelöst: es bleibt beim Geltenden (mit seinen Einschränkungen).
        /// </summary>
        async Task SaveKiAsync(KiSettings snapshot)
        {
            SettingsStore store = _rt.Store;
            bool saved = false;
            await _rt.Saver.SaveAsync(KiSettings.FileName, () =>
            {
                store.Save(KiSettings.FileName, snapshot);
                saved = true;
            });
            if (!saved || _rt.Services.Ki is not { } ki) return;
            KiSettings next = _kiEdited == null || ReferenceEquals(snapshot, _kiEdited) ? snapshot : snapshot.RestrictedBy(_kiEdited) ?? snapshot;
            ki.UpdateSettings(next);
            await Ki.RefreshAvailabilityAsync();
        }

        async Task<bool> IKiSettingsHost.SaveKeyAsync(string providerId, string? key)
        {
            ISecretStore secrets = _rt.Platform.Secrets;
            string name = KiService.KeyName(providerId);
            bool ok = true;
            try { await Task.Run(() => secrets.Set(name, key)); }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme (Ablage, Schutz, Datei): Meldung ohne den Schlüssel, ins Protokoll nur die Art des Fehlers
                Trace.TraceError(@"Schlüssel " + name + @": " + ex.GetType().Name);
                Notify(L.F(key == null ? "Der Schlüssel ließ sich nicht löschen: {0}" : "Der Schlüssel ließ sich nicht speichern: {0}",
                    KiSafeMessage.For(ex, key)), error: true);
                ok = false;
            }
            await Ki.RefreshAvailabilityAsync();
            return ok;
        }

        async Task<KiProviderEdit?> IKiSettingsHost.EditProviderAsync(KiProviderConfig? existing, bool keyStored, Func<KiProviderKind, string> newId)
            => await OverlayWindow.ShowAsync(_window, new KiProviderDialog(existing, keyStored, newId, TestKiProviderAsync)) as KiProviderEdit;

        /// <summary>
        /// „Verbindung testen“ im Hintergrund – über <see cref="AppRuntime.KiTest"/>, also nur die Probeanfrage ohne Daten des Nutzers. Ein eben
        /// getippter Schlüssel gilt nur für diesen Test und wird nicht gespeichert; rohe Ausnahmen (Ablage, Netz, SDK) werden zur Meldung.
        /// </summary>
        Task<string?> TestKiProviderAsync(KiProviderConfig provider, string? typedKey, bool useStoredKey, CancellationToken ct)
        {
            KiConnectionTest test = _rt.KiTest;
            var secrets = new TypedKeyStore(_rt.Platform.Secrets, KiService.KeyName(provider.Id), typedKey, useStoredKey);
            string model = KiService.ModelFor(provider, new KiRoute());
            return Task.Run<string?>(async () =>
            {
                try
                {
                    string? result = await test(provider, secrets, model, ct).ConfigureAwait(false);
                    return result == null ? null : KiSafeMessage.Scrub(result, typedKey);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    // bewusst jede Ausnahme: Ablage (Schutz, Datei), Netz, SDK – der Dialog zeigt sie als Meldung
                    Trace.TraceWarning(@"Verbindungstest: " + ex.GetType().Name);
                    return L.F("Der Verbindungstest ist gescheitert: {0}", KiSafeMessage.For(ex, typedKey));
                }
            }, ct);
        }

        Task<bool> IKiSettingsHost.ConfirmAsync(string message, string yes, string no) => ConfirmAsync(message, yes, no, yesIsDefault: false);

        async Task<bool> IKiSettingsHost.RevokeAsync(IReadOnlyList<KiFeature> features, string done)
        {
            if (_rt.Services.Ki is not { } ki) return false;
            KiFeature[] list = features.ToArray();
            try
            {
                await Task.Run(() =>
                {
                    foreach (KiFeature f in list) ki.Gate.Revoke(f, null);
                });
            }
            catch (IOException ex)
            {
                Notify(ex.Message, error: true);
                return false;
            }
            Notify(done);
            return true;
        }

        /// <summary>
        /// Anbieter mit anderem Ziel (Art, Adresse, „lokal“): im Hintergrund die Zustimmungen aller Funktionen im Fenster zurücknehmen, die der
        /// Jobs für diesen Anbieter (<see cref="KiGate.RevokeAllJobs"/> – Jobs anderer Anbieter behalten Zustimmung und Vorautorisierung
        /// zusammen), und bei jedem Job, dessen wirksame Route ihn benutzt, Vorautorisierung, Zeitplan, „Beim Öffnen prüfen“ und Automatik aus
        /// (in der Job-Datei, <see cref="JobStore.Update"/> mit <see cref="JobDefinition.WithdrawPreauth"/>). Meldung mit den betroffenen Jobs;
        /// danach folgt der Autostart. Seit Task 9 gilt eine Zustimmung ohnehin nur für ihr Ziel – das hier räumt auf und sagt es.
        /// <para>Scheitert das Zurücknehmen im Tor, bleibt alles beim Alten (false, die Anbieteränderung entfällt). Lässt sich danach die Datei eines
        /// Jobs nicht ändern (Sperre, schreibgeschützt), geht es mit den übrigen weiter (M3); die Meldung nennt ihn. Seine Zustimmung ist dann
        /// schon weg, der nächste Lauf sendet nichts, und mit dem neuen Ziel deckt seine Vorautorisierung nichts mehr – das Job-Fenster sagt es.
        /// Die Anbieteränderung gilt (true).</para>
        /// </summary>
        async Task<bool> IKiSettingsHost.TargetChangedAsync(string providerId, KiSettings settings, string done)
        {
            if (_rt.Services.Ki is not { } ki) return false;
            JobStore? jobs = _rt.Services.Jobs;
            (List<string> Withdrawn, List<string> Failed, string? FirstError) r;
            try
            {
                r = await Task.Run(() =>
                {
                    foreach (KiFeature f in Enum.GetValues<KiFeature>()) ki.Gate.Revoke(f, null);
                    ki.Gate.RevokeAllJobs(KiFeature.Inbox, providerId);
                    var withdrawn = new List<string>();
                    var failed = new List<string>();
                    string? firstError = null;
                    if (jobs == null) return (withdrawn, failed, firstError);
                    IReadOnlyList<JobDefinition> all;
                    try
                    {
                        all = jobs.All();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // die Jobs sind nicht zu lesen: ihre Zustimmungen sind schon weg, und mit dem neuen Ziel deckt keine Vorautorisierung mehr
                        failed.Add(L.T("alle Jobs dieses Anbieters"));
                        return (withdrawn, failed, (string?)e.Message);
                    }
                    foreach (JobDefinition j in all)
                    {
                        if (!string.Equals(j.EffectiveRoute(settings)?.ProviderId, providerId, StringComparison.Ordinal)) continue;
                        try
                        {
                            if (jobs.Update(j.Id, x => x.WithdrawPreauth())) withdrawn.Add(j.Name);
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                        {
                            failed.Add(j.Name);
                            firstError ??= e.Message;
                        }
                    }
                    return (withdrawn, failed, firstError);
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Notify(ex.Message, error: true);
                return false;
            }
            string message = done;
            if (r.Withdrawn.Count > 0) message += " " + L.F("Erlaubnis entzogen, Zeitplan und automatisches Ablegen aus: {0}", Format.Names(r.Withdrawn));
            if (r.Failed.Count > 0)
                message += " " + L.F("Erlaubnis konnte nicht entzogen werden: {0}", Format.Names(r.Failed)) + " "
                    + L.F("({0}) – ihre Zustimmung ist trotzdem weg: ohne Fenster senden sie nichts, bis die Erlaubnis im Job-Fenster neu erteilt ist.", r.FirstError ?? "");
            Notify(message, error: r.Failed.Count > 0);
            if (r.Withdrawn.Count > 0) _ = ApplyAutostartAsync();
            return true;
        }

        async Task<KiUsageMonth> IKiSettingsHost.UsageAsync()
        {
            if (_rt.Services.Ki is not { } ki) return new KiUsageMonth(DateTime.UtcNow, [], null);
            KiUsageLedger ledger = ki.Ledger;
            try
            {
                return await Task.Run(() =>
                {
                    DateTime now = ledger.CurrentUtc;
                    return new KiUsageMonth(now, ledger.Month(now), null);
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new KiUsageMonth(DateTime.UtcNow, [], ex.Message);
            }
        }

        /// <summary>Schlüsselablage nur für den Verbindungstest: liefert den eben getippten Schlüssel (oder auf Wunsch den gespeicherten); schreibt nie.</summary>
        sealed class TypedKeyStore(ISecretStore inner, string name, string? typed, bool useStored) : ISecretStore
        {
            public string? Get(string n)
                => !string.Equals(n, name, StringComparison.Ordinal) ? null
                    : !string.IsNullOrEmpty(typed) ? typed
                    : useStored ? inner.Get(n)
                    : null;

            public void Set(string n, string? value) => throw new NotSupportedException();
        }
    }
}
