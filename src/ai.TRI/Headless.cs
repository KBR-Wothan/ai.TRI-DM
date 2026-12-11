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
            Platform = b.Platform;
            Ki = b.Ki;
            Jobs = jobs;
            Host = host;
        }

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
            // die Hilfsprogramme liegen neben ai.TRI (wie beim Hauptfenster), Tesseract darunter in tools\tesseract
            string programDir = AppContext.BaseDirectory;
            var pdf = new IsolatedPdfTools(b.Platform.Processes, b.Platform.Fs, IsolatedPdfTools.ProgramIn(programDir), ToolPaths.TesseractDir(programDir));
            // ohne Speichern (schreibgeschützt) startet der Lauf nicht; der Verlauf wird dann nie geschrieben
            UndoJournal undo = b.Undo ?? new UndoJournal(b.Place.Dir);
            var inbox = new InboxRunner(b.Platform, pdf, b.Documents, b.Ki, b.Ki.Settings, undo, jobs, SystemClock.Instance);
            // der Prozess kann lange laufen (Infobereich): KI-Einstellungen vor jedem Lauf neu aus ki.json (Änderungen ab dem nächsten Lauf)
            var fresh = new FreshKiSettingsRunner(inbox, b.Ki, b.Store);
            return new HeadlessRuntime(b, jobs, new JobHost(jobs, [fresh]));
        }
    }
}
