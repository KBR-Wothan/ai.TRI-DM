using System.Reflection;

namespace Aitri
{
    /// <summary>Name und Version des Programms; die Version kommt aus der Assembly (Quelle: Directory.Build.props).</summary>
    public static class AppInfo
    {
        public const string Name = "AI.tri datamanager";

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
    }
}
