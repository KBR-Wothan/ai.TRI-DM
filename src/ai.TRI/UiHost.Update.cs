using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Dialogs;
using Aitri.Updates;

namespace Aitri
{
    /// <summary>
    /// Updates aus dem Programm (Befehl app.checkUpdates, Knopf im Infofenster, tägliche Prüfung beim Start): Abfrage und Download über
    /// <see cref="UpdateClient"/>, angeboten wird nur eine Version mit gültiger Signatur (<see cref="UpdateSignature"/>). Installieren: Paket nach
    /// %LOCALAPPDATA%\ai.TRI\Update\&lt;Version&gt; laden und prüfen, den Infobereich beenden (Kanal „quit“), den Hilfsprozess
    /// <c>aitri-updater.exe</c> aus dem Programmordner starten (er prüft alles noch einmal selbst, tauscht aus, startet neu, springt notfalls
    /// zurück) und das Fenster schließen. Nicht im schreibgeschützten Programmordner (z. B. C:\Program Files): ein Austausch dort bräuchte
    /// Administratorrechte, und ein erhöhter Prozess, der Dateien aus dem Benutzerprofil übernimmt, wäre ein Einfallstor – dort bleibt der Weg
    /// von Hand über die Release-Seite.
    /// </summary>
    public sealed partial class UiHost
    {
        /// <summary>Tägliche Prüfung und Aufräumen alter Stände nur im echten Programmstart (nicht in Tests und Selbsttests): gesetzt von <see cref="Program"/>.</summary>
        internal static bool UpdatesLive;

        /// <summary>Gestartet vom Hilfsprozess nach dem Austausch: der vorige Stand bleibt bis zum nächsten Start liegen (Rücksprung möglich).</summary>
        internal static bool JustUpdated;

        static readonly TimeSpan DailyInterval = TimeSpan.FromHours(20);
        static readonly Lazy<HttpClient> UpdateHttp = new(() => UpdateClient.CreateHttp(AppInfo.Version));

        /// <summary>Woher Abfrage und Download kommen; Tests setzen einen Ersatz (sonst GitHub mit den eingebauten Schlüsseln).</summary>
        internal static Func<UpdateClient> UpdateClientFactory = () => new UpdateClient(UpdateHttp.Value, UpdateSignature.ReleaseKeys);

        /// <summary>app.checkUpdates: das Updatefenster (Abfrage beim Öffnen, Installieren auf Klick).</summary>
        public async Task CheckUpdatesAsync()
        {
            UpdateClient client = UpdateClientFactory();
            Version current = Version.Parse(AppInfo.Version);
            await _window.ShowOverlayAsync(new UpdateDialog(
                async ct =>
                {
                    UpdateOffer? offer = await Task.Run(() => client.CheckAsync(current, ct), ct);
                    SaveLastCheck();
                    return offer;
                },
                (offer, progress, ct) => InstallUpdateAsync(client, offer, progress, ct),
                OpenReleasePageAsync,
                _rt.Services.Settings.UpdateCheckDaily,
                on =>
                {
                    _rt.Services.Settings.UpdateCheckDaily = on;
                    _ = SaveSettingsAsync();
                }));
        }

        /// <summary>
        /// Beim Start (im Hintergrund): Reste früherer Updates wegräumen und – wenn eingeschaltet und die letzte Prüfung länger her ist – einmal
        /// nachfragen; eine neuere, signierte Version meldet die Meldungszeile. Fehler bleiben still (nur im Protokoll).
        /// </summary>
        internal async Task StartupUpdateWorkAsync()
        {
            if (!UpdatesLive) return;
            string programDir = AppContext.BaseDirectory;
            if (!JustUpdated) await Task.Run(() =>
            {
                try { new UpdateSwap(programDir).Cleanup(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            });
            if (!_rt.Services.Settings.UpdateCheckDaily || UpdateSignature.ReleaseKeys.Count == 0) return;
            DateTime? last = LoadLastCheck();
            if (last is DateTime l && DateTime.UtcNow - l < DailyInterval) return;
            try
            {
                UpdateClient client = UpdateClientFactory();
                UpdateOffer? offer = await Task.Run(() => client.CheckAsync(Version.Parse(AppInfo.Version), CancellationToken.None));
                SaveLastCheck();
                if (offer != null)
                    Notify(L.F("ai.TRI {0} ist verfügbar. Installieren über „Nach Updates suchen“ (Befehlspalette oder Infofenster).",
                        UpdateVersion.Format(offer.Version)));
            }
            catch (UpdateException e)
            {
                AppLog.Warn(@"Update-Prüfung: " + e.Message);
            }
        }

        async Task<string?> InstallUpdateAsync(UpdateClient client, UpdateOffer offer, IProgress<double> progress, CancellationToken ct)
        {
            string programDir = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            string updater = Path.Combine(programDir, UpdateNames.UpdaterExe);
            if (!File.Exists(updater)) return L.T("Der Hilfsprozess für Updates fehlt im Programmordner. Bitte von Hand aktualisieren.");
            if (!CanWrite(programDir))
                return L.F("Der Programmordner ist schreibgeschützt ({0}). Updates aus dem Programm gehen nur in einem beschreibbaren Ordner; " +
                    "bitte von Hand über die Release-Seite aktualisieren.", programDir);
            if (_rt.Services.Queue is { } q && q.Jobs.Any(j => !j.IsFinished))
                return L.T("Es laufen noch Aufträge. Bitte warten, bis sie fertig sind, dann erneut installieren.");
            string work = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), SettingsLocation.AppFolder,
                UpdateNames.WorkFolder, UpdateVersion.Format(offer.Version));
            string zip = await Task.Run(async () =>
            {
                if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
                string path = await client.DownloadAsync(offer, work, progress, ct).ConfigureAwait(false);
                // vorab: Einträge des Pakets (der Hilfsprozess prüft alles noch einmal, bevor er etwas anfasst)
                using FileStream fs = UpdatePackage.OpenLocked(path);
                using var archive = new ZipArchive(fs, ZipArchiveMode.Read);
                UpdatePackage.CheckEntries(archive);
                return path;
            }, ct);
            ct.ThrowIfCancellationRequested();
            if (!await JobChannelClient.TryQuitAsync(JobChannelClient.PipeName(_rt.Store.Place.Dir), ct))
                return L.T("Der Infobereich lässt sich nicht beenden. Bitte über sein Menü beenden und erneut installieren.");
            var psi = new ProcessStartInfo(updater) { UseShellExecute = false, WorkingDirectory = work };
            foreach (string a in new[]
            {
                @"--dir", programDir, @"--package", zip,
                @"--manifest", Path.Combine(work, UpdateManifest.ManifestName(offer.Version)),
                @"--sig", Path.Combine(work, UpdateManifest.SignatureName(offer.Version)),
                @"--wait", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            })
                psi.ArgumentList.Add(a);
            try
            {
                Process.Start(psi)?.Dispose();
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return L.F("Der Hilfsprozess für Updates startet nicht: {0}", e.Message);
            }
            AppLog.Info(@"Update auf " + UpdateVersion.Format(offer.Version) + @" übergeben, Fenster schließt");
            _dispatcher.Post(() => _ = QuitAsync());
            return null;
        }

        static bool CanWrite(string dir)
        {
            string probe = Path.Combine(dir, @".update-probe-" + Guid.NewGuid().ToString(@"N"));
            try
            {
                using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        string? StateFile => _rt.Store.Place.CanSave ? Path.Combine(_rt.Store.Place.Dir, @"update-check.txt") : null;

        DateTime? LoadLastCheck()
        {
            try
            {
                if (StateFile is not { } f || !File.Exists(f)) return null;
                return DateTime.TryParse(File.ReadAllText(f).Trim(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out DateTime d) ? d : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        void SaveLastCheck()
        {
            try
            {
                if (StateFile is { } f) File.WriteAllText(f, DateTime.UtcNow.ToString(@"o", System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
