using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;

namespace Aitri.Views
{
    /// <summary>
    /// Tab-Leiste eines Panels: je Tab der Ordnername (voller Pfad als Hinweis) bzw. bei einer Liste ihr Titel („Suche: …“, Hinweis: der
    /// Ausgangsordner), der aktive hervorgehoben; Klick wechselt, mittlere Maustaste schließt, Rechtsklick meldet <see cref="TabMenuRequested"/>
    /// (Schließen, Duplizieren, andere schließen), "+" legt einen neuen Tab an. Nicht fokussierbar – die Tastatur bleibt in der Liste
    /// (Strg+T, Strg+W, Strg+Tab sind Befehle). Baut sich nur neu auf, wenn sich Tabs, Pfade, Titel oder der aktive Tab geändert haben.
    /// </summary>
    public partial class TabStrip : UserControl
    {
        const string TabClass = "tab", ActiveClass = "active", PanelActiveClass = "panelActive", FavoriteClass = @"favorite";
        const string Heart = "\u2665";

        readonly List<Border> _items = new();
        string _signature = "";
        bool _panelActive;
        int _menuTab = -1;          // Rechtsklick auf diesen Tab gedrückt: das Menü öffnet beim Loslassen
        MouseButton _menuButton;
        long _closedAt;   // Zeitpunkt (Stopwatch) des letzten Schließens per ×; 0 = noch keins

        public TabStrip()
        {
            InitializeComponent();
            NewTabButton.Click += (_, _) =>
            {
                // ein Doppelklick auf das × des letzten Tabs: der zweite Klick träfe das nachgerückte "+" und legte einen Tab an – gesperrt
                // wie die Rückfragen nach dem Erscheinen (gemeinsame Sperre Overlay.PromptInputGuard, Doppelklickzeit des Systems)
                if (_closedAt != 0 && Stopwatch.GetElapsedTime(_closedAt) < Dialogs.Overlay.PromptInputGuard) return;
                NewTabRequested?.Invoke();
            };
        }

        /// <summary>Klick auf einen Tab (Index).</summary>
        public event Action<int>? TabClicked;

        /// <summary>Mittlere Maustaste auf einem Tab (Index).</summary>
        public event Action<int>? TabCloseRequested;

        public event Action? NewTabRequested;

        /// <summary>Doppelklick auf einen Tab (Index): Favoritenreiter an/aus.</summary>
        public event Action<int>? TabFavoriteRequested;

        /// <summary>Rechtsklick (bzw. Strg+Klick in der Mac-Vorlage) auf einen Tab losgelassen (Index): das Panel zeigt sein Menü.</summary>
        public event Action<int>? TabMenuRequested;

        /// <summary>Strg+Klick wirkt wie ein Rechtsklick (Mac-Vorlage).</summary>
        public bool CtrlClickIsRightClick { get; set; }

        /// <summary>Die Tab-Felder (für Tests).</summary>
        internal IReadOnlyList<Border> Items => _items;

        internal string TitleOf(int i)
            => (_items[i].Child as StackPanel)?.Children.OfType<TextBlock>().FirstOrDefault(t => !t.Classes.Contains(FavoriteClass))?.Text ?? "";

        /// <summary>Zeigt der Tab das Herz des Favoritenreiters (für Tests)?</summary>
        internal bool HasHeart(int i) => (_items[i].Child as StackPanel)?.Children.OfType<TextBlock>().Any(t => t.Classes.Contains(FavoriteClass)) == true;

        /// <summary>Quelle der geltenden Tasten (für den Hinweis des ×); ohne Quelle zeigt er nur den Namen.</summary>
        public Func<string, string?>? KeyOf { get; set; }

        /// <summary>Zeigt die Tabs der Seite; <paramref name="panelActive"/>: der aktive Tab bekommt die Akzentfarbe.</summary>
        public void Show(PanelSide side, bool panelActive)
        {
            var sig = new StringBuilder();
            sig.Append(side.ActiveIndex).Append('|');
            // ein Listen-Tab zeigt seinen Titel („Suche: …“), der sich ändern kann, ohne dass sich der Pfad ändert
            foreach (PanelTab t in side.Tabs) sig.Append(t.Path).Append('|').Append(t.List?.Title).Append('|').Append(t.IsFavorite).Append('\n');
            string s = sig.ToString();
            if (s != _signature)
            {
                _signature = s;
                Rebuild(side);
            }
            if (panelActive == _panelActive) return;
            _panelActive = panelActive;
            foreach (Border b in _items) b.Classes.Set(PanelActiveClass, panelActive);
        }

        void Rebuild(PanelSide side)
        {
            foreach (Border b in _items) ItemsHost.Children.Remove(b);
            _items.Clear();
            for (int i = 0; i < side.Tabs.Count; i++)
            {
                PanelTab tab = side.Tabs[i];
                string path = tab.Path;
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                if (tab.IsFavorite)
                {
                    // kleines Herz oben links: Favoritenreiter (öffnet bei jedem Start)
                    var heart = new TextBlock { Text = Heart, VerticalAlignment = VerticalAlignment.Top };
                    heart.Classes.Add(FavoriteClass);
                    content.Children.Add(heart);
                }
                content.Children.Add(new TextBlock { Text = tab.List?.Title ?? Title(path), VerticalAlignment = VerticalAlignment.Center });
                var item = new Border { Child = content, Tag = i };
                // × nur, wenn es etwas zu schließen gibt: der letzte Tab bleibt immer
                if (side.Tabs.Count > 1) content.Children.Add(NewCloseButton(item));
                item.Classes.Add(TabClass);
                item.Classes.Set(ActiveClass, i == side.ActiveIndex);
                item.Classes.Set(PanelActiveClass, _panelActive);
                // Hinweis: der Ordner bzw. der Ausgangsordner der Liste (ohne einen – mehrere Orte – ihr Titel)
                string tip = tab.List is { } list ? list.BaseDir ?? list.Title : path;
                if (tab.IsFavorite) tip += Environment.NewLine + L.T("Favoritenreiter: öffnet bei jedem Start. Doppelklick hebt das auf.");
                ToolTip.SetTip(item, tip);
                item.PointerPressed += OnTabPressed;
                item.PointerReleased += OnTabReleased;
                ItemsHost.Children.Insert(i, item);
                _items.Add(item);
                // Laufwerkswurzel: der Hinweis nennt zusätzlich die Bezeichnung des Laufwerks („C:\  Windows“), im Hintergrund geholt
                if (tab.List == null && Fs is { } fs && DriveLabels.IsRoot(path)) _ = AddDriveLabelAsync(item, fs, path, tip);
            }
        }

        /// <summary>Dateisystem für die Laufwerksbezeichnung im Hinweis eines Wurzel-Tabs; ohne bleibt der Hinweis der Pfad.</summary>
        public IFileSystem? Fs { get; set; }

        async Task AddDriveLabelAsync(Border item, IFileSystem fs, string root, string tip)
        {
            string? label = await DriveLabels.LabelAsync(fs, root);
            // inzwischen neu aufgebaut: der Tab gehört nicht mehr zur Leiste
            if (label == null || !_items.Contains(item)) return;
            ToolTip.SetTip(item, DriveLabels.Tip(root, label) + tip.Substring(root.Length));
        }

        /// <summary>Das × am rechten Rand eines Tabs: schließt genau diesen Tab (derselbe Weg wie die mittlere Maustaste), wählt ihn nicht vorher aus.</summary>
        Button NewCloseButton(Border item)
        {
            var close = new Button
            {
                Content = "×",
                Width = 14,
                Height = 14,
                Focusable = false,
                IsTabStop = false,
                VerticalAlignment = VerticalAlignment.Center,
            };
            close.Classes.Add(@"close");
            RefreshCloseTip(close);
            Avalonia.Automation.AutomationProperties.SetName(close, CloseName);
            // zweiter Klick eines Doppelklicks: der Tab darunter ist nachgerückt, er wird nicht gleich mitgeschlossen
            bool secondClick = false;
            close.AddHandler(PointerPressedEvent, (_, e) => secondClick = e.ClickCount >= 2, RoutingStrategies.Tunnel, handledEventsToo: true);
            close.Click += (_, _) =>
            {
                if (secondClick || item.Tag is not int index) return;
                _closedAt = Stopwatch.GetTimestamp();
                TabCloseRequested?.Invoke(index);
            };
            // die Taste kann umbelegt worden sein: der Hinweis folgt ihr, sobald die Maus über den Tab fährt
            item.PointerEntered += (_, _) => RefreshCloseTip(close);
            return close;
        }

        /// <summary>Sprache umgeschaltet: Name und Hinweis der ×-Knöpfe neu (die Leiste baut sich sonst nur bei geänderten Tabs neu auf).</summary>
        public void Retranslate()
        {
            foreach (Border b in _items)
                foreach (Button close in (b.Child as StackPanel)?.Children.OfType<Button>() ?? Enumerable.Empty<Button>())
                {
                    RefreshCloseTip(close);
                    Avalonia.Automation.AutomationProperties.SetName(close, CloseName);
                }
        }

        static string CloseName => L.T("Tab schließen");

        void RefreshCloseTip(Button close)
        {
            string? key = KeyOf?.Invoke("tab.close");
            ToolTip.SetTip(close, string.IsNullOrEmpty(key) ? CloseName : CloseName + @" (" + key + @")");
        }

        static string Title(string path)
        {
            if (string.IsNullOrEmpty(path)) return "?";
            string name = FsPath.Name(path);
            return name.Length > 0 ? name : path;
        }

        void OnTabPressed(object? sender, PointerPressedEventArgs e)
        {
            if (sender is not Border { Tag: int index }) return;
            PointerPointProperties p = e.GetCurrentPoint(this).Properties;
            _menuTab = -1;
            if (Controls.CommandMenu.IsMenuPress(p, e.KeyModifiers, CtrlClickIsRightClick))
            {
                // das Menü erscheint beim Loslassen
                _menuTab = index;
                _menuButton = p.IsRightButtonPressed ? MouseButton.Right : MouseButton.Left;
            }
            else if (p.IsLeftButtonPressed)
            {
                TabClicked?.Invoke(index);
                if (e.ClickCount == 2) TabFavoriteRequested?.Invoke(index);
            }
            else if (p.IsMiddleButtonPressed) TabCloseRequested?.Invoke(index);
            else return;
            e.Handled = true;
        }

        void OnTabReleased(object? sender, PointerReleasedEventArgs e)
        {
            int index = _menuTab;
            _menuTab = -1;
            if (index < 0 || e.InitialPressMouseButton != _menuButton) return;
            e.Handled = true;
            TabMenuRequested?.Invoke(index);
        }
    }
}
