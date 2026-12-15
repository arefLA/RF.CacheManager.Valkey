using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace RF.CacheManager.Valkey.Internal;

internal static class KeyGuard
{
    public static bool HasValue([NotNullWhen(true)] this string? str) => !string.IsNullOrWhiteSpace(str);

    public static void ThrowIfNullOrWhiteSpace([NotNull] string? value,
        [CallerArgumentExpression(nameof(value))] string? paramName = null)
    {
        ArgumentNullException.ThrowIfNull(value, paramName);

        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"Required input {paramName} was empty.", paramName);
    }
}
