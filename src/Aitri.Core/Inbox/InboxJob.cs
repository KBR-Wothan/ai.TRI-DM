using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Aitri
{
    /// <summary>Ablegen (Konzept 5.8): immer über die Vorschlagsliste (5b) oder sicher erkannte Belege automatisch (5a).</summary>
    public enum FilingMode { ProposalList, AutoSafe }

    /// <summary>Bisherige Ordner nach einer Ordneränderung, deren Dateien liegen geblieben sind; null = keiner. Werden mit abgearbeitet.</summary>
    public sealed class LegacyDirs
    {
        public string? Input, Transfer, Error, Originals;
    }

    /// <summary>
    /// Der Job „Belegeingang“ (Konzept 5.1): vom Eingangsordner über Prüfung und Texterkennung in den Transferordner, Benennung durch die KI
    /// und Ablage im Archiv. Vorgaben wie in der Tabelle 5.1.
    /// </summary>
    public sealed class InboxJob : JobDefinition
    {
        /// <summary>Unterordner des Eingangs, wenn kein eigener Ordner eingestellt ist (Dateinamen, nicht übersetzt).</summary>
        public const string TransferFolder = @"Transfer", ErrorFolder = @"Fehler", OriginalsFolder = @"Originale";

        /// <summary>So lange müssen Größe und Änderungszeit einer Datei im Eingang unverändert sein, bevor sie gilt (Konzept 5.2 Nr. 1, fest).</summary>
        public const int SettleSeconds = 10;

        /// <summary>Leer = Vorgabe-Unterordner des Eingangs (<see cref="TransferPath"/>, <see cref="ErrorPath"/>, <see cref="OriginalsPath"/>).</summary>
        public string InputDir = "", TransferDir = "", ErrorDir = "", OriginalsDir = "";
        public bool KeepOriginals = true;
        public int KeepDays = 30;
        public string ArchiveRoot = "";
        /// <summary>Teilbäume, die nie Ziel sein dürfen, relativ zur Archivwurzel (der Ordner samt allen Unterordnern).</summary>
        public List<string> Excluded = [];
        /// <summary>
        /// Ordner, die selbst nie Ziel sein dürfen, deren Unterordner aber schon (Job-Fenster: „Unterordner einschließen“ aus), relativ zur
        /// Archivwurzel. Fehlt in älteren Job-Dateien (dann leer).
        /// </summary>
        public List<string> ExcludedFolderOnly = [];
        public string OcrLanguages = @"deu+eng";
        public int OcrDpi = 300;
        public bool OcrRotate = true;
        public bool OcrSkipText = true;
        /// <summary>
        /// Benennung: Vorlage, Hinweise, Seiten, Höchstlänge. <see cref="NamingProfile.MaxNameLength"/> zählt die Endung mit: 94 = 90 Zeichen
        /// Name + „.pdf“ (das Job-Fenster zeigt und nimmt den Wert − 4).
        /// </summary>
        public NamingProfile Naming = DefaultNaming();
        /// <summary>Höchstlänge des ganzen Zielpfads.</summary>
        public int MaxPathLength = 255;
        /// <summary>Eigene Route (Anbieter, Modell); null = die Route der Funktion in ki.json.</summary>
        public KiRoute? Route;
        public bool SendPageImages;
        public FilingMode Filing = FilingMode.ProposalList;
        public int MaxMb = 100, MaxPdfPages = 200, MaxExamples = 30;
        /// <summary>Name eines anderen Jobs, dessen Absenderliste dieser Job benutzt; null = eigene.</summary>
        public string? SendersOf;
        public LegacyDirs Legacy = new();

        static NamingProfile DefaultNaming() => new() { MaxNameLength = 94, MaxPages = 5, ImagesIfNoText = false };

        public string TransferPath() => TransferDir.Length > 0 ? TransferDir : Path.Combine(InputDir, TransferFolder);

        public string ErrorPath() => ErrorDir.Length > 0 ? ErrorDir : Path.Combine(InputDir, ErrorFolder);

        public string OriginalsPath() => OriginalsDir.Length > 0 ? OriginalsDir : Path.Combine(InputDir, OriginalsFolder);

        /// <summary>Wie <see cref="JobDefinition.SwitchUnattendedOff"/>, dazu automatisches Ablegen aus (nur noch über die Vorschlagsliste).</summary>
        public override bool SwitchUnattendedOff()
        {
            bool changed = Filing != FilingMode.ProposalList;
            Filing = FilingMode.ProposalList;
            return base.SwitchUnattendedOff() | changed;
        }

        /// <summary>
        /// Deckt die Vorautorisierung, was ein Schritt braucht? Für die Benennung (<paramref name="autoFiling"/> false) das Senden – Datenarten,
        /// Anbieter, Ziel, Modell, Zeitplan –, für das automatische Ablegen zusätzlich „ohne Rückfrage ändern“: <see cref="JobDefinition.PreauthCovers(KiSettings)"/>
        /// mit dem jeweiligen Ablegen. Die eine Regel für den Lauf und für „Jetzt abarbeiten“.
        /// </summary>
        public bool PreauthCovers(KiSettings ki, bool autoFiling)
        {
            InboxJob probe = Clone();
            probe.Filing = autoFiling ? FilingMode.AutoSafe : FilingMode.ProposalList;
            return probe.PreauthCovers(ki);
        }

        /// <summary>Tiefe Kopie über die Form der Job-Datei (das Job-Fenster bearbeitet eine Kopie; fehlende Werte wie beim Lesen auf die Vorgaben).</summary>
        public InboxJob Clone()
        {
            string text = System.Text.Json.JsonSerializer.Serialize<JobDefinition>(this, JobStore.Json);
            var copy = (InboxJob)(System.Text.Json.JsonSerializer.Deserialize<JobDefinition>(text, JobStore.Json)
                ?? throw new System.Text.Json.JsonException(@"null"));
            copy.Normalize();
            return copy;
        }

        /// <summary>Dieselben Einstellungen wie <paramref name="other"/> (verglichen in der Form der Job-Datei, auch Name und Id)?</summary>
        public bool SameSettings(InboxJob other)
        {
            ArgumentNullException.ThrowIfNull(other);
            return string.Equals(System.Text.Json.JsonSerializer.Serialize<JobDefinition>(this, JobStore.Json),
                System.Text.Json.JsonSerializer.Serialize<JobDefinition>(other, JobStore.Json), StringComparison.Ordinal);
        }

        /// <summary>
        /// Die wirksame Route: die eigene (<see cref="Route"/>, gilt dann allein – auch mit „Jedes Mal fragen“ und ohne Anbieter), sonst die der
        /// Funktion <see cref="KiFeature.Inbox"/> in ki.json; null, wenn es keine gibt. Dieselbe Regel wie <c>KiSettings.Resolve(f, route)</c>
        /// beim Senden (<see cref="KiService.SendJobAsync"/> mit <see cref="Route"/>).
        /// </summary>
        public override KiRoute? EffectiveRoute(KiSettings ki)
        {
            ArgumentNullException.ThrowIfNull(ki);
            return Route ?? ki.Routes?.GetValueOrDefault(KiFeature.Inbox);
        }

        /// <summary>
        /// Text, Hinweise, Namen und Dateiliste (mit „Seitenbilder senden“ auch Bilder) an Anbieter, Ziel und Modell der wirksamen Route;
        /// ohne Rückfrage geändert wird beim automatischen Ablegen, ohne Fenster gestartet mit Zeitplan oder „Beim Öffnen prüfen“.
        /// </summary>
        public override JobPreauth Needs(KiSettings ki)
        {
            ArgumentNullException.ThrowIfNull(ki);
            var n = new JobPreauth
            {
                Sends = KiData.Content | KiData.Hints | KiData.Names | KiData.FileList | (SendPageImages ? KiData.Images : KiData.None),
                AutoChanges = Filing == FilingMode.AutoSafe,
                Scheduled = (Schedule?.Kind ?? ScheduleKind.Off) != ScheduleKind.Off || RunOnAppStart,
            };
            KiRoute? route = EffectiveRoute(ki);
            if (ProviderOf(ki, route) is { } provider)
            {
                n.ProviderId = provider.Id;
                n.Target = provider.TargetKey();
                n.Model = KiService.ModelFor(provider, route!);
            }
            return n;
        }

        /// <summary>
        /// Fassung der Einstellungen, die einen Vorschlag bestimmen (Vorlage, Hinweise, Längen, Wurzel, Ausschlüsse, wirksame Route, Seiten,
        /// Seitenbilder): die ersten 16 Hex-Zeichen eines SHA-256. Ein Vorschlag mit anderer Fassung entstand vor einer Änderung. Die Route ist
        /// die wirksame (<see cref="EffectiveRoute"/>: die eigene oder die der Funktion „Belegeingang“ in <paramref name="ki"/>) mit Anbieter,
        /// dessen Ziel (<see cref="KiProviderConfig.TargetKey"/>), Modell (wie beim Senden, <see cref="KiService.ModelFor"/>) und Aufwand –
        /// ändert sich davon etwas in ki.json, gelten ältere Vorschläge als vor der Änderung erstellt.
        /// </summary>
        public string SettingsVersion(KiSettings ki)
        {
            ArgumentNullException.ThrowIfNull(ki);
            var sb = new StringBuilder();
            void Part(string? s)
            {
                s ??= "";
                sb.Append(s.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(s).Append('\n');
            }
            NamingProfile n = Naming ?? new NamingProfile();
            Part(n.Template);
            Part(n.Hints);
            Part(n.MaxNameLength.ToString(CultureInfo.InvariantCulture));
            Part(MaxPathLength.ToString(CultureInfo.InvariantCulture));
            Part(ArchiveRoot);
            List<string> excluded = (Excluded ?? []).Where(e => e != null).OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ThenBy(e => e, StringComparer.Ordinal).ToList();
            Part(excluded.Count.ToString(CultureInfo.InvariantCulture));
            foreach (string e in excluded) Part(e);
            // nur mit Einträgen: ältere Fassungen (ohne diese Angabe) bleiben gleich
            List<string> only = (ExcludedFolderOnly ?? []).Where(e => e != null).OrderBy(e => e, StringComparer.OrdinalIgnoreCase).ThenBy(e => e, StringComparer.Ordinal).ToList();
            if (only.Count > 0)
            {
                Part(@"only:" + only.Count.ToString(CultureInfo.InvariantCulture));
                foreach (string e in only) Part(e);
            }
            KiRoute? route = EffectiveRoute(ki);
            KiProviderConfig? provider = ProviderOf(ki, route);
            Part(route?.ProviderId);
            Part(provider?.TargetKey());
            Part(provider != null ? KiService.ModelFor(provider, route!) : route?.Model);
            Part(route?.Effort);
            Part(n.MaxPages.ToString(CultureInfo.InvariantCulture));
            Part(SendPageImages ? @"1" : @"0");
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }

        internal override void Normalize()
        {
            base.Normalize();
            InputDir ??= "";
            TransferDir ??= "";
            ErrorDir ??= "";
            OriginalsDir ??= "";
            ArchiveRoot ??= "";
            OcrLanguages ??= "";
            Excluded ??= [];
            Excluded.RemoveAll(e => e == null);
            ExcludedFolderOnly ??= [];
            ExcludedFolderOnly.RemoveAll(e => e == null);
            Naming ??= DefaultNaming();
            Naming.Template ??= new NamingProfile().Template;
            Naming.Hints ??= "";
            Legacy ??= new LegacyDirs();
            if (Route != null)
            {
                Route.ProviderId ??= "";
                Route.Model ??= "";
                Route.Effort ??= "";
            }
        }
    }
}
