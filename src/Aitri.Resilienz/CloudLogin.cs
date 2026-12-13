using System;
using System.Collections.Generic;
using System.IO;

namespace Aitri.Resilienz
{
    /// <summary>Wo eine Anmeldung gerade steht (nach Start bzw. Send).</summary>
    public enum LoginPhase
    {
        /// <summary>rclone fragt etwas, das nur der Nutzer beantworten kann (Step, Choices, Hint).</summary>
        Ask,
        /// <summary>Das Programm beantwortet die Frage selbst (AutoAnswer) – nächster Schritt: Send(null).</summary>
        Auto,
        /// <summary>Angemeldet; ein neues Konto steht in konten.json.</summary>
        Done,
        /// <summary>Gescheitert (Error); danach CleanUp.</summary>
        Failed,
        /// <summary>Abgebrochen (Cancel oder rclone beendet); danach CleanUp.</summary>
        Cancelled,
    }

    /// <summary>
    /// Ablauf einer Cloud-Anmeldung ohne Oberfläche (R5, R8, R29) – für ein neues Konto und für „Neu anmelden“. Das Fenster
    /// (LoginForm) zeigt nur Phase und Frage und leitet Antworten und Abbruch weiter.
    /// Start, Send und CleanUp rufen rclone auf und gehören in einen Hintergrund-Thread; Cancel geht aus jedem Thread und
    /// beendet einen laufenden rclone-Prozess (auch das Warten auf die Browser-Anmeldung).
    /// Aufräumen (CleanUp) nach Abbruch oder Fehler: Ein neu entstandenes Remote wird gelöscht – rclone legt es schon bei der
    /// ersten Frage an –, und es wird kein Konto gespeichert. Bei „Neu anmelden“ eines vorhandenen Remotes (Reconnect) wird
    /// nie etwas gelöscht. Antworten gehen nur über RcloneConfig.Continue an rclone (Umgebung, nie Kommandozeile).
    /// </summary>
    public sealed class CloudLogin
    {
        public readonly Account Account;
        public readonly bool Relogin;
        readonly string clientId, clientSecret;
        public readonly Progress Progress = new Progress();
        volatile bool cancelled;

        /// <summary>Letzte Antwort von rclone (die offene Frage bei Ask/Auto).</summary>
        public ConfigStep Step { get; private set; }
        public LoginPhase Phase { get; private set; } = LoginPhase.Auto;
        /// <summary>Das Remote entsteht bei dieser Anmeldung neu (bei Abbruch/Fehler zu löschen).</summary>
        public bool IsNew { get; private set; }
        /// <summary>Bei Failed: verständlicher Text (erkannte Fehlerart vorneweg), dann rclones Meldung.</summary>
        public string Error { get; private set; } = "";
        /// <summary>Bei Auto: die Antwort, die das Programm gibt.</summary>
        public string AutoAnswer { get; private set; }

        /// <summary>account: das Konto (bei einem neuen mit neuem Remote-Namen, siehe New). relogin: „Neu anmelden“.
        /// clientId/clientSecret: eigene Client-ID (nur neues Konto), sonst null.</summary>
        public CloudLogin(Account account, bool relogin, string clientId, string clientSecret)
        {
            Account = account;
            Relogin = relogin;
            this.clientId = clientId;
            this.clientSecret = clientSecret;
        }

        /// <summary>Anmeldung eines neuen Kontos: Remote-Name vom Programm (AccountStore.NewRemoteName), Name wie eingegeben.</summary>
        public static CloudLogin New(TargetKind kind, string name, string clientId, string clientSecret)
        {
            var a = new Account { Remote = AccountStore.NewRemoteName(kind), Name = (name ?? "").Trim(), Kind = kind };
            return new CloudLogin(a, false, clientId, clientSecret);
        }

        /// <summary>Gibt das Programm als Nächstes die Antwort, mit der rclone die Browser-Anmeldung startet und wartet?</summary>
        public bool OpensBrowser
        {
            get { return Phase == LoginPhase.Auto && TargetSetup.OpensBrowser(Step, AutoAnswer); }
        }

        /// <summary>Würde diese Antwort des Nutzers die Browser-Anmeldung starten?</summary>
        public bool AnswerOpensBrowser(string answer)
        {
            return TargetSetup.OpensBrowser(Step, answer);
        }

        /// <summary>Beginnt die Anmeldung (TargetSetup.StartLogin: neu, Reconnect oder nach verlorenem Kennwort neu mit
        /// demselben Remote). Ruft rclone auf.</summary>
        public void Start()
        {
            if (cancelled) { Phase = LoginPhase.Cancelled; return; }   // nichts angelegt
            bool fresh = false;
            ConfigStep s;
            try { s = TargetSetup.StartLogin(Account, Relogin, clientId, Progress, out fresh); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is ArgumentException)
            {
                s = ConfigStep.Fail(ex.Message);
            }
            // auch bei einer unerwarteten Ausnahme (sie geht an den Aufrufer weiter): Ist das Remote schon neu angelegt worden
            // (StartLogin setzt fresh vor Begin), muss CleanUp es beim Abbruch löschen
            finally { IsNew = fresh; }
            Evaluate(s);
        }

        /// <summary>Beantwortet die offene Frage: answer vom Nutzer (Ask) oder null für die Antwort des Programms (Auto).
        /// Ruft rclone auf; bei der Browser-Anmeldung so lange, bis sie fertig ist oder Cancel den Prozess beendet.</summary>
        public void Send(string answer)
        {
            if (Phase != LoginPhase.Ask && Phase != LoginPhase.Auto) throw new InvalidOperationException(@"Phase " + Phase);
            if (cancelled) { Phase = LoginPhase.Cancelled; return; }
            Evaluate(RcloneConfig.Continue(Account.Remote, Step, answer ?? AutoAnswer ?? "", Progress));
        }

        /// <summary>Abbrechen: beendet einen laufenden rclone-Aufruf; die Phase wird danach Cancelled.</summary>
        public void Cancel()
        {
            cancelled = true;
            Progress.Cancel = true;
            if (Phase == LoginPhase.Ask || Phase == LoginPhase.Auto) Phase = LoginPhase.Cancelled;
        }

        /// <summary>Nach Abbruch oder Fehler: entfernt ein neu entstandenes Remote (R5); bei Reconnect und nach Erfolg nichts.
        /// Ruft rclone auf; wirft InvalidOperationException, wenn das Löschen scheitert.</summary>
        public void CleanUp()
        {
            if (Phase == LoginPhase.Done || !IsNew) return;
            RcloneConfig.Delete(Account.Remote);
        }

        /// <summary>Wertet rclones Antwort aus (intern statt privat: für Tests mit aufgezeichneten Fragen).</summary>
        internal void Evaluate(ConfigStep s)
        {
            Step = s;
            AutoAnswer = null;
            if (cancelled || s.Failed && string.IsNullOrEmpty(s.Error)) { Phase = LoginPhase.Cancelled; return; }   // auch: rclone beendet
            if (s.Failed || s.Done && !string.IsNullOrEmpty(s.Error)) { Fail(s.Error); return; }
            if (s.Done)
            {
                try { SaveAccount(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException)
                {
                    Fail(L.T("Die Kontenliste ließ sich nicht speichern:") + " " + ex.Message);
                    return;
                }
                Phase = LoginPhase.Done;
                return;
            }
            // I4: Stellt rclone eine Frage mit Fehlermeldung (Error), hat es die letzte Antwort zurückgewiesen – oft die
            // automatische. Dieselbe Antwort noch einmal ergäbe eine Endlosschleife (bei config_is_local mit immer neuem
            // Browserfenster): Die Frage samt Meldung geht an den Nutzer.
            if (string.IsNullOrEmpty(s.Error)) AutoAnswer = TargetSetup.Answer(Account.Kind, s, clientId, clientSecret);
            Phase = AutoAnswer != null ? LoginPhase.Auto : LoginPhase.Ask;
        }

        void Fail(string error)
        {
            string text = error ?? "";
            var p = RcloneErrors.Classify(new[] { text });
            Error = p == RcloneProblem.None ? text : RcloneErrors.Text(p, Account.Kind) + "\r\n\r\n" + text;
            Phase = LoginPhase.Failed;
        }

        // Neues Konto (auch nach verlorenem Kennwort neu eingerichtet) in konten.json; ein vorhandenes bleibt, wie es ist
        void SaveAccount()
        {
            if (Relogin && !IsNew) return;
            var list = AccountStore.Load();
            list.RemoveAll(x => string.Equals(x.Remote, Account.Remote, StringComparison.OrdinalIgnoreCase));
            list.Add(Account);
            AccountStore.Save(list);
        }

        // ---------- Darstellung einer Frage (Texte, ohne Oberfläche) ----------

        /// <summary>Auswahlwerte einer Frage als (Wert, Anzeigetext): Ja/Nein übersetzt, sonst die erste Zeile von rclones
        /// Beschreibung (mit Wert, wenn er etwas anderes sagt). Leer: freie Eingabe.</summary>
        public static List<KeyValuePair<string, string>> Choices(ConfigStep s)
        {
            var l = new List<KeyValuePair<string, string>>();
            if (s == null) return l;
            foreach (var ex in s.Examples)
            {
                string value = ex.Key ?? "";
                string h = (ex.Value ?? "").Replace("\r", "").Split('\n')[0].Trim();
                string text;
                if (h == @"Yes") text = L.T("Ja");
                else if (h == @"No") text = L.T("Nein");
                else if (h.Length == 0) text = value;
                else text = string.Equals(h, value, StringComparison.OrdinalIgnoreCase) ? h : h + " (" + value + ")";
                l.Add(new KeyValuePair<string, string>(value, text));
            }
            return l;
        }

        /// <summary>Deutsche (übersetzte) Erklärung zu einer Frage, die bei den drei Anbietern vorkommen kann.</summary>
        public static string Hint(ConfigStep s)
        {
            switch (s == null ? "" : s.Name)
            {
                case @"config_shared_client_id":
                    return L.T("Die gemeinsame Client-ID von rclone wird 2026 eingestellt; Anmeldungen damit werden gedrosselt und können dann aufhören zu funktionieren.") + " " +
                           L.T("„Ja“: trotzdem mit der gemeinsamen Client-ID weiter. „Nein“: hier die eigene Client-ID und das Client-Geheimnis eintragen.");
                case @"client_id": return L.T("Die eigene Client-ID (beim Anbieter erzeugt).");
                case @"client_secret": return L.T("Das Client-Geheimnis zur eigenen Client-ID. Es wird verschlüsselt gespeichert.");
                case @"config_driveid": return L.T("Bitte das Laufwerk wählen, auf dem gesichert werden soll (z. B. privat oder geschäftlich).");
                case @"config_drive_ok": return L.T("rclone hat dieses Laufwerk gefunden. Ist es das richtige?");
                default: return L.T("rclone braucht für die Anmeldung noch eine Angabe.");
            }
        }
    }
}
