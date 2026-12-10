using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Aitri.Dialogs
{
    /// <summary>Eine Zeile der Vorschau des Mehrfach-Umbenennens; bleibt über alle Neuberechnungen dieselbe, nur <see cref="Row"/> wechselt.</summary>
    internal sealed class RenameRowVm
    {
        public RenameRowVm(RenameItem item)
        {
            Item = item;
            OldName = FsPath.Name(item.Path);
        }

        public RenameItem Item { get; }
        public string OldName { get; }
        public RenameRow? Row { get; set; }
        public bool Overridden { get; set; }
        public bool Editing { get; set; }
        public TextBox? EditBox { get; set; }

        // Namen aus dem Inhalt: Kästchen zum Abwählen, Hinweis statt des Zustands, gelb = zu prüfen, Begründung der KI
        public bool Selectable { get; set; }
        public bool Selected { get; set; } = true;
        public string? Note { get; set; }
        public bool NoteIsError { get; set; }
        public bool Uncertain { get; set; }
        public string? Reason { get; set; }

        public event Action? Changed;
        public void Raise() => Changed?.Invoke();
    }

    /// <summary>
    /// Baut die Zeilen der Vorschau des Mehrfach-Umbenennens: Alt → Neu → Zustand. Konflikte sind rot und nennen den Grund, unveränderte
    /// grau; „Neu“ wird beim Bearbeiten von Hand zum Eingabefeld (Fokus und Auswahl kommen nach dem Aufbau). Bei Namen aus dem Inhalt steht vor
    /// „Alt“ ein Kästchen (abgewählt = der Name bleibt), der Zustand nennt den Hinweis der Zeile (rot bei einem Fehler der Datei), eine zu
    /// prüfende Zeile ist gelb hinterlegt, und der Tooltip nennt die Begründung der KI.
    /// </summary>
    internal static class RenameRowView
    {
        public const string ErrorClass = "error", MutedClass = "muted", RowClass = "renamerow", UncertainClass = "uncertain";

        public static bool IsConflict(RenameState s) => s is RenameState.Invalid or RenameState.Duplicate or RenameState.Exists;

        /// <param name="vm">Die Zeile; die Ansicht folgt <see cref="RenameRowVm.Changed"/>, solange sie angezeigt wird.</param>
        /// <param name="beginEdit">Doppelklick auf „Neu“: die Zeile wählen und von Hand bearbeiten.</param>
        /// <param name="commit">Das Eingabefeld verliert beim Bearbeiten den Fokus (Klick woandershin): übernehmen wie Enter.</param>
        /// <param name="toggle">Klick auf das Kästchen: die Zeile ab- bzw. wieder anwählen.</param>
        public static Control Build(RenameRowVm vm, Action<RenameRowVm> beginEdit, Action<RenameRowVm, string> commit, Action<RenameRowVm> toggle)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,240") };
            grid.Classes.Add(RowClass);
            var check = new CheckBox { IsTabStop = false, MinWidth = 0, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(check, L.T("Umbenennen"));
            var old = new TextBlock { Text = vm.OldName, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var first = new DockPanel { Children = { check, old } };
            DockPanel.SetDock(check, Dock.Left);
            var neu = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var edit = new TextBox { MinHeight = 0, Padding = new Thickness(4, 1), IsVisible = false, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            edit.Classes.Add("inlinerename");
            AutomationProperties.SetName(edit, L.T("Neuer Name"));
            var state = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var cell = new Grid { Background = Brushes.Transparent, Children = { neu, edit } };
            Grid.SetColumn(cell, 1);
            Grid.SetColumn(state, 2);
            grid.Children.Add(first);
            grid.Children.Add(cell);
            grid.Children.Add(state);
            cell.DoubleTapped += (_, e) =>
            {
                beginEdit(vm);
                e.Handled = true;
            };
            edit.LostFocus += (_, _) =>
            {
                if (vm.Editing && ReferenceEquals(vm.EditBox, edit)) commit(vm, edit.Text ?? "");   // Klick woandershin übernimmt wie Enter
            };
            check.IsCheckedChanged += (_, _) =>
            {
                if ((check.IsChecked == true) != vm.Selected) toggle(vm);   // nur ein Klick des Nutzers, nicht das Abgleichen in Sync
            };

            void Sync()
            {
                RenameRow? r = vm.Row;
                bool conflict = r != null && IsConflict(r.State);
                bool unchanged = r?.State == RenameState.Unchanged;
                neu.Text = r?.NewName ?? "";
                neu.Classes.Set(ErrorClass, conflict);
                neu.Classes.Set(MutedClass, unchanged);
                old.Classes.Set(MutedClass, unchanged);
                check.IsVisible = vm.Selectable;
                check.IsChecked = vm.Selected;
                grid.Classes.Set(UncertainClass, vm.Uncertain && !conflict);
                state.Classes.Set(ErrorClass, conflict || vm.NoteIsError);
                state.Classes.Set(MutedClass, unchanged && !vm.NoteIsError && !vm.Uncertain);
                state.Text = r == null ? "" : conflict ? r.Message ?? r.State.ToString()
                    : vm.Note ?? (unchanged ? L.T("unverändert") : vm.Overridden ? L.T("von Hand geändert") : L.T("wird umbenannt"));
                ToolTip.SetTip(state, vm.Reason is { } reason ? state.Text + "\n" + L.F("Begründung der KI: {0}", reason) : state.Text);
                bool showEdit = vm.Editing;
                neu.IsVisible = !showEdit;
                if (showEdit == edit.IsVisible) return;
                edit.IsVisible = showEdit;
                if (!showEdit) return;
                edit.Text = r?.NewName ?? vm.OldName;
                vm.EditBox = edit;
                Dispatcher.UIThread.Post(() =>
                {
                    if (!vm.Editing || !ReferenceEquals(vm.EditBox, edit)) return;
                    edit.Focus(NavigationMethod.Tab);
                    edit.SelectAll();
                }, DispatcherPriority.Input);
            }

            grid.AttachedToVisualTree += (_, _) =>
            {
                vm.Changed += Sync;
                Sync();
            };
            grid.DetachedFromVisualTree += (_, _) => vm.Changed -= Sync;
            Sync();
            return grid;
        }
    }
}
