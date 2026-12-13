using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace ToxArchiv
{
    /// <summary>
    /// Weitere Einstiege in den Zielassistenten für das Auftragsfenster: nur seine Seiten, die dort gebraucht werden, ohne ein
    /// neues Ziel anzulegen. „Ort ändern“ (PickPlace: Art → Ort bzw. Konto → Ordner), „Kennwort ändern“ (PickPassword: die
    /// Kennwortseite mit „erzeugen“/„eingeben“), „Notfallblatt“ (ConfirmSheet: die Seite Notfallblatt). Ablageart,
    /// Verbindungstest und Verbinden laufen dabei nie; der Assistent ändert weder den Auftrag noch ein Ziel.
    /// </summary>
    public sealed partial class TargetWizard
    {
        /// <summary>Wofür der Assistent geöffnet ist: ein neues Ziel (Vorgabe) oder einer der Einstiege des Auftragsfensters.</summary>
        enum Purpose { AddTarget, Place, Password, Sheet }

        Purpose purpose = Purpose.AddTarget;
        string chosenPassword;       // PickPassword: das neue Kennwort nach „Fertig“
        bool sheetConfirmed;         // ConfirmSheet: Haken gesetzt bei „Fertig“

        /// <summary>„Ort ändern …“: wählt einen neuen Ort für das Ziel current (Art, Konto, Ordner wie beim Anlegen; vorbelegt
        /// mit dem bisherigen). Liefert den gewählten Ort als BackupTarget (Kind, Remote, Path) oder null (abgebrochen). current
        /// bleibt unverändert; ob dort die Sicherung liegt, prüft danach TargetSetup.MoveCheck.</summary>
        public static BackupTarget PickPlace(BackupJob job, BackupTarget current)
        {
            return PickPlace(job, current, null);
        }

        /// <summary>Wie PickPlace(job, current), mit der Warteschlange für die Prüfung „Sicherung läuft?“ beim Anmelden.</summary>
        public static BackupTarget PickPlace(BackupJob job, BackupTarget current, BackupQueue queue)
        {
            using (var w = new TargetWizard(job) { Queue = queue })
            {
                w.purpose = Purpose.Place;
                w.Text = L.T("Ort ändern");
                w.kind = current.Kind;
                foreach (var kv in w.rbKind) kv.Value.Checked = kv.Key == current.Kind;
                if (current.IsCloud)
                {
                    try { w.account = AccountStore.Load().Find(a => string.Equals(a.Remote, current.Remote, StringComparison.OrdinalIgnoreCase)); } catch (Exception) { }
                    if (w.account == null) w.account = new Account { Remote = current.Remote, Kind = current.Kind, Name = TargetSetup.KindText(current.Kind) };
                }
                w.place = current.Path ?? "";
                w.GoTo(Page.Kind);
                if (w.ShowDialog(Form.ActiveForm) != DialogResult.OK || w.Result == null) return null;
                return new BackupTarget { Kind = w.Result.Kind, Remote = w.Result.Remote, Path = w.Result.Path };
            }
        }

        /// <summary>„Kennwort ändern …“: die Kennwortseite des Assistenten (erzeugen oder eigenes eingeben, geprüft mit
        /// JobSecret.EntryError). Liefert das neue Kennwort oder null (abgebrochen). Ändert nichts.</summary>
        public static string PickPassword(IWin32Window owner, BackupJob job)
        {
            using (var w = new TargetWizard(job))
            {
                w.purpose = Purpose.Password;
                w.Text = L.T("Kennwort ändern");
                w.secretStep = SecretStep.Create;
                w.GoTo(Page.Secret);
                if (w.ShowDialog(owner) != DialogResult.OK) return null;
                return w.chosenPassword;
            }
        }

        /// <summary>„Notfallblatt …“: die Seite Notfallblatt des Assistenten für den Auftrag job (alle seine verschlüsselten
        /// Ziele, mit dem vorgemerkten oder abgelegten Kennwort). Liefert true, wenn bei „Fertig“ die Bestätigung angehakt war,
        /// false ohne Haken, null bei Abbruch. Ändert nichts.</summary>
        public static bool? ConfirmSheet(IWin32Window owner, BackupJob job)
        {
            using (var w = new TargetWizard(job))
            {
                w.purpose = Purpose.Sheet;
                w.Text = L.T("Notfallblatt");
                w.secretStep = SecretStep.Create;   // bestätigen erst nach dem Speichern eines neuen Blatts
                w.GoTo(Page.Sheet);
                if (w.ShowDialog(owner) != DialogResult.OK) return null;
                return w.sheetConfirmed;
            }
        }

        /// <summary>Die Seiten eines Einstiegs des Auftragsfensters.</summary>
        List<Page> PurposeSequence()
        {
            switch (purpose)
            {
                case Purpose.Place:
                    return TargetSetup.IsCloud(kind)
                        ? new List<Page> { Page.Kind, Page.Account, Page.Folder }
                        : new List<Page> { Page.Kind, Page.Place };
                case Purpose.Password: return new List<Page> { Page.Secret };
                case Purpose.Sheet: return new List<Page> { Page.Sheet };
                default: throw new NotSupportedException(@"Purpose " + purpose);
            }
        }

        /// <summary>„Fertig“ auf der letzten Seite eines Einstiegs: Ergebnis übernehmen und schließen.</summary>
        void FinishPurpose()
        {
            switch (purpose)
            {
                case Purpose.Place: Result = Current(); break;
                case Purpose.Password:
                    if (newPassword == null) return;
                    chosenPassword = newPassword;
                    break;
                case Purpose.Sheet: sheetConfirmed = cbSheetConfirmed.Checked; break;
                default: throw new NotSupportedException(@"Purpose " + purpose);
            }
            DialogResult = DialogResult.OK;
        }
    }
}
