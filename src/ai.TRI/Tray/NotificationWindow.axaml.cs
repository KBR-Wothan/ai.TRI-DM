using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;

namespace Aitri
{
    /// <summary>
    /// Die Meldung nach Läufen (Konzept 5.1, „Meldung am Infobereich als eigenes kleines Fenster“): unten rechts im Arbeitsbereich des
    /// Hauptbildschirms, ohne Rahmen und Taskleiste, obenauf; es stiehlt keinen Fokus und schließt nach <see cref="Duration"/> – nicht, solange
    /// der Mauszeiger darauf steht oder die Tastatur darin ist. Je Job eine Zeile „{Job}: {Text}“; kommt eine Meldung, solange das Fenster steht,
    /// ersetzt sie die Zeile ihres Jobs bzw. kommt dazu, und die Zeit beginnt neu (<see cref="Show"/>). Klick, Enter oder Leertaste auf einer
    /// Zeile meldet ihren Job (<see cref="Chosen"/>: Belegeingang öffnen) und schließt; Esc und „✕“ schließen. Per Tastatur bedienbar, sobald es
    /// aktiv ist (z. B. nach einem Klick hinein); dasselbe bietet immer auch „Belegeingang öffnen“ im Menü des Infobereichs bzw. die Palette.
    /// Dazu je vorgeschlagenem MCP-Plan eine Zeile (<see cref="ShowPlan"/>): sie öffnet das Planfenster (ebenso „Pläne von KI-Programmen
    /// prüfen“ im Menü des Infobereichs). UI-Thread.
    /// </summary>
    public partial class NotificationWindow : Window
    {
        /// <summary>So lange bleibt die Meldung stehen (Konzept 5.1: 15 s).</summary>
        public static readonly TimeSpan Duration = TimeSpan.FromSeconds(15);

        /// <summary>Abstand zum Rand des Arbeitsbereichs (geräteunabhängige Einheiten).</summary>
        const double Gap = 12;

        readonly DispatcherTimer _timer = new() { Interval = Duration };
        readonly List<Entry> _entries = new();
        readonly List<Button> _buttons = new();
        bool _chosenSet;

        /// <summary>
        /// Eine Zeile: Schlüssel (Job bzw. Plan-Nummer), Text, Tooltip und was ein Klick tut. <see cref="Plan"/>: Zeile eines Plans (öffnet das
        /// Planfenster) – sonst eines Jobs (meldet <see cref="Chosen"/>).
        /// </summary>
        sealed record Entry(string Key, string Line, bool Plan, Action? Open);

        public NotificationWindow()
        {
            InitializeComponent();
            Title = AppInfo.Name;
            TitleText.Text = AppInfo.Name;
            _timer.Tick += (_, _) =>
            {
                _timer.Stop();
                Close();
            };
            CloseButton.Click += (_, _) => Close();
            AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
            PointerEntered += (_, _) => _timer.Stop();
            PointerExited += (_, _) => Restart();
            Closed += (_, _) => _timer.Stop();
        }

        /// <summary>Eine Zeile wurde gewählt: der Name ihres Jobs (Belegeingang öffnen). Das Fenster schließt danach.</summary>
        public event Action<string>? Chosen;

        // für Tests
        internal IReadOnlyList<string> Lines => _entries.Select(n => n.Line).ToList();
        internal string Hint => HintText.Text ?? "";
        internal IReadOnlyList<Button> LineButtons => _buttons;

        /// <summary>
        /// Zeigt <paramref name="notices"/>: im Fenster <paramref name="current"/>, solange es steht, sonst in einem neuen unten rechts (aktiviert
        /// nicht). <paramref name="chosen"/> bekommt den Job einer gewählten Zeile. Liefert das Fenster, das die Meldungen zeigt.
        /// </summary>
        public static NotificationWindow Show(NotificationWindow? current, IReadOnlyList<JobNotice> notices, Action<string> chosen)
        {
            ArgumentNullException.ThrowIfNull(notices);
            ArgumentNullException.ThrowIfNull(chosen);
            return Present(current, chosen, notices.Select(n => new Entry(n.Job, n.Line, false, null)).ToList());
        }

        /// <summary>
        /// Zeigt die Meldung zu einem vorgeschlagenen Plan (Konzept 5.6.5) – wie <see cref="Show"/> im stehenden oder einem neuen Fenster, je
        /// Plan eine Zeile; Klick, Enter oder Leertaste darauf ruft <paramref name="open"/> (Planfenster) und schließt.
        /// </summary>
        public static NotificationWindow ShowPlan(NotificationWindow? current, string planId, string line, Action open)
        {
            ArgumentNullException.ThrowIfNull(planId);
            ArgumentNullException.ThrowIfNull(line);
            ArgumentNullException.ThrowIfNull(open);
            return Present(current, null, [new Entry(planId, line, true, open)]);
        }

        static NotificationWindow Present(NotificationWindow? current, Action<string>? chosen, IReadOnlyList<Entry> entries)
        {
            NotificationWindow w;
            if (current is { IsVisible: true }) w = current;
            else w = new NotificationWindow();
            if (chosen != null && !w._chosenSet)
            {
                w.Chosen += chosen;
                w._chosenSet = true;
            }
            w.Add(entries);
            if (!w.IsVisible)
            {
                w.PlaceInCorner();
                w.Show();
            }
            else w.PlaceInCorner();
            w.Restart();
            return w;
        }

        /// <summary>Je Job bzw. Plan eine Zeile: eine neue Meldung ersetzt die bisherige desselben, sonst kommt sie unten dazu.</summary>
        void Add(IReadOnlyList<Entry> entries)
        {
            foreach (Entry n in entries)
            {
                int at = _entries.FindIndex(x => x.Plan == n.Plan && string.Equals(x.Key, n.Key, StringComparison.OrdinalIgnoreCase));
                if (at >= 0) _entries[at] = n;
                else _entries.Add(n);
            }
            LinesPanel.Children.Clear();
            _buttons.Clear();
            foreach (Entry n in _entries)
            {
                Entry entry = n;
                var b = new Button
                {
                    Content = new TextBlock { Text = n.Line, TextWrapping = TextWrapping.Wrap },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                AutomationProperties.SetName(b, n.Line);
                ToolTip.SetTip(b, n.Plan ? L.T("Plan prüfen") : L.T("Belegeingang öffnen"));
                b.Click += (_, _) => Choose(entry);
                _buttons.Add(b);
                LinesPanel.Children.Add(b);
            }
            HintText.Text = _entries.All(e => !e.Plan) ? L.T("Klick oder Enter öffnet den Belegeingang · Esc schließt")
                : _entries.All(e => e.Plan) ? L.T("Klick oder Enter öffnet den Plan zum Prüfen · Esc schließt")
                : L.T("Klick oder Enter öffnet Belegeingang bzw. Plan · Esc schließt");
        }

        void Choose(Entry entry)
        {
            _timer.Stop();
            if (entry.Plan) entry.Open?.Invoke();
            else Chosen?.Invoke(entry.Key);
            Close();
        }

        /// <summary>Die Zeit beginnt neu – außer der Mauszeiger steht darauf oder die Tastatur ist darin.</summary>
        void Restart()
        {
            _timer.Stop();
            if (!IsPointerOver && !IsKeyboardFocusWithin) _timer.Start();
        }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
        {
            base.OnPropertyChanged(change);
            if (change.Property == IsKeyboardFocusWithinProperty)
            {
                if (IsKeyboardFocusWithin) _timer.Stop();
                else Restart();
            }
            else if (change.Property == ClientSizeProperty && IsVisible) PlaceInCorner();
        }

        void OnKeyDown(object? sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            Close();
        }

        /// <summary>Unten rechts im Arbeitsbereich des Hauptbildschirms (über der Taskleiste); ohne bekannten Bildschirm bleibt die Lage.</summary>
        void PlaceInCorner()
        {
            Screen? screen = Screens?.Primary ?? Screens?.All.FirstOrDefault();
            if (screen == null) return;
            double scaling = screen.Scaling > 0 ? screen.Scaling : 1;
            if (!IsVisible) Measure(new Size(Width, double.PositiveInfinity));
            double height = IsVisible && ClientSize.Height > 0 ? ClientSize.Height : DesiredSize.Height;
            PixelRect area = screen.WorkingArea;
            int w = (int)Math.Ceiling(Width * scaling), h = (int)Math.Ceiling(height * scaling), gap = (int)Math.Round(Gap * scaling);
            Position = new PixelPoint(Math.Max(area.X, area.Right - w - gap), Math.Max(area.Y, area.Bottom - h - gap));
        }
    }
}
