using Aitri;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;

[assembly: AvaloniaTestApplication(typeof(Aitri.Tests.TestAppBuilder))]
// Die Sprache (L) gilt für den ganzen Prozess: Tests, die sie umschalten (Englisch; Sprache des Systems beim Start einer Laufzeit und im
// Dispose mit L.Init(L.Detect())), dürfen nicht neben Tests laufen, die deutsche Texte erwarten. Die Oberflächentests teilen sich ohnehin
// einen UI-Thread – also laufen alle Testklassen nacheinander (Ruling S4-R20).
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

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
