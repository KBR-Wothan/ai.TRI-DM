using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aitri
{
    /// <summary>
    /// Eine Datei im Ordner der eigenen Übersichten. <see cref="File"/>: der Dateiname (ohne Ordner). <see cref="Def"/> null und
    /// <see cref="Error"/> gesetzt: die Datei ist nicht lesbar (kaputtes JSON, falscher Typ, kein Name, Zugriff verweigert) – sie lässt sich
    /// trotzdem löschen (<see cref="OverviewStore.Delete"/> mit dem Dateinamen). <see cref="ChangedUtc"/>: Änderungszeit der Datei beim Lesen,
    /// der Stand für <c>expectedChangedUtc</c> von <see cref="OverviewStore.Save"/> und <see cref="OverviewStore.Delete"/>.
    /// </summary>
    public sealed record StoredOverview(string File, OverviewDef? Def, string? Error, DateTime ChangedUtc);

    /// <summary>Art einer Änderung im Verlauf der eigenen Übersichten.</summary>
    public enum OverviewChangeKind { Created, Changed, Renamed, Deleted }

    /// <summary>
    /// Ein Eintrag des Verlaufs (ohne Inhalte und ohne Pfade). <see cref="OldName"/>: bei Umbenennen der frühere Name.
    /// <see cref="Origin"/>: wer geändert hat (z. B. „Fenster“ oder „MCP“). <see cref="Undone"/>: durch Rückgängig zurückgenommen.
    /// </summary>
    public sealed record OverviewChange(Guid Id, DateTime Utc, OverviewChangeKind Kind, string Name, string? OldName, string Origin, bool Undone);

    /// <summary>
    /// Speicher der eigenen Übersichten im Einstellungsort (Konzept Stand 5, Abschnitt 5.5): <c>&lt;Einstellungsort&gt;\Übersichten</c>, je Übersicht
    /// eine eingerückte JSON-Datei (UTF-8 ohne BOM, ohne Pfade). Mehrere Prozesse (Fenster, Infobereich) dürfen gleichzeitig ändern: jede
    /// Änderung läuft unter der Sperre <c>.verlauf\lock</c>, wird atomar geschrieben (<c>.tmp</c> + Umbenennen) und im Verlauf
    /// (<c>.verlauf\verlauf.jsonl</c>, eine Zeile je Änderung, die vorige Fassung als <c>.verlauf\&lt;Id&gt;.json</c>) festgehalten, damit
    /// <see cref="UndoLast"/> sie zurücknehmen kann. Nichts wird still überschrieben: wer eine Übersicht ändert, die inzwischen anders geändert
    /// wurde, bekommt eine <see cref="IOException"/> (alle Ablehnungen sind übersetzte, anzeigbare <see cref="IOException"/>s).
    /// Nicht auf dem UI-Thread aufrufen (Dateizugriffe, Sperre, Papierkorb).
    /// </summary>
    public sealed class OverviewStore
    {
        public const string FolderName = @"Übersichten", HistoryFolder = @".verlauf";
        public const int KeepHistory = 200;

        const string JournalFile = @"verlauf.jsonl", LockFile = @"lock", Extension = @".json";
        const int MaxFileStem = 100;
        /// <summary>So lange bleibt eine Kopie ohne Verlaufszeile liegen, bevor sie als Rest eines abgebrochenen Vorgangs gilt.</summary>
        static readonly TimeSpan OrphanAge = TimeSpan.FromDays(7);
        static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(15);
        static readonly UTF8Encoding Utf8 = new(false);

        static readonly JsonSerializerOptions JournalOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        readonly IShell? _shell;
        readonly Func<DateTime> _utcNow;
        readonly string _historyDir;

        /// <summary>Was <see cref="LoadAll"/> und eigene Schreibvorgänge zuletzt von einer Datei gesehen haben (Zeit und Inhalts-Hash).</summary>
        readonly ConcurrentDictionary<string, (DateTime Changed, string Hash)> _seen = new(StringComparer.OrdinalIgnoreCase);

        public OverviewStore(string settingsDir, IShell? shell, Func<DateTime>? utcNow = null)
        {
            ArgumentException.ThrowIfNullOrEmpty(settingsDir);
            Dir = Path.Combine(settingsDir, FolderName);
            _historyDir = Path.Combine(Dir, HistoryFolder);
            _shell = shell;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>Der Ordner der Übersichten (<c>&lt;Einstellungsort&gt;\Übersichten</c>); er wird erst beim ersten Speichern angelegt.</summary>
        public string Dir { get; }

        // ---------- Dateiname, JSON ----------

        /// <summary>
        /// Dateiname zu einem Namen: unzulässige Zeichen (<c>&lt; &gt; : " / \ | ? *</c>, Steuerzeichen) → „_“, ein reservierter Gerätename
        /// (CON, PRN, AUX, NUL, COM1–9, LPT1–9, auch mit Endung) bekommt ein „_“ davor, höchstens 100 Zeichen, nachgestellte Punkte und
        /// Leerzeichen → „_“, dann „.json“. Nie leer.
        /// </summary>
        public static string FileNameFor(string name)
        {
            ArgumentNullException.ThrowIfNull(name);
            var sb = new StringBuilder(name.Length + 1);
            foreach (char c in name)
            {
                bool bad = c is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' || char.IsControl(c)
                    || CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                        or UnicodeCategory.PrivateUse;
                sb.Append(bad ? '_' : c);
            }
            if (sb.Length == 0) sb.Append('_');
            if (IsReservedDevice(sb.ToString())) sb.Insert(0, '_');
            if (sb.Length > MaxFileStem)
            {
                int cut = MaxFileStem;
                if (char.IsHighSurrogate(sb[cut - 1])) cut--;   // kein halbes Zeichen
                sb.Length = cut;
            }
            for (int i = sb.Length - 1; i >= 0 && (sb[i] is '.' or ' '); i--) sb[i] = '_';
            return sb + Extension;
        }

        static bool IsReservedDevice(string stem)
        {
            int dot = stem.IndexOf('.');
            string head = (dot < 0 ? stem : stem[..dot]).TrimEnd(' ');
            if (head.Length == 3)
                return head.Equals(@"CON", StringComparison.OrdinalIgnoreCase) || head.Equals(@"PRN", StringComparison.OrdinalIgnoreCase)
                    || head.Equals(@"AUX", StringComparison.OrdinalIgnoreCase) || head.Equals(@"NUL", StringComparison.OrdinalIgnoreCase);
            if (head.Length != 4) return false;
            return (head.StartsWith(@"COM", StringComparison.OrdinalIgnoreCase) || head.StartsWith(@"LPT", StringComparison.OrdinalIgnoreCase))
                && (head[3] is >= '0' and <= '9' or '¹' or '²' or '³');
        }

        /// <summary>Die Beschreibung als JSON-Text (eingerückt, englische Schlüssel, siehe <see cref="OverviewDef.JsonOptions"/>).</summary>
        public static string Serialize(OverviewDef d)
        {
            ArgumentNullException.ThrowIfNull(d);
            return JsonSerializer.Serialize(d, OverviewDef.JsonOptions);
        }

        /// <summary>
        /// Liest eine Beschreibung. Null und <paramref name="error"/> (übersetzt) bei kaputtem JSON, falschem Typ eines Werts (z. B. ein Text
        /// statt einer Zahl) oder anderem, was sich nicht lesen lässt – nie eine Ausnahme.
        /// </summary>
        public static OverviewDef? Parse(string json, out string? error)
        {
            error = null;
            try
            {
                OverviewDef? d = JsonSerializer.Deserialize<OverviewDef>(json ?? "", OverviewDef.JsonOptions);
                if (d != null) return d;
                error = L.T("Die Datei enthält keine Übersicht.");
            }
            catch (JsonException e)
            {
                error = string.IsNullOrEmpty(e.Path) || e.Path == @"$" ? L.T("Die Datei ist keine gültige Übersicht (JSON nicht lesbar).")
                    : L.F("Die Datei ist keine gültige Übersicht (bei ‚{0}‘).", e.Path);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // z. B. FormatException/OverflowException (1e400 in einer Textliste) oder ein Typ, den der Leser nicht kennt
                error = L.T("Die Datei ist keine gültige Übersicht.");
            }
            return null;
        }

        // ---------- Lesen ----------

        /// <summary>Eine Datei im Ordner, mit dem, was beim Lesen davon zu sehen war.</summary>
        sealed record Item(string Leaf, string Path, byte[]? Bytes, string? Hash, DateTime Changed, OverviewDef? Def, string? Error)
        {
            /// <summary>Anzeigename: der Name der Übersicht, bei nicht lesbaren Dateien der Dateiname ohne Endung.</summary>
            public string Label => Def?.Name.Trim() ?? System.IO.Path.GetFileNameWithoutExtension(Leaf);
        }

        static string HashOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

        static string TextOf(byte[] bytes)
        {
            int skip = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;   // von Hand gespeicherte Dateien
            return Utf8.GetString(bytes, skip, bytes.Length - skip);
        }

        static byte[] ReadShared(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var ms = new MemoryStream();
            fs.CopyTo(ms);
            return ms.ToArray();
        }

        /// <summary>Ein liegen gebliebener Zwischenstand dieses Speichers: <c>&lt;Name&gt;.json.tmp</c> oder <c>verlauf.jsonl.tmp</c> (genau dieses Ende, keine Platzhalter).</summary>
        static bool IsOwnTemp(string leaf) => leaf.EndsWith(Extension + @".tmp", StringComparison.OrdinalIgnoreCase) || leaf.Equals(JournalFile + @".tmp", StringComparison.OrdinalIgnoreCase);

        static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        static void TryMove(string from, string to)
        {
            try { File.Move(from, to); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        /// <summary>Hat die Datei noch genau diesen Inhalt (Hash)? Nicht lesbar oder weg: nein.</summary>
        static bool FileIs(string path, string? hash)
        {
            try { return hash != null && File.Exists(path) && HashOf(ReadShared(path)) == hash; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }

        /// <summary>Test: ersetzt das Auflisten des Ordners (um einen Lesefehler nachzustellen).</summary>
        internal Func<string, IEnumerable<string>>? EnumerateFilesHook;

        /// <summary>Test: läuft in Save/Delete nach dem Ersetzen der Datei, vor der Verlaufszeile.</summary>
        internal Action? AfterReplaceHook;

        /// <summary>
        /// Liest den Ordner. <paramref name="strict"/>: ein Lesefehler beim Auflisten bricht mit einer übersetzten <see cref="IOException"/> ab (zum
        /// Schreiben: ohne die Liste ließe sich ein gleichnamiges Vorhandenes nicht erkennen); sonst gilt der Ordner als leer.
        /// </summary>
        List<Item> Scan(bool strict = false)
        {
            var items = new List<Item>();
            if (!Directory.Exists(Dir)) return items;
            List<string> paths;
            try { paths = (EnumerateFilesHook?.Invoke(Dir) ?? Directory.EnumerateFiles(Dir)).Where(p => p.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (strict) throw new IOException(L.T("Der Ordner der Übersichten lässt sich nicht lesen – es wurde nichts geändert."), e);
                return items;
            }
            foreach (string p in paths.OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
            {
                string leaf = Path.GetFileName(p);
                try
                {
                    DateTime changed = File.GetLastWriteTimeUtc(p);   // vor dem Lesen: eine Änderung dazwischen fällt später auf
                    byte[] bytes = ReadShared(p);
                    OverviewDef? def = Parse(TextOf(bytes), out string? err);
                    if (def != null && def.Name.Trim().Length == 0)
                    {
                        def = null;
                        err = L.T("Die Übersicht hat keinen Namen.");
                    }
                    items.Add(new Item(leaf, p, bytes, HashOf(bytes), changed, def, def == null ? err : null));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    items.Add(new Item(leaf, p, null, null, File.GetLastWriteTimeUtc(p), null, L.T("Die Datei lässt sich nicht lesen.")));
                }
            }
            return items;
        }

        /// <summary>
        /// Alle Übersichten im Ordner, nach Dateiname sortiert. Nicht lesbare Dateien kommen als Eintrag mit <see cref="StoredOverview.Error"/>
        /// (und ohne <see cref="StoredOverview.Def"/>) und lassen sich löschen; es gibt nie eine Ausnahme wegen des Inhalts.
        /// </summary>
        public IReadOnlyList<StoredOverview> LoadAll()
        {
            List<Item> items = Scan();
            foreach (Item i in items)
                if (i.Hash != null) _seen[i.Path] = (i.Changed, i.Hash);
            return items.Select(i => new StoredOverview(i.Leaf, i.Def, i.Error, i.Changed)).ToList();
        }

        // ---------- Schreiben ----------

        const string ConflictKey = @"Aitri.OverviewConflict";

        static IOException Conflict(string message)
        {
            var e = new IOException(message);
            e.Data[ConflictKey] = true;
            return e;
        }

        /// <summary>
        /// Ist <paramref name="e"/> die Ablehnung „inzwischen geändert“ bzw. „gibt es nicht mehr“ von <see cref="Save"/> oder
        /// <see cref="Delete"/>? Dann hilft Neu laden (das Formular bietet es an); andere Ablehnungen (Name vergeben, Datei gesperrt) nicht.
        /// </summary>
        public static bool IsConflict(Exception e) => e is IOException && e.Data[ConflictKey] is true;

        static IOException ChangedMeanwhile() => Conflict(L.T("Die Übersicht wurde inzwischen geändert (oder gelöscht) – neu laden und erneut ändern."));

        static IOException Similar() => new(L.T("Ein ähnlicher Name ist schon vergeben."));

        static IOException Gone() => Conflict(L.T("Die Übersicht gibt es nicht mehr – neu laden."));

        /// <summary>
        /// Stimmt die Datei noch mit dem Stand beim Öffnen überein? Verglichen wird genau die Zeit, die <see cref="StoredOverview.ChangedUtc"/>
        /// meldet; eine fehlende Datei (von einem anderen Prozess gelöscht) gilt als geändert. Eine Änderung im selben Zeitschritt
        /// erkennt der Inhalts-Hash, den dieser Speicher beim Laden (und beim eigenen Schreiben) gemerkt hat.
        /// </summary>
        void CheckExpected(Item item, DateTime? expected)
        {
            if (expected == null) return;
            if (!File.Exists(item.Path) || item.Changed != expected.Value) throw ChangedMeanwhile();
            if (item.Hash != null && _seen.TryGetValue(item.Path, out var seen) && seen.Changed == expected.Value && seen.Hash != item.Hash)
                throw ChangedMeanwhile();
        }

        static Item? Find(List<Item> items, string name)
        {
            string n = name.Trim();
            return items.FirstOrDefault(i => i.Def != null && string.Equals(i.Label, n, StringComparison.Ordinal))
                ?? items.FirstOrDefault(i => i.Def != null && string.Equals(i.Label, n, StringComparison.OrdinalIgnoreCase))
                ?? items.FirstOrDefault(i => string.Equals(i.Leaf, n, StringComparison.OrdinalIgnoreCase));
        }

        IDisposable Lock()
        {
            Directory.CreateDirectory(_historyDir);
            return FileLock.Acquire(Path.Combine(_historyDir, LockFile), LockTimeout);
        }

        /// <summary>
        /// Atomar schreiben: erst &lt;Datei&gt;.tmp (geleert), dann über das Ziel verschieben. <paramref name="overwrite"/> false: ein vorhandenes Ziel
        /// wird nie ersetzt (<see cref="IOException"/> „ähnlicher Name“), auch wenn es erst nach der Prüfung entstanden ist.
        /// </summary>
        static void WriteFileAtomic(string path, byte[] content, bool overwrite = true)
        {
            string tmp = path + @".tmp";
            try
            {
                using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(content);
                    fs.Flush(true);
                }
                File.Move(tmp, path, overwrite);
            }
            catch (IOException) when (!overwrite && File.Exists(path))
            {
                TryDelete(tmp);
                throw Similar();
            }
            catch
            {
                TryDelete(tmp);
                throw;
            }
        }

        /// <summary>
        /// Eine Übersichtsdatei atomar schreiben und Zeit und Hash merken. <paramref name="mustExceed"/>: die Zeit der Fassung davor – fiele die
        /// neue in denselben Zeitschritt, wird sie erkennbar später gesetzt, damit ein Fenster mit dem alten Stand die Änderung bemerkt.
        /// </summary>
        void WriteTracked(string path, byte[] content, DateTime? mustExceed = null, bool overwrite = true)
        {
            WriteFileAtomic(path, content, overwrite);
            // ab hier ist die Datei ersetzt: nichts davon darf scheitern lassen (die Kopie der vorigen Fassung wäre sonst verwaist)
            DateTime t = default;
            try
            {
                t = File.GetLastWriteTimeUtc(path);
                if (mustExceed != null && t <= mustExceed.Value)
                {
                    File.SetLastWriteTimeUtc(path, mustExceed.Value.AddMilliseconds(20));
                    t = File.GetLastWriteTimeUtc(path);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Zeit nicht anhebbar (Virenscanner hält die Datei): der Hash im Merker erkennt die Änderung trotzdem
            }
            _seen[path] = (t, HashOf(content));
        }

        string HistoryPath(Guid id) => Path.Combine(_historyDir, id.ToString(@"N") + Extension);

        // ---------- Verlauf (Datei) ----------

        sealed record Entry(OverviewChange Change, string File, string? OldFile, bool HasCopy, string? AfterHash);

        string JournalPath => Path.Combine(_historyDir, JournalFile);

        static IEnumerable<string> Lines(string path)
        {
            if (!File.Exists(path)) yield break;
            foreach (string raw in Utf8.GetString(ReadShared(path)).Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length > 0) yield return line;
            }
        }

        /// <summary>
        /// Liest den Verlauf, älteste Änderung zuerst. Zeilen, die sich nicht lesen lassen (z. B. halb geschrieben, von Hand zerstört), werden
        /// übersprungen. Ein Lesefehler der Datei selbst wird als <see cref="IOException"/> weitergegeben.
        /// </summary>
        List<Entry> ReadJournal() => ReadJournal(out _);

        /// <param name="skipped">Wie viele nicht leere Zeilen übersprungen wurden (0 = der Verlauf ist unversehrt lesbar).</param>
        List<Entry> ReadJournal(out int skipped)
        {
            var entries = new List<Entry>();
            var undone = new HashSet<Guid>();
            int bad = 0;
            foreach (string line in Lines(JournalPath))
            {
                try
                {
                    if (JsonNode.Parse(line) is not JsonObject o) { bad++; continue; }
                    if (o[@"undoes"] is JsonNode u)
                    {
                        if (Guid.TryParse(u.GetValue<string>(), out Guid target)) undone.Add(target); else bad++;
                        continue;
                    }
                    Guid id = Guid.Parse(o[@"id"]!.GetValue<string>());
                    var kind = Enum.Parse<OverviewChangeKind>(o[@"kind"]!.GetValue<string>());
                    if (!Enum.IsDefined(kind)) { bad++; continue; }
                    DateTime utc = DateTime.Parse(o[@"utc"]!.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).ToUniversalTime();
                    string file = o[@"file"]!.GetValue<string>();
                    if (file.Length == 0 || file != Path.GetFileName(file) || !file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) { bad++; continue; }   // nie ein Pfad
                    string? oldFile = o[@"oldFile"]?.GetValue<string>();
                    if (oldFile != null && (oldFile != Path.GetFileName(oldFile) || !oldFile.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))) { bad++; continue; }
                    entries.Add(new Entry(new OverviewChange(id, utc, kind, o[@"name"]?.GetValue<string>() ?? "", o[@"oldName"]?.GetValue<string>(),
                        o[@"origin"]?.GetValue<string>() ?? "", false), file, oldFile, o[@"copy"]?.GetValue<bool>() ?? false, o[@"hash"]?.GetValue<string>()));
                }
                catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or ArgumentException or NullReferenceException
                    or OverflowException)
                {
                    bad++;   // Zeile übersprungen
                }
            }
            skipped = bad;
            return entries.Select(e => undone.Contains(e.Change.Id) ? e with { Change = e.Change with { Undone = true } } : e).ToList();
        }

        void AppendJournal(JsonObject line)
        {
            string path = JournalPath;
            bool needsBreak = false;
            if (File.Exists(path))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > 0)
                {
                    fs.Seek(-1, SeekOrigin.End);
                    needsBreak = fs.ReadByte() != '\n';   // halb geschriebene letzte Zeile: neue Zeile beginnen
                }
            }
            using var w = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
            w.Write(Utf8.GetBytes((needsBreak ? "\n" : "") + line.ToJsonString(JournalOptions) + "\n"));
            w.Flush(true);
        }

        static Guid? IdOfLine(string line)
        {
            try
            {
                if (JsonNode.Parse(line) is not JsonObject o) return null;
                return Guid.TryParse((o[@"undoes"] ?? o[@"id"])?.GetValue<string>(), out Guid g) ? g : null;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return null; }
        }

        /// <summary>
        /// Aufräumen unter der Sperre: bei <paramref name="trim"/> den Verlauf über <see cref="KeepHistory"/> hinaus kürzen (die ältesten Einträge
        /// samt Kopien und Rücknahme-Zeilen); immer Kopien ohne Eintrag (ein Vorgang, der nicht fertig wurde) und liegen gebliebene .tmp
        /// löschen. Aufräumen ist nie ein Grund, eine Änderung abzulehnen.
        /// </summary>
        void Housekeeping(bool trim)
        {
            try
            {
                List<Entry> entries = ReadJournal(out int skipped);   // schlägt das Lesen fehl, wird nichts gelöscht
                if (trim && entries.Count > KeepHistory)
                {
                    List<Entry> drop = entries.Take(entries.Count - KeepHistory).ToList();
                    var dropIds = drop.Select(e => e.Change.Id).ToHashSet();
                    var keep = new StringBuilder();
                    foreach (string raw in Lines(JournalPath))
                        if (IdOfLine(raw) is not { } id || !dropIds.Contains(id)) keep.Append(raw).Append('\n');
                    WriteFileAtomic(JournalPath, Utf8.GetBytes(keep.ToString()));
                    foreach (Entry e in drop) TryDelete(HistoryPath(e.Change.Id));
                    entries = ReadJournal(out skipped);
                }
                // Kopien ohne Eintrag: nur wenn der Verlauf unversehrt und nicht leer gelesen wurde und nur nach OrphanAge - eine Kopie
                // kann die einzige Fassung sein (Absturz nach dem Ersetzen, vor der Verlaufszeile; zerstörter Verlauf)
                bool sweepCopies = skipped == 0 && entries.Count > 0;
                var known = entries.Select(e => e.Change.Id.ToString(@"N")).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (string f in Directory.EnumerateFiles(_historyDir))
                {
                    string leaf = Path.GetFileName(f), stem = Path.GetFileNameWithoutExtension(leaf);
                    if (IsOwnTemp(leaf)) TryDelete(f);
                    else if (sweepCopies && leaf.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(stem, @"N", out _) && !known.Contains(stem)
                        && DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > OrphanAge)
                        TryDelete(f);
                }
                if (!trim)
                    foreach (string f in Directory.EnumerateFiles(Dir))
                        if (IsOwnTemp(Path.GetFileName(f))) TryDelete(f);   // nur eigene, nie fremde .tmp-Dateien
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // siehe oben
            }
        }

        /// <summary>Eine Änderung festhalten: Zeile im Verlauf, danach kürzen.</summary>
        OverviewChange Commit(Guid id, OverviewChangeKind kind, string name, string? oldName, string origin, string file, string? oldFile, bool copy, string? hash)
        {
            DateTime utc = _utcNow().ToUniversalTime();
            var o = new JsonObject
            {
                [@"id"] = id.ToString(@"D"),
                [@"utc"] = utc.ToString(@"O", CultureInfo.InvariantCulture),
                [@"kind"] = kind.ToString(),
                [@"name"] = name,
            };
            if (oldName != null) o[@"oldName"] = oldName;
            o[@"origin"] = origin;
            o[@"file"] = file;
            if (oldFile != null) o[@"oldFile"] = oldFile;
            o[@"copy"] = copy;
            if (hash != null) o[@"hash"] = hash;
            AppendJournal(o);
            Housekeeping(trim: true);
            return new OverviewChange(id, utc, kind, name, oldName, origin, false);
        }

        // ---------- Speichern, Löschen ----------

        /// <summary>
        /// Legt eine Übersicht an (<paramref name="oldName"/> null) oder ändert die mit diesem Namen (auch umbenennen). Der Name ist ohne
        /// Beachtung von Groß- und Kleinschreibung eindeutig, auch nach <see cref="FileNameFor"/> (sonst „Ein ähnlicher Name ist schon
        /// vergeben.“). <paramref name="expectedChangedUtc"/>: <see cref="StoredOverview.ChangedUtc"/> beim Öffnen; weicht die Datei
        /// inzwischen ab oder ist sie weg, wird nichts geschrieben (<see cref="IOException"/> „Die Übersicht wurde inzwischen geändert …“).
        /// Null = nicht prüfen. Die vorige Fassung bleibt im Verlauf. Gibt den Verlaufseintrag zurück.
        /// </summary>
        public OverviewChange Save(OverviewDef def, string? oldName, string origin, DateTime? expectedChangedUtc)
        {
            ArgumentNullException.ThrowIfNull(def);
            ArgumentNullException.ThrowIfNull(origin);
            string name = def.Name.Trim();
            if (name.Length == 0) throw new ArgumentException(L.T("Die Übersicht braucht einen Namen."), nameof(def));
            OverviewDef copy = Parse(Serialize(def), out _) ?? throw new ArgumentException(L.T("Die Datei ist keine gültige Übersicht."), nameof(def));
            copy.Name = name;
            byte[] content = Utf8.GetBytes(Serialize(copy));
            string leaf = FileNameFor(name);

            using IDisposable guard = Lock();
            Housekeeping(trim: false);
            List<Item> items = Scan(strict: true);
            Item? old = null;
            if (oldName != null)
            {
                old = Find(items, oldName) ?? throw Gone();
                CheckExpected(old, expectedChangedUtc);
            }
            foreach (Item other in items)
            {
                if (ReferenceEquals(other, old)) continue;
                if (string.Equals(other.Leaf, leaf, StringComparison.OrdinalIgnoreCase)
                    || (other.Def != null && string.Equals(other.Label, name, StringComparison.OrdinalIgnoreCase)))
                    throw Similar();
            }

            Guid id = Guid.NewGuid();
            string path = Path.Combine(Dir, leaf);
            bool hasCopy = old?.Bytes != null;
            if (hasCopy) WriteFileAtomic(HistoryPath(id), old!.Bytes!);
            // Die Kopie der vorigen Fassung wird nur gelöscht, solange die Datei sicher noch unverändert ist; sobald ersetzt wurde, bleibt sie
            // (verwaist, bis Housekeeping sie nach OrphanAge entfernt) – sie kann dann die einzige Fassung sein.
            void DropCopyIfUnchanged()
            {
                if (hasCopy && old != null && FileIs(old.Path, old.Hash)) TryDelete(HistoryPath(id));
            }
            try
            {
                if (old == null) WriteTracked(path, content, overwrite: false);   // Anlegen ersetzt nie etwas
                else if (old.Leaf == leaf) WriteTracked(path, content, old.Changed);
                else if (string.Equals(old.Leaf, leaf, StringComparison.OrdinalIgnoreCase))
                {
                    File.Move(old.Path, path);   // nur Groß-/Kleinschreibung: dieselbe Datei umbenennen
                    try { WriteTracked(path, content, old.Changed); }
                    catch
                    {
                        if (FileIs(path, old.Hash)) TryMove(path, old.Path);   // nicht ersetzt: zurückbenennen
                        throw;
                    }
                }
                else
                {
                    WriteTracked(path, content, overwrite: false);
                    try { File.Delete(old.Path); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // die alte Datei ist gesperrt: zurückrollen, damit nicht beide Übersichten bestehen
                        bool rolledBack = false;
                        try { File.Delete(path); rolledBack = true; } catch (Exception e2) when (e2 is IOException or UnauthorizedAccessException) { }
                        _seen.TryRemove(path, out _);
                        if (rolledBack) DropCopyIfUnchanged();
                        throw new IOException(rolledBack
                            ? L.F("Die Übersicht ließ sich nicht umbenennen, weil die Datei ‚{0}‘ gesperrt ist – es bleibt alles beim Alten.", old.Leaf)
                            : L.F("Die Übersicht ließ sich nicht umbenennen: Die Datei ‚{0}‘ ist gesperrt, die neue ‚{1}‘ ist schon angelegt – bitte eine der beiden von Hand löschen.", old.Leaf, leaf), e);
                    }
                    _seen.TryRemove(old.Path, out _);
                }
                AfterReplaceHook?.Invoke();
            }
            catch
            {
                DropCopyIfUnchanged();
                throw;
            }

            bool renamed = old != null && (old.Leaf != leaf || !string.Equals(old.Label, name, StringComparison.Ordinal));
            OverviewChangeKind kind = old == null ? OverviewChangeKind.Created : renamed ? OverviewChangeKind.Renamed : OverviewChangeKind.Changed;
            return Commit(id, kind, name, renamed ? old!.Label : null, origin, leaf, renamed ? old!.Leaf : null, hasCopy, HashOf(content));
        }

        /// <summary>
        /// Löscht eine Übersicht: <paramref name="name"/> ist ihr Name oder, bei einer nicht lesbaren Datei, der Dateiname. Eine Kopie bleibt im
        /// Verlauf (für <see cref="UndoLast"/>); die Datei kommt in den Papierkorb, ohne Papierkorb (keine Shell oder nicht unterstützt) wird sie
        /// endgültig gelöscht. <paramref name="expectedChangedUtc"/> wie bei <see cref="Save"/>.
        /// </summary>
        public OverviewChange Delete(string name, string origin, DateTime? expectedChangedUtc)
        {
            ArgumentNullException.ThrowIfNull(name);
            ArgumentNullException.ThrowIfNull(origin);
            using IDisposable guard = Lock();
            Housekeeping(trim: false);
            Item item = Find(Scan(strict: true), name) ?? throw Gone();
            CheckExpected(item, expectedChangedUtc);
            if (item.Bytes == null) throw new IOException(item.Error ?? L.T("Die Datei lässt sich nicht lesen."));

            Guid id = Guid.NewGuid();
            WriteFileAtomic(HistoryPath(id), item.Bytes);
            try
            {
                if (_shell != null && _shell.CanRecycle(item.Path))
                {
                    IReadOnlyList<RecycleFailure> failed = _shell.Recycle([item.Path]);
                    if (failed.Count > 0 || File.Exists(item.Path))
                        throw new IOException(L.F("Die Übersicht ließ sich nicht in den Papierkorb legen: {0}", failed.Count > 0 ? failed[0].Message : item.Leaf));
                }
                else File.Delete(item.Path);
                AfterReplaceHook?.Invoke();
            }
            catch
            {
                // die Kopie ist die einzige Fassung, sobald die Datei weg ist: nur löschen, solange diese noch unverändert da liegt
                if (FileIs(item.Path, item.Hash)) TryDelete(HistoryPath(id));
                throw;
            }
            _seen.TryRemove(item.Path, out _);
            return Commit(id, OverviewChangeKind.Deleted, item.Label, null, origin, item.Leaf, null, true, null);
        }

        // ---------- Verlauf, Rückgängig ----------

        /// <summary>Der Verlauf, jüngste Änderung zuerst (höchstens <see cref="KeepHistory"/>); nicht lesbare Zeilen fehlen.</summary>
        public IReadOnlyList<OverviewChange> History()
        {
            try
            {
                List<Entry> entries = ReadJournal();
                entries.Reverse();
                return entries.Select(e => e.Change).ToList();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }

        /// <summary>
        /// Nimmt die jüngste nicht zurückgenommene Änderung zurück: stellt die vorige Fassung her bzw. entfernt die angelegte Übersicht
        /// (die Datei kommt in den Papierkorb, eine Kopie bleibt im Verlauf – nie endgültig weg). Null mit <paramref name="problem"/>, wenn es
        /// nichts zurückzunehmen gibt oder die Übersicht seither geändert wurde – dann bleibt alles, wie es ist (es wird nie etwas
        /// überschrieben). Sonst der zurückgenommene Eintrag (<see cref="OverviewChange.Undone"/>).
        /// </summary>
        public OverviewChange? UndoLast(out string? problem) => UndoLast(null, out problem);

        /// <summary>
        /// Wie <see cref="UndoLast(out string?)"/>, aber nur, wenn die jüngste nicht zurückgenommene Änderung (unter der Sperre geprüft) genau
        /// <paramref name="expectedId"/> ist – die, die der Nutzer angezeigt bekam („Rückgängig: …“). Ist inzwischen etwas anderes die
        /// jüngste (z. B. ein MCP-Plan oder ein zweites Fenster), wird nichts zurückgenommen und <paramref name="problem"/> sagt es.
        /// Null = ohne diese Prüfung.
        /// </summary>
        public OverviewChange? UndoLast(Guid? expectedId, out string? problem)
        {
            problem = null;
            using IDisposable guard = Lock();
            Housekeeping(trim: false);
            Entry? e = ReadJournal().LastOrDefault(x => !x.Change.Undone);
            if (e == null)
            {
                problem = expectedId == null ? L.T("Es gibt nichts, was sich zurücknehmen ließe.")
                    : L.T("Inzwischen geändert – die angezeigte Änderung ist nicht mehr die jüngste. Es wurde nichts zurückgenommen.");
                return null;
            }
            if (expectedId != null && e.Change.Id != expectedId.Value)
            {
                problem = L.T("Inzwischen geändert – die angezeigte Änderung ist nicht mehr die jüngste. Es wurde nichts zurückgenommen.");
                return null;
            }
            string seither = L.T("Die Übersicht wurde seither geändert – Rückgängig überschreibt sie nicht.");
            string missing = L.T("Die gesicherte Fassung fehlt im Verlauf.");
            string path = Path.Combine(Dir, e.File);
            string? oldPath = e.OldFile == null ? null : Path.Combine(Dir, e.OldFile);
            byte[]? prev = null;
            if (e.HasCopy)
            {
                try { prev = ReadShared(HistoryPath(e.Change.Id)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem = missing; return null; }
            }

            // der jetzige Stand muss genau der sein, den die Änderung hinterlassen hat
            bool IsAfterState()
            {
                try { return e.AfterHash != null && File.Exists(path) && HashOf(ReadShared(path)) == e.AfterHash; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
            }

            switch (e.Change.Kind)
            {
                case OverviewChangeKind.Created:
                    if (!IsAfterState()) { problem = seither; return null; }
                    {
                        // nie endgültig weg: erst eine Kopie in den Verlauf (unter der Id des Eintrags, sie lebt so lange wie er), dann in
                        // den Papierkorb; ohne Papierkorb ist die Kopie das Netz
                        byte[] current;
                        try { current = ReadShared(path); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            problem = L.F("Die Übersicht ließ sich nicht entfernen, weil die Datei ‚{0}‘ gesperrt ist.", e.File);
                            return null;
                        }
                        string keep = HistoryPath(e.Change.Id);
                        WriteFileAtomic(keep, current);
                        try
                        {
                            if (_shell != null && _shell.CanRecycle(path))
                            {
                                IReadOnlyList<RecycleFailure> failed = _shell.Recycle([path]);
                                if (failed.Count > 0 || File.Exists(path))
                                {
                                    if (FileIs(path, e.AfterHash)) TryDelete(keep);
                                    problem = L.F("Die Übersicht ließ sich nicht in den Papierkorb legen: {0}", failed.Count > 0 ? failed[0].Message : e.File);
                                    return null;
                                }
                            }
                            else File.Delete(path);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            if (FileIs(path, e.AfterHash)) TryDelete(keep);
                            problem = L.F("Die Übersicht ließ sich nicht entfernen, weil die Datei ‚{0}‘ gesperrt ist.", e.File);
                            return null;
                        }
                    }
                    _seen.TryRemove(path, out _);
                    break;
                case OverviewChangeKind.Changed:
                    if (prev == null) { problem = missing; return null; }
                    if (!IsAfterState()) { problem = seither; return null; }
                    WriteTracked(path, prev, File.GetLastWriteTimeUtc(path));
                    break;
                case OverviewChangeKind.Renamed:
                    if (prev == null || oldPath == null) { problem = missing; return null; }
                    bool sameFile = string.Equals(e.File, e.OldFile, StringComparison.OrdinalIgnoreCase);
                    if (!IsAfterState() || (!sameFile && File.Exists(oldPath))) { problem = seither; return null; }
                    if (sameFile)
                    {
                        File.Move(path, oldPath);
                        WriteTracked(oldPath, prev, File.GetLastWriteTimeUtc(oldPath));
                    }
                    else
                    {
                        try { WriteTracked(oldPath, prev, overwrite: false); }
                        catch (IOException) when (File.Exists(oldPath)) { problem = seither; return null; }
                        try { File.Delete(path); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            // die umbenannte Datei ist gesperrt: den eben angelegten alten Namen wieder entfernen, es bleibt alles beim Alten
                            try { File.Delete(oldPath); }
                            catch (Exception ex2) when (ex2 is IOException or UnauthorizedAccessException)
                            {
                                throw new IOException(L.F("Das Zurückbenennen ist nur halb gelungen: Die Dateien ‚{0}‘ und ‚{1}‘ bestehen beide – bitte eine von Hand löschen.", e.File, e.OldFile ?? ""), ex2);
                            }
                            _seen.TryRemove(oldPath, out _);
                            problem = L.F("Die Übersicht ließ sich nicht zurückbenennen, weil die Datei ‚{0}‘ gesperrt ist – es bleibt alles beim Alten.", e.File);
                            return null;
                        }
                        _seen.TryRemove(path, out _);
                    }
                    break;
                default:   // Deleted
                    if (prev == null) { problem = missing; return null; }
                    if (File.Exists(path)) { problem = seither; return null; }
                    Directory.CreateDirectory(Dir);
                    try { WriteTracked(path, prev, overwrite: false); }
                    catch (IOException) when (File.Exists(path)) { problem = seither; return null; }
                    break;
            }
            AppendJournal(new JsonObject
            {
                [@"undoes"] = e.Change.Id.ToString(@"D"),
                [@"utc"] = _utcNow().ToUniversalTime().ToString(@"O", CultureInfo.InvariantCulture),
            });
            return e.Change with { Undone = true };
        }
    }
}
