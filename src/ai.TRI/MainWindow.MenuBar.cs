using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Aitri
{
    /// <summary>
    /// Hauptfenster: klassische Menüleiste unter der Titelleiste. Die Menütitel sind die Funktionsbereiche – Dateien, Belege, Wissen,
    /// Ziele &amp; Aufgaben, Daten verteilen, Resilienz (Prüfen, Daten sichern) –, dahinter „Ansicht“ und „Hilfe“. Die Einträge sind vorhandene
    /// Befehle der Befehlspalette und laufen wie Titelleiste und F-Tasten-Leiste über den <see cref="KeyRouter"/> (nicht verfügbar: Grund in
    /// der Meldungszeile). Was es noch nicht gibt, steht ausgegraut mit „kommt noch“ im Menü – es wird nichts dafür ausgeführt. Rechts neben
    /// jedem Eintrag steht seine Taste aus der geltenden Belegung (<see cref="MenuItem.InputGesture"/>, angezeigt wie überall in der Sprache
    /// des Programms). Nach Sprachwechsel oder geänderter Belegung wird die Leiste neu aufgebaut.
    /// <para>
    /// Tastatur: jeder Menütitel hat eine Zugriffstaste (Alt+unterstrichener Buchstabe; keine davon belegt eine Vorlage mit Alt+Buchstabe –
    /// und wer eine solche Taste selbst belegt, behält seinen Befehl: der Router sieht die Taste vor der Menüleiste). Alt allein und F10
    /// (solange F10 keinem Befehl gehört) holen die Leiste in den Fokus, Esc gibt ihn der Dateiliste zurück. Strg+1 … Strg+6 (Mac
    /// Cmd+1 … Cmd+6, <see cref="KeyMap.AreaOf"/>) öffnen die Menüs der sechs Bereiche; der Tooltip des Menütitels nennt die Taste.
    /// </para>
    /// <para>
    /// Für den Mac steht dasselbe Modell auch als <see cref="NativeMenu"/> am Fenster (dort später in der Menüleiste des Systems); unter
    /// Windows zeigt das Fenster die eigene Leiste.
    /// </para>
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>Ein Menüeintrag: ein Befehl (Id), etwas Geplantes (nur Text, ausgegraut) oder – beides null – eine Trennlinie.</summary>
        public sealed record FeatureItem(string? CommandId, string? Planned = null)
        {
            public static readonly FeatureItem Separator = new((string?)null);

            public bool IsSeparator => CommandId == null && Planned == null;
        }

        /// <summary>
        /// Ein Menü der Menüleiste: Name (für Bildschirmleser und Tooltip), Titel mit Zugriffstaste („_“ vor dem Buchstaben) und Einträge.
        /// </summary>
        public sealed record FeatureArea(string Name, string Title, IReadOnlyList<FeatureItem> Items);

        /// <summary>Die Funktionsbereiche in ihrer Reihenfolge (deutsche Texte, übersetzt beim Aufbau); Strg+1 … Strg+6 öffnen sie.</summary>
        public static readonly IReadOnlyList<FeatureArea> FeatureAreas = new[]
        {
            new FeatureArea("Dateien", "Da_teien", new[]
            {
                new FeatureItem("compare.folders"), new FeatureItem("undo.history"), new FeatureItem("app.palette"),
            }),
            new FeatureArea("Belege", "_Belege", new[]
            {
                new FeatureItem("inbox.open"), new FeatureItem("inbox.runNow"), new FeatureItem("inbox.newJob"), new FeatureItem("inbox.editJob"),
                new FeatureItem("ki.organize"),
            }),
            new FeatureArea("Wissen", "_Wissen", new[]
            {
                new FeatureItem("overview.open"), new FeatureItem("bestand.open"), new FeatureItem("payments.open"),
            }),
            new FeatureArea("Ziele & Aufgaben", "_Ziele & Aufgaben", new[] { new FeatureItem("tasks.open") }),
            new FeatureArea("Daten verteilen", "Daten vertei_len", new[] { new FeatureItem("mirror.open"), new FeatureItem("mirror.new") }),
            new FeatureArea("Resilienz", "_Resilienz", new[]
            {
                new FeatureItem("check.audit"), new FeatureItem("check.auditFolder"),
                FeatureItem.Separator, new FeatureItem("backup.open"), new FeatureItem("backup.new"), new FeatureItem("backup.restore"),
            }),
        };

        /// <summary>„Ansicht“: vorhandene Befehle der Ansicht (neu laden, versteckte Dateien, flache Ansicht, Spalten, Sortierung, Seiten).</summary>
        public static readonly FeatureArea ViewMenu = new("Ansicht", "_Ansicht", new[]
        {
            new FeatureItem("nav.refresh"), FeatureItem.Separator,
            new FeatureItem("view.hidden"), new FeatureItem(@"view.flat"), new FeatureItem("view.quick"), new FeatureItem("view.columns"),
            FeatureItem.Separator,
            new FeatureItem("view.sortName"), new FeatureItem("view.sortExt"), new FeatureItem("view.sortDate"), new FeatureItem("view.sortSize"),
            FeatureItem.Separator,
            new FeatureItem("panel.swap"), new FeatureItem("panel.sameFolder"),
        });

        /// <summary>„Hilfe“: Befehlspalette, Tastenbelegung, Fehler erklären (KI), Updates, Info.</summary>
        public static readonly FeatureArea HelpMenu = new("Hilfe", "_Hilfe", new[]
        {
            new FeatureItem("app.palette"), new FeatureItem("app.keymap"), FeatureItem.Separator,
            new FeatureItem("ki.explainError"), FeatureItem.Separator,
            new FeatureItem("app.checkUpdates"), new FeatureItem("app.info"),
        });

        /// <summary>Alle Menüs der Menüleiste in ihrer Reihenfolge: die Bereiche, dann Ansicht und Hilfe.</summary>
        public static readonly IReadOnlyList<FeatureArea> MenuBarMenus = FeatureAreas.Concat(new[] { ViewMenu, HelpMenu }).ToArray();

        /// <summary>Der angezeigte Tastentext eines Eintrags (wie überall in der Sprache des Programms, z. B. „Strg+P“); null ohne Taste.</summary>
        internal static readonly AttachedProperty<string?> GestureTextProperty =
            AvaloniaProperty.RegisterAttached<MainWindow, MenuItem, string?>(@"GestureText");

        internal static string? GetGestureText(MenuItem item) => item.GetValue(GestureTextProperty);

        KeyRouter? _menuRouter;
        bool _altDown;        // Alt ist gedrückt
        bool _altCombined;    // seit Alt gedrückt wurde, kam eine andere Taste dazu (Alt+←, Alt+1, Alt+F4 …)
        bool _altReleasing;   // Alt wird gerade losgelassen (bis die Zugriffstasten von Avalonia damit durch sind)

        /// <summary>
        /// Alt verfolgen, bevor irgendein anderer Empfänger die Taste sieht (Klassenhandler laufen vor den Handlern der Instanz, auch vor
        /// Avalonias Zugriffstasten): nur Alt allein – gedrückt und losgelassen ohne andere Taste – öffnet die Menüleiste.
        /// </summary>
        static MainWindow()
        {
            KeyDownEvent.AddClassHandler<MainWindow>((w, e) => w.TrackAltDown(e), RoutingStrategies.Tunnel, handledEventsToo: true);
            KeyUpEvent.AddClassHandler<MainWindow>((w, e) => w.TrackAltUp(e), RoutingStrategies.Tunnel, handledEventsToo: true);
        }

        const KeyModifiers OtherModifiers = KeyModifiers.Control | KeyModifiers.Shift | KeyModifiers.Meta;

        void TrackAltDown(KeyEventArgs e)
        {
            if (e.Key is Key.LeftAlt or Key.RightAlt)
            {
                // schon Strg, Umschalt oder Win gedrückt: AltGr (Windows meldet es als Strg+Alt), Umschalt+Alt (Tastaturwechsel) – kein Menü
                if (!_altDown) _altCombined = (e.KeyModifiers & OtherModifiers) != 0;
                _altDown = true;
            }
            else if (_altDown || e.KeyModifiers.HasFlag(KeyModifiers.Alt)) _altCombined = true;
        }

        void TrackAltUp(KeyEventArgs e)
        {
            if (e.Key is not (Key.LeftAlt or Key.RightAlt))
            {
                if (_altDown) _altCombined = true;   // Tasten, die nur ein Loslassen melden (Alt+Druck)
                return;
            }
            _altDown = false;
            _altReleasing = true;
            Dispatcher.UIThread.Post(() => _altReleasing = false, DispatcherPriority.Input);
        }

        /// <summary>Darf die Leiste jetzt aufgehen? Nicht beim Loslassen von Alt, wenn Alt mit einer anderen Taste gedrückt war.</summary>
        bool MenuBarMayOpen()
        {
            if (_altReleasing && _altCombined) return false;
            RememberFocusBeforeMenu();
            return true;
        }

        IInputElement? _focusBeforeMenu;   // wo der Fokus vor dem Öffnen der Leiste war (Liste, Befehlszeile, Suchfeld …)

        void RememberFocusBeforeMenu()
        {
            if (MenuBar.IsOpen) return;
            IInputElement? f = FocusManager?.GetFocusedElement();
            _focusBeforeMenu = f is Visual v && v.FindAncestorOfType<Menu>(includeSelf: true) != MenuBar ? f : null;
        }

        /// <summary>Den Fokus von der geschlossenen Leiste dorthin zurück, wo er vorher war; geht das nicht mehr, an die Dateiliste.</summary>
        void RestoreFocusAfterMenu()
        {
            IInputElement? before = _focusBeforeMenu;
            _focusBeforeMenu = null;
            if (Overlays.Current == null && before is InputElement { IsEffectivelyVisible: true, IsEffectivelyEnabled: true, Focusable: true } el
                && TopLevel.GetTopLevel(el) == this && el.Focus())
                return;
            FocusMain();
        }

        bool Mac => Keys.Template == KeyMapTemplates.Mac;

        /// <summary>Die Taste des n-ten Bereichs (ab 1): Strg+n, Mac Cmd+n.</summary>
        KeyChord AreaChord(int n) => new(Mac ? Mods.Meta : Mods.Ctrl, "D" + n);

        /// <summary>Die Menütitel der Leiste (für Tests).</summary>
        internal IReadOnlyList<MenuItem> MenuBarItems => MenuBar.Items.OfType<MenuItem>().ToList();

        /// <summary>Öffnet das Menü des Bereichs (0 = erster); false, wenn es ihn nicht gibt.</summary>
        internal bool OpenArea(int index)
        {
            if (index < 0 || index >= MenuBar.ItemCount || MenuBar.Items[index] is not MenuItem item) return false;
            RememberFocusBeforeMenu();
            foreach (MenuItem other in MenuBarItems)
                if (!ReferenceEquals(other, item) && other.IsSubMenuOpen) other.Close();
            if (!MenuBar.IsOpen) MenuBar.Open();
            item.Focus(NavigationMethod.Directional);
            item.Open();
            return true;
        }

        /// <summary>
        /// Vor allen anderen Tasten: Strg+Ziffer (Mac Cmd+Ziffer) öffnet das Menü des Bereichs – nicht, solange ein Dialog offen ist. F10 allein
        /// holt die Menüleiste in den Fokus, wenn die Belegung F10 keinem Befehl gibt (dann gehört F10 dem Befehl).
        /// </summary>
        bool HandleAreaKeys(KeyEventArgs e)
        {
            if (Overlays.Current != null || AvaloniaKeys.ToChord(e) is not { } chord) return false;
            if (chord == new KeyChord(Mods.None, @"F10"))
            {
                if (Keys.Lookup(chord) != null) return false;
                if (MenuBar.IsOpen) MenuBar.Close();   // wie unter Windows: F10 schaltet die Leiste wieder ab
                else MenuBar.Open();
                return true;
            }
            if (chord.Mods != (Mac ? Mods.Meta : Mods.Ctrl)) return false;   // nur Strg+Ziffer bzw. Cmd+Ziffer allein
            int area = Keys.AreaOf(chord);
            if (area < 0) return false;
            return OpenArea(area);
        }

        /// <summary>
        /// Das Fenster hat die Aktivierung verloren (Alt+Tab oder Wegklicken): ein Alt, das danach losgelassen wird, gehört zu dieser Kombination –
        /// kein Menü beim späteren Loslassen.
        /// </summary>
        void AltReleasedElsewhere()
        {
            _altDown = false;
            _altCombined = true;
        }

        /// <summary>
        /// Nur für Tests: was beim Verlust der Aktivierung geschieht. Headless kann ein Fenster über öffentliche Schnittstellen nicht deaktivieren
        /// (die Meldung der Plattform ist in Avalonia 12 nicht öffentlich).
        /// </summary>
        internal void DeactivatedForTest() => AltReleasedElsewhere();

        void InitMenuBar(KeyRouter router)
        {
            _menuRouter = router;
            MenuBar.CanOpen = MenuBarMayOpen;
            Deactivated += (_, _) => AltReleasedElsewhere();
            // Alt+Mausklick ist eine Kombination (kein Menü beim Loslassen von Alt)
            AddHandler(PointerPressedEvent, (_, _) =>
            {
                if (_altDown) _altCombined = true;
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            // geschlossen (Esc, Klick daneben, Befehl gewählt): hat die Leiste den Fokus noch, geht er dorthin zurück, wo er vorher war
            // (Liste, Befehlszeile, Suchfeld) – ein Dialog, den der Befehl geöffnet hat, behält ihn
            MenuBar.Closed += (_, _) => Dispatcher.UIThread.Post(() =>
            {
                if (MenuBar.IsOpen) return;
                if (FocusManager?.GetFocusedElement() is not Visual v || ReferenceEquals(v, this) || v.FindAncestorOfType<Menu>(includeSelf: true) == MenuBar)
                    RestoreFocusAfterMenu();
                else _focusBeforeMenu = null;
            }, DispatcherPriority.Input);
            // solange eine Überlagerung (Dialog, Palette) offen ist, ist die Leiste gesperrt: ihre Zugriffstasten (Alt+A …) gehören dann dem
            // Dialog, der im selben Fenster liegt
            Overlays.Opened += () =>
            {
                if (MenuBar.IsOpen) MenuBar.Close();
                MenuBar.IsEnabled = false;
            };
            Overlays.Closed += () => MenuBar.IsEnabled = true;
            // aufgebaut wird die Leiste von RefreshTitleBar (gleich danach in InitTitleBar), nicht hier ein zweites Mal
        }

        /// <summary>Blasse Einträge: der Befehl geht gerade nicht (wie in der F-Tasten-Leiste); erreichbar bleiben sie, Eingabe nennt den Grund.</summary>
        internal const double UnavailableOpacity = Views.FKeyBar.FadedOpacity;

        /// <summary>Haken bzw. Punkt der Einträge in „Ansicht“ (wie im Rechtsklickmenü der freien Fläche); null: kein Umschalter.</summary>
        static MenuItemToggleType ToggleOf(string id) => id switch
        {
            "view.hidden" or @"view.flat" or "view.quick" => MenuItemToggleType.CheckBox,
            "view.sortName" or "view.sortExt" or "view.sortDate" or "view.sortSize" => MenuItemToggleType.Radio,
            _ => MenuItemToggleType.None,
        };

        bool IsCheckedNow(string id)
        {
            PanelTab tab = _rt!.Ws.Active.Active;
            DirectoryView v = tab.View;
            return id switch
            {
                "view.hidden" => v.ShowHidden,
                @"view.flat" => tab.List is { Kind: ListKind.Flat },
                "view.quick" => _rt.Ws.QuickView,
                "view.sortName" => v.Sort == SortKey.Name,
                "view.sortExt" => v.Sort == SortKey.Ext,
                "view.sortDate" => v.Sort == SortKey.Modified,
                "view.sortSize" => v.Sort == SortKey.Size,
                _ => false,
            };
        }

        /// <summary>
        /// Beim Aufklappen eines Menüs: Verfügbarkeit (<see cref="CommandRegistry.WhyNot"/> mit dem Kontext, mit dem der Befehl auch liefe) und
        /// Haken der Einträge. Nur dann – der Start kostet nichts, und es gilt, was beim Öffnen wahr ist. Im Speicher, ohne Dateizugriff.
        /// </summary>
        void UpdateMenuState(IEnumerable<(string Id, MenuItem? Item, NativeMenuItem? Native)> entries)
        {
            if (_rt == null) return;
            CommandContext c = NewContext();
            foreach ((string id, MenuItem? mi, NativeMenuItem? ni) in entries)
            {
                string? why = _rt.Commands.WhyNot(id, c);
                bool toggle = ToggleOf(id) != MenuItemToggleType.None;
                bool isChecked = toggle && IsCheckedNow(id);
                if (mi != null)
                {
                    mi.Opacity = why == null ? 1 : UnavailableOpacity;
                    ToolTip.SetTip(mi, why);
                    if (toggle) mi.IsChecked = isChecked;
                }
                if (ni != null)
                {
                    ni.ToolTip = why;
                    if (toggle) ni.IsChecked = isChecked;
                }
            }
        }

        /// <summary>Leiste (neu) aufbauen: Menüs, Texte in der aktuellen Sprache, Tasten nach der geltenden Belegung; dazu das NativeMenu.</summary>
        void RefreshMenuBar()
        {
            if (_rt == null || _menuRouter == null) return;
            KeyRouter router = _menuRouter;
            if (MenuBar.IsOpen) MenuBar.Close();
            MenuBar.Items.Clear();
            var native = new NativeMenu();
            int n = 0;
            foreach (FeatureArea area in MenuBarMenus)
            {
                n++;
                string name = L.T(area.Name);
                var top = new MenuItem { Header = L.T(area.Title), Tag = area.Name };
                AutomationProperties.SetName(top, name);
                if (n <= KeyMap.AreaKeys && n <= FeatureAreas.Count) ToolTip.SetTip(top, name + @" (" + AreaChord(n).Display(KeyDisplay.Mac) + @")");
                var nativeSub = new NativeMenu();
                var entries = new List<(string, MenuItem?, NativeMenuItem?)>();
                foreach (FeatureItem item in area.Items)
                {
                    if (item.IsSeparator)
                    {
                        if (top.Items.Count > 0 && top.Items[^1] is not Separator)
                        {
                            top.Items.Add(new Separator());
                            nativeSub.Items.Add(new NativeMenuItemSeparator());
                        }
                        continue;
                    }
                    if (item.CommandId is { } id)
                    {
                        if (_rt.Commands.All.FirstOrDefault(d => d.Id == id) is not { } def) continue;   // Befehl hier nicht registriert
                        string text = L.T(def.Name);
                        KeyGesture? gesture = Keys.Effective(id) is { Count: > 0 } k ? ToGesture(k[0]) : null;
                        var mi = new MenuItem { Header = text, Tag = id, InputGesture = gesture };
                        mi.SetValue(GestureTextProperty, KeyDisplay.First(Keys, id));
                        mi.TemplateApplied += OnMenuItemTemplateApplied;
                        mi.Click += (_, e) => { e.Handled = true; router.Execute(id); };
                        top.Items.Add(mi);
                        var ni = new NativeMenuItem(text) { Gesture = gesture };
                        ni.Click += (_, _) => router.Execute(id);
                        nativeSub.Items.Add(ni);
                        if (ToggleOf(id) is var toggle and not MenuItemToggleType.None)
                        {
                            mi.ToggleType = toggle;
                            ni.ToggleType = toggle;
                        }
                        entries.Add((id, mi, ni));
                    }
                    else
                    {
                        string text = L.T(item.Planned!);
                        top.Items.Add(new MenuItem { Header = text, IsEnabled = false });
                        nativeSub.Items.Add(new NativeMenuItem(text) { IsEnabled = false });
                    }
                }
                while (top.Items.Count > 0 && top.Items[^1] is Separator)
                {
                    top.Items.RemoveAt(top.Items.Count - 1);
                    nativeSub.Items.RemoveAt(nativeSub.Items.Count - 1);
                }
                top.SubmenuOpened += (_, e) =>
                {
                    if (ReferenceEquals(e.Source, top)) UpdateMenuState(entries.Select(x => (x.Item1, x.Item2, (NativeMenuItem?)null)));
                };
                nativeSub.Opening += (_, _) => UpdateMenuState(entries.Select(x => (x.Item1, (MenuItem?)null, x.Item3)));
                MenuBar.Items.Add(top);
                native.Items.Add(new NativeMenuItem(name) { Menu = nativeSub });
            }
            NativeMenu.SetMenu(this, native);
        }

        /// <summary>Der Tastentext rechts im Eintrag: wie überall im Programm („Strg+Umschalt+P“), nicht Avalonias englische Schreibweise.</summary>
        static void OnMenuItemTemplateApplied(object? sender, Avalonia.Controls.Primitives.TemplateAppliedEventArgs e)
        {
            if (sender is MenuItem mi && e.NameScope.Find<TextBlock>(@"PART_InputGestureText") is { } part && GetGestureText(mi) is { } text)
                part.Text = text;
        }

        /// <summary>Taste als <see cref="KeyGesture"/> (Name wie in Avalonias <see cref="Key"/>); null, wenn es die Taste dort nicht gibt.</summary>
        internal static KeyGesture? ToGesture(KeyChord chord)
        {
            if (!Enum.TryParse(chord.Key, out Key key)) return null;
            KeyModifiers m = KeyModifiers.None;
            if (chord.Mods.HasFlag(Mods.Ctrl)) m |= KeyModifiers.Control;
            if (chord.Mods.HasFlag(Mods.Shift)) m |= KeyModifiers.Shift;
            if (chord.Mods.HasFlag(Mods.Alt)) m |= KeyModifiers.Alt;
            if (chord.Mods.HasFlag(Mods.Meta)) m |= KeyModifiers.Meta;
            return new KeyGesture(key, m);
        }
    }
}
