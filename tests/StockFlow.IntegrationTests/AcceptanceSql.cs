using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;
using Testcontainers.MsSql;
using Xunit;

namespace StockFlow.IntegrationTests;

public sealed class AcceptanceSql : IAsyncLifetime
{
    private MsSqlContainer? _server;

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("STOCKFLOW_SQL_TESTS") != "1")
            return;
        _server = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithPassword($"Sql!{Guid.NewGuid():N}").Build();
        await _server.StartAsync();
    }

    internal AcceptanceDatabase NewDatabase(string prefix = "Acceptance")
    {
        var connection = new SqlConnectionStringBuilder(_server!.GetConnectionString())
        { InitialCatalog = $"StockFlow{prefix}{Guid.NewGuid():N}" };
        return new AcceptanceDatabase(connection.ConnectionString);
    }

    public async Task DisposeAsync()
    {
        if (_server is not null)
            await _server.DisposeAsync();
    }
}

internal sealed class AcceptanceDatabase(string connection) : IDbContextFactory<StockFlowDb>
{
    internal string Password { get; } = $"User!{Guid.NewGuid():N}";
    internal const string AdminEmail = "admin@acceptance.example";

    public StockFlowDb CreateDbContext() => CreateContext(null);

    internal StockFlowDb CreateContext(IInterceptor? interceptor)
    {
        var options = new DbContextOptionsBuilder<StockFlowDb>().UseSqlServer(connection);
        if (interceptor is not null)
            options.AddInterceptors(interceptor);
        return new StockFlowDb(options.Options);
    }

    internal TestClient Client(IInterceptor? interceptor = null) =>
        new(interceptor is null ? this : new InterceptedFactory(this, interceptor));

    internal async Task<TestClient> Install()
    {
        var client = Client();
        await client.Provisioning.Migrate();
        await client.Provisioning.Bootstrap(AdminEmail, Password);
        await client.Identity.Login(AdminEmail, Password);
        return client;
    }

    internal async Task<TestClient> NewSession()
    {
        var client = Client();
        await client.Identity.Login(AdminEmail, Password);
        return client;
    }

    private sealed class InterceptedFactory(AcceptanceDatabase database, IInterceptor interceptor) : IDbContextFactory<StockFlowDb>
    {
        public StockFlowDb CreateDbContext() => database.CreateContext(interceptor);
    }
}

internal sealed class TestClient
{
    internal Session Session { get; } = new(TimeProvider.System);
    internal IdentityService Identity { get; }
    internal CatalogService Catalog { get; }
    internal StockEngine Stock { get; }
    internal Queries Queries { get; }
    internal TradeService Trade { get; }
    internal WarehouseService Warehouses { get; }
    internal Provisioning Provisioning { get; }

    internal TestClient(IDbContextFactory<StockFlowDb> factory)
    {
        var work = new SqlWork(factory, Session, TimeProvider.System);
        Identity = new IdentityService(work, Session);
        Catalog = new CatalogService(work);
        Stock = new StockEngine(work);
        Trade = new TradeService(work, Stock);
        Queries = new Queries(work);
        Warehouses = new WarehouseService(work, Stock);
        Provisioning = new Provisioning(factory, work);
    }

    internal async Task<TestStock> Prepare(decimal quantity = 0)
    {
        var product = await Catalog.SaveProduct(new ProductInput(null, "P1", "SKU1", "SF-001", "Acceptance product",
            10, 20, 20, 1, true));
        var source = await Catalog.SaveWarehouse(new Warehouse { Code = "A", Name = "Source" });
        var destination = await Catalog.SaveWarehouse(new Warehouse { Code = "B", Name = "Destination" });
        var customer = await Catalog.SavePartner(new Partner { Code = "C1", Name = "Customer" });
        var supplier = await Catalog.SavePartner(new Partner { Code = "S1", Name = "Supplier", Type = PartnerType.Supplier });
        if (quantity > 0)
            await Stock.Adjust(Guid.NewGuid(), product, source, quantity, 10, "Acceptance opening stock");
        return new TestStock(product, source, destination, customer, supplier);
    }
}

internal sealed record TestStock(Guid Product, Guid Source, Guid Destination, Guid Customer, Guid Supplier)
{
    internal NewOrder Sale(decimal quantity) => new(OrderKind.Sale, Customer, Source, [new(Product, quantity)]);
    internal NewOrder Purchase(decimal quantity, decimal price) => new(OrderKind.Purchase, Supplier, Source, [new(Product, quantity, price)]);
}
