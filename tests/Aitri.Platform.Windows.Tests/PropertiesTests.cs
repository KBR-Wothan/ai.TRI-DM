using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace Aitri.Platform.Windows.Tests
{
    /// <summary>
    /// Das Eigenschaftenfenster ohne Anzeige: für mehrere Dateien wird die Auswahl als IDataObject gebaut (das, was SHMultiFileProperties
    /// bekommt) – über einen Testhaken statt des Fensters; ein fehlender Pfad wird zur Fehlermeldung; eine Shell, die nicht antwortet, gibt
    /// nach 5 s einen Fehler, und der aufgegebene Faden fordert danach nichts mehr an.
    /// </summary>
    public class PropertiesTests
    {
        static CancellationToken Ct => TestContext.Current.CancellationToken;

        [Fact]
        public async Task Properties_MultiFile_BuildsDataObject_UntilShowing()
        {
            using var t = new TempDir();
            string a = t.P("R-1043.pdf"), b = t.P("R-1100.pdf");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            bool gotData = false, enumerates = false;
            using var exited = new ManualResetEventSlim();
            var hooks = new WinProperties.TestHooks
            {
                Request = data =>
                {
                    gotData = data != null;
                    // über die Schnittstelle IDataObject (nicht IUnknown) aufrufbar – so, wie SHMultiFileProperties sie benutzt
                    enumerates = data?.EnumFormatEtc(ComTypes.DATADIR.DATADIR_GET) != null;
                },
                Exited = exited.Set,
            };

            await Task.Run(() => WinProperties.Show([a, b], hooks), Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct);

            Assert.True(gotData);
            Assert.True(enumerates);
            Assert.True(exited.Wait(TimeSpan.FromSeconds(10), Ct), "der Faden gibt alles frei und endet");
        }

        [Fact]
        public async Task Properties_MissingPaths_FsException()
        {
            using var t = new TempDir();
            File.WriteAllText(t.P("da.txt"), "x");
            bool requested = false;
            var hooks = new WinProperties.TestHooks { Request = _ => requested = true };

            // mehrere: der fehlende Pfad lässt sich nicht auflösen – Fehler, bevor etwas angefordert wird
            await Assert.ThrowsAsync<FsException>(() => Task.Run(() => WinProperties.Show([t.P("fehlt.txt"), t.P("da.txt")], hooks), Ct));
            Assert.False(requested);

            // einer: ShellExecuteEx ohne Oberfläche scheitert (es öffnet sich nichts)
            FsException single = await Assert.ThrowsAsync<FsException>(() => Task.Run(() => WinProperties.Show([t.P("fehlt.txt")]), Ct));
            Assert.Equal(FsError.NotFound, single.Error);
        }

        [Fact]
        public async Task Properties_HangingShell_TimesOutAfter5s_AbandonedRequestsNothing()
        {
            using var t = new TempDir();
            string a = t.P("a.txt"), b = t.P("b.txt");
            File.WriteAllText(a, "a");
            File.WriteAllText(b, "b");
            using var hang = new ManualResetEventSlim();
            using var exited = new ManualResetEventSlim();
            bool requested = false;
            var hooks = new WinProperties.TestHooks
            {
                BeforeRequest = () => hang.Wait(TimeSpan.FromSeconds(30)),   // wie ein Netzlaufwerk, das nicht antwortet
                Request = _ => requested = true,
                Exited = exited.Set,
            };

            var sw = Stopwatch.StartNew();
            FsException e = await Assert.ThrowsAsync<FsException>(() => Task.Run(() => WinProperties.Show([a, b], hooks), Ct));
            Assert.InRange(sw.Elapsed, TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6));
            Assert.False(string.IsNullOrWhiteSpace(e.Message));

            Assert.False(exited.IsSet);
            hang.Set();
            Assert.True(exited.Wait(TimeSpan.FromSeconds(10), Ct));
            Assert.False(requested);   // aufgegeben: kein Fenster mehr
        }
    }
}
