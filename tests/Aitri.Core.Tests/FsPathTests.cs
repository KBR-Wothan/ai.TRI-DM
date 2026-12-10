using System;
using Xunit;

namespace Aitri.Core.Tests
{
    public class FsPathTests
    {
        static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

        [Fact]
        public void IsSameOrInside_ChildBelowParent_True()
            => Assert.True(FsPath.IsSameOrInside(@"C:\Daten", @"C:\Daten\Sich", Cmp));

        [Fact]
        public void IsSameOrInside_SiblingWithSamePrefix_False()
            => Assert.False(FsPath.IsSameOrInside(@"C:\Daten", @"C:\Daten2", Cmp));

        [Fact]
        public void IsSameOrInside_SamePath_True()
            => Assert.True(FsPath.IsSameOrInside(@"C:\Daten", @"C:\Daten", Cmp));

        [Fact]
        public void IsSameOrInside_IgnoresTrailingSeparatorAndCase()
        {
            Assert.True(FsPath.IsSameOrInside(@"C:\Daten\", @"c:\DATEN", Cmp));
            Assert.True(FsPath.IsSameOrInside(@"C:\", @"C:\Daten\Sich", Cmp));
        }

        [Fact]
        public void IsSameOrInside_Ordinal_IsCaseSensitive()
            => Assert.False(FsPath.IsSameOrInside(@"C:\Daten", @"C:\daten\Sich", StringComparer.Ordinal));

        [Fact]
        public void Parent_OfRoot_IsNull()
        {
            Assert.Null(FsPath.Parent(@"C:\"));
            Assert.Null(FsPath.Parent(@"\\server\share"));
            Assert.Null(FsPath.Parent(@"\\server\share\"));
        }

        [Fact]
        public void Parent_OfNested_IsFolderAbove()
        {
            Assert.Equal(@"C:\", FsPath.Parent(@"C:\Daten"));
            Assert.Equal(@"C:\Daten", FsPath.Parent(@"C:\Daten\Sich\"));
            Assert.Equal(@"\\server\share\", FsPath.Parent(@"\\server\share\x"));
            Assert.Equal(@"\\server\share\a", FsPath.Parent(@"\\server\share\a\b"));
        }

        [Fact]
        public void Combine_UncRoot()
        {
            Assert.Equal(@"\\server\share\x", FsPath.Combine(@"\\server\share", "x"));
            Assert.Equal(@"\\server\share\x", FsPath.Combine(@"\\server\share\", "x"));
            Assert.Equal(@"C:\x", FsPath.Combine(@"C:\", "x"));
            Assert.Equal(@"C:\a\x", FsPath.Combine(@"C:\a", "x"));
        }

        [Fact]
        public void Name_And_Root()
        {
            Assert.Equal("b.txt", FsPath.Name(@"C:\a\b.txt"));
            Assert.Equal("a", FsPath.Name(@"C:\a\"));
            Assert.Equal(@"C:\", FsPath.Name(@"C:\"));
            Assert.Equal(@"C:\", FsPath.Root(@"C:\a\b"));
            Assert.Equal(@"\\server\share\", FsPath.Root(@"\\server\share\a\b"));
            Assert.Equal(@"\\server\share\", FsPath.Root(@"\\server\share"));
        }

        [Fact]
        public void Segments_RootThenNames()
        {
            Assert.Equal(new[] { @"C:\", "Daten", "Sich" }, FsPath.Segments(@"C:\Daten\Sich"));
            Assert.Equal(new[] { @"\\server\share\", "x" }, FsPath.Segments(@"\\server\share\x"));
            Assert.Equal(new[] { @"C:\" }, FsPath.Segments(@"C:\"));
        }

        // ---- Laufwerk ohne Trennzeichen ("D:backup"): die Wurzel umfasst nie mehr, als sie erkannt hat ----

        [Fact]
        public void DriveRelative_NoCharacterIsDropped()
        {
            Assert.Equal("D:", FsPath.Root("D:backup"));
            Assert.Equal("D:backup", FsPath.Normalize(@"D:backup\"));
            Assert.Equal("D:", FsPath.Parent("D:backup"));
            Assert.Equal("D:backup", FsPath.Parent(@"D:backup\x"));
            Assert.Equal("backup", FsPath.Name("D:backup"));
            Assert.Equal(new[] { "D:", "backup", "x" }, FsPath.Segments(@"D:backup\x"));
            Assert.Equal("D:backup", FsPath.Combine(FsPath.Parent("D:backup")!, FsPath.Name("D:backup")));
        }

        [Fact]
        public void DriveLetterAlone_IsItsOwnRoot()
        {
            Assert.Equal("D:", FsPath.Root("D:"));
            Assert.Equal("D:", FsPath.Normalize("D:"));
            Assert.Null(FsPath.Parent("D:"));
            Assert.Equal("D:", FsPath.Name("D:"));
            Assert.Equal(new[] { "D:" }, FsPath.Segments("D:"));
        }

        [Fact]
        public void DriveRoot_And_RootedWithoutDrive_And_Unc_Unchanged()
        {
            Assert.Equal(@"D:\", FsPath.Root(@"D:\"));
            Assert.Equal(@"D:\", FsPath.Normalize(@"D:\"));
            Assert.Null(FsPath.Parent(@"D:\"));
            Assert.Equal(new[] { @"D:\" }, FsPath.Segments(@"D:\"));

            Assert.Equal(@"\", FsPath.Root(@"\foo"));
            Assert.Equal(@"\foo", FsPath.Normalize(@"\foo\"));
            Assert.Equal(@"\", FsPath.Parent(@"\foo"));
            Assert.Equal("foo", FsPath.Name(@"\foo"));
            Assert.Equal(new[] { @"\", "foo", "bar" }, FsPath.Segments(@"\foo\bar"));

            Assert.Equal(@"\\server\share\", FsPath.Root(@"\\server\share\a"));
            Assert.Equal(@"\\server\share\a", FsPath.Normalize(@"\\server\share\a\"));
            Assert.Equal("a", FsPath.Name(@"\\server\share\a"));
            Assert.Equal(new[] { @"\\server\share\", "a" }, FsPath.Segments(@"\\server\share\a"));
        }

        [Fact]
        public void IsDriveRelative_And_IsFullyQualified()
        {
            Assert.True(FsPath.IsDriveRelative("D:backup"));
            Assert.True(FsPath.IsDriveRelative("D:"));
            Assert.False(FsPath.IsDriveRelative(@"D:\backup"));
            Assert.False(FsPath.IsDriveRelative(@"\\server\share"));
            Assert.False(FsPath.IsDriveRelative("backup"));

            Assert.True(FsPath.IsFullyQualified(@"D:\backup"));
            Assert.True(FsPath.IsFullyQualified(@"D:\"));
            Assert.True(FsPath.IsFullyQualified(@"\\server\share\x"));
            Assert.False(FsPath.IsFullyQualified("D:backup"));
            Assert.False(FsPath.IsFullyQualified("D:"));
            Assert.False(FsPath.IsFullyQualified(@"\foo"));
            Assert.False(FsPath.IsFullyQualified("foo"));
            Assert.False(FsPath.IsFullyQualified(""));
        }

        [Fact]
        public void AnchorDrive_InputWithoutSeparator_MeansDriveRoot()
        {
            Assert.Equal(@"D:\backup", FsPath.AnchorDrive("D:backup"));
            Assert.Equal(@"D:\", FsPath.AnchorDrive("D:"));
            Assert.Equal(@"D:\backup", FsPath.AnchorDrive(@"D:\backup"));
            Assert.Equal(@"\\server\share", FsPath.AnchorDrive(@"\\server\share"));
            Assert.Equal("backup", FsPath.AnchorDrive("backup"));
        }
    }
}
