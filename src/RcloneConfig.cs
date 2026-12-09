using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ToxArchiv
{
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
                using (var doc = JsonDocument.Parse((json ?? "").Trim()))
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

        /// <summary>Das Konfigurationskennwort. Beim ersten Aufruf: 32 Zufallsbytes (Base64), mit DPAPI für den
        /// Benutzer geschützt in rclone.pass. null, wenn rclone.pass da ist, aber nicht entschlüsselt werden kann
        /// (anderer Benutzer oder Rechner); die Datei bleibt dann unangetastet.</summary>
        public static string Password()
        {
            string f = PassFile;
            if (!File.Exists(f))
            {
                string pw = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
                string enc = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(pw), Entropy, DataProtectionScope.CurrentUser));
                string tmp = f + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tmp, enc, new UTF8Encoding(false));
                try { File.Move(tmp, f); }
                catch (IOException) { try { File.Delete(tmp); } catch (Exception) { } }   // ein anderer Prozess war schneller: dessen Kennwort gilt
            }
            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(File.ReadAllText(f).Trim()), Entropy, DataProtectionScope.CurrentUser));
            }
            catch (Exception) { return null; }
        }

        /// <summary>rclone.pass ist da, lässt sich aber nicht entschlüsseln: die verschlüsselte Konfiguration ist nicht mehr lesbar.</summary>
        public static bool PasswordLost()
        {
            return File.Exists(PassFile) && Password() == null;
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
            //    Standardausgabe. Der Befehl "cmd /c echo %CSSAM_RCLONE_NEWPASS%" liest es aus einer Umgebungsvariable,
            //    die nur der rclone-Kindprozess (und dessen cmd-Kind) hat. Das Kennwort ist Base64 (A-Z a-z 0-9 + / =),
            //    cmd verändert es nicht; das Zeilenende kürzt rclone.
            var rc = new Rclone(BackupPaths.Rclone, FilePath, null);
            rc.ExtraEnv[PassEnv] = pw;
            var r = rc.Run(new List<string> { "config", "encryption", "set", "--password-command", "cmd /c echo %" + PassEnv + "%" }, new Progress());
            if (r.ExitCode != 0 || !IsEncrypted())
                throw new InvalidOperationException(L.T("Die rclone-Konfiguration ließ sich nicht verschlüsseln.") +
                    (r.Errors.Count > 0 ? " " + r.Errors[0] : ""));
        }

        /// <summary>Namen aller Remotes der Konfiguration (leer, wenn sie nicht lesbar ist).</summary>
        public static List<string> Remotes()
        {
            var l = new List<string>();
            var r = Rclone.ForUser().Run(new List<string> { "listremotes" }, new Progress());
            if (r.ExitCode != 0) return l;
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
            Rclone.ForUser().Run(new List<string> { "config", "delete", remote }, new Progress());
        }

        /// <summary>Beginnt die Einrichtung (rclone config create … --non-interactive) und liefert die erste Frage.</summary>
        public static ConfigStep Begin(string remote, string type, IDictionary<string, string> preset, Progress p)
        {
            var args = new List<string> { "config", "create", remote, type };
            if (preset != null) foreach (var kv in preset) args.Add(kv.Key + "=" + kv.Value);
            args.Add("--non-interactive");
            return Step(args, p);
        }

        /// <summary>Beantwortet die letzte Frage. Bei der Anmeldefrage startet rclone den Browser und blockiert bis zum Ende
        /// der Anmeldung; p.Cancel beendet den Prozess (Failed, Error leer).</summary>
        public static ConfigStep Continue(string remote, ConfigStep last, string result, Progress p)
        {
            return Step(new List<string> { "config", "update", remote, "--non-interactive", "--continue", "--state", last.State ?? "", "--result", result ?? "" }, p);
        }

        /// <summary>Meldet ein vorhandenes Remote neu an. Mechanismus (mit rclone 1.76.0 bis zur ersten Frage geprüft):
        /// "config update &lt;remote&gt; config_refresh_token=true --non-interactive" fragt "Browser benutzen?"
        /// (config_is_local); die weiteren Fragen laufen über Continue wie bei Begin. "config reconnect" ist rein
        /// interaktiv und scheidet aus. Bricht der Benutzer ab, bleibt das Remote mit dem alten Token bestehen:
        /// hier nie Delete aufrufen.</summary>
        public static ConfigStep Reconnect(string remote, Progress p)
        {
            return Step(new List<string> { "config", "update", remote, "config_refresh_token=true", "--non-interactive" }, p);
        }

        static ConfigStep Step(List<string> args, Progress p)
        {
            var r = Rclone.ForUser().Run(args, p);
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
