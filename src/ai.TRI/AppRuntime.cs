using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Verbindungstest eines KI-Anbieters (<see cref="IKiProvider.TestAsync"/>): nur auf ausdrückliche Nutzeraktion, umgeht den
    /// <see cref="KiService"/> absichtlich und schickt keine Daten des Nutzers. Liefert null (in Ordnung) oder die übersetzte Meldung.
    /// </summary>
    public delegate Task<string?> KiConnectionTest(KiProviderConfig provider, ISecretStore secrets, string model, CancellationToken ct);

    /// <summary>Lage und Größe des Hauptfensters für die Sitzung: Position in Bildpunkten, Größe in geräteunabhängigen Einheiten.</summary>
    public readonly record struct WindowPlacement(double X, double Y, double Width, double Height, bool Maximized);

    /// <summary>
    /// Alles, was das laufende Programm hält: Arbeitsbereich, Befehle, Dienste, Einstellungsablage, Plattform. Entsteht über
    /// <see cref="Startup.Create"/>; nach dem ersten gezeichneten Bild folgt <see cref="CompleteStartup"/>. Läuft auf dem UI-Thread.
    /// </summary>
    public sealed class AppRuntime : IDisposable
    {
        /// <summary>So lange wartet das Speichern beim Beenden höchstens auf einen Schreibvorgang im Hintergrund.</summary>
        static readonly TimeSpan ExitSaveWait = TimeSpan.FromSeconds(5);

        readonly IReadOnlyList<string> _startNotices;
        // beim Anlegen (UI-Thread) festgehalten: eigene Pfadänderungen kommen aus dem Hintergrund (fertige Aufträge)
        readonly Avalonia.Threading.Dispatcher _ui = Avalonia.Threading.Dispatcher.UIThread;
        bool _completed;
        bool _visitsLoaded;     // erst dann darf visits.json geschrieben werden (sonst ginge der gespeicherte Verlauf verloren)

        /// <param name="startNotices">Hinweise aus dem Start (Einstellungsort, Tastenbelegung), übersetzt.</param>
        internal AppRuntime(Workspace ws, CommandRegistry commands, AppServices services, SettingsStore store, IPlatform platform,
            SessionState session, bool hasSavedSession, IReadOnlyList<string> startNotices, UiJobPrompt jobPrompt, KiConnectionTest kiTest)
        {
            Ws = ws;
            Commands = commands;
            Services = services;
            Store = store;
            Platform = platform;
            Session = session;
            HasSavedSession = hasSavedSession;
            _startNotices = startNotices;
            JobPrompt = jobPrompt;
            KiTest = kiTest;
            // Listen-Tabs führen nach, was ai.TRI selbst verschiebt, umbenennt oder löscht: jeder fertige Auftrag meldet seine Pfadänderungen
            // genau einmal (OwnChanges.ReportFinished), angewandt wird auf dem UI-Thread
            if (services.Queue is { } queue) queue.Changed += services.Changes.ReportFinished;
            services.Changes.Changed += OnOwnChanges;
        }

        /// <summary>Eigene Pfadänderungen (von jedem Thread): an die Listen-Tabs, auf dem UI-Thread.</summary>
        void OnOwnChanges(IReadOnlyList<PathChange> changes)
        {
            if (_ui.CheckAccess()) Ws.ApplyPathChanges(changes);
            else _ui.Post(() => Ws.ApplyPathChanges(changes), Avalonia.Threading.DispatcherPriority.Background);
        }

        public Workspace Ws { get; }
        public CommandRegistry Commands { get; }
        public AppServices Services { get; }
        public SettingsStore Store { get; }
        public IPlatform Platform { get; }

        /// <summary>Speichert die Einstellungsdateien der Reihe nach – nach Änderungen im Hintergrund und beim Beenden.</summary>
        public SettingsSaver Saver { get; } = new();

        /// <summary>Rückfragen der Aufträge (Konflikt, Fehler, Platz); das Hauptfenster zeigt sie als Dialoge.</summary>
        public UiJobPrompt JobPrompt { get; }

        /// <summary>„Verbindung testen“ in den KI-Einstellungen (die Anbieter zum Senden bekommt nur der <see cref="KiService"/>).</summary>
        public KiConnectionTest KiTest { get; }

        /// <summary>
        /// Die laufende exe (für den Autostart-Eintrag <c>"&lt;exe&gt;" --tray --autostart</c> und den Hinweis zu Netzlaufwerk/Wechseldatenträger);
        /// Tests setzen einen eigenen Pfad.
        /// </summary>
        public string ExePath { get; internal set; } = AppInfo.ExePath;

        /// <summary>
        /// Wo nach der Konfiguration von Claude Desktop gesucht wird (<see cref="ClaudeDesktopConfig.Candidates"/>): APPDATA und LOCALAPPDATA des
        /// Benutzers. Tests setzen Temp-Ordner – nie die echte Konfiguration.
        /// </summary>
        public (string AppData, string LocalAppData) ClaudeDirs { get; internal set; } = (
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        /// <summary>Die geladene Sitzung (Fenster, Spaltenbreiten, Bereich); die Tabs stehen danach im Arbeitsbereich.</summary>
        public SessionState Session { get; }

        /// <summary>Es gab eine gespeicherte Sitzung (sonst öffnet das Fenster mittig in Standardgröße).</summary>
        public bool HasSavedSession { get; }

        /// <summary>Zeit vom Prozessstart bis zum ersten gezeichneten Bild des Hauptfensters; <see cref="TimeSpan.Zero"/>, solange es noch nicht gezeichnet ist.</summary>
        public TimeSpan StartupTime { get; private set; }

        /// <summary>
        /// Nach dem ersten gezeichneten Bild: merkt die Startzeit, lädt dann den Besuchsverlauf und verbindet ihn mit dem Arbeitsbereich.
        /// Liefert die Hinweise für den Nutzer (übersetzt): Einstellungsort nicht beschreibbar, Tastenbelegung ergänzt, Einstellungsdateien
        /// nicht lesbar. Nur der erste Aufruf wirkt.
        /// </summary>
        public IReadOnlyList<string> CompleteStartup(TimeSpan startupTime)
        {
            if (_completed) return Array.Empty<string>();
            _completed = true;
            StartupTime = startupTime;

            var loaded = Store.Load<VisitStore>(SettingsStore.VisitsFile);
            Services.Visits.Items = loaded.Items ?? new List<Visit>();
            _visitsLoaded = true;
            VisitWiring.Attach(Ws, Services.Visits, () => DateTime.UtcNow);

            var notices = new List<string>(_startNotices);
            foreach (string file in Store.Unreadable.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                notices.Add(L.F("Die Einstellungsdatei {0} ist nicht lesbar (gesperrt oder keine Rechte) oder beschädigt und ließ sich nicht sichern. Änderungen daran werden in dieser Sitzung nicht gespeichert.",
                    Path.Combine(Store.Place.Dir, file)));
            AppLog.Info(@"Fenster bereit nach " + (long)startupTime.TotalMilliseconds + @" ms");
            foreach (string n in notices) AppLog.Warn(@"Hinweis beim Start: " + n);
            return notices;
        }

        /// <summary>Übernimmt Fenster, Tabs beider Seiten und die aktive Seite in die Sitzung (gespeichert wird sie mit <see cref="SaveAll"/>).</summary>
        void UpdateSession(MainWindow w)
        {
            WindowPlacement p = w.Placement;
            SessionState s = Session;
            s.X = p.X;
            s.Y = p.Y;
            s.Width = p.Width;
            s.Height = p.Height;
            s.Maximized = p.Maximized;
            // nur Ordner-Tabs (Listen werden nicht wiederhergestellt); der aktive zeigt auf den passenden gespeicherten
            s.LeftTabs = TabState.FromSide(Ws.Left, out s.LeftActive);
            s.RightTabs = TabState.FromSide(Ws.Right, out s.RightActive);
            s.ActiveSide = Ws.ActiveSide;
        }

        /// <summary>
        /// Beim Beenden: Sitzung, Einstellungen, Tastenbelegung, Favoriten und Verlauf – über <see cref="Saver"/>, also nie neben einem
        /// Speichern im Hintergrund (auf das wird höchstens <see cref="ExitSaveWait"/> gewartet, sonst bleibt es beim zuletzt Gespeicherten).
        /// Jede Datei für sich; scheitert eine, werden die übrigen trotzdem gespeichert und der Fehler nur protokolliert (beim Beenden kann
        /// niemand mehr eine Meldung lesen).
        /// </summary>
        public void SaveAll(MainWindow w)
        {
            UpdateSession(w);
            var files = new List<(string File, Action Write)>
            {
                (SettingsStore.SessionFile, () => Store.Save(SettingsStore.SessionFile, Session)),
                (SettingsStore.SettingsFile, () => Store.Save(SettingsStore.SettingsFile, Services.Settings)),
                (SettingsStore.KeysFile, () => Store.SaveKeys(Services.Keys)),
                (SettingsStore.FavoritesFile, () => Store.Save(SettingsStore.FavoritesFile, Services.Favorites)),
            };
            if (_visitsLoaded) files.Add((SettingsStore.VisitsFile, () => Store.Save(SettingsStore.VisitsFile, Services.Visits)));
            Saver.SaveNow(files, ExitSaveWait);
        }

        /// <summary>
        /// Der Suchindex dieses Fensters (Konzept 5.2; null ohne Speichern, z. B. im Selbsttest); dieselbe Instanz steht als
        /// <see cref="AppServices.IndexControl"/> in den Diensten.
        /// </summary>
        internal SearchHost? Search { get; init; }

        /// <summary>Hinweise des Suchindex (beschädigt und neu aufgebaut, nicht lesbar …): gesammelt, bis das Fenster sie zeigt.</summary>
        internal NoticeRelay IndexNotices { get; init; } = new();

        /// <summary>So lange wartet das Beenden höchstens darauf, dass der Suchindex geschlossen und seine Leseprozesse beendet sind.</summary>
        static readonly TimeSpan IndexStopWait = TimeSpan.FromSeconds(3);

        /// <summary>
        /// Beendet Laden und Ordnerüberwachung aller Tabs, dann den Suchindex (Indexer, Datenbank, Schreibsperre – ein anderes Fenster übernimmt)
        /// und die Leseprozesse; das Schließen läuft im Hintergrund, gewartet wird höchstens <see cref="IndexStopWait"/>. Zuletzt die Plattform
        /// (M7: der Thread der Everything-Anbindung), wenn sie sich beenden lässt.
        /// </summary>
        public void Dispose()
        {
            if (Services.Queue is { } queue) queue.Changed -= Services.Changes.ReportFinished;
            Services.Changes.Changed -= OnOwnChanges;
            foreach (var t in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) t.Dispose();
            StopSearch();
            (Platform as IDisposable)?.Dispose();
        }

        void StopSearch()
        {
            SearchHost? search = Search;
            ReaderPool? readers = Services.Readers;
            if (search == null && readers == null) return;
            Task stop = Task.Run(async () =>
            {
                if (search != null) await search.DisposeAsync().ConfigureAwait(false);
                if (readers != null) await readers.DisposeAsync().ConfigureAwait(false);
            });
            try
            {
                if (!stop.Wait(IndexStopWait)) Trace.TraceWarning(@"AppRuntime: Suchindex beim Beenden nicht rechtzeitig geschlossen");
            }
            catch (AggregateException e)
            {
                Trace.TraceError(@"AppRuntime: Schließen des Suchindex warf " + e.GetBaseException());
            }
        }
    }

    /// <summary>
    /// Hinweise aus dem Hintergrund (Suchindex), die entstehen können, bevor die Oberfläche sie zeigt: gesammelt, bis ein Empfänger angemeldet
    /// ist (<see cref="Attach"/>), danach gleich weitergegeben. Aus jedem Thread.
    /// </summary>
    internal sealed class NoticeRelay
    {
        readonly object _lock = new();
        List<string>? _pending = [];
        Action<string>? _target;

        public void Post(string text)
        {
            AppLog.Warn(@"Suchindex: " + text);   // beschädigt und neu aufgebaut, nicht lesbar …: auch ins Programmprotokoll
            Action<string>? target;
            lock (_lock)
            {
                target = _target;
                if (target == null)
                {
                    _pending?.Add(text);
                    return;
                }
            }
            target(text);
        }

        /// <summary>Ab jetzt an <paramref name="target"/>; was schon gesammelt ist, zuerst.</summary>
        public void Attach(Action<string> target)
        {
            ArgumentNullException.ThrowIfNull(target);
            List<string> pending;
            lock (_lock)
            {
                _target = target;
                pending = _pending ?? [];
                _pending = null;
            }
            foreach (string text in pending) target(text);
        }
    }
}
