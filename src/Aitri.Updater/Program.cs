using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Aitri;
using Aitri.Updates;

// Hilfsprozess der Updates (aitri-updater.exe im Programmordner), gestartet von ai.TRI kurz vor dem eigenen Ende:
//   aitri-updater --dir <Programmordner> --package <zip> --manifest <json> --sig <sig> --wait <PID von ai.TRI>
// Ablauf (Protokoll: updater.log neben dem Paket):
//   1. warten, bis ai.TRI (PID) endet, dann bis kein anderer Prozess aus dem Programmordner mehr läuft (außer MCP-Brücken) – sonst Abbruch
//   2. Signatur des Manifests mit den eingebauten Schlüsseln, Version höher als die installierte, Paket offen ohne Schreibfreigabe: Größe,
//      SHA-256, Einträge – entpackt nach .update-neu
//   3. Austausch (UpdateSwap): alter Stand nach .update-alt, neuer in den Programmordner
//   4. ai.TRI.exe --update-ok <Datei> starten; legt die neue Fassung die Datei binnen StartWait an, ist das Update fertig. Sonst: beenden,
//      zurücktauschen, alten Stand starten.
// Jeder Fehler vor dem Austausch lässt den Programmordner unverändert; danach startet immer eine Fassung (neu oder alt). Meldungen an den
// Nutzer als Windows-Meldungsfenster.
return UpdaterMain.Run(args);

static class UpdaterMain
{
    static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(60);
    static readonly TimeSpan OthersWait = TimeSpan.FromSeconds(30);
    static readonly TimeSpan StartWait = TimeSpan.FromSeconds(120);

    static StreamWriter? _log;

    public static int Run(string[] args)
    {
        L.Init(L.Detect());
        var a = ParseArgs(args);
        if (a == null) return 2;
        string programDir = Path.GetFullPath(a[@"dir"]);
        string package = Path.GetFullPath(a[@"package"]);
        string workDir = Path.GetDirectoryName(package)!;
        try
        {
            _log = new StreamWriter(new FileStream(Path.Combine(workDir, @"updater.log"), FileMode.Append, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Log(@"Start: " + programDir);
        string exe = Path.Combine(programDir, @"ai.TRI.exe");

        // 1. warten
        if (int.TryParse(a[@"wait"], NumberStyles.None, CultureInfo.InvariantCulture, out int pid)) WaitForExit(pid);
        List<ProgramProcess> others = WaitForOthers(programDir);
        if (others.Count > 0)
        {
            Log(@"Abbruch: laufende Prozesse " + string.Join(@", ", others.Select(p => p.Id + @" " + p.Image)));
            Fail(L.F("Das Update ist nicht möglich, solange ai.TRI noch läuft (zum Beispiel ein weiteres Fenster oder ein Job): {0}",
                string.Join(@", ", others.Select(p => Path.GetFileName(p.Image) + @" (" + p.Id + @")"))), exe, null);
            return 1;
        }

        // 2.–4. prüfen, entpacken, austauschen, neue Fassung starten, notfalls zurück
        var installer = new UpdateInstaller(UpdateSignature.ReleaseKeys, () => StartNew(exe, programDir, workDir), Log);
        InstallOutcome outcome = installer.Run(programDir, package, a[@"manifest"], a[@"sig"]);
        switch (outcome)
        {
            case InstallOutcome.Done:
                return 0;
            case InstallOutcome.Broken:
                Fail(installer.Message!, null, null);
                return 1;
            default:
                WaitForOthers(programDir);
                Fail(installer.Message!, exe, null);
                return 1;
        }
    }

    /// <summary>Startet die neue Fassung mit --update-ok und wartet auf ihr Zeichen; meldet sie sich nicht, wird sie beendet.</summary>
    static bool StartNew(string exe, string programDir, string workDir)
    {
        string ok = Path.Combine(workDir, @"started-" + Guid.NewGuid().ToString(@"N") + @".ok");
        Process? started = null;
        try
        {
            started = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = programDir, ArgumentList = { UpdateNames.StartedOption, ok } });
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed < StartWait && !File.Exists(ok) && started is { HasExited: false }) Thread.Sleep(250);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log(@"Start der neuen Fassung gescheitert: " + e.Message);
        }
        if (File.Exists(ok))
        {
            TryDelete(ok);
            started?.Dispose();
            return true;
        }
        try
        {
            if (started is { HasExited: false }) started.Kill(entireProcessTree: true);
            started?.WaitForExit(10_000);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        started?.Dispose();
        WaitForOthers(programDir);
        return false;
    }

    static Dictionary<string, string>? ParseArgs(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            if (!args[i].StartsWith(@"--", StringComparison.Ordinal)) return null;
            d[args[i][2..]] = args[i + 1];
        }
        foreach (string k in new[] { @"dir", @"package", @"manifest", @"sig", @"wait" })
            if (!d.ContainsKey(k)) return null;
        return d;
    }

    static void WaitForExit(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            if (!p.WaitForExit(ExitWait)) Log(@"ai.TRI (" + pid + @") endet nicht rechtzeitig");
        }
        catch (ArgumentException) { /* schon beendet */ }
        catch (InvalidOperationException) { }
    }

    /// <summary>Wartet bis <see cref="OthersWait"/>, bis außer MCP-Brücken nichts mehr aus dem Programmordner läuft; gibt zurück, was noch läuft.</summary>
    static List<ProgramProcess> WaitForOthers(string programDir)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            List<ProgramProcess> left = ProgramProcesses.InFolder(programDir, Environment.ProcessId).Where(p => !p.IsMcpBridge).ToList();
            if (left.Count == 0 || sw.Elapsed > OthersWait) return left;
            Thread.Sleep(500);
        }
    }




    static void TryDelete(string p)
    {
        try { File.Delete(p); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Meldung zeigen, dann (wenn angegeben) ai.TRI wieder starten.</summary>
    static void Fail(string message, string? restartExe, string? args)
    {
        if (OperatingSystem.IsWindows()) MessageBoxW(IntPtr.Zero, message, L.T("ai.TRI – Update"), 0x30 /* MB_ICONWARNING */);
        if (restartExe == null || !File.Exists(restartExe)) return;
        try
        {
            Process.Start(new ProcessStartInfo(restartExe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(restartExe)!, Arguments = args ?? "" })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log(@"Neustart gescheitert: " + e.Message); }
    }

    static void Log(string line)
    {
        try { _log?.WriteLine(DateTime.Now.ToString(@"yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + @"  " + line); }
        catch (IOException) { }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
