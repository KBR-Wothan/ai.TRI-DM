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
    }
}
