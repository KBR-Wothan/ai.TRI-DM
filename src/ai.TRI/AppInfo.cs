using System;
using System.IO;
using System.Reflection;

namespace Aitri
{
    /// <summary>Name und Version des Programms; die Version kommt aus der Assembly (Quelle: Directory.Build.props).</summary>
    public static class AppInfo
    {
        public const string Name = "ai.TRI DATAmanager";

        /// <summary>Version als Major.Minor.Build, z. B. 0.1.0.</summary>
        public static string Version
        {
            get
            {
                var v = typeof(AppInfo).Assembly.GetName().Version;
                return v == null ? "0.0.0" : v.Major + "." + v.Minor + "." + (v.Build < 0 ? 0 : v.Build);
            }
        }

        public static string Title => Name + " " + Version;

        /// <summary>Die laufende Programmdatei (für Autostart und neue Prozesse wie <c>--inbox</c>); ohne Angabe des Systems ai.TRI.exe im Programmordner.</summary>
        public static string ExePath => Environment.ProcessPath is { Length: > 0 } p ? p : Path.Combine(AppContext.BaseDirectory, @"ai.TRI.exe");
    }
}
