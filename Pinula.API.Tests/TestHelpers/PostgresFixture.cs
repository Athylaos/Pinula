using DotNet.Testcontainers.Builders;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

using Pinula.API.Context;
using Pinula.API.Extensions;

using Testcontainers.PostgreSql;

namespace Pinula.API.Tests.TestHelpers;

public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer? _container;
    private ServiceProvider? _services;
    private AsyncServiceScope? _scope;
    private DbContextOptions<PinulaDbContext>? _options;
    public bool IsAvailable { get; private set; }

    public async Task InitializeAsync()
    {
        try
        {
            _container = new PostgreSqlBuilder("postgres:16-alpine").Build();
            await _container.StartAsync();
        }
        catch (DockerUnavailableException) when (Environment.GetEnvironmentVariable("CI") != "true")
        {
            return;
        }

        IsAvailable = true;

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = _container.GetConnectionString()
            })
            .Build();

        _services = new ServiceCollection().AddPinulaDatabase(configuration).BuildServiceProvider();
        _scope = _services.CreateAsyncScope();
        _options = _scope.Value.ServiceProvider.GetRequiredService<DbContextOptions<PinulaDbContext>>();

        await using var db = NewContext();
        await db.Database.MigrateAsync();
    }

    public PinulaDbContext NewContext() =>
        new(_options ?? throw new InvalidOperationException("The fixture is not initialized."));

    public async Task DisposeAsync()
    {
        if (_scope is not null) await _scope.Value.DisposeAsync();
        if (_services is not null) await _services.DisposeAsync();
        if (_container is not null) await _container.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Postgres";
}
