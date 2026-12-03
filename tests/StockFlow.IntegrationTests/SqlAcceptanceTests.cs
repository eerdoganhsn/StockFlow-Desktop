using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;
using Xunit;
using Xunit.Abstractions;

namespace StockFlow.IntegrationTests;

public sealed class SqlAcceptanceTests(AcceptanceSql server, ITestOutputHelper output) : IClassFixture<AcceptanceSql>
{
    [SqlFact]
    public async Task Clean_install_demo_and_every_role()
    {
        var database = server.NewDatabase("Demo");
        await using var db = database.CreateDbContext();
        Assert.False(await db.Database.CanConnectAsync());
        var admin = database.Client();
        await admin.Provisioning.Migrate();
        Assert.True(await db.Database.CanConnectAsync());
        var expectedMigrations = db.Database.GetMigrations().ToArray();
        Assert.NotEmpty(expectedMigrations);
        Assert.Equal(expectedMigrations, await db.Database.GetAppliedMigrationsAsync());
        await admin.Provisioning.Migrate();
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());

        await admin.Provisioning.SeedDemo(database.Password);
        Assert.Equal(5, await db.Warehouses.CountAsync());
        Assert.Equal(10, await db.Categories.CountAsync());
        Assert.Equal(10, await db.Brands.CountAsync());
        Assert.Equal(100, await db.Products.CountAsync());
        Assert.Equal(30, await db.Partners.CountAsync(p => p.Type == PartnerType.Customer));
        Assert.Equal(15, await db.Partners.CountAsync(p => p.Type == PartnerType.Supplier));
        Assert.Equal(5, await db.Users.CountAsync());
        Assert.True(await db.Orders.AnyAsync(o => o.Kind == OrderKind.Sale && o.Status == OrderStatus.Completed));
        Assert.True(await db.Postings.AnyAsync(p => p.Kind == PostingKind.Receipt));
        Assert.True(await db.Ledger.AnyAsync());
        Assert.True(await db.Inventory.AnyAsync(x => x.QuantityOnHand == 0));
        Assert.True(await db.Notifications.AnyAsync());
        await Assert.ThrowsAsync<BusinessRuleException>(() => admin.Provisioning.SeedDemo(database.Password));
        Assert.Equal(100, await db.Products.CountAsync());

        var super = await admin.Identity.Login("admin@stockflow.local", database.Password);
        await AddAccount(Role.Admin);
        await AddAccount(Role.SalesManager);
        await AddAccount(Role.PurchasingManager);
        var cases = new[]
        {
            (Role.SuperAdmin, "admin@stockflow.local", Permission.Backup, (Permission?)null),
            (Role.Admin, "role-admin@acceptance.example", Permission.Users, Permission.Backup),
            (Role.WarehouseManager, "warehouse@stockflow.local", Permission.Warehouse, Permission.Sell),
            (Role.SalesManager, "role-salesmanager@acceptance.example", Permission.SalesReturn, Permission.Purchase),
            (Role.SalesClerk, "sales@stockflow.local", Permission.Sell, Permission.SalesHistory),
            (Role.PurchasingManager, "role-purchasingmanager@acceptance.example", Permission.Purchase, Permission.Finance),
            (Role.Accountant, "accountant@stockflow.local", Permission.Finance, Permission.Catalog),
            (Role.Viewer, "viewer@stockflow.local", Permission.View, Permission.Catalog)
        };
        Assert.Equal(Enum.GetValues<Role>().Length, cases.Length);
        var sample = await db.Products.Select(p => p.Id).FirstAsync();
        var wh = await db.Warehouses.Select(w => w.Id).FirstAsync();
        var purchase = await db.Orders.Where(o => o.Kind == OrderKind.Purchase).Select(o => o.Id).FirstAsync();
        foreach (var (role, address, expected, forbidden) in cases)
        {
            var client = database.Client();
            var account = await client.Identity.Login(address, database.Password);
            Assert.Equal(role, await db.Users.Where(u => u.Id == account.Id).Select(u => u.Role).SingleAsync());
            Assert.Contains(expected, account.Permissions);
            if (forbidden is Permission denied)
                Assert.DoesNotContain(denied, account.Permissions);
            Assert.NotEmpty((await client.Catalog.Products("")).Items);
            switch (role)
            {
                case Role.SuperAdmin:
                    Assert.Equal(super.Id, account.Id);
                    _ = await client.Queries.Backups(0);
                    break;
                case Role.Admin:
                    Assert.NotEmpty((await client.Queries.Users("", 0)).Items);
                    await Assert.ThrowsAsync<BusinessRuleException>(() => client.Queries.Backups(0));
                    break;
                case Role.WarehouseManager:
                    await client.Stock.Adjust(Guid.NewGuid(), sample, wh, 1, 10, "Warehouse permission check");
                    await Assert.ThrowsAsync<BusinessRuleException>(() => client.Queries.Orders(OrderKind.Sale, "", 0));
                    break;
                case Role.SalesManager:
                    Assert.NotEmpty((await client.Queries.Report(OrderKind.Sale, DateTime.UtcNow.Date.AddDays(-30), DateTime.UtcNow.Date.AddDays(1), "", 0)).Items);
                    await Assert.ThrowsAsync<BusinessRuleException>(() => client.Queries.Order(purchase, OrderKind.Purchase));
                    break;
                case Role.SalesClerk:
                    Assert.NotNull(await client.Catalog.FindScannedProduct("SF2026-002"));
                    Assert.Empty((await client.Queries.Orders(OrderKind.Sale, "", 0)).Items);
                    await Assert.ThrowsAsync<BusinessRuleException>(() => client.Queries.Report(OrderKind.Sale, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(1), "", 0));
                    break;
                case Role.PurchasingManager:
                    Assert.Equal(purchase, (await client.Queries.Order(purchase, OrderKind.Purchase)).Id);
                    await Assert.ThrowsAsync<BusinessRuleException>(() => client.Queries.Balances(PartnerType.Supplier, "", 0));
                    break;
                case Role.Accountant:
                    Assert.NotEmpty((await client.Queries.Balances(PartnerType.Customer, "", 0)).Items);
                    await Assert.ThrowsAsync<BusinessRuleException>(() => client.Stock.Adjust(Guid.NewGuid(), sample, wh, 1, 10, "Denied"));
                    break;
                case Role.Viewer:
                    Assert.Empty((await client.Queries.Dashboard(DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(1))).Sales);
                    await Assert.ThrowsAsync<BusinessRuleException>(() => client.Catalog.SaveProduct(
                        new ProductInput(null, "DENIED", "DENIED", null, "Denied", 0, 0, 0, 0, true)));
                    break;
            }
            client.Identity.Logout();
            await Assert.ThrowsAsync<BusinessRuleException>(() => client.Catalog.Products(""));
        }

        output.WriteLine($"Observed {expectedMigrations.Length} applied migrations; seeded 5 warehouses, 10 categories, 10 brands, 100 products, 30 customers and 15 suppliers; all {cases.Length} roles authenticated and exercised.");
        return;

        async Task AddAccount(Role role)
        {
            var login = $"role-{role.ToString().ToLowerInvariant()}";
            await admin.Identity.SaveUser(null, login, $"{login}@acceptance.example", role.ToString(), role, true, database.Password);
        }
    }

    [SqlFact]
    public async Task Product_edit_purchase_receipts_weighted_average_and_supplier_returns()
    {
        var database = server.NewDatabase();
        var client = await database.Install();
        var stock = await client.Prepare();
        var edit = new ProductInput(stock.Product, "P1", "SKU1", "SF-001", "Edited acceptance product", 10, 24, 20, 1, true);
        Assert.Equal(stock.Product, await client.Catalog.SaveProduct(edit));
        Assert.Equal(24m, Assert.Single((await client.Catalog.Products("Edited acceptance product")).Items).SellingPrice);
        await Assert.ThrowsAsync<BusinessRuleException>(() => client.Catalog.SaveProduct(edit with { Id = null, Code = "P2", Barcode = "OTHER" }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => client.Catalog.SaveProduct(edit with { Id = null, Code = "P3", Sku = "OTHER" }));

        var first = await client.Trade.Create(Guid.NewGuid(), stock.Purchase(5, 10));
        var firstLine = Assert.Single((await client.Queries.Order(first, OrderKind.Purchase)).Lines);
        Assert.Equal(0m, (await client.Queries.StockForProducts(stock.Source, [stock.Product])).Sum(x => x.OnHand));
        await client.Trade.ChangeDraft(Guid.NewGuid(), first, OrderKind.Purchase, false);
        var key = Guid.NewGuid();
        QuantityInput[] partial = [new(firstLine.Id, 2)];
        var secondSession = await database.NewSession();
        var duplicates = await Together<Func<Task<Guid>>, Guid>([
            () => client.Trade.Receive(key, first, partial),
            () => secondSession.Trade.Receive(key, first, partial)
        ], action => action());
        Assert.Equal(duplicates[0], duplicates[1]);
        Assert.Equal(2m, Assert.Single(await client.Queries.StockForProducts(stock.Source, [stock.Product])).OnHand);
        Assert.Equal(OrderStatus.PartiallyReceived, (await client.Queries.Order(first, OrderKind.Purchase)).Status);
        await Assert.ThrowsAsync<BusinessRuleException>(() => client.Trade.Receive(Guid.NewGuid(), first, [new(firstLine.Id, 4)]));
        await client.Trade.Receive(Guid.NewGuid(), first, [new(firstLine.Id, 3)]);
        Assert.Equal(OrderStatus.Completed, (await client.Queries.Order(first, OrderKind.Purchase)).Status);
        Assert.Equal(2, (await client.Queries.Postings(first, OrderKind.Purchase)).Count);

        var second = await client.Trade.Create(Guid.NewGuid(), stock.Purchase(3, 20));
        await client.Trade.ChangeDraft(Guid.NewGuid(), second, OrderKind.Purchase, false);
        var secondLine = Assert.Single((await client.Queries.Order(second, OrderKind.Purchase)).Lines);
        await client.Trade.Receive(Guid.NewGuid(), second, [new(secondLine.Id, 3)]);
        var valuation = Assert.Single(await client.Queries.StockForProducts(stock.Source, [stock.Product]));
        Assert.Equal(8m, valuation.OnHand);
        Assert.Equal(13.75m, valuation.Cost);
        Assert.Equal(110m, valuation.Value);

        var original = (await client.Queries.Postings(first, OrderKind.Purchase)).Single(p => p.Id == duplicates[0]);
        await client.Trade.Return(Guid.NewGuid(), first, OrderKind.Purchase, original.Id,
            [new(Assert.Single(original.Lines).Id, 1)], true, "Supplier credit");
        var afterReturn = Assert.Single(await client.Queries.StockForProducts(stock.Source, [stock.Product]));
        Assert.Equal(7m, afterReturn.OnHand);
        Assert.Equal(13.75m, afterReturn.Cost);
        Assert.Equal(120m, Assert.Single((await client.Queries.Balances(PartnerType.Supplier, "", 0)).Items).Balance);

        await using var db = database.CreateDbContext();
        Assert.Equal(3, await db.StockMovements.CountAsync(m => m.Type == MovementType.Purchase));
        Assert.Equal(4, await db.Ledger.CountAsync());
        Assert.Equal(120m, await db.Ledger.SumAsync(x => x.Amount));
        output.WriteLine("Observed 2-unit partial receipt replayed concurrently with one posting; 3-unit remainder; another 3 units at 20 produced 8 units at average 13.75. Supplier return left 7 units at 13.75 and a TRY 120 payable.");
    }

    [SqlFact]
    public async Task Twenty_parallel_sales_commit_five_and_leave_no_partial_records()
    {
        var database = server.NewDatabase();
        var first = await database.Install();
        var stock = await first.Prepare(10);
        var requests = new SaleRequest[20];
        for (var i = 0; i < requests.Length; i++)
        {
            var client = await database.NewSession();
            var order = await client.Trade.Create(Guid.NewGuid(), stock.Sale(2));
            requests[i] = new SaleRequest(client, order, Guid.NewGuid());
        }

        Assert.Equal(20, requests.Select(x => x.Client.Session).Distinct().Count());
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var outcomes = await Together<SaleRequest, Outcome>(requests, r =>
            Attempt(() => r.Client.Trade.CompleteSale(r.Key, r.Order, [])));
        clock.Stop();

        var successes = requests.Zip(outcomes).Where(x => x.Second.Id.HasValue).ToArray();
        var rejected = requests.Zip(outcomes).Where(x => !x.Second.Id.HasValue).ToArray();
        Assert.Equal(5, successes.Length);
        Assert.Equal(15, rejected.Length);
        Assert.All(rejected, x => Assert.Equal("Insufficient available stock.", x.Second.Reason));
        await using var db = database.CreateDbContext();
        var persisted = await db.Inventory.AsNoTracking().SingleAsync(x => x.ProductId == stock.Product && x.WarehouseId == stock.Source);
        Assert.Equal(0m, persisted.QuantityOnHand);
        Assert.Equal(0m, persisted.ReservedQuantity);
        var moves = await db.StockMovements.AsNoTracking().Where(x => x.ProductId == stock.Product && x.Type == MovementType.Sale)
            .OrderByDescending(x => x.Before).ToArrayAsync();
        Assert.Equal(new[] { 10m, 8m, 6m, 4m, 2m }, moves.Select(x => x.Before));
        Assert.Equal(new[] { 8m, 6m, 4m, 2m, 0m }, moves.Select(x => x.After));
        Assert.All(moves, move => Assert.Equal(-2m, move.Quantity));
        Assert.False(await db.Inventory.AnyAsync(x => x.QuantityOnHand < 0));
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS [Value] FROM sys.check_constraints
            WHERE parent_object_id = OBJECT_ID(N'dbo.Inventory') AND name = N'CK_Inventory_Valid'
              AND is_disabled = 0 AND is_not_trusted = 0
            """).SingleAsync());
        Assert.Equal(5, await db.Postings.CountAsync());
        Assert.Equal(5, await db.PostingLines.CountAsync());
        Assert.Equal(5, await db.Ledger.CountAsync());
        Assert.Equal(240m, await db.Ledger.SumAsync(x => x.Amount));
        var completionKeys = requests.Select(r => r.Key).ToArray();
        Assert.Equal(5, await db.Operations.CountAsync(x => completionKeys.Contains(x.Id)));
        Assert.Equal(5, await db.AuditLog.CountAsync(x => x.Action == "Sale.Complete"));

        foreach (var (request, result) in successes)
        {
            var posting = await db.Postings.AsNoTracking().Include(x => x.Lines).SingleAsync(x => x.OrderId == request.Order);
            Assert.Equal(result.Id, posting.Id);
            Assert.Equal(PostingKind.Sale, posting.Kind);
            Assert.Equal(OrderStatus.Completed, await db.Orders.Where(x => x.Id == request.Order).Select(x => x.Status).SingleAsync());
            Assert.Equal(2m, Assert.Single(posting.Lines).Quantity);
            Assert.Contains(moves, x => x.ReferenceId == posting.Id);
            var entry = await db.Ledger.SingleAsync(x => x.PostingId == posting.Id);
            Assert.Equal(request.Order, entry.OrderId);
            Assert.Equal(48m, entry.Amount);
        }
        var rejectedOrders = rejected.Select(x => x.First.Order).ToArray();
        Assert.Equal(15, await db.Orders.CountAsync(x => rejectedOrders.Contains(x.Id) && x.Status == OrderStatus.Draft));
        Assert.False(await db.OrderLines.AnyAsync(x => rejectedOrders.Contains(x.OrderId) && (x.Posted != 0 || x.UnitCost != 0)));
        Assert.False(await db.Postings.AnyAsync(x => rejectedOrders.Contains(x.OrderId)));
        Assert.False(await db.Ledger.AnyAsync(x => rejectedOrders.Contains(x.OrderId)));
        output.WriteLine($"20-sale race: {clock.Elapsed.TotalMilliseconds:F0} ms; 5 committed, 15 rejected on stock; five matched postings, stock movements and ledger rows, TRY 240 total, zero final stock.");
    }

    [SqlFact]
    public async Task Sql_writes_roll_back_after_save_and_duplicate_sale_replays_once()
    {
        var database = server.NewDatabase();
        var client = await database.Install();
        var stock = await client.Prepare(10);
        var order = await client.Trade.Create(Guid.NewGuid(), stock.Sale(2));
        var key = Guid.NewGuid();
        var failure = new FailAfterSqlSave();
        var faulty = database.Client(failure);
        await faulty.Identity.Login(AcceptanceDatabase.AdminEmail, database.Password);
        failure.Armed = true;
        await Assert.ThrowsAsync<SimulatedSqlCommitFailure>(() =>
            faulty.Trade.CompleteSale(key, order, [new(PaymentMethod.Cash, 8)]));
        Assert.True(failure.ObservedTransactionalWrites > 0);

        await using (var db = database.CreateDbContext())
        {
            Assert.Equal(10m, (await db.Inventory.SingleAsync()).QuantityOnHand);
            Assert.Equal(OrderStatus.Draft, (await db.Orders.SingleAsync()).Status);
            Assert.Equal(0m, (await db.OrderLines.SingleAsync()).Posted);
            Assert.Empty(await db.Postings.ToArrayAsync());
            Assert.Empty(await db.Ledger.ToArrayAsync());
            Assert.False(await db.StockMovements.AnyAsync(m => m.Type == MovementType.Sale));
            Assert.False(await db.Operations.AnyAsync(x => x.Id == key));
            Assert.False(await db.AuditLog.AnyAsync(x => x.CorrelationId == key));
        }

        var workers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => database.NewSession()));
        var submissions = await Together<TestClient, Guid>(workers, c =>
            c.Trade.CompleteSale(key, order, [new(PaymentMethod.Cash, 8)]));
        Assert.All(submissions, x => Assert.Equal(submissions[0], x));
        await Assert.ThrowsAsync<BusinessRuleException>(() => client.Trade.CompleteSale(Guid.NewGuid(), order, []));
        await using var final = database.CreateDbContext();
        Assert.Equal(8m, (await final.Inventory.SingleAsync()).QuantityOnHand);
        Assert.Equal(1, await final.StockMovements.CountAsync(x => x.Type == MovementType.Sale));
        Assert.Equal(2, await final.Postings.CountAsync());
        Assert.Equal(40m, await final.Ledger.SumAsync(x => x.Amount));
        Assert.Equal(1, await final.Operations.CountAsync(x => x.Id == key));
        output.WriteLine($"Observed {failure.ObservedTransactionalWrites} pending EF writes before a simulated pre-commit failure. SQL retained no side effects. Four retry submissions returned the same posting, leaving 8 units and TRY 40 outstanding.");
    }

    [SqlFact]
    public async Task Transfer_payment_and_duplicate_return_races_keep_balances_consistent()
    {
        var database = server.NewDatabase();
        var client = await database.Install();
        var stock = await client.Prepare(10);
        var workers = await Task.WhenAll(database.NewSession(), database.NewSession());
        var ids = new[]
        {
            await client.Warehouses.CreateTransfer(Guid.NewGuid(), stock.Source, stock.Destination, [new(stock.Product, 6)]),
            await client.Warehouses.CreateTransfer(Guid.NewGuid(), stock.Source, stock.Destination, [new(stock.Product, 6)])
        };
        var approvals = await Together<int, Outcome>([0, 1], i =>
            Attempt(() => workers[i].Warehouses.TransitionTransfer(Guid.NewGuid(), ids[i], TransferStatus.Approved)));
        var winner = Assert.Single(approvals, x => x.Id.HasValue).Id!.Value;
        Assert.Single(approvals, x => x.Id is null);
        Assert.Equal(6m, Assert.Single(await client.Queries.StockForProducts(stock.Source, [stock.Product])).Reserved);
        await client.Warehouses.TransitionTransfer(Guid.NewGuid(), winner, TransferStatus.InTransit);
        await client.Warehouses.TransitionTransfer(Guid.NewGuid(), winner, TransferStatus.Completed);
        var order = await client.Trade.Create(Guid.NewGuid(), stock.Sale(4));
        var sale = await client.Trade.CompleteSale(Guid.NewGuid(), order, []);
        var payments = await Together<TestClient, Outcome>(workers, c =>
            Attempt(() => c.Trade.RecordPayment(Guid.NewGuid(), order, new PaymentInput(PaymentMethod.Cash, 60), false)));
        Assert.Single(payments, x => x.Id.HasValue);
        Assert.Single(payments, x => x.Id is null);
        Assert.Equal(36m, Assert.Single((await client.Queries.Balances(PartnerType.Customer, "", 0)).Items).Balance);

        var salePosting = Assert.Single(await client.Queries.Postings(order, OrderKind.Sale), p => p.Id == sale);
        var key = Guid.NewGuid();
        QuantityInput[] returnItems = [new(Assert.Single(salePosting.Lines).Id, 1)];
        var returns = await Together<TestClient, Guid>(workers, c =>
            c.Trade.Return(key, order, OrderKind.Sale, sale, returnItems, true, "Duplicate return validation"));
        Assert.Equal(returns[0], returns[1]);
        await Assert.ThrowsAsync<BusinessRuleException>(() => client.Trade.Return(Guid.NewGuid(), order, OrderKind.Sale, sale,
            [new(returnItems[0].Id, 4)], true, "Exceeds the remaining returnable quantity"));
        await using var db = database.CreateDbContext();
        Assert.Equal(1m, await db.Inventory.Where(x => x.WarehouseId == stock.Source).Select(x => x.QuantityOnHand).SingleAsync());
        Assert.Equal(6m, await db.Inventory.Where(x => x.WarehouseId == stock.Destination).Select(x => x.QuantityOnHand).SingleAsync());
        Assert.Equal(1, await db.Postings.CountAsync(x => x.Kind == PostingKind.Payment));
        Assert.Equal(1, await db.Postings.CountAsync(x => x.Kind == PostingKind.SaleReturn));
        Assert.Equal(1, await db.StockMovements.CountAsync(x => x.Type == MovementType.SalesReturn));
        Assert.Equal(12m, await db.Ledger.Where(x => x.OrderId == order).SumAsync(x => x.Amount));
        output.WriteLine("Observed one of two transfer approvals, one of two TRY 60 payments, one persisted return from two equal-key requests, stock split 1/6 and TRY 12 customer balance.");
    }

    private static async Task<TResult[]> Together<T, TResult>(IEnumerable<T> inputs, Func<T, Task<TResult>> run)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = inputs.Select(async input =>
        {
            await gate.Task;
            return await run(input);
        }).ToArray();
        gate.SetResult();
        return await Task.WhenAll(tasks);
    }

    private static async Task<Outcome> Attempt(Func<Task<Guid>> action)
    {
        try { return new Outcome(await action(), null); }
        catch (BusinessRuleException error) { return new Outcome(null, error.Message); }
    }

    private sealed record Outcome(Guid? Id, string? Reason);
    private sealed record SaleRequest(TestClient Client, Guid Order, Guid Key);

    private sealed class FailAfterSqlSave : SaveChangesInterceptor
    {
        internal bool Armed { get; set; }
        internal int ObservedTransactionalWrites { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (Armed && eventData.Context?.Database.CurrentTransaction is not null && result > 0)
            {
                ObservedTransactionalWrites = result;
                Armed = false;
                throw new SimulatedSqlCommitFailure();
            }
            return new ValueTask<int>(result);
        }
    }

    private sealed class SimulatedSqlCommitFailure : Exception;
}
