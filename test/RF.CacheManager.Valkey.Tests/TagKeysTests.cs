using System;
using System.Linq;
using RF.CacheManager.Valkey.Internal;
using Xunit;

namespace RF.CacheManager.Valkey.Tests;

public class TagKeysTests
{
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" a")]
    [InlineData("a ")]
    public void Validate_BadTag_Throws(string tag)
        => Assert.Throws<ArgumentException>(() => TagKeys.Validate([tag]));

    [Fact]
    public void Validate_NullTag_Throws()
        => Assert.ThrowsAny<ArgumentException>(() => TagKeys.Validate([null!]));

    [Fact]
    public void Validate_NullList_Throws()
        => Assert.Throws<ArgumentNullException>(() => TagKeys.Validate(null!));

    [Fact]
    public void Validate_TooLongTag_Throws()
    {
        Assert.Throws<ArgumentException>(() => TagKeys.Validate([new string('a', 257)]));
        Assert.Single(TagKeys.Validate([new string('a', 256)]));
    }

    [Fact]
    public void Validate_MoreThan32Tags_Throws()
    {
        Assert.Throws<ArgumentException>(() => TagKeys.Validate(Enumerable.Range(0, 33).Select(i => $"t{i}").ToArray()));
        Assert.Equal(32, TagKeys.Validate(Enumerable.Range(0, 32).Select(i => $"t{i}").ToArray()).Length);
    }

    [Fact]
    public void Validate_CollapsesDuplicates_AndIsCaseSensitive()
        => Assert.Equal(["a", "A"], TagKeys.Validate(["a", "A", "a"]));

    [Fact]
    public void ListKey_IncludesThePrefix_AndIsReserved()
    {
        var key = TagKeys.ListKey("app1:", "user:1");

        Assert.StartsWith("app1:", key);
        Assert.NotEqual(TagKeys.ListKey("app2:", "user:1"), key);
        Assert.True(TagKeys.IsReserved(TagKeys.ReservedPrefix + "x"));
        Assert.False(TagKeys.IsReserved("user:1"));
    }

    [Fact]
    public void TagsField_RoundTrips_AwkwardCharacters()
    {
        string[] tags = ["a,b", "say \"hi\"", "naïve ☃", "[x]"];

        var text = TagKeys.Serialize(tags);

        Assert.Equal(tags, TagKeys.Parse(text));
        Assert.True(TagKeys.Contains(text, "a,b"));
        Assert.False(TagKeys.Contains(text, "a"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    public void Contains_UnreadableOrEmptyField_IsFalse(string? text)
        => Assert.False(TagKeys.Contains(text, "a"));
}
