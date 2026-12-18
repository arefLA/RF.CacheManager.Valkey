using System;
using System.Linq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RF.CacheManager.Valkey.Interfaces;
using RF.CacheManager.Valkey.Internal;
using RF.CacheManager.Valkey.Services;
using Valkey.Glide;

namespace RF.CacheManager.Valkey.Extensions;

/// <summary>Registers the Valkey cache services. Call <c>AddValkeyCacheManager</c> once.</summary>
public static class Setup
{
    /// <summary>
    /// Registers <see cref="IValkeyCacheManager{TEntity}"/> and <see cref="IValkeyTagEvictor"/> with a shared Valkey.Glide client.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">A Valkey.Glide connection string such as <c>localhost:6379,ssl=true,password=secret</c>.
    /// Glide supports only some StackExchange.Redis keywords; an unsupported one (for example <c>abortConnect</c>) throws.</param>
    /// <param name="configure">Optional. Changes the <see cref="ValkeyCacheManagerOptions"/>.</param>
    /// <remarks>The manager is registered as Transient: it holds no state, so it can be injected into singletons and background services.</remarks>
    /// <exception cref="ArgumentException">The connection string is blank or uses an unsupported keyword, or
    /// <see cref="ValkeyCacheManagerOptions.CustomImplementation"/> is not valid.</exception>
    /// <exception cref="InvalidOperationException">This was already called on the same <paramref name="services"/>. Call it once.</exception>
    /// <example>
    /// <code>
    /// builder.Services.AddValkeyCacheManager("localhost:6379", options =&gt;
    /// {
    ///     options.InstanceName = "myapp:";
    /// });
    /// </code>
    /// </example>
    public static IServiceCollection AddValkeyCacheManager(
        this IServiceCollection services,
        string? connectionString,
        Action<ValkeyCacheManagerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        KeyGuard.ThrowIfNullOrWhiteSpace(connectionString);

        return Register(services, ParseConnectionString(connectionString), configure);
    }

    /// <summary>
    /// Registers <see cref="IValkeyCacheManager{TEntity}"/> with a shared Valkey.Glide client built from
    /// <paramref name="configuration"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">This was already called on the same <paramref name="services"/>. Call it once.</exception>
    /// <example>
    /// <code>
    /// using Valkey.Glide;
    ///
    /// var configuration = ConfigurationOptions.Parse("localhost:6379,ssl=true");
    /// builder.Services.AddValkeyCacheManager(configuration);
    /// </code>
    /// </example>
    public static IServiceCollection AddValkeyCacheManager(
        this IServiceCollection services,
        ConfigurationOptions configuration,
        Action<ValkeyCacheManagerOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        return Register(services, configuration, configure);
    }

    private static IServiceCollection Register(
        IServiceCollection services,
        ConfigurationOptions configuration,
        Action<ValkeyCacheManagerOptions>? configure)
    {
        // The last registration would win silently and the first call's settings would be lost, so fail instead.
        if (services.Any(descriptor => descriptor.ServiceType == typeof(ValkeyConnection)))
            throw new InvalidOperationException(
                "AddValkeyCacheManager was already called on this service collection. Call it once and configure " +
                "everything in that one call (the connection and the options).");

        var options = new ValkeyCacheManagerOptions();
        configure?.Invoke(options);

        if (options.CustomImplementation is not null)
            ValidateCustomImplementation(options.CustomImplementation);

        services.AddSingleton(options);
        // Created by the container, so it is disposed on shutdown (sync or async, matching how the provider is disposed).
        services.AddSingleton(_ => new ValkeyConnection(configuration));
        services.AddSingleton<IValkeyEntryStore>(provider =>
            new ValkeyEntryStore(provider.GetRequiredService<ValkeyConnection>(), options.InstanceName,
                provider.GetService<ILogger<ValkeyEntryStore>>(), options.OnDeserializationError));

        // The default is always registered as itself, so a decorator can take it in its constructor.
        // Transient: the manager holds no state, so it can also be injected into a singleton.
        services.AddTransient(typeof(ValkeyCacheManager<>));
        services.AddTransient(typeof(IValkeyCacheManager<>),
            options.CustomImplementation ?? typeof(ValkeyCacheManager<>));
        services.AddTransient<IValkeyTagEvictor, ValkeyTagEvictor>();

        return services;
    }

    private static ConfigurationOptions ParseConnectionString(string connectionString)
    {
        try
        {
            return ConfigurationOptions.Parse(connectionString);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException)
        {
            throw new ArgumentException(
                $"The Valkey connection string is not valid for Valkey.Glide: {exception.Message} " +
                "Glide supports only some StackExchange.Redis keywords. Remove the keyword, or pass a " +
                "Valkey.Glide ConfigurationOptions to AddValkeyCacheManager instead.",
                nameof(connectionString), exception);
        }
    }

    // BUG-6 and WEAK-6 in CacheManager.Redis: a closed or wrong type was accepted or silently ignored. Fail here instead.
    private static void ValidateCustomImplementation(Type type)
    {
        var option = nameof(ValkeyCacheManagerOptions.CustomImplementation);

        if (!type.IsClass || type.IsAbstract)
            throw Invalid($"{type.Name} is not a concrete class.");

        if (!type.IsGenericTypeDefinition || type.GetGenericArguments().Length != 1)
            throw Invalid($"{type.Name} must be an open generic class with exactly one type parameter, " +
                          $"such as MyCache<T> (not {type.Name} for one type). To use a manager for one type, " +
                          "register it yourself after AddValkeyCacheManager, for example: " +
                          "services.AddScoped<IValkeyCacheManager<User>, UserCache>();");

        var typeParameter = type.GetGenericArguments()[0];
        var implementsInterface = type.GetInterfaces().Any(i =>
            i.IsGenericType &&
            i.GetGenericTypeDefinition() == typeof(IValkeyCacheManager<>) &&
            i.GetGenericArguments()[0] == typeParameter);

        if (!implementsInterface)
            throw Invalid($"{type.Name} must implement IValkeyCacheManager<{typeParameter.Name}> " +
                          $"for its own type parameter {typeParameter.Name}.");

        ArgumentException Invalid(string reason)
            => new($"{option} is not valid: {reason}", option);
    }
}
