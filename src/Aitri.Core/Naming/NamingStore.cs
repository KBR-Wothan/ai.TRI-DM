using System;
using System.Collections.Generic;

namespace Aitri
{
    /// <summary>Ein Eintrag der Absenderliste in naming.json.</summary>
    public sealed class SenderEntry
    {
        public string Long = "";
        public string Short = "";
    }

    /// <summary>Inhalt von naming.json: Profil und Absenderliste (Ruling R5).</summary>
    public sealed class NamingFile
    {
        public NamingProfile Profile = new();
        public List<SenderEntry> Senders = new();
    }

    /// <summary>
    /// naming.json im Einstellungsort: Profil und Absenderliste zusammen (<see cref="NamingFile"/>). Gespeichert wird immer der ganze Stand.
    /// Greift auf den Datenträger zu – nicht auf dem UI-Thread; Speicherfehler kommen als Ausnahme von <see cref="SettingsStore"/>.
    /// </summary>
    public sealed class NamingStore
    {
        public const string FileName = "naming.json";

        readonly SettingsStore _settings;

        public NamingStore(SettingsStore s) => _settings = s;

        /// <summary>
        /// Liest Profil und Liste; fehlt die Datei oder ist sie kaputt: Vorgaben. Von Hand verdorbene Werte werden repariert (leere oder
        /// fehlerhafte Vorlage → Vorgabe, Zahlen in ihre Grenzen), ungültige Einträge der Liste fallen weg.
        /// </summary>
        public (NamingProfile Profile, SenderList Senders) Load()
        {
            NamingFile f = _settings.Load<NamingFile>(FileName);
            var defaults = new NamingProfile();
            NamingProfile p = f.Profile ?? new NamingProfile();
            if (string.IsNullOrWhiteSpace(p.Template) || NamingTemplate.Check(p.Template) != null) p.Template = defaults.Template;
            p.Hints ??= "";
            p.MaxPages = Math.Clamp(p.MaxPages, NamingProfile.MinPages, NamingProfile.MaxPagesLimit);
            p.MaxNameLength = Math.Clamp(p.MaxNameLength, NamingProfile.MinNameLength, NamingProfile.MaxNameLengthLimit);
            var senders = new SenderList();
            foreach (SenderEntry? e in f.Senders ?? new List<SenderEntry>())
            {
                if (e == null) continue;
                try
                {
                    senders.Add(e.Long ?? "", e.Short ?? "");
                }
                catch (ArgumentException)
                {
                    // von Hand verdorbener Eintrag: fällt weg
                }
            }
            return (p, senders);
        }

        /// <summary>Speichert Profil und Liste (atomar, über <see cref="SettingsStore"/>).</summary>
        public void Save(NamingProfile p, SenderList senders)
        {
            ArgumentNullException.ThrowIfNull(p);
            ArgumentNullException.ThrowIfNull(senders);
            var f = new NamingFile { Profile = p.Clone() };
            foreach (var (longForm, shortForm) in senders.Entries) f.Senders.Add(new SenderEntry { Long = longForm, Short = shortForm });
            _settings.Save(FileName, f);
        }
    }
}
