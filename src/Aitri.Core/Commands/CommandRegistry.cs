using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// Alle Befehle des Programms. Tasten (<see cref="KeyMap"/>), Befehlspalette und Oberfläche führen Befehle nur hierüber aus.
    /// Ist ein Befehl gerade nicht ausführbar, nennt <see cref="WhyNot"/> den Grund (die Oberfläche meldet ihn, statt still nichts zu tun).
    /// Aufrufe kommen vom UI-Thread.
    /// </summary>
    public sealed class CommandRegistry
    {
        public const int MaxRecent = 10;

        /// <summary>
        /// „Markieren und Ordnergröße“ (die Leertaste): seine erste Taste nennt der Grund der Auswahlbefehle (<see cref="NothingSelected"/>);
        /// hat er keine wirksame, die von „Markieren“.
        /// </summary>
        const string MarkCommand = "sel.toggleSize", MarkFallbackCommand = "sel.toggle";

        sealed record Entry(CommandDef Def, Func<CommandContext, bool> CanExecute, Func<CommandContext, Task> Execute,
            Func<CommandContext, string?>? WhyNot);

        readonly List<CommandDef> _all = new();
        readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);
        readonly List<string> _recent = new();

        /// <summary>Wirft <see cref="ArgumentException"/>, wenn die Id schon vergeben ist. Ohne eigenen Grund gilt der Vorgabetext (<see cref="WhyNot"/>).</summary>
        public void Add(CommandDef def, Func<CommandContext, bool> canExecute, Func<CommandContext, Task> execute)
            => AddEntry(def, canExecute, execute, null);

        /// <summary>
        /// Wie <see cref="Add(CommandDef, Func{CommandContext, bool}, Func{CommandContext, Task})"/>, mit eigenem Grund: <paramref name="whyNot"/>
        /// wird nur gefragt, wenn der Befehl nicht ausführbar ist, und liefert den übersetzten Text (null = Vorgabetext).
        /// </summary>
        public void Add(CommandDef def, Func<CommandContext, bool> canExecute, Func<CommandContext, Task> execute, Func<CommandContext, string?> whyNot)
            => AddEntry(def, canExecute, execute, whyNot);

        void AddEntry(CommandDef def, Func<CommandContext, bool> canExecute, Func<CommandContext, Task> execute, Func<CommandContext, string?>? whyNot)
        {
            if (_byId.ContainsKey(def.Id)) throw new ArgumentException(L.F("Befehl {0} ist schon registriert.", def.Id), nameof(def));
            _byId[def.Id] = new Entry(def, canExecute, execute, whyNot);
            _all.Add(def);
        }

        /// <summary>Alle Befehle in der Reihenfolge der Registrierung.</summary>
        public IReadOnlyList<CommandDef> All => _all;

        /// <summary>Ist der Befehl jetzt ausführbar? Unbekannte Ids und eine scheiternde Prüfung ergeben false.</summary>
        public bool CanExecute(string id, CommandContext c)
            => _byId.TryGetValue(id, out var e) && Check(e, c);

        /// <summary>
        /// Warum ist der Befehl jetzt nicht ausführbar? null = er ist ausführbar; sonst der übersetzte Grund: der eigene des Befehls oder
        /// „„Name“ ist gerade nicht möglich.“ (auch für unbekannte Ids und wenn die eigene Begründung scheitert).
        /// </summary>
        public string? WhyNot(string id, CommandContext c)
        {
            if (!_byId.TryGetValue(id, out var e)) return L.F("„{0}“ ist gerade nicht möglich.", id);
            if (Check(e, c)) return null;
            string? own = null;
            if (e.WhyNot != null)
            {
                try { own = e.WhyNot(c); }
                catch (Exception ex)
                {
                    Trace.TraceError("Befehl " + e.Def.Id + ": Begründung warf " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            return string.IsNullOrEmpty(own) ? L.F("„{0}“ ist gerade nicht möglich.", L.T(e.Def.Name)) : own;
        }

        /// <summary>
        /// Grund der Auswahlbefehle (Kopieren, Löschen …) auf „..“ bzw. ohne Auswahl. Nennt die erste wirksame Taste von „Markieren und Ordnergröße“ (sonst von „Markieren“) in der
        /// geltenden Belegung (<see cref="KeyMap.Effective"/>, Windows: Einfg) – keine, die eine eigene Änderung verdeckt; ohne eine solche
        /// Taste nur den Hinweis auf ↑/↓.
        /// </summary>
        public static string NothingSelected(string commandName, KeyMap keys)
        {
            string name = L.T(commandName);
            IReadOnlyList<KeyChord> mark = keys.Effective(MarkCommand);
            if (mark.Count == 0) mark = keys.Effective(MarkFallbackCommand);
            return mark.Count > 0
                ? L.F("„{0}“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen oder mit {1} markieren.", name, mark[0].Display(OperatingSystem.IsMacOS()))
                : L.F("„{0}“: nichts ausgewählt – mit ↑/↓ einen Eintrag wählen.", name);
        }

        /// <summary>
        /// Grund der reinen Cursor-Befehle (Umbenennen, Ansehen, Bearbeiten, Mit Standardprogramm öffnen) ohne Eintrag unter dem Cursor: sie
        /// wirken nie auf Markierte, darum ohne Hinweis aufs Markieren.
        /// </summary>
        public static string NoEntry(string commandName)
            => L.F("„{0}“: kein Eintrag gewählt – mit ↑/↓ einen Eintrag wählen.", L.T(commandName));

        static bool Check(Entry e, CommandContext c)
        {
            try { return e.CanExecute(c); }
            catch (Exception ex)
            {
                Trace.TraceError("Befehl " + e.Def.Id + ": Prüfung warf " + ex.GetType().Name + ": " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Führt den Befehl aus, wenn er verfügbar ist (sonst false). Ein Fehler beim Ausführen wird als Meldung über
        /// <see cref="IUiHost.Notify"/> gezeigt, nicht weitergeworfen; der Befehl gilt dann trotzdem als ausgeführt.
        /// </summary>
        public async Task<bool> ExecuteAsync(string id, CommandContext c)
        {
            if (!_byId.TryGetValue(id, out var e) || !Check(e, c)) return false;
            Remember(e.Def);
            try
            {
                await e.Execute(c);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Trace.TraceError("Befehl " + id + " warf " + ex.GetType().Name + ": " + ex.Message);
                c.Ui.Notify(ex.Message, error: true);
            }
            return true;
        }

        /// <summary>Zuletzt ausgeführte Befehle, der neueste zuerst, ohne Doppelte, höchstens <see cref="MaxRecent"/>. Nur Befehle der Palette.</summary>
        public IReadOnlyList<string> Recent => _recent;

        void Remember(CommandDef d)
        {
            if (!d.InPalette) return;    // erscheint ohnehin nicht in der Palette
            _recent.Remove(d.Id);
            _recent.Insert(0, d.Id);
            if (_recent.Count > MaxRecent) _recent.RemoveAt(_recent.Count - 1);
        }
    }
}
