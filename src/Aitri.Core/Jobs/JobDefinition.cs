using System;
using System.Text.Json.Serialization;

namespace Aitri
{
    /// <summary>
    /// Was der Nutzer für einen Job bestätigt hat (Konzept 5.8): diese Datenarten an diesen Anbieter (Id und Ziel, <see cref="KiProviderConfig.TargetKey"/>)
    /// mit diesem Modell, und ob der Job ohne Rückfrage ändern (<see cref="AutoChanges"/>) bzw. ohne Fenster starten darf (<see cref="Scheduled"/>).
    /// </summary>
    public sealed class JobPreauth
    {
        public KiData Sends;
        public string ProviderId = "";
        public string Target = "";
        public string Model = "";
        public bool AutoChanges;
        public bool Scheduled;
        public DateTime ConfirmedUtc;
    }

    /// <summary>
    /// Ein Job: Einstellungsdatei &lt;Einstellungsort&gt;\Jobs\&lt;Name&gt;.json (<see cref="JobStore"/>), die Art steht in „art“. Jede Einstellung
    /// bleibt später änderbar; Änderungen gelten ab dem nächsten Lauf.
    /// </summary>
    [JsonPolymorphic(TypeDiscriminatorPropertyName = @"art")]
    [JsonDerivedType(typeof(InboxJob), @"belegeingang")]
    [JsonDerivedType(typeof(MirrorJob), @"spiegeln")]
    [JsonDerivedType(typeof(BackupJobDefinition), @"sichern")]
    public abstract class JobDefinition
    {
        public Guid Id = Guid.NewGuid();
        public string Name = "";
        public Schedule Schedule = new(ScheduleKind.Off);
        public bool RunOnAppStart;
        public JobPreauth? Preauth;

        /// <summary>
        /// Was der Job mit den jetzigen Einstellungen sendet (Datenarten, Anbieter, Ziel, Modell der wirksamen Route) und ob er ohne Rückfrage
        /// ändert oder ohne Fenster startet. Ohne Anbieter (keine Route, Anbieter fehlt) ist <see cref="JobPreauth.ProviderId"/> leer.
        /// </summary>
        public abstract JobPreauth Needs(KiSettings ki);

        /// <summary>Die Route, über die der Job die KI benutzt; null = keine. Jobs ohne KI behalten die Vorgabe.</summary>
        public virtual KiRoute? EffectiveRoute(KiSettings ki) => null;

        /// <summary>
        /// Deckt die gespeicherte Vorautorisierung ab, was der Job jetzt braucht (<see cref="Needs"/>)? Ja nur mit Anbieter, höchstens den
        /// bestätigten Datenarten, demselben Anbieter mit demselben Ziel und Modell, und Automatik bzw. Zeitplan nur, wenn bestätigt. Hat die
        /// wirksame Route „Jedes Mal fragen“, nie (ohne Fenster wird dann nichts gesendet, Festlegung R23).
        /// </summary>
        public bool PreauthCovers(KiSettings ki)
        {
            ArgumentNullException.ThrowIfNull(ki);
            JobPreauth? p = Preauth;
            if (p == null || EffectiveRoute(ki) is { AskEveryTime: true }) return false;
            JobPreauth n = Needs(ki);
            return n.ProviderId.Length > 0
                && (n.Sends & ~p.Sends) == KiData.None
                && string.Equals(n.ProviderId, p.ProviderId, StringComparison.Ordinal)
                && string.Equals(n.Target, p.Target, StringComparison.Ordinal)
                && string.Equals(n.Model, p.Model, StringComparison.Ordinal)
                && (!n.AutoChanges || p.AutoChanges)
                && (!n.Scheduled || p.Scheduled);
        }

        /// <summary>
        /// Schaltet aus, was ohne Fenster bzw. ohne Rückfrage läuft: Zeitplan (Minuten und Uhrzeit bleiben für ein späteres Einschalten) und
        /// „Beim Öffnen prüfen“; ein Job mit automatischem Modus schaltet ihn mit aus (<see cref="InboxJob"/>). Die Vorautorisierung bleibt.
        /// True, wenn sich etwas geändert hat.
        /// </summary>
        public virtual bool SwitchUnattendedOff()
        {
            Schedule s = Schedule ?? new Schedule(ScheduleKind.Off);
            bool changed = s.Kind != ScheduleKind.Off || RunOnAppStart;
            Schedule = s with { Kind = ScheduleKind.Off };
            RunOnAppStart = false;
            return changed;
        }

        /// <summary>
        /// „Erlaubnis entziehen“ (Konzept 5.8) – die eine Regel für Job-Fenster, Zieländerung eines Anbieters und Belegeingang: Vorautorisierung
        /// weg und alles aus, was ohne Fenster oder ohne Rückfrage läuft (<see cref="SwitchUnattendedOff"/>). Die Zustimmung im Tor nimmt der
        /// Aufrufer zurück. True, wenn sich etwas geändert hat.
        /// </summary>
        public bool WithdrawPreauth()
        {
            bool changed = Preauth != null;
            Preauth = null;
            return SwitchUnattendedOff() | changed;
        }

        /// <summary>Der eingerichtete Anbieter einer Route (nach Id); null ohne Route, ohne Anbieter-Id oder wenn es ihn nicht gibt.</summary>
        protected static KiProviderConfig? ProviderOf(KiSettings ki, KiRoute? route)
        {
            if (route == null || string.IsNullOrEmpty(route.ProviderId)) return null;
            string id = route.ProviderId;
            return ki.Providers?.Find(x => x != null && string.Equals(x.Id, id, StringComparison.Ordinal));
        }

        /// <summary>Nach dem Lesen einer (von Hand bearbeiteten) Datei: fehlende Werte auf die Vorgaben.</summary>
        internal virtual void Normalize()
        {
            Name ??= "";
            Schedule ??= new Schedule(ScheduleKind.Off);
            if (Preauth != null)
            {
                Preauth.ProviderId ??= "";
                Preauth.Target ??= "";
                Preauth.Model ??= "";
            }
        }
    }
}
