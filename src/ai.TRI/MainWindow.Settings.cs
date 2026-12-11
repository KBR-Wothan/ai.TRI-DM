namespace Aitri
{
    /// <summary>
    /// Hauptfenster, dritter Teil: was Einstellungen und Tastenbelegung zur Laufzeit ändern – Sprache (alle offenen Texte neu), versteckte
    /// Dateien in allen Tabs und die geltende Tastenbelegung (Tastenweiterleitung und F-Tasten-Leiste). Schrift, Zeilenhöhe und Spalten
    /// wendet <see cref="ApplyListSettings"/> an. UI-Thread.
    /// </summary>
    public partial class MainWindow
    {
        /// <summary>
        /// Nach <see cref="L.Init"/>: setzt alle Texte des Fensters in der neuen Sprache – die <c>{l:Tr}</c>-Texte (auch die der offenen
        /// Überlagerung), Pfadleisten, Statuszeilen, Auftragsanzeige, Spaltenköpfe, Listen (Datums- und Größenformat) und F-Tasten-Leiste.
        /// </summary>
        public void Retranslate()
        {
            TrExtension.Retranslate();
            LeftPanel.Retranslate();
            RightPanel.Retranslate();
            Queue.Retranslate();
            RefreshTitleBar();
            ApplyListSettings();
        }

        /// <summary>Versteckte Dateien in allen Tabs beider Seiten zeigen oder nicht (wie der Befehl view.hidden).</summary>
        public void ApplyShowHidden(bool show)
        {
            if (_rt == null) return;
            foreach (PanelTab t in _rt.Ws.Left.Tabs) t.View.ShowHidden = show;
            foreach (PanelTab t in _rt.Ws.Right.Tabs) t.View.ShowHidden = show;
            SyncPanels();
        }

        /// <summary>Ab jetzt gilt <paramref name="keys"/>: für die Tasten, die F-Tasten-Leiste, Titelleiste, Palette und Befehlszeile.</summary>
        internal void SetKeys(KeyMap keys)
        {
            _rt!.Services.Keys = keys;
            _router!.Keys = keys;
            FKeys.Rebuild();
            RefreshTitleBar();
            ApplyCtrlClick();
            LeftPanel.UpdateEmptyHint();
            RightPanel.UpdateEmptyHint();
        }

        /// <summary>Die geltende Tastenbelegung wurde an Ort und Stelle geändert: F-Tasten-Leiste (auch ein-/ausblenden) und Tasten der Titelleiste neu.</summary>
        internal void KeysEdited()
        {
            FKeys.Rebuild();
            RefreshTitleBar();
            LeftPanel.UpdateEmptyHint();
            RightPanel.UpdateEmptyHint();
        }
    }
}
