using System.Runtime.Versioning;

namespace Aitri.Platform.Windows
{
    [SupportedOSPlatform("windows")]
    public sealed class WindowsPlatform : IPlatform
    {
        public IFileSystem Fs { get; } = new WinFileSystem();
        public IShell Shell { get; } = new WinShell();
    }
}
