using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Tests.Fakers;

/// <summary>
/// A server-free <see cref="IDatabase"/> that answers only the two calls a slide makes. Any other call fails the test.
/// </summary>
public class FakeDatabase : DispatchProxy
{
    public int ScriptCalls { get; private set; }
    public int ExpireCalls { get; private set; }

    /// <summary>What the script call throws. Null means the test did not expect a script call.</summary>
    public Exception? ScriptError { get; set; }

    /// <summary>What the plain expire returns.</summary>
    public bool ExpireResult { get; set; } = true;

    public static FakeDatabase Create(out IDatabase database)
    {
        database = Create<IDatabase, FakeDatabase>();
        return (FakeDatabase)(object)database;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        switch (targetMethod!.Name)
        {
            case nameof(IDatabaseAsync.ScriptEvaluateAsync):
                ScriptCalls++;
                return Task.FromException<ValkeyResult>(
                    ScriptError ?? new InvalidOperationException("The test did not expect a script call."));
            case nameof(IDatabaseAsync.KeyExpireAsync):
                ExpireCalls++;
                return Task.FromResult(ExpireResult);
            default:
                throw new NotSupportedException($"FakeDatabase does not answer {targetMethod.Name}.");
        }
    }
}
