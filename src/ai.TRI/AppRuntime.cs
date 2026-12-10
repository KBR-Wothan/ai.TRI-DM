using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Aitri
{
    /// <summary>Lage und Größe des Hauptfensters für die Sitzung: Position in Bildpunkten, Größe in geräteunabhängigen Einheiten.</summary>
    public readonly record struct WindowPlacement(double X, double Y, double Width, double Height, bool Maximized);

    /// <summary>
    /// Alles, was das laufende Programm hält: Arbeitsbereich, Befehle, Dienste, Einstellungsablage, Plattform. Entsteht über
    /// <see cref="Startup.Create"/>; nach dem ersten gezeichneten Bild folgt <see cref="CompleteStartup"/>. Läuft auf dem UI-Thread.
    /// </summary>
    public sealed class AppRuntime : IDisposable
    {
        readonly string? _placeWarning;
        bool _completed;
        bool _visitsLoaded;     // erst dann darf visits.json geschrieben werden (sonst ginge der gespeicherte Verlauf verloren)

        internal AppRuntime(Workspace ws, CommandRegistry commands, AppServices services, SettingsStore store, IPlatform platform,
            SessionState session, bool hasSavedSession, string? placeWarning, UiJobPrompt jobPrompt)
        {
            Ws = ws;
            Commands = commands;
            Services = services;
            Store = store;
            Platform = platform;
            Session = session;
            HasSavedSession = hasSavedSession;
            _placeWarning = placeWarning;
            JobPrompt = jobPrompt;
        }

        public Workspace Ws { get; }
        public CommandRegistry Commands { get; }
        public AppServices Services { get; }
        public SettingsStore Store { get; }
        public IPlatform Platform { get; }

        /// <summary>Rückfragen der Aufträge (Konflikt, Fehler, Platz); das Hauptfenster zeigt sie als Dialoge.</summary>
        public UiJobPrompt JobPrompt { get; }

        /// <summary>Die geladene Sitzung (Fenster, Spaltenbreiten, Bereich); die Tabs stehen danach im Arbeitsbereich.</summary>
        public SessionState Session { get; }

        /// <summary>Es gab eine gespeicherte Sitzung (sonst öffnet das Fenster mittig in Standardgröße).</summary>
        public bool HasSavedSession { get; }

        /// <summary>Zeit vom Prozessstart bis zum ersten gezeichneten Bild des Hauptfensters; <see cref="TimeSpan.Zero"/>, solange es noch nicht gezeichnet ist.</summary>
        public TimeSpan StartupTime { get; private set; }

        /// <summary>
        /// Nach dem ersten gezeichneten Bild: merkt die Startzeit, lädt dann den Besuchsverlauf und verbindet ihn mit dem Arbeitsbereich.
        /// Liefert die Hinweise für den Nutzer (übersetzt): Einstellungsort nicht beschreibbar, Einstellungsdateien nicht lesbar.
        /// Nur der erste Aufruf wirkt.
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

            var notices = new List<string>();
            if (_placeWarning != null) notices.Add(_placeWarning);
            foreach (string file in Store.Unreadable.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                notices.Add(L.F("Die Einstellungsdatei {0} ist nicht lesbar (gesperrt oder keine Rechte). Änderungen daran werden in dieser Sitzung nicht gespeichert.",
                    Path.Combine(Store.Place.Dir, file)));
            return notices;
        }

        /// <summary>Speichert Fenster, Tabs beider Seiten und die aktive Seite in session.json. Wirft bei Schreibfehlern.</summary>
        public void SaveSession(MainWindow w)
        {
            WindowPlacement p = w.Placement;
            SessionState s = Session;
            s.X = p.X;
            s.Y = p.Y;
            s.Width = p.Width;
            s.Height = p.Height;
            s.Maximized = p.Maximized;
            s.LeftTabs = Tabs(Ws.Left);
            s.RightTabs = Tabs(Ws.Right);
            s.LeftActive = Ws.Left.ActiveIndex;
            s.RightActive = Ws.Right.ActiveIndex;
            s.ActiveSide = Ws.ActiveSide;
            Store.Save(SettingsStore.SessionFile, s);
        }

        /// <summary>
        /// Beim Beenden: Sitzung, Einstellungen, Tastenbelegung, Favoriten und Verlauf. Jede Datei für sich; scheitert eine, werden die
        /// übrigen trotzdem gespeichert und der Fehler nur protokolliert (beim Beenden kann niemand mehr eine Meldung lesen).
        /// </summary>
        public void SaveAll(MainWindow w)
        {
            Save(SettingsStore.SessionFile, () => SaveSession(w));
            Save(SettingsStore.SettingsFile, () => Store.Save(SettingsStore.SettingsFile, Services.Settings));
            Save(SettingsStore.KeysFile, () => Store.SaveKeys(Services.Keys));
            Save(SettingsStore.FavoritesFile, () => Store.Save(SettingsStore.FavoritesFile, Services.Favorites));
            if (_visitsLoaded) Save(SettingsStore.VisitsFile, () => Store.Save(SettingsStore.VisitsFile, Services.Visits));
        }

        static void Save(string file, Action save)
        {
            try { save(); }
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: eine Datei, die nicht gespeichert werden kann, darf weder die anderen noch das Beenden verhindern
                Trace.TraceError("Speichern von " + file + " scheiterte: " + ex);
            }
        }

        static List<TabState> Tabs(PanelSide side)
            => side.Tabs.Select(t => new TabState { Path = t.Path, Sort = t.View.Sort, Descending = t.View.Descending }).ToList();

        /// <summary>Beendet Laden und Ordnerüberwachung aller Tabs.</summary>
        public void Dispose()
        {
            foreach (var t in Ws.Left.Tabs.Concat(Ws.Right.Tabs)) t.Dispose();
        }
    }
}
