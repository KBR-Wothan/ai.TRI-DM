using System;
using System.Linq;
using Aitri.Controls;
using Aitri.Views;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;

namespace Aitri.Tests
{
    /// <summary>Schmales Fenster (B10): bei Mindestbreite mit allen sechs Spalten bleibt der Name mindestens 80 breit, nichts ragt hinaus.</summary>
    public class NarrowWindowTests
    {
        static readonly string[] AllSix = ["name", "ext", "size", "modified", "created", "attributes"];

        [AvaloniaFact]
        public void MinWidthWindow_AllColumns_HeaderAndListAligned_NameAtLeast80()
        {
            using var env = new TestEnv();
            env.Store.Save(SettingsStore.SettingsFile, new AppSettings { Language = "de", Columns = [.. AllSix] });
            string a = env.Folder("a", "Bericht.final.pdf", "eins.txt");
            env.Session(a, a);
            var rt = env.Start(new FakePlatform());
            var w = App.CreateMainWindow(rt);
            w.Show();
            w.Width = 640;
            Pump.Until(() => rt.StartupTime > TimeSpan.Zero);
            Pump.Loaded(rt);
            Pump.Until(() => Math.Abs(w.Bounds.Width - 640) < 0.5);

            foreach (string side in new[] { "LeftPanel", "RightPanel" })
            {
                var panel = w.FindControl<FilePanel>(side)!;
                var header = panel.FindControl<ColumnHeader>("Header")!;
                var list = panel.FindControl<FileListControl>("List")!;
                Pump.Until(() => list.Bounds.Width > 100 && header.Bounds.Width > 100);
                Pump.Until(() => list.RenderCount > 0);

                Assert.Equal(header.Bounds.Width, list.Bounds.Width, 0.5);
                ColumnSlot[] slots = list.Slots;
                Assert.True(slots.Length < AllSix.Length, "bei ~320 px muss etwas wegfallen");
                foreach (ColumnSlot s in slots)
                {
                    Rect r = header.ColumnRect(s.Id)!.Value;
                    Assert.Equal(s.X, r.X, 0.01);
                    Assert.Equal(s.Width, r.Width, 0.01);
                }
                foreach (string id in AllSix.Except(slots.Select(s => s.Id)))
                    Assert.Null(header.ColumnRect(id));

                ColumnSlot name = slots.Single(s => s.Id == FileColumns.Name);
                Assert.True(name.Width >= 80, $"Name {name.Width}");
                ColumnSlot last = slots[^1];
                Assert.True(last.X + last.Width <= panel.Bounds.Width + 0.01, "nichts ragt über den rechten Rand");
                Assert.True(last.X + last.Width <= list.Bounds.Width - FileColumns.ScrollBarReserve + 0.01);

                // so, wie die Zellen gezeichnet sind: Endung weg -> der Name zeigt sie selbst; Datum (schmal) im Kurzformat
                int drawn = list.RenderCount;
                list.InvalidateVisual();
                Pump.Until(() => list.RenderCount > drawn);
                PanelTab tab = side == "LeftPanel" ? rt.Ws.Left.Active : rt.Ws.Right.Active;
                FileItem report = tab.View.Visible.First(i => i.Entry.Name == "Bericht.final.pdf");
                bool extShown = slots.Any(s => s.Id == FileColumns.Ext);
                Assert.Equal(extShown ? "Bericht.final" : "Bericht.final.pdf", list.DrawnText(report, FileColumns.Name));
                if (extShown) Assert.Equal("pdf", list.DrawnText(report, FileColumns.Ext));
                ColumnSlot modified = Assert.Single(slots, s => s.Id == FileColumns.Modified);   // „Geändert“ fällt zuletzt weg
                Assert.True(modified.Compact);
                DateTime when = report.Entry.ModifiedUtc;
                DateTime local = when.Kind == DateTimeKind.Local ? when : DateTime.SpecifyKind(when, DateTimeKind.Utc).ToLocalTime();
                Assert.Equal(local.ToString("dd.MM.yy", System.Globalization.CultureInfo.InvariantCulture), list.DrawnText(report, FileColumns.Modified));
            }
            w.Close();
        }
    }
}
