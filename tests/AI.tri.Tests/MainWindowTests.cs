using Avalonia.Headless.XUnit;
using Xunit;

namespace Aitri.Tests
{
    public class MainWindowTests
    {
        [AvaloniaFact]
        public void Title_ShowsNameAndVersion()
        {
            var w = new MainWindow();
            Assert.Matches(@"^AI\.tri datamanager \d+\.\d+\.\d+$", w.Title);
        }
    }
}
