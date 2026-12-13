// Der übernommene Kern ruft Windows direkt auf (Native.cs: lange Pfade, FindFirstFileEx, Job-Objekte in ChildJob.cs, DPAPI).
// Bis zur Anbindung an die Plattformschicht (IFileSystem/WinFileSystem, WinProcessLauncher, ISecretStore) gilt er als Windows-only.
[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]
