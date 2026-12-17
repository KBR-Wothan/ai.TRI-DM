using System;

namespace Aitri
{
    /// <summary>
    /// Laufzeit ohne Fenster für Läufe von Jobs (<c>--job</c>, Infobereich): derselbe Einstellungsort, dieselbe Plattform, Sprache und
    /// KI-Grundlage wie das Hauptfenster (<see cref="Startup.CreateBasics"/>), dazu die Jobs (<see cref="JobStore"/>, ohne
    /// <see cref="SettingsPlace.CanSave"/> startet kein Lauf) und ein <see cref="JobHost"/> mit dem Lauf des Belegeingangs. Vor jedem Lauf werden
    /// die KI-Einstellungen aus ki.json neu gelesen (<see cref="FreshKiSettingsRunner"/>) – der Prozess kann lange laufen. PDFs und Dokumente
    /// verarbeiten nur die abgeschotteten Hilfsprozesse neben ai.TRI (<see cref="IsolatedPdfTools"/>, <see cref="IsolatedDocumentReader"/>);
    /// Tesseract liegt unter <see cref="ToolPaths.TesseractDir"/>. Kein Avalonia.
    /// </summary>
    public sealed class HeadlessRuntime
    {
        HeadlessRuntime(Startup.Basics b, JobStore jobs, JobHost host)
        {
            Place = b.Place;
            Store = b.Store;
            Settings = b.Settings;
            Platform = b.Platform;
            Ki = b.Ki;
            Jobs = jobs;
            Host = host;
        }

        /// <summary>Die Einstellungen (settings.json) beim Start: Sprache (schon gesetzt), Thema.</summary>
        public AppSettings Settings { get; }

        /// <summary>Der Einstellungsort (wie beim Hauptfenster).</summary>
        public string SettingsDir => Place.Dir;

        /// <summary>Einstellungsort mit Hinweis (z. B. nicht beschreibbar) und <see cref="SettingsPlace.CanSave"/>.</summary>
        public SettingsPlace Place { get; }

        /// <summary>Die Einstellungsdateien des Orts (wie beim Hauptfenster).</summary>
        public SettingsStore Store { get; }

        public IPlatform Platform { get; }

        /// <summary>
        /// Der KI-Dienst: Einstellungen aus ki.json, neu gelesen zu Beginn jedes Laufs des <see cref="Host"/>; Zustimmungen liest das Tor vor jeder
        /// Prüfung neu.
        /// </summary>
        public KiService Ki { get; }

        public JobStore Jobs { get; }

        /// <summary>Kennwort je Job für verschlüsselte Ziele (<see cref="CreateSecrets"/>); null außerhalb Windows.</summary>
        public IJobSecrets? JobSecrets { get; private init; }

        /// <summary>Führt die Läufe dieses Prozesses nacheinander aus.</summary>
        public JobHost Host { get; }

        /// <summary>Name des Kanals zum Infobereich-Prozess dieses Einstellungsorts (<see cref="JobChannelClient.PipeName"/>).</summary>
        public string PipeName => JobChannelClient.PipeName(SettingsDir);

        /// <summary>Baut die Laufzeit für ein Programm in <paramref name="exeDir"/> (Einstellungsort wie das Hauptfenster). Liest Einstellungsdateien.</summary>
        public static HeadlessRuntime Create(string exeDir) => Create(exeDir, null, null);

        /// <param name="platform">Nur für Tests; null = die Plattform dieses Betriebssystems.</param>
        /// <param name="kiProviders">Nur für Tests: baut die KI-Anbieter (sonst echtes Netz).</param>
        internal static HeadlessRuntime Create(string exeDir, IPlatform? platform, Func<KiProviderConfig, ISecretStore, IKiProvider>? kiProviders)
        {
            ArgumentNullException.ThrowIfNull(exeDir);
            Startup.Basics b = Startup.CreateBasics(exeDir, platform, readOnlySettings: false, kiProviders);
            var jobs = new JobStore(b.Place);
            IJobSecrets? secrets = CreateSecrets();
            return new HeadlessRuntime(b, jobs, CreateHost(b, jobs, freshKiSettings: true, CreatePdf(b.Platform), secrets)) { JobSecrets = secrets };
        }

        /// <summary>
        /// Kennwort je Job für verschlüsselte Ziele: unter Windows <c>Sicherung\kennwort</c> im Einstellungsort (DPAPI, <see cref="global::Aitri.Platform.Windows.WinJobSecrets"/>),
        /// sonst null. Erst nach <see cref="Startup.CreateBasics"/> aufrufen (setzt den Einstellungsort der Resilienz).
        /// </summary>
        internal static IJobSecrets? CreateSecrets()
        {
            if (!OperatingSystem.IsWindows()) return null;
            return new global::Aitri.Platform.Windows.WinJobSecrets(System.IO.Path.Combine(Resilienz.ResilienzPaths.Backup, @"kennwort"));
        }

        /// <summary>Die PDF-Werkzeuge: der abgeschottete Hilfsprozess neben ai.TRI, Tesseract darunter in tools\tesseract.</summary>
        internal static IPdfTools CreatePdf(IPlatform p)
        {
            string programDir = AppContext.BaseDirectory;
            return new IsolatedPdfTools(p.Processes, p.Fs, IsolatedPdfTools.ProgramIn(programDir), ToolPaths.TesseractDir(programDir));
        }

        /// <summary>
        /// Der <see cref="JobHost"/> mit den Läufen von Belegeingang und (unter Windows) Spiegeln und Sichern – für Prozesse ohne Fenster und für das Hauptfenster gleich gebaut: PDFs über
        /// <paramref name="pdf"/> (<see cref="CreatePdf"/>), Dokumente über den abgeschotteten Leser. <paramref name="freshKiSettings"/>: vor jedem
        /// Lauf ki.json neu lesen (<see cref="FreshKiSettingsRunner"/>, für langlebige Prozesse ohne Fenster); das Hauptfenster hält die
        /// KI-Einstellungen seines Dienstes selbst aktuell (ein Neuladen nähme dort ungespeicherte Änderungen zurück). <paramref name="secrets"/>
        /// (<see cref="CreateSecrets"/>) bekommt nur der Lauf „sichern“; „spiegeln“ kennt keine Kennwörter.
        /// </summary>
        internal static JobHost CreateHost(Startup.Basics b, JobStore jobs, bool freshKiSettings, IPdfTools pdf, IJobSecrets? secrets)
        {
            // ohne Speichern (schreibgeschützt) startet der Lauf nicht; der Verlauf wird dann nie geschrieben
            UndoJournal undo = b.Undo ?? new UndoJournal(b.Place.Dir);
            var inbox = new InboxRunner(b.Platform, pdf, b.Documents, b.Ki, b.Ki.Settings, undo, jobs, SystemClock.Instance);
            // der Prozess kann lange laufen (Infobereich): KI-Einstellungen vor jedem Lauf neu aus ki.json (Änderungen ab dem nächsten Lauf)
            IJobRunner runner = freshKiSettings ? new FreshKiSettingsRunner(inbox, b.Ki, b.Store) : inbox;
            // Spiegeln (Daten verteilen, U4) und Sichern (U5): der übernommene Sicherungskern läuft nur unter Windows
            if (!OperatingSystem.IsWindows()) return new JobHost(jobs, [runner]);
            Resilienz.TargetJobRunner.Register(jobs);
            return new JobHost(jobs, [runner, new Resilienz.TargetJobRunner(jobs, Resilienz.TargetJobRunner.MirrorKind),
                new Resilienz.TargetJobRunner(jobs, Resilienz.TargetJobRunner.BackupKind, secrets)]);
        }
    }
}
