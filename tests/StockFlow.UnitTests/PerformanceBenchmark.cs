using System.Data.Common;
using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application;
using StockFlow.Desktop;
using StockFlow.Domain;
using StockFlow.Infrastructure;
using Testcontainers.MsSql;
using Xunit;

namespace StockFlow.UnitTests;

public sealed class BenchmarkFactAttribute : FactAttribute
{
    public BenchmarkFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("STOCKFLOW_BENCHMARK") != "1")
            Skip = "Set STOCKFLOW_BENCHMARK=1 for the isolated SQL and Windows benchmark.";
    }
}

public sealed partial class WpfSmokeTests
{
    [BenchmarkFact]
    public async Task Benchmark_disposable_database()
    {
        await using var server = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithPassword($"Bench!{Guid.NewGuid():N}").Build();
        await server.StartAsync();
        var adminConnection = new SqlConnectionStringBuilder(server.GetConnectionString())
            { InitialCatalog = $"StockFlowBenchmark_{Guid.NewGuid():N}" };
        using var adminServices = new ServiceCollection()
            .AddDbContextFactory<StockFlowDb>(options => options.UseSqlServer(adminConnection.ConnectionString)).BuildServiceProvider();
        var adminFactory = adminServices.GetRequiredService<IDbContextFactory<StockFlowDb>>();
        var session = new Session(TimeProvider.System);
        var setup = new Provisioning(adminFactory, new SqlWork(adminFactory, session, TimeProvider.System));
        var seedTime = Stopwatch.StartNew();
        await setup.Migrate();
        const string username = "benchmark@stockflow.invalid";
        var password = $"Bench!{Guid.NewGuid():N}";
        await setup.Bootstrap(username, password);
        await using (var seedConnection = new SqlConnection(adminConnection.ConnectionString))
        {
            await seedConnection.OpenAsync();
            await using var seed = seedConnection.CreateCommand();
            seed.CommandTimeout = 180;
            seed.CommandText = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "BenchmarkSeed.sql"));
            await seed.ExecuteNonQueryAsync();
        }
        var connection = await CreateRuntimeConnection(adminConnection);
        var counter = new BenchmarkCommands();
        using var runtimeServices = new ServiceCollection().AddDbContextFactory<StockFlowDb>(options =>
            options.UseSqlServer(connection).AddInterceptors(counter)).BuildServiceProvider();
        var runtime = runtimeServices.GetRequiredService<IDbContextFactory<StockFlowDb>>();
        var work = new SqlWork(runtime, session, TimeProvider.System);
        var identity = new IdentityService(work, session);
        var catalog = new CatalogService(work);
        var queries = new Queries(work);
        var stock = new StockEngine(work);
        var trade = new TradeService(work, stock);
        var warehouse = new WarehouseService(work, stock);
        var documents = new Documents(work, queries, catalog);
        var dialogs = new AuditDialogs();
        var model = new ShellViewModel(identity, catalog, queries, trade, stock, warehouse, documents, new BackupService(work), dialogs);
        var directory = Directory.CreateTempSubdirectory("StockFlow-benchmark-");
        var today = DateTime.UtcNow.Date;
        var end = today.AddDays(1);
        var log = new List<string>();
        void Log(string line) { log.Add(line); output.WriteLine(line); }
        Log($"Migrate, bootstrap and seed: {seedTime.Elapsed.TotalSeconds:F2} s; runtime: {Environment.Version}; CPU count: {Environment.ProcessorCount}");
        try
        {
            Guid source;
            Guid destination;
            Guid customer;
            Guid[] products;
            Guid referenceOrder;
            await using (var db = await runtime.CreateDbContextAsync())
            {
                var counts = new[] { await db.Products.CountAsync(), await db.Partners.CountAsync(x => x.Type == PartnerType.Customer),
                    await db.Partners.CountAsync(x => x.Type == PartnerType.Supplier), await db.Warehouses.CountAsync(),
                    await db.Orders.CountAsync(x => x.Kind == OrderKind.Sale), await db.StockMovements.CountAsync() };
                Assert.Equal([10000, 5000, 1000, 20, 50000, 100000], counts);
                Log($"Seed counts (products, customers, suppliers, warehouses, sales, movements): {string.Join(", ", counts)}");
                var depots = await db.Warehouses.OrderBy(x => x.Code).Select(x => x.Id).Take(2).ToArrayAsync();
                source = depots[0];
                destination = depots[1];
                customer = await db.Partners.Where(x => x.Type == PartnerType.Customer).OrderBy(x => x.Code).Select(x => x.Id).FirstAsync();
                products = await db.Inventory.Where(x => x.WarehouseId == source).Join(db.Products, row => row.ProductId,
                    item => item.Id, (_, item) => item).OrderBy(x => x.Sku).Select(x => x.Id).Take(20).ToArrayAsync();
                referenceOrder = await db.Orders.OrderBy(x => x.Number).Select(x => x.Id).FirstAsync();
            }

            Log("operation | samples | first ms | median ms | min ms | max ms | SQL commands (median) | allocated MiB (median)");
            if (Environment.GetEnvironmentVariable("STOCKFLOW_PUBLISHED_EXE") is { Length: > 0 })
                await Measure("Startup (EXE to native main window)", async () => Assert.NotNull(await CheckPublishedApp(connection)), 5, warmup: false);
            await Measure("Login (restricted SQL, warm client)", () => identity.Login(username, password));
            model.IdentityText = username;
            await model.SignInCommand.ExecuteAsync(password);
            Assert.True(model.SignedIn, model.Status);
            await Measure("Dashboard (desktop view-model refresh)", async () =>
            {
                await model.RefreshCommand.ExecuteAsync(null);
                Assert.Equal("Ready", model.Status);
            });
            await Measure("Product search (substring, first page)", async () =>
                Assert.Equal(50, (await catalog.Products("Cable")).Items.Count));
            await Measure("Barcode search (exact hit)", async () =>
                Assert.Equal("BENCH-S00001", (await catalog.FindScannedProduct("BENCH-B00001"))?.Sku));
            await Measure("Inventory filter (depot, name substring)", async () =>
                Assert.NotEmpty((await queries.Inventory("Bearing", 0, warehouseId: source)).Items));
            await Measure("Report generation (7-day sale detail)", async () =>
                Assert.NotEmpty((await documents.TradeReport(OrderKind.Sale, end.AddDays(-7), end, "")).Rows));
            var export = await documents.Products();
            Assert.Equal(10000, export.Rows.Count);
            await Measure("Excel generation + local file (10,000 products)", () =>
                Task.Run(() => Documents.Save(export, Path.Combine(directory.FullName, "products.xlsx"))), 5);
            var receipt = await documents.Order(referenceOrder, OrderKind.Sale);
            await Measure("PDF generation + local file (receipt)", () =>
                Task.Run(() => Documents.Save(receipt, Path.Combine(directory.FullName, "receipt.pdf"))), 5);
            await MeasurePrepared("Sales completion (20 lines, one cash payment)", async () =>
            {
                var id = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Sale, customer, source,
                    products.Select(product => new OrderItemInput(product, 1)).ToArray()));
                return async () => { await trade.CompleteSale(Guid.NewGuid(), id, [new PaymentInput(PaymentMethod.Cash, 10)]); };
            });
            await Measure("Stock transfer (20 lines, create through receive)", async () =>
            {
                var id = await warehouse.CreateTransfer(Guid.NewGuid(), source, destination,
                    products.Select(product => new QuantityInput(product, 1)).ToArray());
                await warehouse.TransitionTransfer(Guid.NewGuid(), id, TransferStatus.Approved);
                await warehouse.TransitionTransfer(Guid.NewGuid(), id, TransferStatus.InTransit);
                await warehouse.TransitionTransfer(Guid.NewGuid(), id, TransferStatus.Completed);
            });
            var openPos = Assert.IsAssignableFrom<IAsyncRelayCommand>(model.Navigation.SelectMany(group => group.Items)
                .Single(item => item.Key == "Point of sale").Command);
            await openPos.ExecuteAsync(null);
            await Measure("POS catalog refresh (product page, stock and customer choices)", async () =>
            {
                await model.RefreshCommand.ExecuteAsync(null);
                Assert.Equal("Ready", model.Status);
            });
            Log($"Default POS customer choices: {model.PosCustomers.Count}");
            Assert.Equal(100, model.PosCustomers.Count);
            Assert.DoesNotContain(model.PosCustomers, item => item.Name.EndsWith("05000"));
            const string lastCustomerCode = "BENCH-05000";
            await Measure("POS exact customer lookup (5,000th account)", async () =>
                Assert.EndsWith(lastCustomerCode, Assert.Single(await catalog.FindPosCustomers(lastCustomerCode)).Name));
            Assert.Empty(await catalog.FindPosCustomers("BENCH-06000"));

            var lastCustomer = Assert.Single(await catalog.FindPosCustomers(lastCustomerCode));
            dialogs.EditNext("Find customer", fields => fields[0].Text = lastCustomerCode);
            dialogs.EditNext("Find customer", fields => Assert.Equal(lastCustomer.Id, fields[0].Value<Choice>().Id));
            await model.FindPosCustomerCommand.ExecuteAsync(null);
            dialogs.AssertConsumed();
            Assert.Equal("Ready", model.Status);
            await model.RefreshCommand.ExecuteAsync(null);
            Assert.Equal("Ready", model.Status);
            Assert.Equal(lastCustomer.Id, model.PosCustomer?.Id);

            var held = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Sale, lastCustomer.Id, source,
                [new OrderItemInput(products[0], 1)]));
            var heldNumber = (await queries.Order(held, OrderKind.Sale)).Number;
            model.PosCustomer = model.PosCustomers[0];
            var openSales = Assert.IsAssignableFrom<IAsyncRelayCommand>(model.Navigation.SelectMany(group => group.Items)
                .Single(item => item.Key == "Sales orders").Command);
            await openSales.ExecuteAsync(null);
            model.SearchText = heldNumber;
            await model.RefreshCommand.ExecuteAsync(null);
            Assert.Equal("Ready", model.Status);
            model.SelectedRow = Assert.Single(model.Rows, row => row.Item is TradeOrder order && order.Id == held);
            var resume = Assert.IsAssignableFrom<IAsyncRelayCommand>(model.Actions.Single(action => action.Label == "Resume sale").Command);
            await resume.ExecuteAsync(null);
            Assert.Equal("Ready", model.Status);
            Assert.True(model.IsPos);
            Assert.Equal(lastCustomer.Id, model.PosCustomer?.Id);
            Assert.Equal("Fictional Retail 05000", model.PosCustomer?.Name);
            Assert.False(model.CanChangePosParties);
            Log("Verified selection, refresh, and held-sale resumption for the 5,000th customer.");
            if (Environment.GetEnvironmentVariable("STOCKFLOW_BENCHMARK_OUTPUT") is { Length: > 0 } result)
                await File.WriteAllLinesAsync(result, log);
        }
        finally
        {
            foreach (var file in directory.EnumerateFiles())
                file.Delete();
            directory.Delete();
        }

        Task Measure(string name, Func<Task> action, int samples = 7, bool warmup = true) =>
            MeasurePrepared(name, () => Task.FromResult(action), samples, warmup);

        async Task MeasurePrepared(string name, Func<Task<Func<Task>>> prepare, int samples = 7, bool warmup = true)
        {
            if (warmup)
                await (await prepare())();
            var measurements = new List<(double Ms, int Commands, double Mib)>();
            for (var index = 0; index < samples; index++)
            {
                var action = await prepare();
                var allocated = GC.GetTotalAllocatedBytes(precise: true);
                counter.Count = 0;
                var timer = Stopwatch.StartNew();
                await action();
                timer.Stop();
                measurements.Add((timer.Elapsed.TotalMilliseconds, counter.Count,
                    (GC.GetTotalAllocatedBytes(precise: true) - allocated) / 1048576d));
            }
            var middle = samples / 2;
            Log(FormattableString.Invariant($"{name} | {samples} | {measurements[0].Ms:F2} | {measurements.Select(x => x.Ms).Order().ElementAt(middle):F2} | {measurements.Min(x => x.Ms):F2} | {measurements.Max(x => x.Ms):F2} | {measurements.Select(x => x.Commands).Order().ElementAt(middle)} | {measurements.Select(x => x.Mib).Order().ElementAt(middle):F2}"));
        }
    }

    private sealed class BenchmarkCommands : DbCommandInterceptor
    {
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            Count++;
            return ValueTask.FromResult(result);
        }
    }
}
