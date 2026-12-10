using System;
using System.Drawing;
using System.Windows.Forms;
using Xunit;

namespace ToxArchiv.Tests
{
    /// <summary>Fehler aus 1.8.0 im Bereich „Sichern“: „Die SplitterDistance muss zwischen Panel1MinSize und
    /// Width - Panel2MinSize liegen“, wenn der Bereich kleiner wird als beide Mindestgrößen (Minimieren, Verkleinern).</summary>
    public class SplitTests
    {
        // Aufbau wie BackupView: waagerecht, Trennlinie 6, Mindestgrößen 160 und 120, in einem Fenster mit Handle; die Größe
        // setzt der Test direkt (so wie ein Layout sie beim Verkleinern setzt)
        static (Form, T) Host<T>(T split) where T : SplitContainer
        {
            // außerhalb des Bildschirms; erst ein sichtbares Fenster passt die Trennlinie beim Verkleinern an
            var f = new Form { ClientSize = new Size(600, 500), ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-3000, -3000) };
            var outer = new Panel { Dock = DockStyle.Fill };
            split.Dock = DockStyle.Fill;
            split.Orientation = Orientation.Horizontal;
            split.SplitterWidth = 6;
            outer.Controls.Add(split);
            f.Controls.Add(outer);
            f.Show();
            return (f, split);
        }

        [Fact]
        public void PlainSplitContainer_TooSmall_Throws()
        {
            // belegt die Ursache: der eingebaute SplitContainer wirft beim Verkleinern selbst
            var (f, s) = Host(new SplitContainer());
            using (f)
            {
                s.Panel1MinSize = 160;
                s.Panel2MinSize = 120;
                s.SplitterDistance = 330;
                Exception ex = Record.Exception(() =>
                {
                    s.Dock = DockStyle.None;
                    s.Size = new Size(600, 500);
                    s.Size = new Size(600, 60);
                });
                Assert.NotNull(ex);
                Assert.True(ex is InvalidOperationException || ex is ArgumentException, ex.GetType().Name);
            }
        }

        [Fact]
        public void SafeSplit_TooSmall_NoException_MinSizesBackWhenLargeAgain()
        {
            var (f, s) = Host(new SafeSplit());
            using (f)
            {
                s.MinSize1 = 160;
                s.MinSize2 = 120;
                Assert.True(s.SetDistance(330));
                Assert.Equal(160, s.Panel1MinSize);
                Assert.Equal(120, s.Panel2MinSize);
                s.Dock = DockStyle.None;
                s.Size = new Size(600, 500);

                foreach (int h in new[] { 60, 3, 0, 285, 1, 100 })
                    Assert.Null(Record.Exception(() => s.Size = new Size(600, h)));

                s.Size = new Size(600, 500);
                Assert.Equal(160, s.Panel1MinSize);
                Assert.Equal(120, s.Panel2MinSize);
                Assert.InRange(s.SplitterDistance, 160, 500 - 120 - 6);
            }
        }

        [Fact]
        public void SafeSplit_SetDistance_ClampsOrRefuses()
        {
            var (f, s) = Host(new SafeSplit());
            using (f)
            {
                s.MinSize1 = 160;
                s.MinSize2 = 120;
                s.Dock = DockStyle.None;
                s.Size = new Size(600, 500);
                Assert.True(s.SetDistance(10000));
                Assert.Equal(500 - 120 - 6, s.SplitterDistance);
                Assert.True(s.SetDistance(5));
                Assert.Equal(160, s.SplitterDistance);
                s.Size = new Size(600, 2);
                Assert.Null(Record.Exception(() => s.SetDistance(100)));
            }
        }
    }
}
