using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Tests.Fakers;

/// <summary>
/// A server-free <see cref="IDatabase"/> that answers only the two calls a slide makes. Any other call fails the test.
/// </summary>
public class FakeDatabase : DispatchProxy
{
    private int _scriptCalls;
    private int _expireCalls;

    public int ScriptCalls => Volatile.Read(ref _scriptCalls);
    public int ExpireCalls => Volatile.Read(ref _expireCalls);

    /// <summary>When set, the script call waits for this task before it fails, so tests can keep calls in flight together.</summary>
    public Task? ScriptGate { get; set; }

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
                Interlocked.Increment(ref _scriptCalls);
                var error = ScriptError ?? new InvalidOperationException("The test did not expect a script call.");
                return ScriptGate is null
                    ? Task.FromException<ValkeyResult>(error)
                    : FailAfter(ScriptGate, error);
            case nameof(IDatabaseAsync.KeyExpireAsync):
                Interlocked.Increment(ref _expireCalls);
                return Task.FromResult(ExpireResult);
            default:
                throw new NotSupportedException($"FakeDatabase does not answer {targetMethod.Name}.");
        }
    }

    private static async Task<ValkeyResult> FailAfter(Task gate, Exception error)
    {
        await gate.ConfigureAwait(false);
        throw error;
    }
}
