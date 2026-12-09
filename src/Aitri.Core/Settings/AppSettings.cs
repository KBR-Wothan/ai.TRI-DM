using System.Collections.Generic;

namespace Aitri
{
    public enum ThemeMode { System, Light, Dark }

    public sealed class CopyDefaults
    {
        public bool Verify;
        public bool KeepTimes = true;
        public bool KeepAttributes = true;
        public bool OnlyNewer;
    }

    /// <summary>settings.json.</summary>
    public sealed class AppSettings
    {
        /// <summary>"" = nach System.</summary>
        public string Language = "";
        public ThemeMode Theme;
        public string FontFamily = "";
        public double FontSize = 13;
        public bool Compact;
        /// <summary>Wird vom Befehl view.hidden mitgeführt (siehe CoreCommands).</summary>
        public bool ShowHidden;
        public bool ConfirmRecycle = true;
        public List<string> Columns = ["name", "ext", "size", "modified"];
        public CopyDefaults Copy = new();
    }
}