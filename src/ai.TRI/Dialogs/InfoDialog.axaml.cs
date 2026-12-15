using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Infofenster „Über ai.TRI“ (Befehl app.info, Info-Knopf der Titelleiste; Vorbild: Infofenster des ArchiveManagers): Name, Version aus
    /// <see cref="AppInfo"/>, Untertitel; Abschnitte Zweck und Aufgabe, Funktionen (Stand 1 und 2), Bedienung (Befehlspalette und die wichtigsten
    /// Tasten der geltenden Belegung – Befehle ohne Taste fehlen dort), Urheber (wie in LICENSE, mit der Adresse des Repositorys),
    /// Nutzungsbedingungen (MIT-Lizenz) und Haftungsausschluss (Kurzfassung „ohne Gewähr“). Der Inhalt blättert mit ↑/↓, Bild↑/Bild↓,
    /// Pos1/Ende, während der Fokus auf „Schließen“ bleibt; Enter und Esc schließen.
    /// </summary>
    public partial class InfoDialog : Overlay
    {
        /// <summary>Urheber, wörtlich wie in LICENSE.</summary>
        public const string Copyright = @"Copyright (c) 2026 cyberknud";

        /// <summary>Öffentliches Repository.</summary>
        public const string RepositoryUrl = @"https://github.com/KBR-Wothan/ai.TRI-DM";

        /// <summary>Die Befehle, deren Tasten „Bedienung“ nennt, in dieser Reihenfolge.</summary>
        static readonly string[] KeyCommands =
        {
            "app.palette", "cmdline.focus", "nav.quickJump", "panel.switch", "sel.toggleSize", "view.file", "edit.file", "file.copy",
            "file.move", "file.mkdir", "file.rename", "file.delete", "undo.last", "app.settings", "app.quit",
        };

        readonly List<string> _sections = new();

        /// <summary>
        /// Was „Nach Updates suchen“ tut (öffnet die Seite der Veröffentlichungen im Browser, <see cref="IUiHost.OpenReleasePageAsync"/>); das
        /// Fenster bleibt offen. Gesetzt vom Aufrufer; ohne tut der Knopf nichts.
        /// </summary>
        internal Func<Task>? CheckUpdates { get; set; }

        /// <summary>
        /// Was „Programmprotokoll“ tut (Ordner des Protokolls als Tab, <see cref="CoreCommands.OpenLogFolderAsync"/>); das Fenster schließt vorher.
        /// Ohne (kein Protokoll) ist der Knopf nicht zu sehen.
        /// </summary>
        internal Func<Task>? OpenLog
        {
            get => _openLog;
            set
            {
                _openLog = value;
                LogButton.IsVisible = value != null;
            }
        }

        Func<Task>? _openLog;

        public InfoDialog()
        {
            InitializeComponent();
            CloseButtonCtl.Click += (_, _) => Close(true);
            LogButton.Click += async (_, _) =>
            {
                if (_openLog is not { } open) return;
                Close(true);
                await open();
            };
            UpdatesButton.Click += async (_, _) =>
            {
                if (CheckUpdates is { } open) await open();
            };
            AddHandler(KeyDownEvent, OnScrollKey, RoutingStrategies.Tunnel);
        }

        public InfoDialog(KeyMap keys, CommandRegistry commands) : this()
        {
            string title = L.T("Über ai.TRI");
            AutomationProperties.SetName(this, title);
            NameBlock.Text = AppInfo.Name;
            VersionBlock.Text = L.F("Version {0}", AppInfo.Version);

            Section(L.T("Zweck und Aufgabe"),
                L.T("Ein Dateimanager mit zwei Panels im Stil der Commander-Programme: Dateien und Ordner finden, ansehen, kopieren, " +
                    "verschieben, umbenennen und löschen. Vollständig mit der Tastatur bedienbar, ohne Installation aus einem Ordner lauffähig. " +
                    "Die KI-Funktionen arbeiten nur, wenn man sie einrichtet, und fragen vor dem ersten Senden nach."));
            Section(L.T("Funktionen"),
                Bullet(L.T("Zwei Panels mit Tabs, Filter durch Lostippen, Schnellsprung zu besuchten Ordnern und Favoriten")),
                Bullet(L.T("Befehlspalette und Befehlszeile")),
                Bullet(L.T("Kopieren, Verschieben und Löschen als Aufträge mit Warteschlange; Ziehen und Ablegen")),
                Bullet(L.T("Einstellungen und frei belegbare Tasten; helles und dunkles Thema; Deutsch und Englisch")),
                Bullet(L.T("Rückgängig mit Verlauf, auch nach einem Neustart")),
                Bullet(L.T("Mehrfach-Umbenennen mit Vorschau und Vorlagen")),
                Bullet(L.T("Betrachter für Text, Hex und Bilder, Schnellansicht, eigene Betrachter und Editoren je Dateityp")),
                Bullet(L.T("KI (freiwillig): Befehlspalette in Alltagssprache, Muster aus Sprache, Umbenennen nach Beispiel, Namen aus dem Inhalt")));
            Section(L.T("Bedienung"), Operation(keys, commands));
            Section(L.T("Urheber"), Copyright, L.F("Quelltext: {0}", RepositoryUrl));
            Section(L.T("Nutzungsbedingungen"),
                L.T("Freie Software unter der MIT-Lizenz: Nutzen, Kopieren, Ändern und Weitergeben sind erlaubt, solange der " +
                    "Urheberrechtsvermerk und der Lizenztext erhalten bleiben. Den vollständigen Text enthält die Datei LICENSE im Programmordner."));
            Section(L.T("Haftungsausschluss"),
                L.T("Die Software wird ohne jede Gewähr bereitgestellt, weder ausdrücklich noch stillschweigend. Die Urheber haften nicht " +
                    "für Schäden oder sonstige Ansprüche aus der Nutzung der Software. Verbindlich ist der englische Wortlaut in LICENSE."));
        }

        /// <summary>„Bedienung“: Befehlspalette, Belegung, dann je Befehl mit Taste eine Zeile „Name: Tasten“.</summary>
        static string[] Operation(KeyMap keys, CommandRegistry commands)
        {
            var lines = new List<string>
            {
                L.T("Jede Funktion ist ein Befehl. Die Befehlspalette findet jeden Befehl über seinen Namen und zeigt seine Taste; unter " +
                    "„Tastenbelegung“ lassen sich alle Tasten frei belegen. Die wichtigsten Tasten:"),
            };
            foreach (string id in KeyCommands)
            {
                if (commands.All.FirstOrDefault(d => d.Id == id) is not { } def) continue;
                string shown = KeyDisplay.Of(keys, id);
                if (shown.Length > 0) lines.Add(Bullet(L.T(def.Name) + @": " + shown));
            }
            return lines.ToArray();
        }

        static string Bullet(string text) => @"• " + text;

        void Section(string heading, params string[] lines)
        {
            _sections.Add(heading);
            ContentPanel.Children.Add(new TextBlock
            {
                Text = heading,
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, _sections.Count == 1 ? 0 : 10, 0, 0),
            });
            foreach (string line in lines)
                ContentPanel.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap });
        }

        /// <summary>Pfeile, Bild↑/↓, Pos1/Ende blättern den Inhalt (der Knopf braucht diese Tasten nicht).</summary>
        void OnScrollKey(object? sender, KeyEventArgs e)
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
            switch (e.Key)
            {
                case Key.Down: ContentScroll.LineDown(); break;
                case Key.Up: ContentScroll.LineUp(); break;
                case Key.PageDown: ContentScroll.PageDown(); break;
                case Key.PageUp: ContentScroll.PageUp(); break;
                case Key.Home: ContentScroll.ScrollToHome(); break;
                case Key.End: ContentScroll.ScrollToEnd(); break;
                default: return;
            }
            e.Handled = true;
        }

        // für Tests
        internal IReadOnlyList<string> Sections => _sections;
        internal string AllText => string.Join("\n", new[] { NameBlock.Text, VersionBlock.Text, SubtitleBlock.Text }
            .Concat(ContentPanel.Children.OfType<TextBlock>().Select(t => t.Text)));
        internal ScrollViewer Scroller => ContentScroll;
        internal Button UpdatesButtonCtl => UpdatesButton;

        public override void FocusInitial() => CloseButtonCtl.Focus(NavigationMethod.Tab);
    }
}
