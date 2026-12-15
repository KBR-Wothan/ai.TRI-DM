using System;
using System.Collections.Generic;
using System.IO;

namespace Aitri.Updates
{
    /// <summary>Wie ein Update im Hilfsprozess ausging.</summary>
    public enum InstallOutcome
    {
        /// <summary>Die neue Fassung läuft.</summary>
        Done,
        /// <summary>Nichts angefasst (Prüfung gescheitert); der vorige Stand ist unverändert.</summary>
        NotInstalled,
        /// <summary>Ausgetauscht, aber die neue Fassung meldete sich nicht: zurückgetauscht.</summary>
        RolledBack,
        /// <summary>Der Rücksprung blieb unvollständig – der Programmordner braucht Hilfe von Hand.</summary>
        Broken,
    }

    /// <summary>
    /// Der Ablauf im Hilfsprozess (<c>aitri-updater</c>), ohne Prozesse und Fenster, damit er sich prüfen lässt: Signatur des Manifests mit den
    /// vertrauten Schlüsseln, Version höher als die installierte, Paket offen ohne Schreibfreigabe prüfen und nach <c>.update-neu</c> entpacken,
    /// austauschen (<see cref="UpdateSwap"/>), die neue Fassung starten und auf ihr Zeichen warten (<paramref name="startNew"/> im Konstruktor),
    /// sonst zurücktauschen. Vor dem Austausch bleibt der Programmordner bei jedem Fehler unverändert.
    /// </summary>
    public sealed class UpdateInstaller
    {
        readonly IReadOnlyList<byte[]> _keys;
        readonly Func<bool> _startNew;
        readonly Action<string> _log;

        /// <param name="keys">Vertraute Schlüssel (im Hilfsprozess die eingebauten seines eigenen Aitri.Core.dll).</param>
        /// <param name="startNew">Startet die neue Fassung und wartet auf ihr Zeichen; true = sie läuft. Beendet sie selbst, wenn nicht.</param>
        /// <param name="log">Protokollzeile.</param>
        public UpdateInstaller(IReadOnlyList<byte[]> keys, Func<bool> startNew, Action<string> log)
        {
            _keys = keys ?? throw new ArgumentNullException(nameof(keys));
            _startNew = startNew ?? throw new ArgumentNullException(nameof(startNew));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        /// <summary>Meldung für den Nutzer, wenn nicht <see cref="InstallOutcome.Done"/>.</summary>
        public string? Message { get; private set; }

        /// <summary>Die Version aus dem Manifest, sobald es geprüft ist.</summary>
        public Version? Version { get; private set; }

        public InstallOutcome Run(string programDir, string package, string manifestPath, string signaturePath)
        {
            var swap = new UpdateSwap(programDir);
            try
            {
                byte[] mBytes = ReadSmall(manifestPath, UpdateManifest.MaxBytes);
                byte[] sBytes = ReadSmall(signaturePath, UpdateSignature.MaxBytes);
                if (!UpdateSignature.Verify(mBytes, sBytes, _keys)) throw new UpdateException(L.T("Die Signatur des Updates ist ungültig."));
                UpdateManifest manifest = UpdateManifest.Parse(mBytes);
                Version = manifest.Version;
                Version installed = InstalledVersion(swap.ProgramDir);
                if (manifest.Version <= installed)
                    throw new UpdateException(L.F("Version {0} ist nicht neuer als die installierte ({1}).", UpdateVersion.Format(manifest.Version),
                        UpdateVersion.Format(installed)));
                if (!string.Equals(Path.GetFileName(package), manifest.File, StringComparison.Ordinal))
                    throw new UpdateException(L.T("Das Paket passt nicht zum Manifest."));
                swap.Cleanup();
                string target = swap.PrepareNew();
                using (FileStream fs = UpdatePackage.OpenLocked(package))
                    UpdatePackage.VerifyAndExtract(fs, manifest, target);
                _log(@"Geprüft und entpackt: " + UpdateVersion.Format(manifest.Version));
            }
            catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                _log(@"Abbruch vor dem Austausch: " + e);
                try { if (Directory.Exists(swap.NewDir)) Directory.Delete(swap.NewDir, recursive: true); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                Message = L.F("Das Update wurde nicht installiert: {0}", e.Message);
                return InstallOutcome.NotInstalled;
            }

            List<string> added;
            try
            {
                added = swap.Apply();
                _log(@"Ausgetauscht: " + string.Join(@", ", added));
            }
            catch (Exception e) when (e is UpdateException or IOException or UnauthorizedAccessException)
            {
                _log(@"Austausch gescheitert, zurückgetauscht: " + e);
                Message = L.F("Das Update wurde nicht installiert, der vorige Stand ist wieder da: {0}", e.Message);
                return e is UpdateException ? InstallOutcome.Broken : InstallOutcome.NotInstalled;
            }

            if (_startNew())
            {
                _log(@"Fertig: " + UpdateVersion.Format(Version!));
                return InstallOutcome.Done;
            }
            _log(@"Die neue Fassung hat sich nicht gemeldet: Rücksprung");
            try
            {
                swap.Rollback(added);
                _log(@"Vorigen Stand wiederhergestellt");
                Message = L.F("Version {0} ließ sich nicht starten. Der vorige Stand ist wiederhergestellt.", UpdateVersion.Format(Version!));
                return InstallOutcome.RolledBack;
            }
            catch (UpdateException e)
            {
                _log(@"Rücksprung unvollständig: " + e);
                Message = L.F("{0} Die Dateien liegen in {1}.", e.Message, swap.OldDir);
                return InstallOutcome.Broken;
            }
        }

        /// <summary>Version von ai.TRI.dll im Programmordner; 0.0.0, wenn nicht lesbar.</summary>
        public static Version InstalledVersion(string programDir)
        {
            try
            {
                Version? v = System.Reflection.AssemblyName.GetAssemblyName(Path.Combine(programDir, @"ai.TRI.dll")).Version;
                return v == null ? new Version(0, 0, 0) : UpdateVersion.Normalize(v);
            }
            catch (Exception e) when (e is IOException or BadImageFormatException or ArgumentException)
            {
                return new Version(0, 0, 0);
            }
        }

        static byte[] ReadSmall(string path, int max)
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length > max) throw new UpdateException(L.T("Manifest oder Signatur fehlen oder sind zu groß."));
            return File.ReadAllBytes(path);
        }
    }
}
