using System;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Aitri.Controls;
using Aitri.Dialogs;
using Aitri.Views;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>
    /// F-Tasten wirken auch, wenn die Schreibmarke in der Befehlszeile steht; Tasten zum Bearbeiten von Text bleiben dort. Eine belegte Taste,
    /// deren Befehl gerade nicht verfügbar ist, nennt den Grund (Cursor auf „..“). Durch das echte Hauptfenster bedient, Texte auf Deutsch.
    /// </summary>
    [SupportedOSPlatform("windows")]
    public sealed class FKeyFromCommandLineTests : IDisposable
    {
        public void Dispose() => L.Init(L.Detect());

        static (MainWindow, AppRuntime) Open(TestEnv env, string left, string right)
        {
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de" });
            env.Session(left, right);
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            return (w, rt);
        }

        static void Press(Window w, Key key, PhysicalKey physical, RawInputModifiers mods = RawInputModifiers.None)
        {
            w.KeyPress(key, mods, physical, null);
            w.KeyRelease(key, mods, physical, null);
            Pump.Until(() => true);
        }

        static OverlayHost Overlays(Window w) => w.FindControl<OverlayHost>("Overlays")!;

        static T WaitForOverlay<T>(Window w) where T : Overlay
        {
            T? o = null;
            Pump.Until(() => (o = Overlays(w).Current as T) != null);
            return o!;
        }

        static TextBox CommandInput(Window w) => w.FindControl<CommandLine>("CmdLine")!.InputBox;

        /// <summary>Schreibmarke in die Befehlszeile, wie per Klick hinein.</summary>
        static TextBox FocusCommandLine(MainWindow w)
        {
            w.FocusCommandLine(null);
            TextBox input = CommandInput(w);
            Pump.Until(() => input.IsFocused);
            return input;
        }

        static string MessageOf(Window w) => w.FindControl<TextBlock>("MessageText")!.Text ?? "";

        static bool MessageShown(Window w) => w.FindControl<Control>("MessageBar")!.IsVisible;

        [AvaloniaFact]
        public void CommandLine_F5_CopiesMarked()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt"), b = env.Folder("b");
            var (w, rt) = Open(env, a, b);
            var view = rt.Ws.Left.Active.View;
            Assert.True(view.TrySelect("zwei.txt"));
            view.ToggleMark();
            Assert.True(view.TrySelect("eins.txt"));   // Cursor woanders: kopiert wird die Markierung
            FocusCommandLine(w);

            Press(w, Key.F5, PhysicalKey.F5);
            var dlg = WaitForOverlay<CopyDialog>(w);
            Assert.Equal(b, dlg.TargetBox.Text);
            Assert.Contains("zwei.txt", dlg.SummaryText);
            Assert.DoesNotContain("eins.txt", dlg.SummaryText);

            dlg.Cancel();
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        [AvaloniaFact]
        public void CommandLine_F7_CreatesFolderDialog()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);
            TextBox input = FocusCommandLine(w);
            w.KeyTextInput("dir");
            Pump.Until(() => input.Text == "dir");

            Press(w, Key.F7, PhysicalKey.F7);
            var dlg = WaitForOverlay<NameDialog>(w);
            Assert.Equal("Neuer Ordner", dlg.Heading);
            Assert.Equal("dir", input.Text);   // die F-Taste hat nichts in die Zeile geschrieben

            dlg.Cancel();
            Pump.Until(() => Overlays(w).Current == null);
            w.Close();
        }

        /// <summary>
        /// Review Focus 1: Strg+A, Strg+C, Strg+←, Rücktaste bleiben im Feld, obwohl sie (zum Teil) Befehle der Belegung sind (Alles markieren,
        /// Im linken Panel öffnen, Übergeordneter Ordner; Strg+C hier zusätzlich auf die Befehlspalette gelegt).
        /// </summary>
        [AvaloniaFact]
        public void CommandLine_TextEditingKeys_StayInField()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt", "zwei.txt");
            env.Folder(Path.Combine("a", "sub"));
            string b = env.Folder("b");
            var (w, rt) = Open(env, a, b);
            rt.Services.Keys.Set("app.palette", [new KeyChord(Mods.Ctrl, "P"), new KeyChord(Mods.Ctrl, "C")]);
            Assert.True(rt.Ws.Left.Active.View.TrySelect("sub"));
            TextBox input = FocusCommandLine(w);
            w.KeyTextInput("abc def");
            Pump.Until(() => input.Text == "abc def");

            Press(w, Key.A, PhysicalKey.A, RawInputModifiers.Control);
            Assert.Equal(0, Math.Min(input.SelectionStart, input.SelectionEnd));
            Assert.Equal(7, Math.Max(input.SelectionStart, input.SelectionEnd));
            Press(w, Key.C, PhysicalKey.C, RawInputModifiers.Control);
            Press(w, Key.Left, PhysicalKey.ArrowLeft, RawInputModifiers.Control);
            Assert.Equal(4, input.CaretIndex);          // Wortanfang von „def“
            Press(w, Key.Back, PhysicalKey.Backspace);
            Pump.Until(() => input.Text == "abcdef");
            Assert.Equal(3, input.CaretIndex);

            // kein Befehl ausgeführt: nichts markiert, kein Ordnerwechsel, keine Palette, keine Meldung, Fokus noch im Feld
            Assert.DoesNotContain(rt.Ws.Left.Active.View.Visible, i => i.Marked);
            Assert.Equal(a, rt.Ws.Left.Active.Path);
            Assert.Equal(b, rt.Ws.Right.Active.Path);
            Assert.Null(Overlays(w).Current);
            Assert.False(MessageShown(w));
            Assert.True(input.IsFocused);
            w.Close();
        }

        [AvaloniaFact]
        public void ParentRow_F5_ShowsReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt"), b = env.Folder("b");
            var (w, rt) = Open(env, a, b);
            Assert.True(rt.Ws.Left.Active.View.Current!.IsParent);

            Press(w, Key.F5, PhysicalKey.F5);
            Pump.Until(() => MessageShown(w));
            Assert.Equal("„Kopieren“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Leertaste markieren.", MessageOf(w));
            Assert.Null(Overlays(w).Current);

            // aus der Befehlszeile genauso
            w.FindControl<TextBlock>("MessageText")!.Text = "";
            FocusCommandLine(w);
            Press(w, Key.F6, PhysicalKey.F6);
            Pump.Until(() => MessageOf(w).Length > 0);
            Assert.Equal("„Verschieben“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit Leertaste markieren.", MessageOf(w));
            Assert.Null(Overlays(w).Current);
            w.Close();
        }

        /// <summary>Ruling R4: eine Kombination mit Strg, deren Befehl nicht verfügbar ist, nennt den Grund.</summary>
        [AvaloniaFact]
        public void CtrlChord_UnavailableCommand_ShowsReason()
        {
            using var env = new TestEnv();
            string a = env.Folder("a", "eins.txt");
            var (w, _) = Open(env, a, a);

            Press(w, Key.W, PhysicalKey.W, RawInputModifiers.Control);   // Tab schließen, aber es gibt nur einen
            Pump.Until(() => MessageShown(w));
            Assert.Equal("Es ist nur ein Tab offen.", MessageOf(w));
            w.Close();
        }

        /// <summary>
        /// Ruling R4: einfache Tasten ohne Strg/Alt/Cmd bleiben still, wenn ihr Befehl nicht verfügbar ist – Leertaste und Einfg ohne Einträge,
        /// Enter in einer leeren Liste, Rücktaste an der Laufwerkswurzel (Lostippen → übergeordneter Ordner).
        /// </summary>
        [AvaloniaFact]
        public void SimpleKeys_UnavailableCommand_NoMessage()
        {
            using var env = new TestEnv();
            string empty = env.Folder("leer"), root = Path.GetPathRoot(env.Data)!;
            var (w, rt) = Open(env, empty, root);
            var view = rt.Ws.Left.Active.View;
            Assert.DoesNotContain(view.Visible, i => !i.IsParent);

            Press(w, Key.Space, PhysicalKey.Space);
            Press(w, Key.Insert, PhysicalKey.Insert);
            Assert.False(rt.Commands.CanExecute("sel.toggle", w.NewContext()));
            Assert.False(MessageShown(w));

            // rechts die Laufwerkswurzel (ohne ".."): ein Filter, zu dem nichts passt, ergibt eine leere Liste
            Press(w, Key.Tab, PhysicalKey.Tab);
            Pump.Until(() => rt.Ws.ActiveSide == Side.Right);
            Assert.Equal(root, rt.Ws.Right.Active.Path);
            var rootView = rt.Ws.Right.Active.View;
            w.KeyTextInput("zqzqzq");
            Pump.Until(() => rootView.Filter == "zqzqzq");
            Assert.Null(rootView.Current);
            Press(w, Key.Enter, PhysicalKey.Enter);
            Assert.False(MessageShown(w));

            // Rücktaste an der Wurzel (Filter erst leeren) führt nirgends hin
            Press(w, Key.Escape, PhysicalKey.Escape);
            Pump.Until(() => rootView.Filter.Length == 0);
            Press(w, Key.Back, PhysicalKey.Backspace);
            Pump.Until(() => true);
            Assert.Equal(root, rt.Ws.Right.Active.Path);
            Assert.False(MessageShown(w));
            w.Close();
        }
    }
}
