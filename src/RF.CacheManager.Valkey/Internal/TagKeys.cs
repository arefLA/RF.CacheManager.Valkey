using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace RF.CacheManager.Valkey.Internal;

/// <summary>Tag rules and key names. Kept apart from the store so it can move to a shared core later.</summary>
internal static class TagKeys
{
    /// <summary>Entry keys may not start with this: tag lists live under it.</summary>
    public const string ReservedPrefix = "__rf_tag__:";

    public const int MaxTagLength = 256;
    public const int MaxTags = 32;

    public static bool IsReserved(string key) => key.StartsWith(ReservedPrefix, StringComparison.Ordinal);

    public static void ThrowIfReserved(string key)
    {
        if (IsReserved(key))
            throw new ArgumentException($"Keys starting with '{ReservedPrefix}' are reserved for tag lists. Use a key that does not start with it, for example \"user:42\".", nameof(key));
    }

    /// <summary>The key of the list of entry keys that carry the tag. Includes the instance prefix, so apps do not share tags.</summary>
    public static string ListKey(string instancePrefix, string tag) => instancePrefix + ReservedPrefix + tag;

    public static void ValidateTag(string? tag, string? paramName = "tag")
    {
        ArgumentNullException.ThrowIfNull(tag, paramName);
        if (tag.Length == 0 || string.IsNullOrWhiteSpace(tag))
            throw new ArgumentException("A tag must not be empty. Pass a non-blank text, for example \"tenant:7\".", paramName);
        if (tag != tag.Trim())
            throw new ArgumentException("A tag must not start or end with a space. Trim it first, for example tag.Trim().", paramName);
        if (tag.Length > MaxTagLength)
            throw new ArgumentException($"A tag can be at most {MaxTagLength} characters. Use a shorter tag, or a short id instead of long text.", paramName);
    }

    /// <summary>Checks the tags and returns them without duplicates (tags are case-sensitive).</summary>
    public static string[] Validate(IReadOnlyCollection<string> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        foreach (var tag in tags) ValidateTag(tag, nameof(tags));

        var distinct = tags.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length > MaxTags)
            throw new ArgumentException($"An entry can have at most {MaxTags} tags. Pass fewer tags, or group them into broader ones.", nameof(tags));
        return distinct;
    }

    /// <summary>The text of the entry's <c>tags</c> field: a JSON array, or empty for no tags.</summary>
    public static string Serialize(string[] tags) => tags.Length == 0 ? string.Empty : JsonSerializer.Serialize(tags);

    public static string[] Parse(string? text)
    {
        if (string.IsNullOrEmpty(text)) return [];
        try
        {
            return JsonSerializer.Deserialize<string[]>(text) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public static bool Contains(string? text, string tag) => Array.IndexOf(Parse(text), tag) >= 0;
}
