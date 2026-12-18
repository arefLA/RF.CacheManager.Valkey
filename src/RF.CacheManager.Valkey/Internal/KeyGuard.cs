using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace RF.CacheManager.Valkey.Internal;

internal static class KeyGuard
{
    public static void ThrowIfNullOrWhiteSpace([NotNull] string? value,
        [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);

        if (!string.IsNullOrWhiteSpace(value)) return;

        var example = paramName == "key" ? "\"user:42\"" : "\"localhost:6379\"";
        throw new ArgumentException($"The {paramName} must not be blank. Pass a non-empty string, for example {example}.", paramName);
    }
}
