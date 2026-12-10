using Aitri;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;

[assembly: AvaloniaTestApplication(typeof(Aitri.Tests.TestAppBuilder))]

namespace Aitri.Tests
{
    public static class TestAppBuilder
    {
        /// <summary>
        /// Kopflos. Für Bildschirmfotos (<see cref="ShotTests.Variable"/> gesetzt, tools\shots.ps1) wird echt über Skia gezeichnet, sonst
        /// mit dem schnelleren kopflosen Zeichnen ohne Pixel.
        /// </summary>
        public static AppBuilder BuildAvaloniaApp() => ShotTests.ShotsDir != null
            ? AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            : AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions());
    }
}
