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
    /// UI-Thread.
    /// </summary>
    public partial class NotificationWindow : Window
    {
        /// <summary>So lange bleibt die Meldung stehen (Konzept 5.1: 15 s).</summary>
        public static readonly TimeSpan Duration = TimeSpan.FromSeconds(15);

        /// <summary>Abstand zum Rand des Arbeitsbereichs (geräteunabhängige Einheiten).</summary>
        const double Gap = 12;

        readonly DispatcherTimer _timer = new() { Interval = Duration };
        readonly List<JobNotice> _notices = new();
        readonly List<Button> _buttons = new();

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
        internal IReadOnlyList<string> Lines => _notices.Select(n => n.Line).ToList();
        internal IReadOnlyList<Button> LineButtons => _buttons;

        /// <summary>
        /// Zeigt <paramref name="notices"/>: im Fenster <paramref name="current"/>, solange es steht, sonst in einem neuen unten rechts (aktiviert
        /// nicht). <paramref name="chosen"/> bekommt den Job einer gewählten Zeile. Liefert das Fenster, das die Meldungen zeigt.
        /// </summary>
        public static NotificationWindow Show(NotificationWindow? current, IReadOnlyList<JobNotice> notices, Action<string> chosen)
        {
            ArgumentNullException.ThrowIfNull(notices);
            ArgumentNullException.ThrowIfNull(chosen);
            NotificationWindow w;
            if (current is { IsVisible: true }) w = current;
            else
            {
                w = new NotificationWindow();
                w.Chosen += chosen;
            }
            w.Add(notices);
            if (!w.IsVisible)
            {
                w.PlaceInCorner();
                w.Show();
            }
            else w.PlaceInCorner();
            w.Restart();
            return w;
        }

        /// <summary>Je Job eine Zeile: eine neue Meldung ersetzt die bisherige ihres Jobs, sonst kommt sie unten dazu.</summary>
        void Add(IReadOnlyList<JobNotice> notices)
        {
            foreach (JobNotice n in notices)
            {
                int at = _notices.FindIndex(x => string.Equals(x.Job, n.Job, StringComparison.OrdinalIgnoreCase));
                if (at >= 0) _notices[at] = n;
                else _notices.Add(n);
            }
            LinesPanel.Children.Clear();
            _buttons.Clear();
            foreach (JobNotice n in _notices)
            {
                string job = n.Job;
                var b = new Button
                {
                    Content = new TextBlock { Text = n.Line, TextWrapping = TextWrapping.Wrap },
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Left,
                };
                AutomationProperties.SetName(b, n.Line);
                ToolTip.SetTip(b, L.T("Belegeingang öffnen"));
                b.Click += (_, _) => Choose(job);
                _buttons.Add(b);
                LinesPanel.Children.Add(b);
            }
        }

        void Choose(string job)
        {
            _timer.Stop();
            Chosen?.Invoke(job);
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
