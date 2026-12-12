using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Aitri.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Aitri.Viewer
{
    /// <summary>
    /// Schreibgeschützte Darstellung einer Datei – im Betrachterfenster (F3) und eingebettet in ein Panel (Schnellansicht): Text (mit
    /// erkannter Kodierung und Zeilenindex im Hintergrund, Fortschritt „Index: n Zeilen …“), Hex oder Bild (im Hintergrund, abbrechbar und
    /// speicherbegrenzt dekodiert, sehr große Bilder verkleinert; einpassen und zoomen). Die Art wird aus Name und Anfang der Datei erraten (<see cref="ViewerKinds.Guess"/>)
    /// und lässt sich umschalten (<see cref="SetModeAsync"/>). <see cref="ShowAsync"/> lädt eine Datei, bricht das Laden der vorigen ab und gibt
    /// ihre Ressourcen frei; <see cref="Clear"/> gibt alles frei. Die Platte wird nie auf dem UI-Thread gelesen. Fehler (gesperrt, fehlt,
    /// Lesefehler, kaputtes Bild) erscheinen als Meldung über dem Inhalt (<see cref="Message"/>), nie als Ausnahme.
    /// </summary>
    public partial class ViewerView : UserControl
    {
        const int HeadLength = 8192;
        /// <summary>Längere Bildseiten werden beim Dekodieren auf diese Größe verkleinert (Speicher).</summary>
        public const int MaxDecodeSide = 4096;
        /// <summary>Ohne erkannten Bildkopf (z. B. Taste 3 auf einer großen Binärdatei) wird nur bis zu dieser Dateigröße dekodiert.</summary>
        internal const long MaxUnknownImageBytes = 64L << 20;
        /// <summary>Größte Bilddatei, die dekodiert wird (der Dekodierer liest sie ganz in den Speicher).</summary>
        internal const long MaxImageBytes = 256L << 20;
        /// <summary>Größtes Bild in Bildpunkten (manche Formate werden vor dem Verkleinern in voller Größe dekodiert: 4 Byte je Bildpunkt).</summary>
        internal const long MaxImagePixels = 150_000_000;
        /// <summary>So viele Bilder werden höchstens gleichzeitig dekodiert (alle Betrachter und Schnellansichten zusammen).</summary>
        static readonly SemaphoreSlim DecodeSlots = new(2, 2);
        const double ZoomStep = 1.25, MinZoom = 0.02, MaxZoom = 32;
        static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

        /// <summary>Was zur gezeigten Datei gehört; nach einem Wechsel verworfen (Laufendes bricht ab, Freigaben folgen).</summary>
        sealed class Shown
        {
            public required string Path, Name;
            public required Func<Stream> Open;
            public readonly CancellationTokenSource Cts = new();
            public CancellationTokenRegistration Outer;
            public bool HeadRead;
            public Encoding Encoding = Encoding.UTF8;
            public long Length;
            public ViewerKind? Mode;
            public TextPager? Text;
            public Task? Index;
            public Task<HexPager>? Hex;
            public Task<Decoded>? Image;
            public long TextTop, HexTop, DocTop;   // Bildlaufstand je Art
            // Dokumenttext (PDF/.docx aus einem Suchergebnis): UTF-8, Seiten getrennt; eigener Zeilenindex
            public byte[]? Document;
            public int DocumentPages;
            public bool ReadingDocument;
            public TextPager? Doc;
            public Task? DocIndex;

            public CancellationToken Token => Cts.Token;
        }

        /// <summary>Das dekodierte (ggf. verkleinerte) Bild und seine Originalgröße.</summary>
        internal sealed record Decoded(Bitmap Bitmap, PixelSize Original);

        sealed class PagerLines(TextPager pager) : ILineSource
        {
            public long Count => pager.KnownLines;
            public IReadOnlyList<string> Read(long first, int count) => pager.ReadLines(first, count);
        }

        sealed class HexLines(HexPager pager) : ILineSource
        {
            public long Count => (pager.Length + HexPager.BytesPerRow - 1) / HexPager.BytesPerRow;
            public IReadOnlyList<string> Read(long first, int count) => pager.ReadRows(first, count);
        }

        readonly DispatcherTimer _poll = new() { Interval = PollInterval };
        IFileSystem? _fs;
        Shown? _s;
        CancellationTokenSource? _find;
        double _zoom = 1;
        bool _fit = true;

        public ViewerView()
        {
            InitializeComponent();
            _poll.Tick += (_, _) => OnPoll();
            TextView.ReadFailed += e =>
            {
                if (_s is { } s) Fail(s, e);
            };
            ImageArea.SizeChanged += (_, _) =>
            {
                if (_fit) ApplyZoom();
            };
            // Strg+Mausrad (Mac: Cmd) zoomt das Bild, statt zu blättern
            ImageArea.AddHandler(PointerWheelChangedEvent, (_, e) =>
            {
                if ((e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || e.Delta.Y == 0) return;
                if (e.Delta.Y > 0) ZoomIn(); else ZoomOut();
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            ImageArea.AddHandler(PointerPressedEvent, (_, _) => ImageArea.Focus(NavigationMethod.Pointer), RoutingStrategies.Tunnel);
        }

        /// <summary>Dateisystem zum Lesen; einmal vor dem ersten <see cref="ShowAsync"/>.</summary>
        public void Init(IFileSystem fs) => _fs = fs;

        /// <summary>Die gezeigte Datei (null = keine).</summary>
        public string? Path => _s?.Path;

        /// <summary>Gezeigte Art; null, solange der Anfang der Datei noch nicht gelesen ist (oder nicht lesbar war).</summary>
        public ViewerKind? Mode => _s?.Mode;

        /// <summary>Meldung über dem Inhalt (übersetzt); null = keine.</summary>
        public string? Message { get; private set; }

        /// <summary>Text der Statuszeile: Art, Kodierung, Zeilen bzw. Index-Fortschritt, Größe, Zoom.</summary>
        public string Status => StatusText.Text ?? "";

        /// <summary>Der Zeilenindex der Textansicht ist fertig.</summary>
        public bool IndexComplete => _s is { } s && PagerOf(s)?.IndexComplete == true;

        /// <summary>Text oder Dokumenttext: Zeilen mit Index, Suchen geht.</summary>
        static bool IsText(ViewerKind? mode) => mode is ViewerKind.Text or ViewerKind.Document;

        /// <summary>Der Zeilenindex der gezeigten Art (Text der Datei bzw. Dokumenttext); null bei Hex und Bild.</summary>
        static TextPager? PagerOf(Shown s) => s.Mode switch
        {
            ViewerKind.Document => s.Doc,
            ViewerKind.Text => s.Text,
            _ => null,
        };

        /// <summary>Der laufende bzw. letzte Indexlauf der gezeigten Art.</summary>
        static Task? IndexOf(Shown s) => s.Mode == ViewerKind.Document ? s.DocIndex : s.Index;

        /// <summary>Ein Bild wird gezeigt.</summary>
        public bool HasImage => Picture.Source != null;

        /// <summary>Zoom des Bildes (1 = ein Bildpunkt des dekodierten Bildes je Einheit).</summary>
        public double Zoom => _zoom;

        /// <summary>Das Bild ist ins Fenster eingepasst (nie größer als 100 %); folgt der Fenstergröße.</summary>
        public bool ZoomFits => _fit;

        /// <summary>Zeilenumbruch in Text und Hex.</summary>
        public bool Wrap
        {
            get => TextView.Wrap;
            set
            {
                TextView.Wrap = value;
                UpdateStatus();
            }
        }

        /// <summary>
        /// Zeigt die Datei: Anfang im Hintergrund lesen, Art und Kodierung erraten, die Art laden. Bricht das Laden der vorigen Datei ab und
        /// gibt sie frei. Fertig, sobald die Art geladen ist (der Textindex läuft dann weiter), gescheitert (Meldung), abgebrochen
        /// (<paramref name="ct"/>) oder von einer anderen Datei abgelöst. Ein Abbruch über <paramref name="ct"/> wirkt sofort (auch wenn das
        /// Lesen im Hintergrund noch hängt) und beendet auch Index und Dekodieren; die Statuszeile meldet danach nichts mehr als „wird gelesen“
        /// – vor dem Lesen des Anfangs Abgebrochenes bleibt leer. Wirft nicht. <paramref name="documentPages"/> (aus einem Suchergebnis): eine
        /// PDF bzw. .docx erscheint als ihr gelesener Text (<see cref="ViewerKind.Document"/>, Seiten getrennt durch „— Seite {0} —“), gelesen auf
        /// dem Thread-Pool (F16); liefert er nichts, wie sonst.
        /// </summary>
        public async Task ShowAsync(string path, CancellationToken ct,
            Func<string, CancellationToken, Task<IReadOnlyList<string>?>>? documentPages = null)
        {
            IFileSystem fs = _fs ?? throw new InvalidOperationException("ViewerView.Init fehlt");
            Release();
            var s = new Shown { Path = path, Name = FsPath.Name(path), Open = () => fs.OpenRead(path) };
            s.Outer = ct.Register(() => s.Cts.Cancel());
            _s = s;
            SetMessage(null);
            ShowArea(null);
            UpdateStatus();
            try
            {
                (byte[] head, long length) = await Task.Run(() => ReadHead(s.Open), s.Token).WaitAsync(s.Token);
                if (!IsCurrent(s)) return;
                s.Token.ThrowIfCancellationRequested();
                s.HeadRead = true;
                s.Length = length;
                s.Encoding = EncodingDetector.Detect(head);
                if (documentPages != null && ViewerOptions.IsDocument(s.Name) && await ReadDocumentAsync(s, documentPages))
                {
                    await LoadModeAsync(s, ViewerKind.Document);
                    return;
                }
                if (!IsCurrent(s)) return;
                await LoadModeAsync(s, ViewerKinds.Guess(s.Name, head));
            }
            catch (OperationCanceledException)
            {
                if (IsCurrent(s)) UpdateStatus();
            }
            catch (Exception e)
            {
                if (IsCurrent(s)) Fail(s, e);
            }
        }

        /// <summary>
        /// Liest den Dokumenttext (Index bzw. Leseprozess, auf dem Thread-Pool) und legt ihn als UTF-8 ab; true, wenn es Text gibt. Scheitert das
        /// Lesen, zeigt der Betrachter die Datei wie sonst (kein Fehler).
        /// </summary>
        async Task<bool> ReadDocumentAsync(Shown s, Func<string, CancellationToken, Task<IReadOnlyList<string>?>> documentPages)
        {
            s.ReadingDocument = true;
            UpdateStatus();
            try
            {
                string path = s.Path;
                CancellationToken token = s.Token;
                (byte[]? bytes, int pages) = await Task.Run(async () =>
                {
                    IReadOnlyList<string>? read = await documentPages(path, token).ConfigureAwait(false);
                    return read is { Count: > 0 } ? (Encoding.UTF8.GetBytes(DocumentText(read)), read.Count) : ((byte[]?)null, 0);
                }, token).WaitAsync(token);
                if (bytes == null || !IsCurrent(s)) return false;
                s.Document = bytes;
                s.DocumentPages = pages;
                return true;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Trace.TraceWarning(@"Betrachter: Dokumenttext von " + s.Path + @": " + e.Message);
                return false;
            }
            finally
            {
                s.ReadingDocument = false;
            }
        }

        /// <summary>Die Seiten untereinander, getrennt durch eine Zeile „— Seite {n} —“ vor jeder weiteren Seite.</summary>
        internal static string DocumentText(IReadOnlyList<string> pages)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < pages.Count; i++)
            {
                if (i > 0) sb.Append('\n').Append(L.F("— Seite {0} —", i + 1)).Append('\n');
                sb.Append((pages[i] ?? "").TrimEnd('\r', '\n'));
            }
            return sb.ToString();
        }

        /// <summary>Schaltet die Art um (1/2/3 im Fenster); erst, wenn der Anfang der Datei gelesen ist. Dokumenttext nur, wenn es ihn gibt.</summary>
        public Task SetModeAsync(ViewerKind kind)
        {
            if (_s is not { HeadRead: true } s || s.Mode == kind) return Task.CompletedTask;
            if (kind == ViewerKind.Document && s.Document == null) return Task.CompletedTask;
            return LoadModeAsync(s, kind);
        }

        /// <summary>
        /// Sucht <paramref name="text"/> (ohne Groß-/Kleinschreibung) in der Textansicht ab der obersten sichtbaren Zeile, mit
        /// <paramref name="next"/> ab der Zeile nach dem letzten Treffer; ein Treffer wird hervorgehoben und ins Bild geblättert. Liefert
        /// null bei Treffer (oder abgebrochen), sonst den Hinweis für den Nutzer (übersetzt). Wirft nicht.
        /// </summary>
        public async Task<string?> FindAsync(string text, bool next)
        {
            if (_s is not { } s || !IsText(s.Mode) || PagerOf(s) is not { } pager) return L.T("Suchen geht nur in der Textansicht (1).");
            if (text.Length == 0) return null;
            ViewerKind mode = s.Mode!.Value;
            long from = next && TextView.HighlightLine >= 0 ? TextView.HighlightLine + 1 : TextView.TopLine;
            // Index abgebrochen oder gescheitert: neu beginnen, sonst wartet die Suche vergeblich
            if (IndexOf(s) is { IsCompleted: true } && !pager.IndexComplete) StartIndex(s);
            _find?.Cancel();
            var find = CancellationTokenSource.CreateLinkedTokenSource(s.Token);
            _find = find;
            try
            {
                long? hit = await pager.FindAsync(text, from, matchCase: false, find.Token);
                if (!IsCurrent(s) || s.Mode != mode || find.IsCancellationRequested) return null;
                if (hit is not { } line) return L.F("„{0}“ nicht gefunden", text);
                TextView.Highlight(line, text);
                return null;
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { return null; }
            catch (Exception e)
            {
                // Lesefehler oder kein Index (der Fehler des Index steht schon als Meldung da)
                return L.F("Suche nicht möglich: {0}", e.Message);
            }
            finally
            {
                if (ReferenceEquals(_find, find)) _find = null;
                find.Dispose();
            }
        }

        public void ZoomIn() => SetZoom(_zoom * ZoomStep);

        public void ZoomOut() => SetZoom(_zoom / ZoomStep);

        /// <summary>Wieder einpassen (Taste 0).</summary>
        public void ZoomFit()
        {
            if (!HasImage) return;
            _fit = true;
            ApplyZoom();
        }

        /// <summary>Tastaturfokus auf den Inhalt (Text/Hex oder Bild).</summary>
        public void FocusContent()
        {
            if (ImageArea.IsVisible) ImageArea.Focus(NavigationMethod.Tab);
            else TextView.Focus(NavigationMethod.Tab);
        }

        /// <summary>Gibt die gezeigte Datei frei (laufendes Lesen bricht ab) und leert die Anzeige.</summary>
        public void Clear()
        {
            Release();
            SetMessage(null);
            ShowArea(null);
            UpdateStatus();
        }

        // ---- Laden ----

        bool IsCurrent(Shown s) => ReferenceEquals(_s, s);

        static (byte[] Head, long Length) ReadHead(Func<Stream> open)
        {
            using Stream st = open();
            var head = new byte[HeadLength];
            int got = 0;
            while (got < head.Length)
            {
                int n = st.Read(head, got, head.Length - got);
                if (n <= 0) break;
                got += n;
            }
            Array.Resize(ref head, got);
            return (head, st.Length);
        }

        /// <summary>Lädt die Art (Hex-Seiten und Bild je Datei nur einmal, ein gescheiterter Versuch wird wiederholt). Wirft nicht.</summary>
        async Task LoadModeAsync(Shown s, ViewerKind kind)
        {
            RememberTop(s);
            s.Mode = kind;
            SetMessage(null);
            TextView.SetSource(null);
            Picture.Source = null;
            ShowArea(kind);
            UpdateStatus();
            try
            {
                switch (kind)
                {
                    case ViewerKind.Text:
                        if (s.Text == null)
                        {
                            s.Text = new TextPager(s.Open, s.Encoding);
                            StartIndex(s);
                        }
                        TextView.SetSource(new PagerLines(s.Text), s.TextTop);
                        break;
                    case ViewerKind.Document:
                        if (s.Doc == null)
                        {
                            byte[] doc = s.Document!;
                            s.Doc = new TextPager(() => new MemoryStream(doc, writable: false), Encoding.UTF8);
                            StartIndex(s);
                        }
                        TextView.SetSource(new PagerLines(s.Doc), s.DocTop);
                        break;
                    case ViewerKind.Hex:
                        if (s.Hex is { IsFaulted: true } or { IsCanceled: true }) s.Hex = null;
                        s.Hex ??= Task.Run(() => new HexPager(s.Open), s.Token);
                        HexPager hex = await s.Hex.WaitAsync(s.Token);
                        if (!IsCurrent(s) || s.Mode != kind) return;
                        TextView.SetSource(new HexLines(hex), s.HexTop);
                        break;
                    case ViewerKind.Image:
                        if (s.Image is { IsFaulted: true } or { IsCanceled: true }) s.Image = null;
                        s.Image ??= DecodeAsync(s.Open, s.Token);
                        Decoded image = await s.Image.WaitAsync(s.Token);
                        if (!IsCurrent(s) || s.Mode != kind) return;
                        Picture.Source = image.Bitmap;
                        _fit = true;
                        ApplyZoom();
                        break;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (IsCurrent(s) && s.Mode == kind) Fail(s, e);
            }
            if (IsCurrent(s)) UpdateStatus();
        }

        void RememberTop(Shown s)
        {
            if (s.Mode == ViewerKind.Text) s.TextTop = TextView.TopLine;
            else if (s.Mode == ViewerKind.Hex) s.HexTop = TextView.TopLine;
            else if (s.Mode == ViewerKind.Document) s.DocTop = TextView.TopLine;
        }

        /// <summary>Zeilenindex der gezeigten Art (Text der Datei bzw. Dokumenttext) im Hintergrund.</summary>
        void StartIndex(Shown s)
        {
            Task index = PagerOf(s)!.IndexAsync(null, s.Token);
            if (s.Mode == ViewerKind.Document) s.DocIndex = index;
            else s.Index = index;
            _poll.Start();
            _ = WatchIndexAsync(s, index);
        }

        async Task WatchIndexAsync(Shown s, Task index)
        {
            try
            {
                await index;
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
            catch (Exception e)
            {
                if (IsCurrent(s) && IsText(s.Mode)) Fail(s, e);
            }
            if (!IsCurrent(s)) return;
            if (IsText(s.Mode)) TextView.Refresh();
            UpdateStatus();
        }

        /// <summary>Während der Index läuft: neue Zeilen zeigen, Fortschritt in der Statuszeile.</summary>
        void OnPoll()
        {
            if (_s is not { } s || IndexOf(s) is not { IsCompleted: false })
            {
                _poll.Stop();
                return;
            }
            if (IsText(s.Mode)) TextView.Refresh();
            UpdateStatus();
        }

        /// <summary>
        /// Bild im Hintergrund dekodieren, höchstens <c>DecodeSlots</c> zugleich: wer beim schnellen Blättern wartet, entfällt mit
        /// <paramref name="ct"/>, ohne einen Thread zu belegen.
        /// </summary>
        static async Task<Decoded> DecodeAsync(Func<Stream> open, CancellationToken ct)
        {
            await DecodeSlots.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                return await Task.Run(() => Decode(open, ct), ct).ConfigureAwait(false);
            }
            finally { DecodeSlots.Release(); }
        }

        /// <summary>
        /// Dekodiert das Bild; ist eine Seite länger als <see cref="MaxDecodeSide"/>, gleich verkleinert. Vorher wird der Speicher begrenzt
        /// (<see cref="InvalidDataException"/> mit übersetzter Meldung): ohne erkannten Bildkopf nur bis <paramref name="maxUnknownBytes"/>,
        /// sonst bis <paramref name="maxBytes"/> Dateigröße (der Dekodierer liest die Datei ganz in den Speicher; ein nicht suchbarer
        /// Datenstrom wird nur bis dahin kopiert) und <see cref="MaxImagePixels"/> Bildpunkte (manche Formate werden vor dem Verkleinern ganz
        /// dekodiert). Abbruch wird vor dem Öffnen, beim Kopieren und vor dem Dekodieren geprüft.
        /// </summary>
        internal static Decoded Decode(Func<Stream> open, CancellationToken ct, long maxBytes = MaxImageBytes, long maxUnknownBytes = MaxUnknownImageBytes)
        {
            ct.ThrowIfCancellationRequested();
            using Stream file = open();
            Stream data = file;
            MemoryStream? copy = null;
            if (!file.CanSeek)
            {
                copy = new MemoryStream();
                CopyAtMost(file, copy, maxBytes, ct);
                copy.Position = 0;
                data = copy;
            }
            using (copy)
            {
                long length = data.Length;
                bool known = ImageHeader.TryReadSize(data, out int w, out int h);
                data.Position = 0;
                if (!known && length > maxUnknownBytes) throw new InvalidDataException(L.T("Kein unterstütztes Bildformat"));
                if (length > maxBytes) throw TooLarge(maxBytes);
                if (known && (long)w * h > MaxImagePixels)
                    throw new InvalidDataException(L.F("Bild zu groß zum Anzeigen ({0} × {1} Bildpunkte)", w, h));
                ct.ThrowIfCancellationRequested();
                Bitmap bitmap = !known || Math.Max(w, h) <= MaxDecodeSide ? new Bitmap(data)
                    : w >= h ? Bitmap.DecodeToWidth(data, MaxDecodeSide, BitmapInterpolationMode.HighQuality)
                    : Bitmap.DecodeToHeight(data, MaxDecodeSide, BitmapInterpolationMode.HighQuality);
                return new Decoded(bitmap, known ? new PixelSize(w, h) : bitmap.PixelSize);
            }
        }

        static void CopyAtMost(Stream from, Stream to, long max, CancellationToken ct)
        {
            var buffer = new byte[81920];
            long total = 0;
            int n;
            while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                total += n;
                if (total > max) throw TooLarge(max);
                to.Write(buffer, 0, n);
            }
        }

        static InvalidDataException TooLarge(long maxBytes)
            => new(L.F("Bild zu groß zum Anzeigen (über {0})", Format.Size(maxBytes, FileColumns.Culture)));

        /// <summary>Gibt die gezeigte Datei frei: Laufendes bricht ab, Index und Bild werden freigegeben (ein Bild auch, wenn es erst später fertig wird).</summary>
        void Release()
        {
            _find?.Cancel();
            if (_s is not { } s) return;
            _s = null;
            _poll.Stop();
            TextView.SetSource(null);
            Picture.Source = null;
            s.Outer.Dispose();
            s.Cts.Cancel();
            s.Text?.Dispose();
            s.Doc?.Dispose();
            s.Image?.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) t.Result.Bitmap.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        // ---- Anzeige ----

        void Fail(Shown s, Exception e)
        {
            if (e is not (IOException or UnauthorizedAccessException or InvalidDataException)) Trace.TraceError("Betrachter: " + s.Path + ": " + e);
            SetMessage(L.F("{0} lässt sich nicht anzeigen: {1}", s.Name, e.Message));
            UpdateStatus();
        }

        void SetMessage(string? text)
        {
            Message = text;
            MessageText.Text = text;
            MessageBar.IsVisible = text != null;
        }

        /// <summary>Text/Hex oder Bild sichtbar; null = noch nichts (Text-Fläche leer).</summary>
        void ShowArea(ViewerKind? kind)
        {
            bool image = kind == ViewerKind.Image;
            bool hadFocus = IsKeyboardFocusWithin;
            ImageArea.IsVisible = image;
            TextView.IsVisible = !image;
            if (hadFocus && !IsKeyboardFocusWithin) FocusContent();
        }

        void SetZoom(double zoom)
        {
            if (!HasImage) return;
            _fit = false;
            _zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
            ApplyZoom();
        }

        void ApplyZoom()
        {
            if (Picture.Source is not Bitmap b || b.Size.Width <= 0 || b.Size.Height <= 0) return;
            Size image = b.Size;
            if (_fit)
            {
                Size view = ImageArea.Bounds.Size;
                _zoom = view.Width > 0 && view.Height > 0 ? Math.Min(1, Math.Min(view.Width / image.Width, view.Height / image.Height)) : 1;
            }
            Picture.Width = image.Width * _zoom;
            Picture.Height = image.Height * _zoom;
            UpdateStatus();
        }

        void UpdateStatus() => StatusText.Text = StatusFor(_s);

        /// <summary>Zeilen bzw. Fortschritt des Zeilenindex.</summary>
        static string LinesText(TextPager t, Task? index, System.Globalization.CultureInfo culture)
        {
            string lines = t.KnownLines.ToString("N0", culture);
            return t.IndexComplete ? L.F("{0} Zeilen", lines)
                : index is { IsCompleted: false } ? L.F("Index: {0} Zeilen …", lines)
                : L.F("{0} Zeilen (Index unvollständig)", lines);
        }

        string StatusFor(Shown? s)
        {
            if (s == null) return "";
            if (!s.HeadRead) return Message == null && !s.Token.IsCancellationRequested ? L.T("Wird gelesen …") : "";
            if (s.ReadingDocument && s.Mode == null) return L.T("Dokumenttext wird gelesen …");
            var culture = FileColumns.Culture;
            var parts = new List<string>();
            switch (s.Mode)
            {
                case ViewerKind.Text:
                    parts.Add(L.T("Text"));
                    parts.Add(EncodingName(s.Encoding));
                    if (s.Text is { } t) parts.Add(LinesText(t, s.Index, culture));
                    break;
                case ViewerKind.Document:
                    parts.Add(L.T("Dokumenttext"));
                    parts.Add(s.DocumentPages == 1 ? L.T("1 Seite") : L.F("{0} Seiten", s.DocumentPages.ToString("N0", culture)));
                    if (s.Doc is { } d) parts.Add(LinesText(d, s.DocIndex, culture));
                    break;
                case ViewerKind.Hex:
                    parts.Add(L.T("Hex"));
                    parts.Add(L.F("{0} Bytes", s.Length.ToString("N0", culture)));
                    break;
                case ViewerKind.Image:
                    parts.Add(L.T("Bild"));
                    if (s.Image is { IsCompletedSuccessfully: true } img && Picture.Source is Bitmap b)
                    {
                        PixelSize o = img.Result.Original;
                        parts.Add(o.Width.ToString(culture) + " × " + o.Height.ToString(culture));
                        double percent = _zoom * b.PixelSize.Width / Math.Max(1, o.Width) * 100;
                        parts.Add(Math.Round(percent).ToString(culture) + " %");
                    }
                    break;
            }
            if (Wrap && s.Mode != ViewerKind.Image) parts.Add(L.T("Umbruch"));
            return string.Join(" · ", parts);
        }

        static string EncodingName(Encoding e) => e.CodePage switch
        {
            65001 => "UTF-8",
            1200 => "UTF-16 LE",
            1201 => "UTF-16 BE",
            1252 => "Windows-1252",
            _ => e.WebName,
        };
    }
}
