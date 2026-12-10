namespace Aitri
{
    /// <summary>Alles, was ein Befehl beim Ausführen braucht. Die Oberfläche erzeugt ihn je Tastendruck bzw. Aufruf frisch.</summary>
    public sealed class CommandContext
    {
        public required Workspace Ws;
        public required IPlatform Platform;
        public required IUiHost Ui;
        public required AppServices Services;
    }
}
