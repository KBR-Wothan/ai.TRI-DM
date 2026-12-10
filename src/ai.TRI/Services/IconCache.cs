using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Aitri
{
    /// <summary>
    /// Symbole der Dateiliste. <see cref="Get"/> (UI-Thread) liefert ein vorhandenes Symbol oder null – dann zeichnet die Liste ein
    /// neutrales – und fordert es beim ersten Mal an. <see cref="IShell.IconPng"/> läuft nie auf dem UI-Thread, sondern auf höchstens
    /// zwei Hintergrund-Arbeitern (neueste Anforderung zuerst: das sind die gerade sichtbaren Zeilen); nur das Dekodieren der schon
    /// geholten, kleinen PNG-Daten geschieht über <c>post</c> auf dem UI-Thread. Zwischengespeichert wird wie bei der Plattform: Ordner
    /// gemeinsam, .exe/.lnk/.ico je Datei, sonst je Endung. Ist etwas dazugekommen, meldet <see cref="Loaded"/> das einmal je Durchlauf.
    /// </summary>
    public sealed class IconCache
    {
        const int Workers = 2;
        /// <summary>Mehr offene Anforderungen werden nicht gehalten (die ältesten fallen weg und werden bei Bedarf neu angefordert).</summary>
        const int MaxPending = 256;
        /// <summary>Danach beginnt der Speicher von vorn (zum Beispiel nach sehr vielen .exe-Dateien).</summary>
        const int MaxEntries = 2000;

        /// <summary>Endungen, deren Symbol je Datei verschieden ist (wie bei der Plattform).</summary>
        static readonly HashSet<string> PerFile = new(StringComparer.OrdinalIgnoreCase) { "exe", "lnk", "ico" };

        sealed record Request(string Key, string Path, bool IsDir, int Size);

        readonly IShell _shell;
        readonly Action<Action> _post;
        readonly Dictionary<string, Bitmap?> _done = new(StringComparer.Ordinal);   // null: kein Symbol zu bekommen
        readonly HashSet<string> _requested = new(StringComparer.Ordinal);          // angefordert, noch nicht da
        readonly object _lock = new();
        readonly LinkedList<Request> _queue = new();                                 // unter _lock; vorne die neueste
        int _running;                                                                // laufende Arbeiter, unter _lock
        bool _loadedPosted;

        /// <param name="post">Führt eine Aktion auf dem UI-Thread aus.</param>
        public IconCache(IShell shell, Action<Action> post)
        {
            _shell = shell;
            _post = post;
        }

        /// <summary>Neue Symbole sind da (UI-Thread).</summary>
        public event Action? Loaded;

        /// <summary>UI-Thread. Symbol des Eintrags im Ordner <paramref name="folder"/> oder null (noch nicht da, keins, oder "..").</summary>
        public IImage? Get(string folder, FileItem item, int pixelSize)
        {
            if (item.IsParent || pixelSize <= 0) return null;
            string path = FsPath.Combine(folder, item.Entry.Name);
            string key = Key(item, path, pixelSize);
            if (_done.TryGetValue(key, out Bitmap? bmp)) return bmp;
            if (_requested.Add(key)) Enqueue(new Request(key, path, item.Entry.IsDir, pixelSize));
            return null;
        }

        static string Key(FileItem item, string path, int pixels)
        {
            string size = pixels.ToString(CultureInfo.InvariantCulture);
            if (item.Entry.IsDir) return "d|" + size;
            return PerFile.Contains(item.Ext) ? "f|" + path + "|" + size : "e|" + item.Ext.ToLowerInvariant() + "|" + size;
        }

        void Enqueue(Request r)
        {
            Request? dropped = null;
            bool start = false;
            lock (_lock)
            {
                _queue.AddFirst(r);
                if (_queue.Count > MaxPending)
                {
                    dropped = _queue.Last!.Value;
                    _queue.RemoveLast();
                }
                if (_running < Workers)
                {
                    _running++;
                    start = true;
                }
            }
            if (dropped != null) _requested.Remove(dropped.Key);
            if (start) _ = Task.Run(Work);
        }

        /// <summary>Hintergrund: holt PNG-Daten, bis nichts mehr ansteht.</summary>
        void Work()
        {
            while (true)
            {
                Request r;
                lock (_lock)
                {
                    if (_queue.Count == 0)
                    {
                        _running--;
                        return;
                    }
                    r = _queue.First!.Value;
                    _queue.RemoveFirst();
                }
                byte[]? png = null;
                try { png = _shell.IconPng(r.Path, r.IsDir, r.Size); }
                catch (Exception ex)
                {
                    // bewusst jede Ausnahme: ein Symbol darf den Arbeiter nie beenden, die Liste zeigt dann das neutrale
                    Trace.TraceWarning("IconCache: " + r.Path + ": " + ex.GetType().Name + ": " + ex.Message);
                }
                _post(() => Complete(r, png));
            }
        }

        /// <summary>UI-Thread: dekodiert die (kleinen) PNG-Daten und merkt sich das Bild.</summary>
        void Complete(Request r, byte[]? png)
        {
            if (!_requested.Remove(r.Key)) return;   // inzwischen verworfen (Speicher geleert)
            Bitmap? bmp = null;
            if (png != null)
            {
                try
                {
                    using var ms = new MemoryStream(png, writable: false);
                    bmp = new Bitmap(ms);
                }
                catch (Exception ex)
                {
                    // bewusst jede Ausnahme: kaputte Bilddaten zeigen das neutrale Symbol
                    Trace.TraceWarning("IconCache: Bild von " + r.Path + " nicht lesbar: " + ex.Message);
                }
            }
            if (_done.Count >= MaxEntries)
            {
                foreach (Bitmap? old in _done.Values) old?.Dispose();
                _done.Clear();
            }
            _done[r.Key] = bmp;
            if (_loadedPosted) return;
            _loadedPosted = true;
            _post(() =>
            {
                _loadedPosted = false;
                Loaded?.Invoke();
            });
        }
    }
}
