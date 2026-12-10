using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;

namespace Aitri
{
    /// <summary>
    /// Oberfläche, KI-Teil: die Rückfrage vor dem Senden (<see cref="KiConsentDialog"/> im eigenen Fenster – eine offene Überlagerung wie die
    /// Palette bleibt dahinter stehen), der Sendeweg der Oberfläche (<see cref="KiUi"/>) und was die Gruppe „KI“ der Einstellungen braucht
    /// (<see cref="IKiSettingsHost"/>). Schlüssel gehen nur in die geschützte Ablage und nur im Hintergrund; nie erscheint einer in einer Meldung
    /// oder im Protokoll. KI-Einstellungen werden erst gespeichert, dann übernommen.
    /// </summary>
    public sealed partial class UiHost : IKiSettingsHost
    {
        /// <summary>Die KI der Oberfläche: Verfügbarkeit je Funktion und der Sendeweg mit Rückfrage.</summary>
        internal KiUi Ki { get; }

        /// <summary>Rückfrage vor dem Senden (<see cref="KiConsentDialog"/>); geschlossen ohne Wahl heißt Abbrechen.</summary>
        public async Task<KiConsentChoice> ConfirmKiSendAsync(KiFeature f, KiData sends, string description, KiLimit? limitReached, bool canRemember)
            => await OverlayWindow.ShowAsync(_window, new KiConsentDialog(f, description, limitReached, canRemember)) is KiConsentChoice c
                ? c
                : KiConsentChoice.Cancel;

        /// <summary>
        /// Text einer Ausnahme für eine Meldung: bei bekannten Arten (Datei, Ablage, Netz, KI) ihre übersetzte Meldung, sonst nur die Art des
        /// Fehlers; ein bekannter Schlüssel wird darin nie wiedergegeben.
        /// </summary>
        internal static string SafeMessage(Exception ex, string? secret)
        {
            string text = ex is FsException or IOException or UnauthorizedAccessException or CryptographicException or HttpRequestException
                or KiBlockedException
                ? ex.Message
                : ex.GetType().Name;
            return Scrub(text, secret);
        }

        static string Scrub(string text, string? secret)
            => string.IsNullOrEmpty(secret) ? text : text.Replace(secret, @"…", StringComparison.Ordinal);

        // ---- Gruppe „KI“ der Einstellungen ----

        KiSettings IKiSettingsHost.Current() => (_rt.Services.Ki?.Settings ?? new KiSettings()).Clone();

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

        void IKiSettingsHost.Changed(KiSettings snapshot) => _ = SaveKiAsync(snapshot);

        /// <summary>
        /// ki.json im Hintergrund (der Reihe nach mit den übrigen Einstellungsdateien); erst danach gilt der Stand für Anfragen und Verfügbarkeit.
        /// Gescheitert (Meldung über <see cref="SettingsSaver.Failed"/>) oder von einem neueren Stand abgelöst: dieser Stand gilt nicht.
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
            ki.UpdateSettings(snapshot);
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
                    SafeMessage(ex, key)), error: true);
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
                    return result == null ? null : Scrub(result, typedKey);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    // bewusst jede Ausnahme: Ablage (Schutz, Datei), Netz, SDK – der Dialog zeigt sie als Meldung
                    Trace.TraceWarning(@"Verbindungstest: " + ex.GetType().Name);
                    return L.F("Der Verbindungstest ist gescheitert: {0}", SafeMessage(ex, typedKey));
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
