using System;
using System.Collections.Generic;
using System.IO;

namespace Aitri.Updates
{
    /// <summary>
    /// Tauscht die Programmdateien im Programmordner aus – nur durch Umbenennen innerhalb des Ordners (dasselbe Laufwerk): Alles außer den
    /// Einstellungen (<see cref="UpdateNames.IsKept"/>) wandert nach <c>.update-alt</c>, dann alles aus <c>.update-neu</c> in den Programmordner.
    /// Windows erlaubt das Umbenennen laufender Programmdateien; so stört auch ein noch laufender Hilfsprozess den Austausch nicht. Scheitert
    /// ein Schritt, kommt der vorige Stand zurück (<see cref="Rollback"/>).
    /// </summary>
    public sealed class UpdateSwap
    {
        public string ProgramDir { get; }
        public string NewDir => Path.Combine(ProgramDir, UpdateNames.NewFolder);
        public string OldDir => Path.Combine(ProgramDir, UpdateNames.OldFolder);
        public string FailedDir => Path.Combine(ProgramDir, UpdateNames.FailedFolder);

        public UpdateSwap(string programDir)
        {
            ArgumentException.ThrowIfNullOrEmpty(programDir);
            ProgramDir = Path.GetFullPath(programDir);
        }

        /// <summary>
        /// Räumt Reste früherer Updates weg (<c>.update-alt</c>, <c>.update-fehl</c>, <c>.update-neu</c>); was noch benutzt wird, bleibt (false).
        /// </summary>
        public bool Cleanup()
        {
            bool all = true;
            foreach (string d in Directory.EnumerateDirectories(ProgramDir, @".update-*"))
            {
                try
                {
                    Directory.Delete(d, recursive: true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    all = false;
                }
            }
            return all;
        }

        /// <summary>Ein leerer Ordner <c>.update-neu</c> zum Entpacken (ein alter wird vorher gelöscht).</summary>
        public string PrepareNew()
        {
            if (Directory.Exists(NewDir)) Directory.Delete(NewDir, recursive: true);
            Directory.CreateDirectory(NewDir);
            return NewDir;
        }

        /// <summary>
        /// Der Austausch. Vorher muss <c>.update-neu</c> das geprüfte Paket enthalten und <c>.update-alt</c> darf nicht bestehen (sonst wird
        /// es zuerst gelöscht; geht das nicht, bricht der Austausch ab, bevor etwas bewegt ist). Gibt die Namen zurück, die neu in den
        /// Programmordner kamen (für <see cref="Rollback"/>). Scheitert ein Schritt, wird zurückgetauscht und die Ausnahme weitergegeben.
        /// </summary>
        public List<string> Apply()
        {
            if (!Directory.Exists(NewDir)) throw new UpdateException(L.T("Das neue Programm fehlt."));
            if (Directory.Exists(OldDir)) Directory.Delete(OldDir, recursive: true);
            Directory.CreateDirectory(OldDir);
            var added = new List<string>();
            try
            {
                foreach (string path in Entries(ProgramDir))
                {
                    string name = Path.GetFileName(path);
                    if (UpdateNames.IsKept(name)) continue;
                    Move(path, Path.Combine(OldDir, name));
                }
                foreach (string path in Entries(NewDir))
                {
                    string name = Path.GetFileName(path);
                    if (UpdateNames.IsKept(name)) continue;   // ein Paket bringt nie Einstellungen mit
                    string dest = Path.Combine(ProgramDir, name);
                    Move(path, dest);
                    added.Add(name);
                }
            }
            catch
            {
                Rollback(added);
                throw;
            }
            try { Directory.Delete(NewDir, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Rest: weg beim nächsten Start */ }
            return added;
        }

        /// <summary>
        /// Zurück zum vorigen Stand: was neu kam (<paramref name="added"/>), wandert nach <c>.update-fehl</c>, dann alles aus <c>.update-alt</c>
        /// zurück. Jeder Schritt wird versucht, auch wenn einer scheitert; danach meldet die erste Ausnahme, dass etwas fehlt.
        /// </summary>
        public void Rollback(IReadOnlyList<string> added)
        {
            Exception? first = null;
            try { Directory.CreateDirectory(FailedDir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { first ??= e; }
            foreach (string name in added)
            {
                string path = Path.Combine(ProgramDir, name);
                try
                {
                    if (Exists(path)) Move(path, Unique(Path.Combine(FailedDir, name)));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { first ??= e; }
            }
            if (Directory.Exists(OldDir))
            {
                foreach (string path in Entries(OldDir))
                {
                    string dest = Path.Combine(ProgramDir, Path.GetFileName(path));
                    try
                    {
                        if (!Exists(dest)) Move(path, dest);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { first ??= e; }
                }
            }
            if (first != null) throw new UpdateException(L.F("Der vorige Stand ließ sich nicht vollständig wiederherstellen: {0}", first.Message), first);
        }

        static List<string> Entries(string dir) => new(Directory.EnumerateFileSystemEntries(dir));

        static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

        static void Move(string from, string to)
        {
            if (Directory.Exists(from)) Directory.Move(from, to);
            else File.Move(from, to);
        }

        static string Unique(string path)
        {
            string p = path;
            for (int i = 1; Exists(p); i++) p = path + @"." + i;
            return p;
        }
    }
}
