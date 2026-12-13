using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Aitri.Core.Tests
{
    /// <summary>
    /// Plan des Angleichens (Konzept 5.6, Task 13): Vorbelegung je Zustand und Vorlage, erlaubte Aktionen, Zähler der Vorschau – ohne
    /// Dateisystem. In der Sprach-Sammlung (Hinweise sind übersetzte Texte).
    /// </summary>
    [Collection(LanguageCollection.Name)]
    public class SyncPlanTests
    {
        public SyncPlanTests() => L.Init("de");

        static readonly DateTime T0 = new(2026, 3, 2, 10, 0, 0, DateTimeKind.Utc);

        static FileEntry F(string name, long size = 10, bool dir = false)
            => new() { Name = name, Kind = dir ? EntryKind.Directory : EntryKind.File, Size = size, ModifiedUtc = T0 };

        static CompareRow Row(CompareState s, string? left, string? right, bool folder = false, string? note = null, params CompareRow[] children)
            => new(s, left, right, left == null ? null : F(left, 10, folder), right == null ? null : F(right, 20, folder), folder, note, children);

        [Fact]
        public void Plan_Defaults_PerState_DeleteNeverPreset()
        {
            var rows = new[]
            {
                Row(CompareState.LeftOnly, "nurlinks.pdf", null),
                Row(CompareState.RightOnly, null, "nurrechts.pdf"),
                Row(CompareState.LeftNewer, "a.pdf", "a.pdf"),
                Row(CompareState.RightNewer, "b.pdf", "b.pdf"),
                Row(CompareState.Different, "c.pdf", "c.pdf"),
                Row(CompareState.TypeMismatch, "d", "d"),
                Row(CompareState.Unreadable, "e", null, note: "Links nicht lesbar"),
                Row(CompareState.Moved, "alt.pdf", "neu.pdf"),
                Row(CompareState.FolderMoved, "Alt", "Neu", folder: true),
                Row(CompareState.Equal, "g.pdf", "g.pdf"),
                Row(CompareState.LeftOnly, "Steuer", null, folder: true, null, Row(CompareState.LeftOnly, "Steuer\\2024.pdf".Replace('\\', FsPath.Separator), null)),
            };
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.BothComplete);
            Assert.Equal(12, items.Count);   // samt Kindzeile
            Assert.Equal(
                new[]
                {
                    SyncAction.CopyToRight, SyncAction.CopyToLeft, SyncAction.CopyToRight, SyncAction.CopyToLeft, SyncAction.Ignore, SyncAction.Ignore,
                    SyncAction.Ignore, SyncAction.Ignore, SyncAction.Ignore, SyncAction.Ignore, SyncAction.CopyToRight, SyncAction.CopyToRight,
                },
                items.Select(i => i.Action));
            Assert.DoesNotContain(items, i => i.Action is SyncAction.DeleteLeft or SyncAction.DeleteRight);
            Assert.Same(items[10], items[11].Parent);
            Assert.Same(items[11], Assert.Single(items[10].Children));
        }

        [Fact]
        public void Plan_RightLikeLeft_OnlyRightDeleteRight()
        {
            var rows = new[]
            {
                Row(CompareState.LeftOnly, "nurlinks.pdf", null),
                Row(CompareState.RightOnly, null, "nurrechts.pdf"),
                Row(CompareState.LeftNewer, "a.pdf", "a.pdf"),
                Row(CompareState.RightNewer, "b.pdf", "b.pdf"),
                Row(CompareState.Different, "c.pdf", "c.pdf"),
                Row(CompareState.TypeMismatch, "d", "d"),
                Row(CompareState.Unreadable, "e", null, note: "x"),
                Row(CompareState.Moved, "alt.pdf", "neu.pdf"),
                Row(CompareState.FolderMoved, "Alt", "Neu", folder: true),
                // „nur rechts“ mit Hinweis (linke Seite nicht ganz gelesen): beim Spiegeln nie gelöscht
                Row(CompareState.RightOnly, null, "vorsicht.pdf", note: "Die linke Seite wurde nicht ganz gelesen"),
            };
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.RightLikeLeft);
            Assert.Equal(
                new[]
                {
                    SyncAction.CopyToRight, SyncAction.DeleteRight, SyncAction.CopyToRight, SyncAction.CopyToRight, SyncAction.CopyToRight,
                    SyncAction.Ignore, SyncAction.Ignore, SyncAction.MatchRight, SyncAction.MatchRight, SyncAction.Ignore,
                },
                items.Select(i => i.Action));
        }

        [Fact]
        public void Allowed_MatchOnlyForMoved()
        {
            foreach (CompareState s in Enum.GetValues<CompareState>())
            {
                bool folder = s == CompareState.FolderMoved;
                CompareRow r = s switch
                {
                    CompareState.LeftOnly => Row(s, "x", null),
                    CompareState.RightOnly => Row(s, null, "x"),
                    _ => Row(s, "x", s == CompareState.Moved || s == CompareState.FolderMoved ? "y" : "x", folder),
                };
                IReadOnlyList<SyncAction> a = SyncPlanner.Allowed(r);
                Assert.Equal(SyncAction.Ignore, a[0]);
                bool match = a.Contains(SyncAction.MatchRight) || a.Contains(SyncAction.MatchLeft);
                Assert.Equal(s is CompareState.Moved or CompareState.FolderMoved, match);
                // Löschen nur auf Seiten mit Eintrag
                if (r.Left == null) Assert.DoesNotContain(SyncAction.DeleteLeft, a);
                if (r.Right == null) Assert.DoesNotContain(SyncAction.DeleteRight, a);
                if (r.Left == null) Assert.DoesNotContain(SyncAction.CopyToRight, a);
                if (r.Right == null) Assert.DoesNotContain(SyncAction.CopyToLeft, a);
            }
            Assert.Equal(new[] { SyncAction.Ignore }, SyncPlanner.Allowed(Row(CompareState.Unreadable, "x", null)));
            Assert.Equal(new[] { SyncAction.Ignore }, SyncPlanner.Allowed(Row(CompareState.TypeMismatch, "x", "x")));
            // ein einseitiger Ordner, dessen Inhalt nicht gelesen wurde: nur „nichts tun“
            Assert.Equal(new[] { SyncAction.Ignore }, SyncPlanner.Allowed(Row(CompareState.LeftOnly, "Ordner", null, folder: true, note: "Inhalt nicht gelesen")));
            // Leertaste geht reihum durch die erlaubten
            CompareRow moved = Row(CompareState.Moved, "a", "b");
            Assert.Equal(SyncAction.MatchRight, SyncPlanner.Next(moved, SyncAction.Ignore));
            Assert.Equal(SyncAction.Ignore, SyncPlanner.Next(moved, SyncAction.DeleteRight));
            Assert.Equal(SyncAction.DeleteRight, SyncPlanner.Next(moved, SyncAction.Ignore, back: true));
        }

        [Fact]
        public void SetAction_FolderCascadesToChildren_WhereAllowed()
        {
            string kid = "Steuer" + FsPath.Separator + "2024.pdf";
            var rows = new[] { Row(CompareState.LeftOnly, "Steuer", null, folder: true, null, Row(CompareState.LeftOnly, kid, null)) };
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.BothComplete);
            Assert.True(SyncPlanner.SetAction(items[0], SyncAction.DeleteLeft));
            Assert.Equal(SyncAction.DeleteLeft, items[1].Action);
            Assert.False(SyncPlanner.SetAction(items[0], SyncAction.CopyToLeft));   // nicht erlaubt: bleibt
            Assert.Equal(SyncAction.DeleteLeft, items[0].Action);
        }

        /// <summary>Review M3: so viele Aktionen fallen weg, weil der Filter ihre Zeilen ausblendet (die Vorschau nennt sie).</summary>
        [Fact]
        public void Plan_HiddenCount_OnlyActionsFilteredOut()
        {
            var rows = new[]
            {
                Row(CompareState.LeftOnly, "a.pdf", null),
                Row(CompareState.RightOnly, null, "b.pdf"),
                Row(CompareState.Equal, "c.pdf", "c.pdf"),
                Row(CompareState.LeftNewer, "d.pdf", "d.pdf"),
            };
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.RightLikeLeft);
            Assert.Equal(2, SyncPlanner.HiddenCount(items, r => r.State == CompareState.LeftOnly));     // b (löschen) und d (kopieren); c tut nichts
            Assert.Equal(0, SyncPlanner.HiddenCount(items, _ => true));
        }

        [Fact]
        public void Summary_CountsAndBytes_NotUndoableFlag()
        {
            var rows = new[]
            {
                Row(CompareState.LeftOnly, "nurlinks.pdf", null),        // → 10 Byte
                Row(CompareState.LeftNewer, "a.pdf", "a.pdf"),             // → 10 Byte, überschreibt rechts
                Row(CompareState.RightOnly, null, "nurrechts.pdf"),      // ← 20 Byte
                Row(CompareState.Moved, "alt.pdf", "neu.pdf"),
                Row(CompareState.RightOnly, null, "weg.pdf"),
            };
            IReadOnlyList<SyncItem> items = SyncPlanner.Plan(rows, SyncTemplate.BothComplete);
            items[3].Action = SyncAction.MatchRight;
            items[4].Action = SyncAction.DeleteRight;
            string left = @"C:\Links", right = @"D:\Rechts";
            SyncSummary s = SyncPlanner.Summarize(items, left, right, _ => true);
            Assert.Equal((2, 1, 1, 1, 1, 40L, false), (s.CopyRight, s.CopyLeft, s.Moves, s.Deletes, s.Overwrites, s.Bytes, s.AnyNotUndoable));
            Assert.Equal(0, s.NotUndoable);
            Assert.Equal(5, s.Total);

            // rechts ohne Papierkorb: alles, was dort schreibt oder löscht (2× kopieren, 1× löschen), nicht das Umbenennen
            var asked = new List<string>();
            SyncSummary noBin = SyncPlanner.Summarize(items, left, right, p =>
            {
                asked.Add(p);
                return !p.StartsWith(right, StringComparison.OrdinalIgnoreCase);
            });
            Assert.True(noBin.AnyNotUndoable);
            Assert.Equal(3, noBin.NotUndoable);
            Assert.Contains(FsPath.Combine(right, "a.pdf"), asked);
            Assert.Contains(FsPath.Combine(left, "nurrechts.pdf"), asked);

            // ein Fehler beim Fragen gilt als „kein Papierkorb“
            SyncSummary failing = SyncPlanner.Summarize(items, left, right, _ => throw new System.IO.IOException("Laufwerk antwortet nicht"));
            Assert.Equal(4, failing.NotUndoable);
        }
    }
}
