using System;
using System.Collections.Generic;
using System.Linq;

namespace Aitri
{
    /// <summary>
    /// Gespeicherte Vorlagen des Mehrfach-Umbenennens in <see cref="FileName"/> im Einstellungsort (Name → <see cref="RenameOptions"/>).
    /// Jeder Aufruf liest die Datei neu (ein anderes Fenster kann sie geändert haben); Namen gelten ohne Beachtung der Groß-/Kleinschreibung
    /// als gleich. Greift auf den Datenträger zu – nicht auf dem UI-Thread; Speicherfehler kommen als Ausnahme von <see cref="SettingsStore"/>.
    /// </summary>
    public sealed class RenameTemplateStore
    {
        public const string FileName = "rename-templates.json";

        readonly SettingsStore _settings;

        public RenameTemplateStore(SettingsStore s) => _settings = s;

        /// <summary>Alle Vorlagen, nach Namen sortiert.</summary>
        public IReadOnlyList<(string Name, RenameOptions Options)> All()
            => Load().OrderBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase).Select(kv => (kv.Key, kv.Value)).ToArray();

        /// <summary>Speichert unter <paramref name="name"/>; eine Vorlage gleichen Namens wird ersetzt.</summary>
        public void Save(string name, RenameOptions o)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException(L.T("Bitte einen Namen für die Vorlage angeben."), nameof(name));
            Dictionary<string, RenameOptions> all = Load();
            all.Remove(name);                    // auch eine anders geschriebene: der neue Name gilt
            all[name] = o;
            _settings.Save(FileName, all);
        }

        /// <summary>Entfernt die Vorlage; eine unbekannte zu löschen ist kein Fehler.</summary>
        public void Delete(string name)
        {
            Dictionary<string, RenameOptions> all = Load();
            if (all.Remove(name)) _settings.Save(FileName, all);
        }

        Dictionary<string, RenameOptions> Load()
        {
            var all = new Dictionary<string, RenameOptions>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, options) in _settings.Load<Dictionary<string, RenameOptions>>(FileName))
            {
                if (options != null) all[name] = options;
            }
            return all;
        }
    }
}
