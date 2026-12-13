using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ToxArchiv
{
    /// <summary>rclone konnte die Konten der Konfiguration nicht lesen (Message: der Grund). Nicht dasselbe wie „das Konto
    /// fehlt“: die Anmeldung kann in Ordnung sein.</summary>
    public sealed class RcloneConfigException : Exception
    {
        public RcloneConfigException(string detail) : base(detail) { }

        /// <summary>Meldung für Lauf und Anzeige.</summary>
        public string UserText { get { return L.F("Die Konten ließen sich gerade nicht lesen: {0}", Message); } }
    }

    /// <summary>Eine Frage (oder das Ende) der Einrichtung eines rclone-Remotes ohne Konsole.</summary>
    public sealed class ConfigStep
    {
        /// <summary>rclone stellt keine Frage mehr: das Remote ist fertig eingerichtet (oder der Aufruf ist gescheitert, siehe Failed).</summary>
        public bool Done;
        /// <summary>rclone ist gescheitert, ohne eine Frage zu liefern, oder wurde abgebrochen; Error nennt den Grund (bei Abbruch leer).</summary>
        public bool Failed;
        /// <summary>Zustand der rclone-Einrichtung; gehört unverändert in den nächsten Continue-Aufruf.</summary>
        public string State;
        public string Name, Help, Default, Error;
        public bool Exclusive, IsPassword, Required;
        /// <summary>Auswahlwerte (Wert, Beschreibung).</summary>
        public List<KeyValuePair<string, string>> Examples = new List<KeyValuePair<string, string>>();

        /// <summary>Liest die JSON-Ausgabe von "rclone config create/update --non-interactive".</summary>
        public static ConfigStep Parse(string json)
        {
            var s = new ConfigStep();
            try
            {
                using (var doc = FirstObject(json))
                {
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
                    s.State = Str(root, "State");
                    s.Error = Str(root, "Error");
                    if (!root.TryGetProperty("Option", out var o) || o.ValueKind != JsonValueKind.Object)
                    {
                        s.Done = true;
                        return s;
                    }
                    s.Name = Str(o, "Name");
                    s.Help = Str(o, "Help");
                    s.Default = o.TryGetProperty("DefaultStr", out var ds) && ds.ValueKind == JsonValueKind.String
                        ? ds.GetString() : Text(o, "Default");
                    s.Exclusive = Bool(o, "Exclusive");
                    s.IsPassword = Bool(o, "IsPassword");
                    s.Required = Bool(o, "Required");
                    if (o.TryGetProperty("Examples", out var ex) && ex.ValueKind == JsonValueKind.Array)
                        foreach (var e in ex.EnumerateArray())
                            s.Examples.Add(new KeyValuePair<string, string>(Str(e, "Value"), Str(e, "Help")));
                    return s;
                }
            }
            catch (JsonException)
            {
                return Fail(L.T("rclone hat eine unverständliche Antwort geliefert."));
            }
        }

        // Das JSON-Objekt der Ausgabe. Nach einer Browser-Anmeldung (nicht automatisch prüfbar) könnte rclone davor oder
        // danach eine Textzeile ausgeben: dann gilt das erste Objekt, das am Zeilenanfang beginnt; Text danach zählt nicht.
        static JsonDocument FirstObject(string json)
        {
            string t = (json ?? "").Trim();
            int i = t.StartsWith("{", StringComparison.Ordinal) ? 0 : t.IndexOf("\n{", StringComparison.Ordinal);
            if (i < 0) return JsonDocument.Parse(t);   // kein Objekt: Fehler wie bisher (oder anderer JSON-Wert)
            if (i > 0) i++;
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(t.Substring(i)));
            return JsonDocument.ParseValue(ref reader);
        }

        internal static ConfigStep Fail(string error)
        {
            return new ConfigStep { Done = true, Failed = true, Error = error ?? "" };
        }

        static string Str(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
        }

        static bool Bool(JsonElement e, string name)
        {
            return e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
        }

        static string Text(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return "";
            switch (v.ValueKind)
            {
                case JsonValueKind.String: return v.GetString();
                case JsonValueKind.True: return "true";
                case JsonValueKind.False: return "false";
                case JsonValueKind.Number: return v.GetRawText();
                default: return "";
            }
        }
    }

    /// <summary>Die verschlüsselte rclone-Konfiguration des Benutzers: Kennwort (DPAPI), Remotes, Einrichtung.</summary>
    public static class RcloneConfig
    {
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("CSS ArchiveManager rclone");
        const string EncryptMarker = "RCLONE_ENCRYPT_V0:";
        const string PassEnv = "CSSAM_RCLONE_NEWPASS";   // nur für den Kindprozess von "config encryption set"

        public static string FilePath { get { return Path.Combine(BackupPaths.DataDir, "rclone.conf"); } }
        static string PassFile { get { return Path.Combine(BackupPaths.DataDir, "rclone.pass"); } }

        /// <summary>Das Konfigurationskennwort (32 Zufallsbytes, Base64, mit DPAPI für den Benutzer geschützt in rclone.pass).
        /// Erzeugt wird es nur, solange rclone.conf nicht verschlüsselt ist (dabei ersetzt es eine unlesbare rclone.pass).
        /// null, wenn die Konfiguration verschlüsselt ist und das Kennwort fehlt oder sich nicht entschlüsseln lässt
        /// (PasswordLost); nichts wird dann angelegt oder überschrieben. Lässt sich rclone.pass gerade nicht lesen (gesperrt,
        /// Zugriff verweigert), wirft es (IOException, UnauthorizedAccessException) – ohne etwas zu ersetzen.</summary>
        public static string Password()
        {
            string pw = ReadPassword();
            if (pw != null) return pw;
            // Ist die Konfiguration schon verschlüsselt, passt ein neues Kennwort nie: nichts erzeugen, nichts überschreiben.
            if (IsEncrypted()) return null;

            // Konfiguration im Klartext (oder leer): neues Kennwort; eine unlesbare rclone.pass ersetzt es.
            string f = PassFile;
            pw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            string enc = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(pw), Entropy, DataProtectionScope.CurrentUser));
            string tmp = f + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, enc, new UTF8Encoding(false));
            try { File.Move(tmp, f, File.Exists(f)); return pw; }
            catch (IOException)
            {
                try { File.Delete(tmp); } catch (Exception) { }
                return ReadPassword();   // ein anderer Prozess war schneller: dessen Kennwort gilt
            }
        }

        // Das gespeicherte Kennwort; null, wenn rclone.pass fehlt oder sich nicht entschlüsseln lässt (kein Base64, DPAPI
        // lehnt ab: anderer Benutzer oder Rechner) – nur das heißt „verloren“. Ein Lesefehler (Datei gerade gesperrt,
        // Zugriff verweigert …) geht als Ausnahme an den Aufrufer (M2): Als „verloren“ gelesen, setzte „Neu anmelden“ die
        // Konfiguration zurück, und die Anmeldungen aller anderen Konten wären dahin.
        static string ReadPassword()
        {
            string f = PassFile;
            if (!File.Exists(f)) return null;
            string text;
            try { text = File.ReadAllText(f); }
            catch (FileNotFoundException) { return null; }   // eben entfernt: fehlt
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text.Trim()), Entropy, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException) { return null; }
            catch (FormatException) { return null; }
        }

        /// <summary>Die Konfiguration ist verschlüsselt und es gibt kein brauchbares Kennwort dazu (rclone.pass fehlt oder
        /// lässt sich nicht entschlüsseln: anderer Benutzer oder Rechner). Lokale und Netzziele laufen trotzdem
        /// (Rclone.ForLocal). Lässt sich rclone.pass gerade nicht lesen (IOException, UnauthorizedAccessException), wirft es –
        /// das ist kein Verlust.</summary>
        public static bool PasswordLost()
        {
            return IsEncrypted() && ReadPassword() == null;
        }

        /// <summary>Für „Neu anmelden“ bei verlorenem Kennwort: die unlesbare Konfiguration und das Kennwort werden beiseite
        /// gelegt (rclone.conf.verloren-&lt;Zeitstempel&gt;, rclone.pass.verloren-&lt;Zeitstempel&gt;) – nichts wird gelöscht.
        /// Danach beginnt die Kontenliste leer.</summary>
        public static void ResetLost()
        {
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HHmmss");
            string f = FilePath;
            if (File.Exists(f)) File.Move(f, f + ".verloren-" + stamp);
            if (File.Exists(PassFile)) File.Move(PassFile, PassFile + ".verloren-" + stamp);
        }

        /// <summary>Pfad der leeren Konfiguration für lokale und Netzziele.</summary>
        public static string LocalFilePath { get { return Path.Combine(BackupPaths.DataDir, "rclone-lokal.conf"); } }

        const string CopyPrefix = "rclone-kopie-";

        /// <summary>
        /// Vorübergehende Kopie von rclone.conf (verschlüsselt wie das Original) samt rclone darauf, für Arbeiten des
        /// Zielassistenten mit einem Konto (Ordner auflisten und anlegen, Verbindungstest). Erneuert rclone dabei eine
        /// abgelaufene Anmeldung, landet sie nur in der Kopie: Der Assistent schreibt nie in die gemeinsame Konfiguration und
        /// darf deshalb auch arbeiten, während eine Sicherung läuft (Rückmeldungen 1.8.0, Punkt 5 – bis rclone als Dauerdienst
        /// läuft). Die gespeicherte Anmeldung bleibt gültig: Dropbox und Google tauschen den Erneuerungsschlüssel nicht aus,
        /// Microsoft lässt den alten bis zu seinem Ablauf gelten. Die Kopie liegt im Datenordner neben dem Original; Dispose
        /// löscht sie samt rclones Zwischenständen. Reste eines abgestürzten Programms (älter als ein Tag) räumt der nächste
        /// Aufruf weg. rclone speichert die Konfiguration über Umbenennen – fehlt das Original dabei kurz, wird erneut gelesen.
        /// </summary>
        public static RcloneConfigCopy TempCopy()
        {
            string dir = BackupPaths.DataDir;
            Directory.CreateDirectory(dir);
            RemoveOldCopies(dir);
            string copy = Path.Combine(dir, CopyPrefix + Guid.NewGuid().ToString("N") + ".conf");
            string f = FilePath;
            byte[] data = new byte[0];
            for (int i = 0; i < 20; i++)
            {
                try
                {
                    if (File.Exists(f)) { data = ReadShared(f); if (data.Length > 0) break; }
                    // fehlt oder leer: nur weiter warten, solange rclone gerade speichert (dann gibt es rclone.conf.old)
                    if (!File.Exists(f + ".old")) break;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { if (i == 19) throw; }
                System.Threading.Thread.Sleep(100);
            }
            File.WriteAllBytes(copy, data);
            try { return new RcloneConfigCopy(copy, new Rclone(BackupPaths.Rclone, copy, Password())); }
            catch (Exception) { DeleteCopy(copy); throw; }
        }

        static byte[] ReadShared(string f)
        {
            using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var m = new MemoryStream())
            {
                s.CopyTo(m);
                return m.ToArray();
            }
        }

        static void RemoveOldCopies(string dir)
        {
            try
            {
                foreach (string f in Directory.GetFiles(dir, CopyPrefix + "*"))
                    try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f); } catch (Exception) { }
            }
            catch (Exception) { }
        }

        /// <summary>Löscht eine Kopie aus TempCopy samt rclones Zwischenständen (Name der Kopie + Endung).</summary>
        internal static void DeleteCopy(string copy)
        {
            try
            {
                foreach (string f in Directory.GetFiles(Path.GetDirectoryName(copy), Path.GetFileName(copy) + "*"))
                    try { File.Delete(f); } catch (Exception) { }
            }
            catch (Exception) { }
        }

        public static bool IsEncrypted()
        {
            string f = FilePath;
            if (!File.Exists(f)) return false;
            try
            {
                using (var r = new StreamReader(f, Encoding.UTF8))
                {
                    for (int i = 0; i < 5; i++)
                    {
                        string line = r.ReadLine();
                        if (line == null) return false;
                        if (line.StartsWith(EncryptMarker, StringComparison.Ordinal)) return true;
                    }
                }
            }
            catch (IOException) { }
            return false;
        }

        /// <summary>Verschlüsselt rclone.conf mit dem Benutzerkennwort, falls sie noch im Klartext liegt.</summary>
        public static void EnsureEncrypted()
        {
            if (IsEncrypted()) return;
            string pw = Password();
            if (pw == null) throw new InvalidOperationException(L.T("Das Kennwort der rclone-Konfiguration ist nicht lesbar."));

            // Wie das Kennwort an "rclone config encryption set" gelangt (mit rclone 1.76.0 geprüft):
            //  - RCLONE_CONFIG_PASS allein genügt nicht: "config encryption set" fragt trotzdem nach einem NEUEN
            //    Kennwort und scheitert bei --ask-password=false ohne Eingabe (EOF).
            //  - Als Argument kommt es nicht in Frage (sichtbar in der Prozessliste).
            //  - --password-command liefert es: rclone startet den Befehl und liest das Kennwort von dessen
            //    Standardausgabe. Der Befehl "cmd.exe /d /c echo %CSSAM_RCLONE_NEWPASS%" liest es aus einer Umgebungsvariable,
            //    die nur der rclone-Kindprozess (und dessen cmd-Kind) hat. /d: keine AutoRun-Befehle aus der Registry
            //    (deren Ausgabe würde Teil des Kennworts). Das Kennwort ist Base64 (A-Z a-z 0-9 + / =),
            //    cmd verändert es nicht; das Zeilenende kürzt rclone.
            // Danach wird die Konfiguration mit dem gespeicherten Kennwort gelesen: nur so ist sicher, dass rclone
            // dasselbe Kennwort verwendet hat und die Konfiguration nicht unlesbar abgeschlossen wurde.
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            if (cmd.IndexOf(' ') >= 0) cmd = "\"" + cmd + "\"";
            var rc = new Rclone(BackupPaths.Rclone, FilePath, null);
            rc.ExtraEnv[PassEnv] = pw;
            var r = rc.Run(new List<string> { "config", "encryption", "set", "--password-command", cmd + " /d /c echo %" + PassEnv + "%" }, new Progress());
            if (r.ExitCode != 0 || !IsEncrypted())
                throw new InvalidOperationException(L.T("Die rclone-Konfiguration ließ sich nicht verschlüsseln.") +
                    (r.Errors.Count > 0 ? " " + r.Errors[0] : ""));
            var check = new Rclone(BackupPaths.Rclone, FilePath, pw).Run(new List<string> { "listremotes" }, new Progress());
            if (check.ExitCode != 0)
                throw new InvalidOperationException(L.T("Die verschlüsselte rclone-Konfiguration ließ sich mit dem gespeicherten Kennwort nicht lesen."));
        }

        /// <summary>Namen aller Remotes der Konfiguration. Keine Konten ist eine leere Liste; scheitert rclone (startet nicht,
        /// Konfiguration nicht lesbar), wirft es RcloneConfigException mit dem Grund – ein Fehler ist nicht „kein Konto“.</summary>
        public static List<string> Remotes()
        {
            string error;
            var l = ReadRemotes(out error);
            if (l == null) throw new RcloneConfigException(error);
            return l;
        }

        /// <summary>Wie Remotes, aber null statt Ausnahme, wenn rclone die Konfiguration nicht lesen konnte (für die Anzeige).</summary>
        public static List<string> TryRemotes()
        {
            string error;
            return ReadRemotes(out error);
        }

        static List<string> ReadRemotes(out string error)
        {
            error = null;
            var l = new List<string>();
            RcloneResult r;
            try { r = Rclone.ForUser().Run(new List<string> { "listremotes" }, new Progress()); }
            catch (System.ComponentModel.Win32Exception ex) { error = ex.Message; return null; }
            catch (IOException ex) { error = ex.Message; return null; }
            if (r.ExitCode != 0)
            {
                error = r.Errors.Count > 0 ? r.Errors[0] : L.F("rclone endete mit Rückgabewert {0}.", r.ExitCode);
                return null;
            }
            foreach (string line in r.StdOut.Split('\n'))
            {
                string t = line.Trim();
                if (t.EndsWith(":")) t = t.Substring(0, t.Length - 1);
                if (t.Length > 0) l.Add(t);
            }
            return l;
        }

        /// <summary>Entfernt ein Remote samt Anmeldedaten aus der Konfiguration (auch bei abgebrochener Einrichtung:
        /// rclone legt das Remote schon bei der ersten Frage an).</summary>
        public static void Delete(string remote)
        {
            var r = Rclone.ForUser().Run(new List<string> { "config", "delete", remote }, new Progress());
            if (r.ExitCode != 0)
                throw new InvalidOperationException(L.T("Das Konto ließ sich nicht aus der rclone-Konfiguration entfernen.") +
                    (r.Errors.Count > 0 ? " " + r.Errors[0] : ""));
        }

        static bool IsCloudType(string type)
        {
            return type == "dropbox" || type == "onedrive" || type == "drive";
        }

        /// <summary>Beginnt die Einrichtung (rclone config create … --non-interactive) und liefert die erste Frage.
        /// preset nur für Werte ohne Geheimnis (sie stehen auf der Kommandozeile); Geheimes geht über Continue.
        /// Bei Cloud-Typen wird die Konfiguration vorher verschlüsselt, damit nie ein Token im Klartext auf die Platte kommt.
        /// all (--all): rclone fragt zuerst die Optionen des Typs ab, die nicht in preset stehen – so kommt ein eigenes
        /// Client-Geheimnis als Frage („client_secret“) und damit über Continue statt über die Kommandozeile (mit rclone
        /// 1.76.0 geprüft: ohne --all fragt rclone es nie, bei Google nur nach „nein“ auf die Client-ID-Warnung). Danach
        /// folgen die übrigen Optionen des Typs (z. B. region, scope), „config_fs_advanced“ und die gewohnten Fragen.</summary>
        public static ConfigStep Begin(string remote, string type, IDictionary<string, string> preset, Progress p, bool all = false)
        {
            if (IsCloudType(type))
            {
                try { EnsureEncrypted(); }
                catch (InvalidOperationException ex) { return ConfigStep.Fail(ex.Message); }
            }
            var args = new List<string> { "config", "create", remote, type };
            if (preset != null) foreach (var kv in preset) args.Add(kv.Key + "=" + kv.Value);
            if (all) args.Add("--all");
            args.Add("--non-interactive");
            return Step(args, p, null);
        }

        /// <summary>Beantwortet die letzte Frage. Die Antwort geht über die Umgebungsvariable RCLONE_RESULT an rclone,
        /// nie als Argument (kann ein Geheimnis sein: Client-Secret, Token). Bei der Anmeldefrage startet rclone den
        /// Browser und blockiert bis zum Ende der Anmeldung; p.Cancel beendet den Prozess (Failed, Error leer).</summary>
        public static ConfigStep Continue(string remote, ConfigStep last, string result, Progress p)
        {
            return Step(new List<string> { "config", "update", remote, "--non-interactive", "--continue", "--state", last.State ?? "" }, p, result ?? "");
        }

        /// <summary>Meldet ein vorhandenes Remote neu an. Mechanismus (mit rclone 1.76.0 bis zur ersten Frage geprüft):
        /// "config update &lt;remote&gt; config_refresh_token=true --non-interactive" fragt "Browser benutzen?"
        /// (config_is_local); die weiteren Fragen laufen über Continue wie bei Begin. "config reconnect" ist rein
        /// interaktiv und scheidet aus. Bricht der Benutzer ab, bleibt das Remote mit dem alten Token bestehen:
        /// hier nie Delete aufrufen.</summary>
        public static ConfigStep Reconnect(string remote, Progress p)
        {
            return Step(new List<string> { "config", "update", remote, "config_refresh_token=true", "--non-interactive" }, p, null);
        }

        /// <summary>Für Tests: die Argumente des letzten Einrichtungsaufrufs (Begin/Continue/Reconnect).</summary>
        public static List<string> LastStepCalls = new List<string>();

        static ConfigStep Step(List<string> args, Progress p, string result)
        {
            // Kennwort der Konfiguration nur über eine Pipe, nie in der Umgebung: rclone startet hier den Browser.
            var rc = Rclone.ForUserLogin();
            if (result != null) rc.ExtraEnv["RCLONE_RESULT"] = result;
            var r = rc.Run(args, p);
            LastStepCalls = rc.CallLog;
            if (r.ExitCode == -1) return ConfigStep.Fail("");
            if (r.ExitCode != 0)
                return ConfigStep.Fail(r.Errors.Count > 0 ? string.Join(" ", r.Errors) : L.T("rclone ist fehlgeschlagen."));
            return ConfigStep.Parse(r.StdOut);
        }
    }

    /// <summary>Ein angemeldetes Cloud-Konto: das rclone-Remote und der Anzeigename.</summary>
    public sealed class Account
    {
        public string Remote = "";
        public string Name = "";
        public TargetKind Kind = TargetKind.Dropbox;
    }

    /// <summary>Eine vorübergehende Kopie der rclone-Konfiguration (RcloneConfig.TempCopy) mit rclone darauf; Dispose löscht sie.</summary>
    public sealed class RcloneConfigCopy : IDisposable
    {
        public readonly string File;
        public readonly Rclone Rclone;

        internal RcloneConfigCopy(string file, Rclone rclone)
        {
            File = file;
            Rclone = rclone;
        }

        public void Dispose() { RcloneConfig.DeleteCopy(File); }
    }

    /// <summary>Die Kontenliste in &lt;DataDir&gt;\konten.json (ohne Anmeldedaten; die liegen verschlüsselt in rclone.conf).</summary>
    public static class AccountStore
    {
        static readonly JsonSerializerOptions Opt = new JsonSerializerOptions
        {
            IncludeFields = true,
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        static string FilePath { get { return Path.Combine(BackupPaths.DataDir, "konten.json"); } }

        public static List<Account> Load()
        {
            string f = FilePath;
            if (!File.Exists(f)) return new List<Account>();
            return JsonSerializer.Deserialize<List<Account>>(File.ReadAllText(f, Encoding.UTF8), Opt) ?? new List<Account>();
        }

        public static void Save(List<Account> accounts)
        {
            string f = FilePath, tmp = f + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(accounts, Opt), new UTF8Encoding(false));
            if (File.Exists(f)) File.Replace(tmp, f, null);
            else File.Move(tmp, f);
        }

        /// <summary>Neuer, noch nicht vergebener Remote-Name: dropbox-, onedrive- oder drive- plus 8 Hex-Zeichen.</summary>
        public static string NewRemoteName(TargetKind k)
        {
            string prefix;
            switch (k)
            {
                case TargetKind.Dropbox: prefix = "dropbox"; break;
                case TargetKind.OneDrive: prefix = "onedrive"; break;
                case TargetKind.GoogleDrive: prefix = "drive"; break;
                default: throw new ArgumentException("Kein Cloud-Ziel: " + k);
            }
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in Load()) taken.Add(a.Remote);
            string name;
            do { name = prefix + "-" + Guid.NewGuid().ToString("N").Substring(0, 8); } while (taken.Contains(name));
            return name;
        }
    }
}
