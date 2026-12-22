using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace Aitri.Core.Tests
{
    [Collection(LanguageCollection.Name)]
    public class KeyMapTests
    {
        public KeyMapTests() => L.Init("de");   // Sprache selbst setzen: die Reihenfolge der Klassen in der Sammlung ist nicht fest

        /// <summary>
        /// Alle Befehle des Programms (Kern-, Datei-, Rückgängig-, Betrachter- und Belegeingang-Befehle …), die Windows-Anbindung mit einer
        /// Shell, die das Windows-Menü hat (wie unter Windows).
        /// </summary>
        internal static CommandRegistry AllCommands()
        {
            var r = new CommandRegistry();
            CoreCommands.Register(r);
            FileCommands.Register(r);
            UndoCommands.Register(r);
            ViewCommands.Register(r);
            InboxCommands.Register(r);
            KiCommands.Register(r);
            SearchCommands.Register(r);
            CompareCommands.Register(r);
            ArchiveCommands.Register(r);
            ChecksumCommands.Register(r);
            McpCommands.Register(r);
            ShellCommands.Register(r, new MenuShell());
            return r;
        }

        /// <summary>
        /// Befehle, die nur die Oberfläche selbst auslöst und die deshalb weder eine Taste der Vorlagen noch einen Platz in der Palette
        /// brauchen: cmdline.run läuft über Enter in der Befehlszeile (<see cref="FileCommands.RunCommandLine"/>, braucht deren Text).
        /// Jede weitere Ausnahme muss hier ausdrücklich eingetragen und begründet werden.
        /// </summary>
        static readonly string[] UiOnly = { "cmdline.run" };

        static KeyChord K(string s) => KeyChord.Parse(s);

        static string Keys(KeyMap m, string id) => string.Join(", ", m.For(id));

        // ---- KeyChord ----

        [Theory]
        [InlineData("Ctrl+Shift+P", "Ctrl+Shift+P")]
        [InlineData("shift+ctrl+p", "Ctrl+Shift+P")]
        [InlineData("Meta+Shift+Alt+Ctrl+F12", "Ctrl+Alt+Shift+Meta+F12")]
        [InlineData(" Alt + D3 ", "Alt+D3")]
        [InlineData("Cmd+G", "Meta+G")]
        [InlineData("oempipe", "OemPipe")]
        [InlineData("Ctrl+PageUp", "Ctrl+PageUp")]
        public void KeyChord_ParseToStringRoundTrip(string input, string canonical)
        {
            var k = K(input);
            Assert.Equal(canonical, k.ToString());
            Assert.Equal(k, K(k.ToString()));
        }

        [Fact]
        public void KeyChord_AllKeyNames_RoundTrip()
        {
            var names = new List<string>();
            for (char c = 'A'; c <= 'Z'; c++) names.Add(c.ToString());
            for (int i = 0; i <= 9; i++) names.Add("D" + i);
            for (int i = 1; i <= 12; i++) names.Add("F" + i);
            names.AddRange(new[] { "Enter", "Back", "Tab", "Space", "Insert", "Delete", "Left", "Right", "Up", "Down", "PageUp", "PageDown",
                "Home", "End", "Add", "Subtract", "Multiply", "OemPipe", "OemComma", "OemPeriod", "OemPlus", "OemMinus",
                "OemOpenBrackets", "OemCloseBrackets", "Escape" });
            foreach (var n in names)
            {
                var k = K("Ctrl+" + n);
                Assert.Equal(new KeyChord(Mods.Ctrl, n), k);
                Assert.Equal("Ctrl+" + n, k.ToString());
            }
        }

        [Theory]
        [InlineData("")]
        [InlineData("Ctrl+")]
        [InlineData("Ctrl+Shift")]
        [InlineData("A+B")]
        [InlineData("Ctrl+Gibtsnicht")]
        [InlineData("Hyper+A")]
        public void KeyChord_Parse_Invalid_Throws(string s)
        {
            Assert.Throws<FormatException>(() => K(s));
            Assert.False(KeyChord.TryParse(s, out _));
        }

        [Fact]
        public void KeyChord_Display_De_En_Mac()
        {
            try
            {
                L.Init("de");
                Assert.Equal("Strg+Umschalt+P", K("Ctrl+Shift+P").Display(false));
                Assert.Equal("Alt+←", K("Alt+Left").Display(false));
                Assert.Equal("Strg+,", K("Ctrl+OemComma").Display(false));
                Assert.Equal("Strg+\\", K("Ctrl+OemPipe").Display(false));
                Assert.Equal("Num +", K("Add").Display(false));
                Assert.Equal("Rücktaste", K("Back").Display(false));
                Assert.Equal("Strg+Bild↑", K("Ctrl+PageUp").Display(false));
                Assert.Equal("Alt+3", K("Alt+D3").Display(false));
                Assert.Equal("Alt+F4", K("Alt+F4").Display(false));

                L.Init("en");
                Assert.Equal("Ctrl+Shift+P", K("Ctrl+Shift+P").Display(false));
                Assert.Equal("Backspace", K("Back").Display(false));
                Assert.Equal("Ctrl+PgUp", K("Ctrl+PageUp").Display(false));
                Assert.Equal("Shift+Del", K("Shift+Delete").Display(false));

                Assert.Equal("⌘⇧P", K("Meta+Shift+P").Display(true));
                Assert.Equal("⌘⌥←", K("Meta+Alt+Left").Display(true));
                Assert.Equal("⌘⌫", K("Meta+Back").Display(true));
                Assert.Equal("⌃⇥", K("Ctrl+Tab").Display(true));
                Assert.Equal("⌘,", K("Meta+OemComma").Display(true));
            }
            finally { L.Init("de"); }
        }

        // ---- Vorlagen ----

        [Fact]
        public void Commander_MatchesStage1Table()
        {
            var expected = new Dictionary<string, string>
            {
                ["nav.open"] = "Enter",
                ["nav.parent"] = "Back, Ctrl+PageUp",
                ["nav.root"] = "Ctrl+OemPipe",
                ["nav.back"] = "Alt+Left",
                ["nav.forward"] = "Alt+Right",
                ["nav.refresh"] = "Ctrl+R",
                ["nav.drivesLeft"] = "Alt+F1",
                ["nav.drivesRight"] = "Alt+F2",
                ["nav.quickJump"] = "Ctrl+G",
                ["nav.favorites"] = "Ctrl+D",
                ["nav.openInLeft"] = "Ctrl+Left",
                ["nav.openInRight"] = "Ctrl+Right",
                ["nav.editPath"] = "Ctrl+L",
                ["nav.copyPath"] = "Ctrl+Shift+C",
                ["nav.gotoFolder"] = "Shift+Enter",
                ["nav.recentFolders"] = "",
                ["panel.switch"] = "Tab",
                ["panel.swap"] = "Ctrl+U",
                ["panel.sameFolder"] = "Ctrl+Shift+U",
                ["tab.new"] = "Ctrl+T",
                ["tab.close"] = "Ctrl+W",
                ["tab.next"] = "Ctrl+Tab",
                ["tab.prev"] = "Ctrl+Shift+Tab",
                ["view.hidden"] = "Ctrl+H",
                ["view.sortName"] = "Ctrl+F3",
                ["view.sortExt"] = "Ctrl+F4",
                ["view.sortDate"] = "Ctrl+F5",
                ["view.sortSize"] = "Ctrl+F6",
                ["view.sortCreated"] = "Ctrl+F7",
                ["view.sortFolder"] = "Ctrl+F8",
                ["view.flat"] = "Ctrl+B",
                ["view.columns"] = "",
                ["sel.toggle"] = "Insert",
                // Ordnergrößen (Stand 5): die Leertaste markiert und berechnet die Größe eines Ordners; Einfg markiert nur
                ["sel.toggleSize"] = "Space",
                ["dir.sizesAll"] = "Alt+Shift+Enter",
                ["sel.pattern"] = "Add",
                ["sel.unpattern"] = "Subtract",
                ["sel.invert"] = "Multiply",
                ["sel.all"] = "Ctrl+A",
                ["sel.none"] = "Ctrl+Shift+A",
                ["cmdline.focus"] = "Ctrl+K",
                ["cmdline.insertName"] = "Ctrl+Enter",
                ["cmdline.insertPath"] = "Ctrl+Shift+Enter",
                ["app.palette"] = "Ctrl+P",
                ["app.settings"] = "Ctrl+OemComma",
                ["app.keymap"] = "",
                ["app.queue"] = "Ctrl+J",
                ["app.quit"] = "Alt+F4",
                ["app.info"] = "",
                ["app.checkUpdates"] = "",
                ["history.clear"] = "",
                ["file.copy"] = "F5",
                ["file.move"] = "F6",
                ["clip.cut"] = "Ctrl+X",
                ["clip.copy"] = "Ctrl+C",
                ["clip.paste"] = "Ctrl+V",
                ["file.delete"] = "F8, Delete",
                ["file.deletePermanent"] = "Shift+F8, Shift+Delete",
                ["file.mkdir"] = "F7",
                ["file.newFile"] = "Shift+F4",
                ["file.rename"] = "F2, Shift+F6",
                ["file.multiRename"] = "Ctrl+M",
                ["file.openDefault"] = "",
                ["queue.pauseAll"] = "",
                ["queue.resumeAll"] = "",
                ["queue.cancelAll"] = "",
                ["cmdline.run"] = "",
                ["undo.last"] = "Ctrl+Z",
                ["undo.history"] = "",
                ["view.file"] = "F3",
                ["view.fileBuiltin"] = "Shift+F3",
                ["view.quick"] = "Ctrl+Q",
                ["edit.file"] = "F4",
                ["tab.duplicate"] = "",
                ["tab.closeOthers"] = "",
                ["tab.favorite"] = "",
                ["app.contextMenu"] = "Apps, Shift+F10",
                // wie im Explorer: Eigenschaften Alt+Eingabe; die übrigen Explorer-Befehle nur über Rechtsklickmenü und Palette
                ["file.properties"] = "Alt+Enter",
                ["nav.folderProperties"] = "",
                ["file.openWith"] = "",
                ["nav.terminal"] = "Ctrl+Shift+T",   // Stand 5: „Terminal hier“ mit Taste
                ["nav.terminalFolder"] = "",   // „Ordner im Terminal öffnen“: nur Rechtsklickmenü und Palette (per Taste belegbar)
                ["nav.openInNewTab"] = "",
                ["view.sortAscending"] = "",
                ["view.sortDescending"] = "",
                // Belegeingang: nur über die Palette (das Hauptfenster hat kein Menü)
                ["inbox.open"] = "",
                ["inbox.runNow"] = "",
                ["inbox.newJob"] = "",
                ["inbox.editJob"] = "",
                ["inbox.senders"] = "",
                ["naming.settings"] = "",
                // KI (Stand 4.1)
                ["ki.summarize"] = "Ctrl+Shift+Q",
                ["ki.organize"] = "Ctrl+Shift+O",
                ["ki.explainError"] = "Ctrl+Shift+E",
                // Suchindex: nur über die Palette (Anhalten auch per Klick in der Statuszeile)
                ["index.update"] = "",
                ["index.pause"] = "",
                ["index.create"] = "",   // Index für diesen Ordner anlegen: Palette, Kopfzeile „ohne Index“, Einstellungen
                // Suche: Alt+F7 (Mac Cmd+F); die Lückenliste über die Palette (und Klick auf die Lückenzeile)
                ["search.open"] = "Alt+F7",
                ["search.box"] = "Ctrl+F, Ctrl+E",   // Suchfeld oben rechts wie im Explorer
                ["search.gaps"] = "",
                ["search.recognize"] = "",
                ["search.recognizeAgain"] = "",
                ["search.locations"] = "",
                // Ordnervergleich: Umschalt+F2 (Mac Cmd+Umschalt+K)
                ["compare.folders"] = "Shift+F2",
                ["tasks.open"] = "",
                ["overview.open"] = "",
                ["bestand.open"] = "",
                ["payments.open"] = "",
                // zip (Stand 5): Als Archiv öffnen; Windows-Anbindung: Weitere Optionen (Windows) (Eigenschaften und Terminal oben)
                ["nav.openArchive"] = "Ctrl+PageDown",
                ["shell.systemMenu"] = "Ctrl+Shift+F10",
                // Packen und Entpacken (Stand 5)
                ["zip.pack"] = "Alt+F5",
                ["zip.unpack"] = "Alt+F9",
                // Prüfsummen (Stand 5): nur über die Palette und das Rechtsklickmenü
                ["checksum.create"] = "",
                ["checksum.verify"] = "",
                // MCP (Stand 5): Einstellungen und Verlauf nur über die Palette
                ["mcp.settings"] = "",
                ["mcp.history"] = "",
                // Programmprotokoll: nur Palette und „Über ai.TRI“
                ["app.log"] = "",
            };
            for (int i = 1; i <= 9; i++) expected["nav.favorite" + i] = "Alt+D" + i;

            var m = KeyMap.FromTemplate("commander");
            Assert.Equal("commander", m.Template);
            foreach (var (id, keys) in expected) Assert.True(keys == Keys(m, id), $"{id}: erwartet \"{keys}\", ist \"{Keys(m, id)}\"");
            Assert.Equal(expected.Keys.OrderBy(x => x, StringComparer.Ordinal), AllCommands().All.Select(d => d.Id).OrderBy(x => x, StringComparer.Ordinal));
        }

        [Fact]
        public void Mac_UsesSpecChords_NoFunctionKeys_MetaEverywhere()
        {
            var m = KeyMap.FromTemplate("mac");
            Assert.Equal("mac", m.Template);
            Assert.Contains(K("Meta+Shift+P"), m.For("app.palette"));
            Assert.Contains(K("Meta+G"), m.For("nav.quickJump"));
            // Dateibefehle nach Konzept 5.3 (Mac-Spalte)
            var files = new Dictionary<string, string>
            {
                ["file.copy"] = "Shift+Meta+C",
                ["file.move"] = "Shift+Meta+M",
                ["clip.cut"] = "Meta+X",
                ["clip.copy"] = "Meta+C",
                ["clip.paste"] = "Meta+V",
                ["file.rename"] = "Enter, Meta+R",
                ["file.multiRename"] = "Shift+Meta+R",
                ["file.mkdir"] = "Shift+Meta+N",
                ["file.newFile"] = "Alt+Meta+N",
                ["file.delete"] = "Meta+Back",
                ["file.deletePermanent"] = "Alt+Meta+Back",
                ["undo.last"] = "Meta+Z",
                ["view.file"] = "Meta+Y",
                ["view.fileBuiltin"] = "Shift+Meta+Y",
                ["view.quick"] = "Alt+Meta+Y",
                ["edit.file"] = "Meta+E",
            };
            foreach (var (id, keys) in files) Assert.True(keys == Keys(m, id), $"{id}: erwartet \"{keys}\", ist \"{Keys(m, id)}\"");
            // KI (Stand 4.1): Cmd+Alt statt Cmd+Umschalt (Cmd+Umschalt+Q meldet unter macOS ab)
            Assert.Equal("Alt+Meta+U", Keys(m, "ki.summarize"));
            Assert.Equal("Alt+Meta+O", Keys(m, "ki.organize"));
            Assert.Equal("Alt+Meta+E", Keys(m, "ki.explainError"));
            foreach (var d in AllCommands().All)
            {
                var keys = m.For(d.Id);
                Assert.DoesNotContain(keys, k => k.Key.Length > 1 && k.Key[0] == 'F' && char.IsDigit(k.Key[1]));
                // panel.switch (Tab) und die Leertaste (Markieren und Ordnergröße) sind einfache Tasten ohne Cmd-Entsprechung
                if (keys.Count > 0 && d.Id is not ("panel.switch" or "sel.toggleSize"))
                    Assert.True(keys.Any(k => k.Mods.HasFlag(Mods.Meta)), d.Id + " ohne Cmd-Kürzel");
            }
        }

        /// <summary>Vorlage „Windows Explorer“: die Kürzel des Explorers; was er nicht kennt, ohne Konflikt daneben.</summary>
        [Fact]
        public void Explorer_UsesExplorerShortcuts()
        {
            var m = KeyMap.FromTemplate("explorer");
            Assert.Equal("explorer", m.Template);
            var expected = new Dictionary<string, string>
            {
                ["file.rename"] = "F2",
                ["search.box"] = "F3, Ctrl+F, Ctrl+E",
                ["nav.editPath"] = "F4, Ctrl+L, Alt+D",
                ["nav.refresh"] = "F5, Ctrl+R",
                ["panel.switch"] = "Tab, F6",
                ["file.delete"] = "Delete, Ctrl+D",
                ["file.deletePermanent"] = "Shift+Delete",
                ["file.mkdir"] = "Ctrl+Shift+N",
                ["nav.back"] = "Back, Alt+Left",
                ["nav.parent"] = "Alt+Up, Ctrl+PageUp",
                ["clip.cut"] = "Ctrl+X",
                ["clip.copy"] = "Ctrl+C",
                ["clip.paste"] = "Ctrl+V",
                ["file.properties"] = "Alt+Enter",
                ["nav.copyPath"] = "Ctrl+Shift+C",
                ["view.quick"] = "Alt+P",
                ["nav.favorites"] = "Ctrl+Shift+D",
                ["file.copy"] = "Shift+F5",
                ["file.move"] = "Shift+F6",
                ["undo.last"] = "Ctrl+Z",
                ["sel.all"] = "Ctrl+A",
                // Stand 5 wie im Commander; Strg+Bild↓ als Gegenstück zu Strg+Bild↑ (übergeordneter Ordner)
                ["nav.openArchive"] = "Ctrl+PageDown",
                ["sel.toggleSize"] = "Space",
                ["sel.toggle"] = "Insert, Ctrl+Space",
                ["zip.pack"] = "Alt+F5",
                ["zip.unpack"] = "Alt+F9",
                ["dir.sizesAll"] = "Alt+Shift+Enter",
            };
            foreach (var (id, keys) in expected)
                Assert.True(Canon(keys) == Keys(m, id), $"{id}: erwartet \"{Canon(keys)}\", ist \"{Keys(m, id)}\"");
            Assert.Null(m.Lookup(K("F7")));   // F7/F8 des Commanders sind hier frei
            Assert.Null(m.Lookup(K("F8")));
        }

        static string Canon(string keys) => string.Join(", ", keys.Split(',').Select(k => KeyChord.Parse(k.Trim())));

        [Fact]
        public void Templates_SameCommandsHaveKeys()
        {
            var c = KeyMap.FromTemplate("commander");
            var m = KeyMap.FromTemplate("mac");
            var x = KeyMap.FromTemplate("explorer");
            foreach (var d in AllCommands().All)
            {
                // Ausnahme (Global Constraints): „Weitere Optionen (Windows)“ gibt es auf dem Mac nicht
                if (d.Id != "shell.systemMenu") Assert.True(c.For(d.Id).Count > 0 == m.For(d.Id).Count > 0, d.Id);
                Assert.True(c.For(d.Id).Count > 0 == x.For(d.Id).Count > 0, d.Id);
            }
        }

        /// <summary>
        /// Terminal hier, Eigenschaften und Weitere Optionen (Windows) mit den Tasten aus Festlegung 10, ohne Konflikt und ohne reservierte Taste;
        /// die Mac-Vorlage hat kein <c>shell.systemMenu</c> (es steht in der Palette). Kontextmenü-Taste und Umschalt+F10 bleiben beim eigenen Menü.
        /// </summary>
        [Fact]
        public void KeyMaps_TerminalPropertiesSystemMenu_AllTemplates_NoConflict()
        {
            var c = KeyMap.FromTemplate("commander");
            var m = KeyMap.FromTemplate("mac");
            var x = KeyMap.FromTemplate("explorer");
            Assert.Equal("Alt+Enter", Keys(c, "file.properties"));
            Assert.Equal("Ctrl+Shift+T", Keys(c, "nav.terminal"));
            Assert.Equal("Ctrl+Shift+F10", Keys(c, "shell.systemMenu"));
            Assert.Equal("Meta+I", Keys(m, "file.properties"));
            Assert.Equal("Alt+Meta+T", Keys(m, "nav.terminal"));
            Assert.Equal("Alt+Enter", Keys(x, "file.properties"));
            Assert.Equal("Ctrl+Shift+T", Keys(x, "nav.terminal"));
            Assert.Equal("Ctrl+Shift+F10", Keys(x, "shell.systemMenu"));
            Assert.Equal("Apps, Shift+F10", Keys(x, "app.contextMenu"));
            Assert.Empty(m.For("shell.systemMenu"));
            Assert.Equal("Apps, Shift+F10", Keys(c, "app.contextMenu"));
            foreach (KeyMap map in new[] { c, m, x })
            {
                Assert.Empty(map.Conflicts());
                foreach (string id in new[] { "file.properties", "nav.terminal", "shell.systemMenu" })
                    foreach (KeyChord k in map.For(id))
                    {
                        Assert.Equal(id, map.Lookup(k));
                        Assert.False(map.IsReserved(k), id);
                    }
            }
            CommandDef systemMenu = Assert.Single(AllCommands().All, d => d.Id == "shell.systemMenu");
            Assert.True(systemMenu.InPalette);
        }

        [Theory]
        [InlineData("commander")]
        [InlineData("explorer")]
        [InlineData("mac")]
        public void Templates_NoConflicts_BothTemplates(string template)
        {
            var m = KeyMap.FromTemplate(template);
            Assert.Empty(m.Conflicts());
            Assert.False(m.HasOverrides);
        }

        [Theory]
        [InlineData("commander")]
        [InlineData("explorer")]
        [InlineData("mac")]
        public void Templates_NoCommandOnReservedCtrl1to3(string template)
        {
            var m = KeyMap.FromTemplate(template);
            Assert.Subset(m.ReservedChords.ToHashSet(), KeyMap.Reserved.ToHashSet());
            foreach (var k in m.ReservedChords) Assert.Null(m.Lookup(k));
            foreach (var d in AllCommands().All) Assert.DoesNotContain(m.For(d.Id), m.IsReserved);
        }

        [Fact]
        public void Mac_ReservesCmd1to3()
        {
            var m = KeyMap.FromTemplate("mac");
            Assert.True(m.IsReserved(K("Meta+D2")));
            Assert.True(m.IsReserved(K("Ctrl+D1")));
            Assert.False(KeyMap.FromTemplate("commander").IsReserved(K("Meta+D2")));
            // Bereichsmenüs: Strg+1 … Strg+6 (Mac auch Cmd+1 … Cmd+6), in der Reihenfolge der Menüleiste
            Assert.True(m.IsReserved(K("Meta+D6")));
            Assert.False(m.IsReserved(K("Meta+D7")));
            Assert.Equal(5, m.AreaOf(K("Meta+D6")));
            Assert.Equal(0, KeyMap.FromTemplate("commander").AreaOf(K("Ctrl+D1")));
            Assert.Equal(-1, KeyMap.FromTemplate("commander").AreaOf(K("Alt+D1")));   // Alt+Ziffer: Favoriten
            Assert.Equal(-1, KeyMap.FromTemplate("commander").AreaOf(K("Ctrl+D7")));
        }

        [Theory]
        [InlineData("commander")]
        [InlineData("explorer")]
        [InlineData("mac")]
        public void Templates_EveryPaletteLessCommandHasKey(string template)
        {
            var m = KeyMap.FromTemplate(template);
            var paletteLess = AllCommands().All.Where(d => !d.InPalette && !UiOnly.Contains(d.Id)).ToList();
            Assert.NotEmpty(paletteLess);
            foreach (var d in paletteLess) Assert.True(m.For(d.Id).Count > 0, d.Id);
        }

        [Fact]
        public void EveryCommand_HasKeyOrPalette()
        {
            var all = AllCommands().All;
            Assert.NotEmpty(all);
            foreach (var template in KeyMapTemplates.Names)
            {
                var m = KeyMap.FromTemplate(template);
                foreach (var d in all)
                {
                    if (UiOnly.Contains(d.Id)) continue;     // begründete Ausnahmen, siehe UiOnly
                    Assert.True(d.InPalette || m.For(d.Id).Count > 0, $"{template}: {d.Id}");
                }
            }
        }

        [Fact]
        public void UiOnlyCommands_AreRegistered_HiddenFromPalette_WithoutTemplateKeys()
        {
            var all = AllCommands().All;
            foreach (string id in UiOnly)
            {
                var d = Assert.Single(all, x => x.Id == id);
                Assert.False(d.InPalette, id);
                foreach (var template in KeyMapTemplates.Names) Assert.Empty(KeyMap.FromTemplate(template).For(id));
            }
        }

        [Theory]
        [InlineData("commander")]
        [InlineData("explorer")]
        [InlineData("mac")]
        public void Templates_ReferToRegisteredCommands(string template)
        {
            var ids = AllCommands().All.Select(d => d.Id).ToHashSet();
            foreach (var id in KeyMapTemplates.Get(template).Keys)
                Assert.Contains(id, ids);
        }

        [Fact]
        public void FromTemplate_Unknown_Throws() => Assert.Throws<ArgumentException>(() => KeyMap.FromTemplate("emacs"));

        // ---- Belegung ändern ----

        [Fact]
        public void KeyMap_Lookup_FindsCommand()
        {
            var m = KeyMap.FromTemplate("commander");
            Assert.Equal("app.palette", m.Lookup(K("Ctrl+P")));
            Assert.Equal("nav.favorite3", m.Lookup(K("Alt+D3")));
            Assert.Equal("nav.parent", m.Lookup(K("Back")));
            Assert.Equal("view.quick", m.Lookup(K("Ctrl+Q")));
            Assert.Equal("ki.summarize", m.Lookup(K("Ctrl+Shift+Q")));
            Assert.Null(m.Lookup(K("Ctrl+Shift+F12")));
            Assert.Null(m.Lookup(default));
        }

        [Fact]
        public void KeyMap_Set_ChangesForAndLookup()
        {
            var m = KeyMap.FromTemplate("commander");
            m.Set("nav.refresh", new[] { K("F9"), K("Ctrl+R") });
            Assert.Equal("F9, Ctrl+R", Keys(m, "nav.refresh"));
            Assert.Equal("nav.refresh", m.Lookup(K("F9")));
            Assert.True(m.HasOverrides);

            m.Set("nav.refresh", Array.Empty<KeyChord>());
            Assert.Empty(m.For("nav.refresh"));
            Assert.Null(m.Lookup(K("Ctrl+R")));

            // zurück auf die Vorlage: keine eigene Änderung mehr
            m.Set("nav.refresh", new[] { K("Ctrl+R") });
            Assert.False(m.HasOverrides);
        }

        [Fact]
        public void KeyMap_Set_Reserved_Throws()
        {
            var m = KeyMap.FromTemplate("commander");
            var ex = Assert.Throws<ArgumentException>(() => m.Set("nav.refresh", new[] { K("F9"), K("Ctrl+D2") }));
            Assert.False(string.IsNullOrWhiteSpace(ex.Message));
            Assert.Equal("Ctrl+R", Keys(m, "nav.refresh"));   // nichts geändert
            Assert.Throws<ArgumentException>(() => KeyMap.FromTemplate("mac").Set("nav.refresh", new[] { K("Meta+D1") }));
        }

        [Fact]
        public void KeyMap_Conflicts_Reported()
        {
            var m = KeyMap.FromTemplate("commander");
            m.Set("view.hidden", new[] { K("Ctrl+H"), K("Ctrl+R") });
            m.Set("app.keymap", new[] { K("Ctrl+R") });
            var c = Assert.Single(m.Conflicts());
            Assert.Equal(K("Ctrl+R"), c.Chord);
            Assert.Equal(new[] { "app.keymap", "nav.refresh", "view.hidden" }, c.CommandIds);
            // eigene Belegung geht beim Nachschlagen vor
            Assert.NotEqual("nav.refresh", m.Lookup(K("Ctrl+R")));
        }

        [Fact]
        public void KeyMap_JsonRoundTrip_OnlyOverridesStored()
        {
            var m = KeyMap.FromTemplate("mac");
            m.Set("nav.refresh", new[] { K("Meta+Shift+F") });
            m.Set("history.clear", new[] { K("Meta+Alt+Shift+H") });
            m.Set("app.quit", Array.Empty<KeyChord>());
            m.Set("tab.new", m.For("tab.new").ToArray());    // unverändert: kein Eintrag

            string json = m.ToJson();
            using (var doc = JsonDocument.Parse(json))
            {
                Assert.Equal("mac", doc.RootElement.GetProperty("template").GetString());
                var ids = doc.RootElement.GetProperty("overrides").EnumerateObject().Select(p => p.Name).OrderBy(x => x, StringComparer.Ordinal);
                Assert.Equal(new[] { "app.quit", "history.clear", "nav.refresh" }, ids);
                Assert.Equal("Shift+Meta+F", doc.RootElement.GetProperty("overrides").GetProperty("nav.refresh")[0].GetString());
            }

            var back = KeyMap.FromJson(json);
            Assert.Equal("mac", back.Template);
            foreach (var d in AllCommands().All) Assert.Equal(m.For(d.Id), back.For(d.Id));
            Assert.Equal(json, back.ToJson());
        }

        [Fact]
        public void KeyMap_FromJson_SkipsBadEntries_UnknownTemplateIsCommander()
        {
            var m = KeyMap.FromJson("{\"template\":\"emacs\",\"overrides\":{\"nav.refresh\":[\"F9\",\"Kaputt+X\",\"Ctrl+D1\"],\"app.quit\":42,\"spaeter.befehl\":[\"Ctrl+Shift+F12\"]}}");
            Assert.Equal("commander", m.Template);
            Assert.Equal("F9", Keys(m, "nav.refresh"));
            Assert.Equal("Alt+F4", Keys(m, "app.quit"));
            Assert.Equal("spaeter.befehl", m.Lookup(K("Ctrl+Shift+F12")));   // unbekannte Befehle bleiben erhalten
            Assert.Contains("spaeter.befehl", m.ToJson());
        }

        [Fact]
        public void KeyMap_FromJson_Empty_IsCommander()
        {
            var m = KeyMap.FromJson("{}");
            Assert.Equal("commander", m.Template);
            Assert.False(m.HasOverrides);
        }

        // ---- Lostippen (Ruling R30), Erreichbarkeit, Import ----

        [Theory]
        [InlineData("Q", true)]
        [InlineData("Shift+Q", true)]
        [InlineData("D5", true)]
        [InlineData("OemComma", true)]
        [InlineData("OemMinus", true)]
        [InlineData("OemPlus", true)]                  // „+“ der Haupttastatur ist Text …
        [InlineData("Add", false)]                     // … Ziffernblock + - * sind benannte Tasten (Muster markieren)
        [InlineData("Subtract", false)]
        [InlineData("Multiply", false)]
        [InlineData("Shift+Add", false)]
        [InlineData("Space", true)]
        [InlineData("Shift+Space", true)]
        [InlineData("Back", true)]
        [InlineData("Escape", true)]
        [InlineData("Ctrl+Q", false)]
        [InlineData("Alt+Q", false)]
        [InlineData("Meta+D1", false)]
        [InlineData("Ctrl+Space", false)]
        [InlineData("Alt+Back", false)]
        [InlineData("Enter", false)]
        [InlineData("Tab", false)]
        [InlineData("Shift+Tab", false)]
        [InlineData("F5", false)]
        [InlineData("Shift+F8", false)]
        [InlineData("Left", false)]
        [InlineData("Down", false)]
        [InlineData("Insert", false)]
        [InlineData("Delete", false)]
        [InlineData("Home", false)]
        [InlineData("End", false)]
        [InlineData("PageUp", false)]
        [InlineData("PageDown", false)]
        public void KeyChord_IsTyping(string chord, bool typing) => Assert.Equal(typing, K(chord).IsTyping);

        /// <summary>Befehle, die nicht in der Palette stehen – nur per Taste erreichbar.</summary>
        static string[] KeyOnly() => AllCommands().All.Where(d => !d.InPalette).Select(d => d.Id).ToArray();

        [Fact]
        public void KeyMap_IsReachable_OwnKeyThatNoOtherCommandShadows()
        {
            var m = KeyMap.FromTemplate("commander");
            Assert.True(m.IsReachable("app.palette"));
            Assert.False(m.IsReachable("cmdline.run"));                     // hat nie eine Taste
            m.Set("tab.new", new[] { K("Ctrl+T"), K("Ctrl+P") });          // eigene Änderung geht beim Drücken vor
            Assert.False(m.IsReachable("app.palette"));
            m.Set("tab.new", new[] { K("Ctrl+T") });
            Assert.True(m.IsReachable("app.palette"));
            m.Set("app.palette", Array.Empty<KeyChord>());
            Assert.False(m.IsReachable("app.palette"));
        }

        /// <summary>
        /// I1: Angezeigt werden nur Tasten, die beim Drücken auch zum Befehl führen. Legt eine eigene Änderung Strg+Umschalt+C auf einen
        /// anderen Befehl, hat „Pfad kopieren“ keine wirksame Taste mehr; bei mehreren Tasten bleibt die nicht verdeckte.
        /// </summary>
        [Fact]
        public void KeyMap_Effective_OnlyKeysThatLeadToTheCommand()
        {
            var m = KeyMap.FromTemplate("commander");
            Assert.Equal(new[] { K("Ctrl+Shift+C") }, m.Effective("nav.copyPath"));
            Assert.Empty(m.Effective("cmdline.run"));

            m.Set("file.copy", new[] { K("F5"), K("Ctrl+Shift+C") });
            Assert.Empty(m.Effective("nav.copyPath"));
            Assert.Equal(new[] { K("Ctrl+Shift+C") }, m.For("nav.copyPath"));        // die Belegung selbst bleibt (die Tastenbelegung zeigt den Konflikt)
            Assert.Equal(new[] { K("F5"), K("Ctrl+Shift+C") }, m.Effective("file.copy"));

            m.Set("nav.refresh", new[] { K("Space"), K("Insert") });                  // verdeckt die Taste von „Markieren und Ordnergröße“
            Assert.Empty(m.Effective("sel.toggleSize"));
            Assert.Empty(m.Effective("sel.toggle"));
            m.Set("nav.refresh", new[] { K("Space") });
            Assert.Equal(new[] { K("Insert") }, m.Effective("sel.toggle"));
        }

        [Fact]
        public void KeyMap_EnsureReachable_RestoresTemplateKey_RemovesShadow()
        {
            var noKey = KeyMap.FromJson("{\"template\":\"commander\",\"overrides\":{\"app.palette\":[],\"nav.refresh\":[\"F9\"]}}");
            Assert.Equal(new[] { "app.palette" }, noKey.EnsureReachable(KeyOnly()));
            Assert.Equal("Ctrl+P", Keys(noKey, "app.palette"));
            Assert.Equal("F9", Keys(noKey, "nav.refresh"));                  // anderes bleibt

            var shadowed = KeyMap.FromJson("{\"template\":\"commander\",\"overrides\":{\"tab.new\":[\"Ctrl+T\",\"Ctrl+P\"]}}");
            Assert.Equal(new[] { "app.palette" }, shadowed.EnsureReachable(KeyOnly()));
            Assert.Equal("app.palette", shadowed.Lookup(K("Ctrl+P")));
            Assert.Equal("Ctrl+T", Keys(shadowed, "tab.new"));
            Assert.False(shadowed.HasOverrides);

            foreach (string t in KeyMapTemplates.Names)
                Assert.Empty(KeyMap.FromTemplate(t).EnsureReachable(KeyOnly()));   // cmdline.run hat auch in der Vorlage keine Taste
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("[1,2]")]
        [InlineData("kein json")]
        [InlineData("")]
        [InlineData("{\"template\":\"emacs\"}")]
        [InlineData("{\"overrides\":[\"F9\"]}")]
        [InlineData("{\"Language\":\"de\",\"Theme\":\"Dark\",\"Columns\":[\"name\",\"ext\"]}")]   // eine settings.json
        public void KeyMap_TryImport_RejectsWhatIsNoKeyMap(string json)
        {
            Assert.False(KeyMap.TryImport(json, out KeyMap? m));
            Assert.Null(m);
        }

        [Fact]
        public void KeyMap_TryImport_AcceptsKeyFiles()
        {
            var own = KeyMap.FromTemplate("mac");
            own.Set("nav.refresh", new[] { K("F9") });
            Assert.True(KeyMap.TryImport(own.ToJson(), out KeyMap? back));
            Assert.Equal("mac", back!.Template);
            Assert.Equal("F9", Keys(back, "nav.refresh"));

            Assert.True(KeyMap.TryImport("{\"overrides\":{\"nav.refresh\":[\"F9\"]}}", out back));
            Assert.Equal("commander", back!.Template);
            Assert.Equal("F9", Keys(back, "nav.refresh"));
            Assert.True(KeyMap.TryImport("{\"template\":\"commander\"}", out back));
            Assert.False(back!.HasOverrides);
        }
    }
}
