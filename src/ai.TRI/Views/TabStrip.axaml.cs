using System;
using System.Collections.Generic;
using System.Text;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace Aitri.Views
{
    /// <summary>
    /// Tab-Leiste eines Panels: je Tab der Ordnername (voller Pfad als Hinweis), der aktive hervorgehoben; Klick wechselt, mittlere
    /// Maustaste schließt, "+" legt einen neuen Tab an. Nicht fokussierbar – die Tastatur bleibt in der Liste (Strg+T, Strg+W,
    /// Strg+Tab sind Befehle). Baut sich nur neu auf, wenn sich Tabs, Pfade oder der aktive Tab geändert haben.
    /// </summary>
    public partial class TabStrip : UserControl
    {
        const string TabClass = "tab", ActiveClass = "active", PanelActiveClass = "panelActive";

        readonly List<Border> _items = new();
        string _signature = "";
        bool _panelActive;

        public TabStrip()
        {
            InitializeComponent();
            NewTabButton.Click += (_, _) => NewTabRequested?.Invoke();
        }

        /// <summary>Klick auf einen Tab (Index).</summary>
        public event Action<int>? TabClicked;

        /// <summary>Mittlere Maustaste auf einem Tab (Index).</summary>
        public event Action<int>? TabCloseRequested;

        public event Action? NewTabRequested;

        /// <summary>Die Tab-Felder (für Tests).</summary>
        internal IReadOnlyList<Border> Items => _items;

        internal string TitleOf(int i) => (_items[i].Child as TextBlock)?.Text ?? "";

        /// <summary>Zeigt die Tabs der Seite; <paramref name="panelActive"/>: der aktive Tab bekommt die Akzentfarbe.</summary>
        public void Show(PanelSide side, bool panelActive)
        {
            var sig = new StringBuilder();
            sig.Append(side.ActiveIndex).Append('|');
            foreach (PanelTab t in side.Tabs) sig.Append(t.Path).Append('\n');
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
                string path = side.Tabs[i].Path;
                var item = new Border
                {
                    Child = new TextBlock { Text = Title(path), VerticalAlignment = VerticalAlignment.Center },
                    Tag = i,
                };
                item.Classes.Add(TabClass);
                item.Classes.Set(ActiveClass, i == side.ActiveIndex);
                item.Classes.Set(PanelActiveClass, _panelActive);
                ToolTip.SetTip(item, path);
                item.PointerPressed += OnTabPressed;
                ItemsHost.Children.Insert(i, item);
                _items.Add(item);
            }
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
            if (p.IsLeftButtonPressed) TabClicked?.Invoke(index);
            else if (p.IsMiddleButtonPressed) TabCloseRequested?.Invoke(index);
            else return;
            e.Handled = true;
        }
    }
}
