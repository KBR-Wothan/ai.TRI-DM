using System;
using System.IO;
using System.Threading.Tasks;

namespace Aitri
{
    /// <summary>
    /// zip-Archive wie Ordner (Konzept 5.1) – das Verhalten der Befehle, die im zip anders wirken: öffnen (Enter auf <c>.zip</c>,
    /// <c>nav.openArchive</c> auf jeder Datei), Ordner wechseln und verlassen (<c>nav.parent</c>, <c>nav.back</c>), inneres zip, Ansehen über den
    /// Temp-Ordner (<see cref="ZipTemp"/>), flache Ansicht, Namenssuche, Eigenschaften eines Eintrags. Registriert werden die Befehle bei
    /// <see cref="CoreCommands"/>, <see cref="ViewCommands"/>, <see cref="SearchCommands"/> und <see cref="ShellCommands"/>; ein zip ist nur lesbar
    /// (<see cref="CommandSelection.ZipReadOnlyReason"/>). Entpackt und gelesen wird nur im Hintergrund.
    /// </summary>
    public static class ZipCommands
    {
        /// <summary>Der Temp-Ordner der Dienste, angelegt beim ersten Gebrauch (der Ordner selbst erst beim ersten Entpacken).</summary>
        public static ZipTemp Temp(AppServices s) => s.ZipTemp ??= new ZipTemp();

        /// <summary>Das zip des aktiven Tabs, wenn er eins zeigt.</summary>
        internal static ZipSource? Of(CommandContext c) => c.Ws.Active.Active.List as ZipSource;

        /// <summary>Der Eintrag des Archivs unter dem Cursor (nicht ".."); null außerhalb eines zip.</summary>
        internal static ZipNode? Current(CommandContext c)
        {
            PanelTab tab = c.Ws.Active.Active;
            return tab.List is ZipSource zip && tab.View.Current is { IsParent: false } cur ? zip.NodeOf(tab.PathOf(cur)) : null;
        }

        // ---- Öffnen ----

        /// <summary>
        /// Zeigt die Datei <paramref name="file"/> als zip im aktiven Tab. Vorher wird im Hintergrund geprüft, ob sie eins ist (mit Wartehinweis,
        /// abbrechbar): sonst bleibt der Tab, wie er ist, und eine Meldung sagt es – „Keine zip-Datei: {0}“ (<paramref name="anyName"/>, Strg+Bild↓)
        /// bzw. der Grund (beschädigt, nicht lesbar). <paramref name="displayPath"/>: wie das Archiv heißt (beim inneren zip sein Pfad im äußeren).
        /// </summary>
        public static async Task OpenAsync(CommandContext c, string file, string displayPath, ZipSource? outer, bool anyName)
        {
            IFileSystem fs = c.Platform.Fs;
            PanelTab tab = c.Ws.Active.Active;
            string name = FsPath.Name(displayPath);
            try
            {
                await c.Ui.RunCancelableAsync(L.T("Das Archiv wird geprüft …"), async ct =>
                {
                    await ZipSource.CheckAsync(fs, file, ct);
                    return true;
                });
            }
            catch (InvalidDataException e)
            {
                c.Ui.Notify(anyName ? L.F("Keine zip-Datei: {0}", name) : L.F("{0}: {1}", name, e.Message), error: true);
                return;
            }
            catch (FsException e)
            {
                c.Ui.Notify(e.Message, error: true);
                return;
            }
            await tab.ShowListAsync(new ZipSource(fs, file, displayPath, "", outer: outer));
        }

        /// <summary>
        /// Enter in einem zip: Ordner → hinein; inneres <c>.zip</c> → öffnen (<see cref="OpenNestedAsync"/>); jede andere Datei → Ansehen (F3,
        /// Festlegung 4: nichts startet aus dem Temp-Ordner).
        /// </summary>
        internal static Task OpenEntryAsync(CommandContext c, ZipSource zip, FileItem cur)
        {
            PanelTab tab = c.Ws.Active.Active;
            string path = tab.PathOf(cur);
            if (zip.NodeOf(path) is not { } node) return Task.CompletedTask;
            if (node.IsDir) return tab.ShowListAsync(zip.Folder(node.Inner));
            if (ZipCatalog.IsZipName(node.Name)) return OpenNestedAsync(c, zip, node, path, anyName: false);
            return ViewAsync(c, zip, node, path);
        }

        /// <summary>
        /// Ein zip im zip (bzw. Strg+Bild↓ auf einem Eintrag): bis <see cref="ZipTemp.NestedLimit"/> in den Temp-Ordner entpacken und öffnen; das
        /// äußere bleibt erreichbar (<c>nav.parent</c> an der Wurzel des inneren). Größer: „Das innere zip ist größer als 512 MB – erst entpacken.“
        /// </summary>
        internal static async Task OpenNestedAsync(CommandContext c, ZipSource zip, ZipNode node, string path, bool anyName)
        {
            ZipTemp temp = Temp(c.Services);
            if (node.Size > temp.NestedLimit)
            {
                c.Ui.Notify(L.T("Das innere zip ist größer als 512 MB – erst entpacken."), error: true);
                return;
            }
            string? file = await ExtractAsync(c, zip, node, temp.NestedLimit);
            if (file == null) return;
            PanelTab tab = c.Ws.Active.Active;
            await OpenAsync(c, file, path, zip, anyName);
            if (tab.List is not ZipSource { Outer: not null } inner || !string.Equals(inner.ZipFile, file, StringComparison.Ordinal))
                _ = Task.Run(() => temp.Release(file));   // kein zip: die Kopie wird nicht gebraucht
        }

        /// <summary>
        /// <c>nav.parent</c> und <c>nav.back</c> im zip: eine Ebene höher (der Cursor auf dem Ordner, aus dem man kommt); an der obersten Ebene
        /// zurück ins äußere zip bzw. aus dem Archiv hinaus in seinen Ordner, der Cursor auf dem Archiv.
        /// </summary>
        internal static async Task UpAsync(CommandContext c, ZipSource zip)
        {
            PanelTab tab = c.Ws.Active.Active;
            string from = CommandSelection.CurrentPath(c) ?? zip.BaseDir ?? zip.DisplayPath;
            if (zip.Parent() is { } up)
            {
                // aus einem Ordner: der Cursor auf ihm; aus der flachen Ansicht: auf dem, was die Datei enthält
                string? top = FsPath.TopBelow(up.BaseDir ?? up.DisplayPath, zip.IsFlat || zip.NameFilter != null ? from : zip.BaseDir ?? from,
                    c.Platform.Fs.NameComparer);
                await tab.ShowListAsync(up);
                if (top != null) tab.View.TrySelectPath(FsPath.Combine(up.BaseDir ?? up.DisplayPath, top));
                return;
            }
            if (zip.Outer is { } outer)
            {
                await tab.ShowListAsync(outer.Copy());
                tab.View.TrySelectPath(zip.DisplayPath);
                ZipTemp temp = Temp(c.Services);
                string file = zip.ZipFile;
                _ = Task.Run(() => temp.Release(file));   // die entpackte Kopie des inneren zip
                return;
            }
            await tab.LeaveListAsync(zip.ZipFile);
        }

        // ---- Ansehen ----

        /// <summary>
        /// F3 im zip: den Eintrag in den Temp-Ordner entpacken (Wartehinweis, abbrechbar) und im eingebauten Betrachter zeigen – mit seinem Pfad
        /// im Archiv; ist der Betrachter zu, wird die Kopie gelöscht. Verschlüsselt: „verschlüsselt – mit einem anderen Programm entpacken“.
        /// </summary>
        internal static async Task ViewAsync(CommandContext c, ZipSource zip, ZipNode node, string path)
        {
            if (node.IsDir)
            {
                c.Ui.Notify(L.T("Ordner lassen sich nicht ansehen."));
                return;
            }
            string? file = await ExtractAsync(c, zip, node);
            if (file == null) return;
            ZipTemp temp = Temp(c.Services);
            await c.Ui.OpenViewerAsync([file], 0, new ViewerOptions(null, null)
            {
                Shown = path,
                Closed = () => _ = Task.Run(() => temp.Release(file)),
            });
        }

        /// <summary>Entpackt den Eintrag mit Wartehinweis; scheitert es (verschlüsselt, nicht lesbar), sagt eine Meldung warum: null.</summary>
        static async Task<string?> ExtractAsync(CommandContext c, ZipSource zip, ZipNode node, long? limit = null)
        {
            ZipTemp temp = Temp(c.Services);
            try
            {
                return await c.Ui.RunCancelableAsync(L.F("{0} wird entpackt …", node.Name), ct => temp.ExtractAsync(zip, node, ct, limit));
            }
            catch (FsException e)
            {
                c.Ui.Notify(e.Message, error: true);
                return null;
            }
        }

        // ---- Ansichten ----

        /// <summary>Strg+B im zip: Ordneransicht ↔ alle Dateien darunter (zurück: der Cursor auf dem, was die Datei enthält).</summary>
        internal static Task ToggleFlatAsync(CommandContext c, ZipSource zip)
            => zip.IsFlat || zip.NameFilter != null ? UpAsync(c, zip) : c.Ws.Active.Active.ShowListAsync(zip.AsFlat());

        /// <summary>„Gehe zu Ordner des Eintrags“ in der flachen Ansicht bzw. Namenssuche eines zip: sein Ordner im Archiv, der Cursor auf ihm.</summary>
        internal static async Task GotoFolderAsync(CommandContext c, ZipSource zip)
        {
            PanelTab tab = c.Ws.Active.Active;
            if (CommandSelection.CurrentPath(c) is not { } path || zip.NodeOf(path) is not { } node) return;
            await tab.ShowListAsync(zip.Folder(ZipSource.FolderOf(node.Inner)));
            tab.View.TrySelectPath(path);
        }

        /// <summary>
        /// Alt+F7 im zip: nur ein Namensfeld (der Index und die Suche gehen nie in zips); das Ergebnis als neuer Tab im aktiven Panel mit den
        /// passenden Dateien unter dem gezeigten Ordner (<see cref="ZipSource.Search"/>).
        /// </summary>
        internal static async Task SearchAsync(CommandContext c, ZipSource zip)
        {
            string? name = await c.Ui.AskNameAsync(L.T("Im zip suchen"), "",
                n => string.IsNullOrWhiteSpace(n) ? L.T("Bitte einen Namen oder ein Muster eingeben, z. B. *.pdf") : null,
                L.T("Im zip wird nur nach Namen gesucht."));
            if (string.IsNullOrWhiteSpace(name)) return;
            PanelTab current = c.Ws.Active.Active;
            PanelTab tab = c.Ws.Active.NewTab(current.FolderPath, countVisit: false);
            await tab.ShowListAsync(zip.Search(name));
        }

        /// <summary>
        /// Suchfeld oben rechts im zip: wie Alt+F7 dort nur nach Namen (mit „Inhalt“ ein Hinweis, gesucht wird trotzdem nach Namen), das Ergebnis
        /// als neuer Tab mit den passenden Dateien unter dem gezeigten Ordner; steht der Tab schon auf einer Namenssuche im zip, ersetzt das neue
        /// Ergebnis sie (wie beim Suchfeld außerhalb). False: nichts gesucht (leerer Text).
        /// </summary>
        internal static bool QuickSearch(CommandContext c, ZipSource zip, string text, bool content)
        {
            text = text.Trim();
            if (text.Length == 0) return false;
            if (content) c.Ui.Notify(L.T("Im zip wird nur nach Namen gesucht."));
            PanelTab active = c.Ws.Active.Active;
            PanelTab tab = zip.NameFilter != null ? active : c.Ws.Active.NewTab(active.FolderPath, countVisit: false);
            Task shown = tab.ShowListAsync(zip.Search(text));
            _ = shown.ContinueWith(t => System.Diagnostics.Trace.TraceError(@"search.box zip: " + t.Exception?.GetBaseException()),
                System.Threading.CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            return true;
        }

        /// <summary>Eigenschaften im zip (Alt+Enter): gepackte und entpackte Größe, Datum, verschlüsselt, Pfad im Archiv.</summary>
        internal static Task ShowInfoAsync(CommandContext c)
            => Of(c) is { } zip && Current(c) is { } node ? c.Ui.ShowZipEntryInfoAsync(node, zip.DisplayPath) : Task.CompletedTask;
    }
}
