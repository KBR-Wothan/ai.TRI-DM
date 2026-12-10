using System.IO;

namespace Aitri
{
    public enum FsError
    {
        None, NotFound, AccessDenied, InUse, PathTooLong, DiskFull, AlreadyExists, InvalidName,
        NetworkUnreachable, NotEmpty, ReadOnlyMedia, Other
    }

    /// <summary>Fehler einer Dateisystemoperation. <see cref="Exception.Message"/> ist bereits übersetzt.</summary>
    public sealed class FsException(FsError error, string path, string message) : IOException(message)
    {
        public FsError Error { get; } = error;
        public string Path { get; } = path;
    }
}
