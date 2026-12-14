using System;
using System.IO;

namespace Aitri
{
    /// <summary>
    /// Die Absenderliste, die ein Job des Belegeingangs benutzt: seit Benennung, Begriffe und Absender für alle Jobs gelten, die eine Liste in
    /// naming.json (<see cref="NamingStore"/>, auch für „Namen aus dem Inhalt“ im Mehrfach-Umbenennen). Früher hatte jeder Job eine eigene
    /// Datei &lt;Job-Ordner&gt;\Absender.txt (<see cref="FileName"/>); sie wird beim ersten Lesen einmal übernommen und bleibt liegen. Ein
    /// Zugang aus einem Lauf (<see cref="Add"/>) ändert den frisch gelesenen Stand um einen Eintrag; wer die ganze Liste bearbeitet hat
    /// (Dialog), speichert dreifach zusammengeführt (<see cref="Save"/>). Dateizugriffe: nicht auf dem UI-Thread.
    /// </summary>
    public sealed class JobSenders
    {
        /// <summary>Die frühere Absenderliste je Job (nur noch für die einmalige Übernahme gelesen).</summary>
        public const string FileName = @"Absender.txt";

        readonly NamingStore _store;

        /// <param name="settingsDir">Der Einstellungsort (darunter naming.json und der Ordner der Jobs).</param>
        public JobSenders(string settingsDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            _store = new NamingStore(new SettingsStore(new SettingsPlace(settingsDir, false, true, null)));
        }

        /// <summary>
        /// Die Absenderliste für <paramref name="job"/>: die für alle Jobs im Einstellungsort über <paramref name="jobDir"/>
        /// (&lt;Einstellungsort&gt;\Jobs\&lt;Name&gt;).
        /// </summary>
        public static JobSenders For(InboxJob job, string jobDir)
        {
            ArgumentNullException.ThrowIfNull(job);
            ArgumentException.ThrowIfNullOrEmpty(jobDir);
            string? jobs = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(jobDir));
            string? settings = jobs != null ? Path.GetDirectoryName(jobs) : null;
            return new JobSenders(string.IsNullOrEmpty(settings) ? jobDir : settings);
        }

        /// <summary>Die Liste (frisch gelesen, Absender und Begriffe); fehlt die Datei: leer. Unlesbare Einträge fallen weg.</summary>
        public SenderList Load() => _store.Load().Senders;

        /// <summary>Ein Zugang: legt den Absender auf dem frisch gelesenen Stand an (die Langform gibt es schon: ersetzt). Ungültig: <see cref="ArgumentException"/>.</summary>
        public void Add(string longForm, string shortForm) => _store.AddSender(longForm, shortForm);

        /// <summary>Speichert das Ergebnis einer Bearbeitung dreifach zusammengeführt: <paramref name="baseline"/> = Stand beim Öffnen.</summary>
        public void Save(SenderList edited, SenderList baseline) => _store.SaveSenders(edited, baseline);
    }
}
