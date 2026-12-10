using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Input;

namespace Aitri.Dialogs
{
    /// <summary>
    /// Ergebnis des Anbieter-Dialogs: die Einrichtung (ohne Schlüssel), ein neu eingegebener Schlüssel (null: keiner getippt – der gespeicherte
    /// bleibt) und ob der gespeicherte Schlüssel entfernt werden soll.
    /// </summary>
    public sealed record KiProviderEdit(KiProviderConfig Config, string? NewKey, bool RemoveKey);

    /// <summary>
    /// Verbindungstest mit der Einrichtung, wie sie gerade im Formular steht: <paramref name="typedKey"/> ist der eben getippte (noch nicht
    /// gespeicherte) Schlüssel, sonst null; <paramref name="useStoredKey"/>: ohne getippten den gespeicherten benutzen. Liefert null (in Ordnung)
    /// oder die übersetzte Meldung; nur ein Abbruch kommt als Ausnahme.
    /// </summary>
    public delegate Task<string?> KiProviderTest(KiProviderConfig provider, string? typedKey, bool useStoredKey, CancellationToken ct);

    /// <summary>
    /// Einen KI-Anbieter hinzufügen oder bearbeiten (aus der Gruppe „KI“ der Einstellungen, in einem eigenen Fenster): Art (Anthropic oder
    /// OpenAI-kompatibel), Name, Adresse, Modell, „lokal“ (nur mit lokaler Adresse) und der Schlüssel als Passwortfeld. Der Schlüssel wird nie angezeigt – auch kein
    /// gespeicherter; das Formular sagt nur „gespeichert“ oder „fehlt“, „Schlüssel entfernen“ löscht ihn beim Übernehmen. „Verbindung testen“
    /// prüft die Eingaben im Hintergrund (auch mit dem eben getippten Schlüssel, ohne ihn zu speichern); die Oberfläche bleibt bedienbar,
    /// Schließen bricht den Test ab. Übernehmen (Standardknopf) nur mit gültigen Eingaben; Esc bricht ab. Formular: keine Eingabesperre (R20).
    /// </summary>
    public partial class KiProviderDialog : Overlay
    {
        const string DefaultAnthropicUrl = @"https://api.anthropic.com";
        const string ExampleLocalUrl = @"http://localhost:11434/v1";
        const string ErrorClass = @"error";
        static readonly KiProviderKind[] Kinds = [KiProviderKind.Anthropic, KiProviderKind.OpenAiCompatible];

        KiProviderConfig? _existing;
        bool _keyStored, _removeKey, _updating;
        Func<KiProviderKind, string> _newId = _ => "";
        readonly Dictionary<KiProviderKind, string> _newIds = new();   // je Art einmal: Verbindungstests und der neue Anbieter teilen die Id
        KiProviderTest? _test;
        CancellationTokenSource? _testCts;
        int _testRun;

        public KiProviderDialog()
        {
            InitializeComponent();
            KindLabel.Target = KindBox;
            NameLabel.Target = NameBox;
            UrlLabel.Target = UrlBox;
            ModelLabel.Target = ModelBox;
            KeyLabel.Target = KeyBox;
            KindBox.ItemsSource = new[] { L.T("Anthropic (Claude)"), L.T("OpenAI-kompatibel (OpenAI, Ollama, LM Studio …)") };
            KindBox.SelectedIndex = 0;
            KindBox.SelectionChanged += (_, _) => OnKindChanged();
            NameBox.TextChanged += (_, _) => Validate();
            UrlBox.TextChanged += (_, _) =>
            {
                ShowLocal();
                HttpWarning.IsVisible = UnencryptedRemote(UrlBox.Text);
                Validate();
            };
            ModelBox.TextChanged += (_, _) => Validate();
            LocalBox.IsCheckedChanged += (_, _) =>
            {
                if (LocalBox.IsChecked == true && !LocalAllowed()) LocalBox.IsChecked = false;   // auch von außen gesetzt: nur mit lokaler Adresse
                ShowKeyState();
            };
            KeyBox.TextChanged += (_, _) => ShowKeyState();
            RemoveKeyButton.Click += (_, _) =>
            {
                _removeKey = true;
                ShowKeyState();
                KeyBox.Focus(NavigationMethod.Tab);
            };
            TestButton.Click += (_, _) => _ = TestAsync();
            OkButton.Click += (_, _) => Accept();
            CancelButton.Click += (_, _) => Cancel();
            _ = CancelTestWhenClosedAsync();
        }

        /// <param name="existing">Der zu bearbeitende Anbieter; null = neu.</param>
        /// <param name="keyStored">Für ihn ist ein Schlüssel gespeichert.</param>
        /// <param name="newId">Id eines neuen Anbieters dieser Art (eindeutig, nie wiederverwendet).</param>
        /// <param name="test">Verbindungstest im Hintergrund.</param>
        public KiProviderDialog(KiProviderConfig? existing, bool keyStored, Func<KiProviderKind, string> newId, KiProviderTest test) : this()
        {
            _existing = existing?.Copy();
            _keyStored = existing != null && keyStored;
            _newId = newId;
            _test = test;
            Heading.Text = existing == null ? L.T("KI-Anbieter hinzufügen") : L.T("KI-Anbieter bearbeiten");
            Avalonia.Automation.AutomationProperties.SetName(this, Heading.Text);
            _updating = true;
            try
            {
                if (existing != null)
                {
                    KindBox.SelectedIndex = Math.Max(0, Array.IndexOf(Kinds, existing.Kind));
                    NameBox.Text = existing.Name;
                    UrlBox.Text = existing.BaseUrl;
                    ModelBox.Text = existing.DefaultModel;
                    LocalBox.IsChecked = existing.IsLocal;
                }
                else NameBox.Text = DefaultName(KiProviderKind.Anthropic);
            }
            finally { _updating = false; }
            ShowKind();
            ShowKeyState();
            Validate();
        }

        public override void FocusInitial() => (_existing == null ? (Avalonia.Controls.Control)KindBox : NameBox).Focus(NavigationMethod.Tab);

        KiProviderKind Kind => Kinds[Math.Clamp(KindBox.SelectedIndex, 0, Kinds.Length - 1)];

        bool Typed => !string.IsNullOrWhiteSpace(KeyBox.Text);

        static string DefaultName(KiProviderKind k) => k == KiProviderKind.Anthropic ? L.T("Claude (Anthropic)") : L.T("OpenAI-kompatibel");

        /// <summary>Andere Art: ein vorgeschlagener (oder leerer) Name folgt ihr; Vorgaben und „lokal“ passen sich an.</summary>
        void OnKindChanged()
        {
            if (_updating) return;
            string name = (NameBox.Text ?? "").Trim();
            if (name.Length == 0 || Kinds.Any(k => name == DefaultName(k))) NameBox.Text = DefaultName(Kind);
            ShowKind();
            Validate();
        }

        /// <summary>Vorgaben der Art als Platzhalter; Anthropic ist nie lokal.</summary>
        void ShowKind()
        {
            bool anthropic = Kind == KiProviderKind.Anthropic;
            UrlBox.PlaceholderText = anthropic ? L.F("leer: {0}", DefaultAnthropicUrl) : L.F("z. B. {0}", ExampleLocalUrl);
            ModelBox.PlaceholderText = anthropic
                ? KiService.ModelFor(new KiProviderConfig { Kind = KiProviderKind.Anthropic }, new KiRoute())
                : L.T("z. B. llama3");
            ShowLocal();
            ShowKeyState();
        }

        /// <summary>
        /// „Lokal“ nur für einen OpenAI-kompatiblen Dienst mit lokaler Adresse (<see cref="KiProviderConfig.IsLocalAddress"/>) – sonst sagte die
        /// Rückfrage „bleibt im eigenen Rechner bzw. Netz“ für einen entfernten Dienst, und das Monatslimit griffe nicht.
        /// </summary>
        bool LocalAllowed() => Kind == KiProviderKind.OpenAiCompatible && KiProviderConfig.IsLocalAddress(UrlBox.Text);

        /// <summary>
        /// Geht die Adresse unverschlüsselt (http://) aus dem eigenen Rechner bzw. Netz hinaus (<see cref="KiProviderConfig.IsLocalAddress"/>)?
        /// Dann wären Schlüssel und Inhalte unterwegs lesbar – das Formular warnt (gespeichert werden darf sie trotzdem).
        /// </summary>
        internal static bool UnencryptedRemote(string? url)
            => Uri.TryCreate((url ?? "").Trim(), UriKind.Absolute, out Uri? u) && u.Scheme == Uri.UriSchemeHttp && !KiProviderConfig.IsLocalAddress(url);

        /// <summary>Kästchen „lokal“ nur bei lokaler Adresse setzbar (sonst abgewählt), für OpenAI-kompatible Dienste mit Hinweis warum.</summary>
        void ShowLocal()
        {
            bool allowed = LocalAllowed();
            if (!allowed && LocalBox.IsChecked == true) LocalBox.IsChecked = false;
            LocalBox.IsEnabled = allowed;
            LocalHint.IsVisible = !allowed && Kind == KiProviderKind.OpenAiCompatible;
        }

        /// <summary>Id des Anbieters: die bisherige, für einen neuen eine je Art (für Tests und Übernehmen dieselbe).</summary>
        string Id()
        {
            if (_existing != null) return _existing.Id;
            if (!_newIds.TryGetValue(Kind, out string? id)) _newIds[Kind] = id = _newId(Kind);
            return id;
        }

        /// <summary>Nur „gespeichert“ oder „fehlt“ – den Schlüssel selbst zeigt das Formular nie.</summary>
        void ShowKeyState()
        {
            KeyStatus.Text = Typed ? L.T("Neuer Schlüssel – wird beim Übernehmen gespeichert")
                : _keyStored && _removeKey ? L.T("Schlüssel wird beim Übernehmen entfernt")
                : _keyStored ? L.T("Schlüssel gespeichert")
                : LocalBox.IsChecked == true ? L.T("Lokal: kein Schlüssel nötig")
                : L.T("Kein Schlüssel gespeichert");
            RemoveKeyButton.IsVisible = _keyStored && !_removeKey && !Typed;
            KeyBox.PlaceholderText = _keyStored && !_removeKey ? L.T("gespeichert – zum Ändern neu eingeben") : "";
        }

        /// <summary>Was an den Eingaben fehlt oder falsch ist (null: in Ordnung).</summary>
        string? ProblemText()
        {
            if (string.IsNullOrWhiteSpace(NameBox.Text)) return L.T("Bitte einen Namen eingeben.");
            string url = (UrlBox.Text ?? "").Trim();
            if (url.Length == 0)
            {
                if (Kind == KiProviderKind.OpenAiCompatible) return L.T("Bitte die Adresse des Dienstes eingeben.");
            }
            else if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps))
                return L.T("Die Adresse muss mit http:// oder https:// beginnen.");
            if (Kind == KiProviderKind.OpenAiCompatible && string.IsNullOrWhiteSpace(ModelBox.Text)) return L.T("Bitte ein Modell eingeben.");
            return null;
        }

        void Validate()
        {
            if (_updating) return;
            string? p = ProblemText();
            Problem.Text = p;
            Problem.IsVisible = p != null;
            OkButton.IsEnabled = p == null;
        }

        KiProviderConfig Build(string id) => new()
        {
            Id = id,
            Name = (NameBox.Text ?? "").Trim(),
            Kind = Kind,
            BaseUrl = (UrlBox.Text ?? "").Trim().TrimEnd('/'),
            IsLocal = LocalBox.IsChecked == true && LocalAllowed(),
            DefaultModel = (ModelBox.Text ?? "").Trim(),
        };

        void Accept()
        {
            Validate();
            if (!OkButton.IsEnabled) return;
            string? key = Typed ? KeyBox.Text!.Trim() : null;
            Close(new KiProviderEdit(Build(Id()), key, key == null && _removeKey));
        }

        /// <summary>„Verbindung testen“: im Hintergrund mit den Eingaben des Formulars; ein neuer Test ersetzt einen laufenden.</summary>
        async Task TestAsync()
        {
            if (_test == null) return;
            if (ProblemText() is { } problem)
            {
                ShowTest(problem, error: true);
                return;
            }
            _testCts?.Cancel();
            var cts = _testCts = new CancellationTokenSource();
            int run = ++_testRun;
            string? typed = Typed ? KeyBox.Text!.Trim() : null;
            KiProviderConfig c = Build(Id());
            bool useStored = _existing != null && _keyStored && !_removeKey;
            TestButton.IsEnabled = false;
            ShowTest(L.T("Verbindung wird getestet …"), error: false);
            string? result;
            try { result = await _test(c, typed, useStored, cts.Token); }
            catch (OperationCanceledException) { return; }   // geschlossen oder von einem neuen Test abgelöst
            catch (Exception ex)
            {
                // bewusst jede Ausnahme: der Test darf den Dialog nie beenden (die Meldung nennt nur die Art des Fehlers)
                Trace.TraceError(@"Verbindungstest: " + ex.GetType().Name);
                result = L.F("Der Verbindungstest ist gescheitert: {0}", ex.GetType().Name);
            }
            finally
            {
                if (run == _testRun) TestButton.IsEnabled = true;
            }
            if (IsClosed || run != _testRun) return;
            ShowTest(result ?? L.T("Verbindung in Ordnung."), error: result != null);
        }

        void ShowTest(string text, bool error)
        {
            TestResult.Text = text;
            TestResult.Classes.Set(ErrorClass, error);
        }

        async Task CancelTestWhenClosedAsync()
        {
            await Result;
            _testCts?.Cancel();
        }
    }
}
