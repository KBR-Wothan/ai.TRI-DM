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
        public event Action? Changed;
        public void Raise() => Changed?.Invoke();
    }

    /// <summary>
    /// Baut die Zeilen der Vorschau des Mehrfach-Umbenennens: Alt → Neu → Zustand. Konflikte sind rot und nennen den Grund, unveränderte
    /// grau; „Neu“ wird beim Bearbeiten von Hand zum Eingabefeld (Fokus und Auswahl kommen nach dem Aufbau).
    /// </summary>
    internal static class RenameRowView
    {
        public const string ErrorClass = "error", MutedClass = "muted";

        public static bool IsConflict(RenameState s) => s is RenameState.Invalid or RenameState.Duplicate or RenameState.Exists;

        /// <param name="vm">Die Zeile; die Ansicht folgt <see cref="RenameRowVm.Changed"/>, solange sie angezeigt wird.</param>
        /// <param name="beginEdit">Doppelklick auf „Neu“: die Zeile wählen und von Hand bearbeiten.</param>
        /// <param name="commit">Das Eingabefeld verliert beim Bearbeiten den Fokus (Klick woandershin): übernehmen wie Enter.</param>
        public static Control Build(RenameRowVm vm, Action<RenameRowVm> beginEdit, Action<RenameRowVm, string> commit)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,240"), Background = Brushes.Transparent };
            var old = new TextBlock { Text = vm.OldName, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var neu = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var edit = new TextBox { MinHeight = 0, Padding = new Thickness(4, 1), IsVisible = false, Margin = new Thickness(0, 0, 8, 0), VerticalContentAlignment = VerticalAlignment.Center };
            edit.Classes.Add("inlinerename");
            AutomationProperties.SetName(edit, L.T("Neuer Name"));
            var state = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var cell = new Grid { Background = Brushes.Transparent, Children = { neu, edit } };
            Grid.SetColumn(cell, 1);
            Grid.SetColumn(state, 2);
            grid.Children.Add(old);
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

            void Sync()
            {
                RenameRow? r = vm.Row;
                bool conflict = r != null && IsConflict(r.State);
                neu.Text = r?.NewName ?? "";
                neu.Classes.Set(ErrorClass, conflict);
                neu.Classes.Set(MutedClass, r?.State == RenameState.Unchanged);
                old.Classes.Set(MutedClass, r?.State == RenameState.Unchanged);
                state.Classes.Set(ErrorClass, conflict);
                state.Classes.Set(MutedClass, r?.State == RenameState.Unchanged);
                state.Text = r == null ? "" : conflict ? r.Message ?? r.State.ToString()
                    : r.State == RenameState.Unchanged ? L.T("unverändert")
                    : vm.Overridden ? L.T("von Hand geändert") : L.T("wird umbenannt");
                ToolTip.SetTip(state, state.Text);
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
