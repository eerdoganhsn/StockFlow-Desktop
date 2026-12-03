using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application;
using StockFlow.Domain;
using StockFlow.Infrastructure;
using Testcontainers.MsSql;
using Xunit;

namespace StockFlow.IntegrationTests;

public sealed class SqlFactAttribute : FactAttribute
{
    public SqlFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("STOCKFLOW_SQL_TESTS") != "1")
            Skip = "Set STOCKFLOW_SQL_TESTS=1 to run against a disposable Testcontainers SQL Server.";
    }
}

public sealed class SqlWorkflows
{
    [SqlFact]
    public async Task SQL_posts_orders_and_rolls_back_concurrent_oversell()
    {
        await using var container = new MsSqlBuilder("mcr.microsoft.com/mssql/server:2022-latest")
            .WithPassword($"Tmp!{Guid.NewGuid():N}").Build();
        await container.StartAsync();
        var connection = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(container.GetConnectionString()) { InitialCatalog = "StockFlowTest" };
        using var provider = new ServiceCollection().AddDbContextFactory<StockFlowDb>(x => x.UseSqlServer(connection.ConnectionString))
            .BuildServiceProvider();
        var factory = provider.GetRequiredService<IDbContextFactory<StockFlowDb>>();
        var session = new Session(TimeProvider.System);
        var work = new SqlWork(factory, session, TimeProvider.System);
        var identity = new IdentityService(work, session);
        var catalog = new CatalogService(work);
        var stock = new StockEngine(work);
        var trade = new TradeService(work, stock);
        var warehouseService = new WarehouseService(work, stock);
        var queries = new Queries(work);
        var provisioning = new Provisioning(factory, work);
        var password = $"Test-{Guid.NewGuid():N}";
        await provisioning.Migrate();
        var admin = await provisioning.Bootstrap("admin@example.test", password);
        await Assert.ThrowsAsync<BusinessRuleException>(() => identity.Login("admin", "wrong"));
        Assert.Equal(admin, (await identity.Login("admin@example.test", password)).Id);
        var product = new ProductInput(null, "P1", "SKU1", "SF-001", "Adapter", 10, 20, 20, 2, true);
        var productId = await catalog.SaveProduct(product);
        await Assert.ThrowsAsync<BusinessRuleException>(() => catalog.SaveProduct(product with { Code = "P2", Barcode = "SF-002" }));
        await Assert.ThrowsAsync<BusinessRuleException>(() => catalog.SaveProduct(product with { Code = "P3", Sku = "SKU3" }));
        var warehouse = await catalog.SaveWarehouse(new Warehouse { Code = "A", Name = "Central" });
        var second = await catalog.SaveWarehouse(new Warehouse { Code = "B", Name = "Retail" });
        var customer = await catalog.SavePartner(new Partner { Code = "C1", Name = "Example customer" });
        var supplier = await catalog.SavePartner(new Partner { Code = "S1", Name = "Example supplier", Type = PartnerType.Supplier });
        Assert.Single((await queries.Records<Partner>(Permission.Purchase, "Example", 0)).Items);

        var purchase = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Purchase, supplier, warehouse, [new(productId, 10)]));
        await trade.ChangeDraft(Guid.NewGuid(), purchase, OrderKind.Purchase, false);
        var purchaseOrder = await queries.Order(purchase, OrderKind.Purchase);
        var receiveKey = Guid.NewGuid();
        QuantityInput[] receiving = [new(purchaseOrder.Lines.Single().Id, 10)];
        var receipt = await trade.Receive(receiveKey, purchase, receiving);
        Assert.Equal(receipt, await trade.Receive(receiveKey, purchase, receiving));
        await Assert.ThrowsAsync<BusinessRuleException>(() => trade.Receive(receiveKey, purchase, [receiving[0] with { Quantity = 9 }]));

        var first = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Sale, customer, warehouse, [new(productId, 8)]));
        var competing = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Sale, customer, warehouse, [new(productId, 8)]));
        var firstKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        var posted = await Task.WhenAll(Complete(first, firstKey), Complete(competing, secondKey));
        var winner = Assert.Single(posted.OfType<Guid>());
        var winnerOrder = posted[0] is not null ? first : competing;
        var winnerKey = posted[0] is not null ? firstKey : secondKey;
        Assert.Equal(winner, await trade.CompleteSale(winnerKey, winnerOrder, [new(PaymentMethod.Cash, 5)]));
        Assert.Equal(2, Assert.Single((await queries.Inventory("", 0)).Items).OnHand);

        var failed = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Sale, customer, warehouse,
            [new(productId, 1), new(productId, 2)]));
        await Assert.ThrowsAsync<BusinessRuleException>(() => trade.CompleteSale(Guid.NewGuid(), failed, []));
        Assert.Equal(2, Assert.Single((await queries.Inventory("", 0)).Items).OnHand);
        Assert.Empty(await queries.Postings(failed, OrderKind.Sale));

        var salePosting = Assert.Single(await queries.Postings(winnerOrder, OrderKind.Sale), x => x.Kind == PostingKind.Sale);
        var returnKey = Guid.NewGuid();
        QuantityInput[] returning = [new(salePosting.Lines.Single().Id, 2)];
        var returned = await trade.Return(returnKey, winnerOrder, OrderKind.Sale, winner, returning, true, "Unopened stock");
        Assert.Equal(returned, await trade.Return(returnKey, winnerOrder, OrderKind.Sale, winner, returning, true, "Unopened stock"));
        var originalReceipt = Assert.Single(await queries.Postings(purchase, OrderKind.Purchase));
        await trade.Return(Guid.NewGuid(), purchase, OrderKind.Purchase, receipt, [new(originalReceipt.Lines.Single().Id, 1)], true, "Wrong packaging");
        Assert.Equal(3, Assert.Single((await queries.Inventory("", 0)).Items).OnHand);

        var payments = await Task.WhenAll(Pay(100), Pay(100));
        Assert.Single(payments, x => x);
        Assert.Equal(39, Assert.Single((await queries.Balances(PartnerType.Customer, "", 0)).Items).Balance);
        var transferA = await warehouseService.CreateTransfer(Guid.NewGuid(), warehouse, second, [new(productId, 2)]);
        var transferB = await warehouseService.CreateTransfer(Guid.NewGuid(), warehouse, second, [new(productId, 2)]);
        var approval = await Task.WhenAll(Approve(transferA), Approve(transferB));
        Assert.Single(approval, x => x);
        var approved = approval[0] ? transferA : transferB;
        await warehouseService.TransitionTransfer(Guid.NewGuid(), approved, TransferStatus.InTransit);
        Assert.Equal(1, Assert.Single((await queries.Inventory("", 0)).Items).OnHand);
        await warehouseService.TransitionTransfer(Guid.NewGuid(), approved, TransferStatus.Completed);
        Assert.Equal(3, (await queries.Inventory("", 0)).Items.Sum(x => x.OnHand));

        var stale = await warehouseService.StartCount(Guid.NewGuid(), second);
        await Submit(stale, 1);
        await stock.Adjust(Guid.NewGuid(), productId, second, 1, null, "Corrected intake");
        await Assert.ThrowsAsync<BusinessRuleException>(() => warehouseService.FinalizeCount(Guid.NewGuid(), stale, false));
        var count = await warehouseService.StartCount(Guid.NewGuid(), second);
        await Submit(count, 2);
        await warehouseService.FinalizeCount(Guid.NewGuid(), count, false);
        Assert.Equal(2, Assert.Single((await queries.Inventory("", 0, warehouseId: second)).Items).OnHand);
        Assert.DoesNotContain((await queries.Audit("", 0)).Items, x => x.After.Contains(password));
        Assert.Contains((await queries.Audit("", 0)).Items, x => x.Action == "Sale.Complete");
        Assert.Equal(1, (await queries.Dashboard(DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(1))).Products);
        var saleReport = (await queries.Report(OrderKind.Sale, DateTime.UtcNow.Date, DateTime.UtcNow.Date.AddDays(1), "", 0)).Items;
        Assert.Contains(saleReport, x => x.Kind == PostingKind.SaleReturn && x.Quantity == -2m && x.Net == -40m && x.Tax == -8m);
        Assert.NotEmpty((await queries.Movements("SKU1", 0, warehouse)).Items);
        var from = DateTime.UtcNow.Date.AddDays(-1);
        var to = DateTime.UtcNow.Date.AddDays(1);
        Assert.NotEmpty(await queries.DashboardHighlights());
        Assert.Contains(await queries.Search("SKU1"), x => x.Module == "Products");
        var matchingAudit = Assert.Single((await queries.Audit("", 0, filter: new AuditFilter(Action: "Sale.Complete", Start: from, End: to))).Items);
        Assert.NotEmpty(matchingAudit.Workstation);
        foreach (var chart in new[] { "Sales by category", "Top-selling products", "Inventory distribution", "Purchase trends" })
            Assert.NotEmpty(await queries.DashboardChart(new ChartReport(from, to, chart)));

        var documents = new Documents(work, queries, catalog);
        foreach (var analysis in new[] { TradeAnalysis.Daily, TradeAnalysis.Monthly, TradeAnalysis.Product, TradeAnalysis.Category,
            TradeAnalysis.Partner, TradeAnalysis.Employee, TradeAnalysis.Returns, TradeAnalysis.Payments, TradeAnalysis.GrossProfit })
            Assert.NotEmpty((await documents.TradeSummary(OrderKind.Sale, analysis, new TradeFilter(Warehouse: warehouse), from, to)).Rows);
        Assert.Empty((await documents.TradeSummary(OrderKind.Purchase, TradeAnalysis.PendingPurchases, new TradeFilter(), from, to)).Rows);
        foreach (var mode in new[] { InventoryAnalysis.CurrentStock, InventoryAnalysis.Movements,
            InventoryAnalysis.FastMoving, InventoryAnalysis.SlowMoving, InventoryAnalysis.CountDiscrepancies })
            Assert.NotEmpty((await documents.InventorySummary(mode, new TradeFilter(), from, to, "")).Rows);
        Assert.NotEmpty((await documents.Statement(customer, "TRY")).Rows);
        Assert.NotEmpty(await queries.PaymentOrders(customer, false));
        await queries.RefreshDueNotices(stock);
        Assert.NotEmpty(await queries.ReportOptions("Employee", OrderKind.Sale));

        var meter = await catalog.SaveUnit(new Unit { Name = "Meter", Precision = 3 });
        var centimeter = await catalog.SaveUnit(new Unit { Name = "Centimeter", Precision = 1, BaseUnitId = meter, FactorToBase = 0.01m });
        Assert.Equal(1.25m, await catalog.ConvertQuantity(centimeter, meter, 125));
        await Assert.ThrowsAsync<BusinessRuleException>(() => catalog.SaveUnit(new Unit { Id = meter, Name = "Meter", BaseUnitId = centimeter, FactorToBase = 100 }));
        Assert.NotEmpty((await catalog.Details(productId)).TradeHistory);
        Assert.NotEmpty((await catalog.PartnerDetails(PartnerType.Customer, customer)).Payments);

        var files = Directory.CreateTempSubdirectory("StockFlow-test-");
        try
        {
            var receiptFile = Path.Combine(files.FullName, "receipt.pdf");
            Documents.Save(await documents.Order(winnerOrder, OrderKind.Sale), receiptFile);
            Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(await File.ReadAllBytesAsync(receiptFile)));
            var workbook = Path.Combine(files.FullName, "inventory.xlsx");
            Documents.Save(await documents.Inventory(""), workbook);
            using var spreadsheet = new ClosedXML.Excel.XLWorkbook(workbook);
            Assert.Equal("SKU", spreadsheet.Worksheet(1).Cell(1, 1).GetString());
            Assert.Equal("SKU1", spreadsheet.Worksheet(1).Cell(2, 1).GetString());
            var barcode = Documents.Barcode("SF-001", "Code 128");
            Assert.Equal(barcode.Width * barcode.Height * 4, barcode.Pixels.Length);

            var opening = Path.Combine(files.FullName, "opening.csv");
            var newItem = await catalog.SaveProduct(product with { Code = "P-FILE", Sku = "FILE1", Barcode = null });
            await File.WriteAllTextAsync(opening, "SKU,Warehouse code,Quantity,Unit cost\nFILE1,A,7,5.25");
            var openingRows = await documents.PreviewBatch(ImportKind.OpeningStock, opening);
            Assert.Equal("", Assert.Single(openingRows).Error);
            var import = Guid.NewGuid();
            Assert.Equal(import, await documents.ImportBatch(import, ImportKind.OpeningStock, openingRows, stock));
            Assert.Equal(import, await documents.ImportBatch(import, ImportKind.OpeningStock, openingRows, stock));
            Assert.Equal(newItem, Assert.Single((await queries.Inventory("FILE1", 0)).Items).ProductId);
            Assert.Equal(7m, Assert.Single((await queries.Inventory("FILE1", 0)).Items).OnHand);
            Assert.NotEqual("", Assert.Single(await documents.PreviewBatch(ImportKind.OpeningStock, opening)).Error);

            var partialOrder = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Purchase, supplier, second, [new(newItem, 3)]));
            await trade.ChangeDraft(Guid.NewGuid(), partialOrder, OrderKind.Purchase, false);
            var partialLine = Assert.Single((await queries.Order(partialOrder, OrderKind.Purchase)).Lines);
            await trade.Receive(Guid.NewGuid(), partialOrder, [new(partialLine.Id, 1)]);
            Assert.Equal(OrderStatus.PartiallyReceived, (await queries.Order(partialOrder, OrderKind.Purchase)).Status);
            await Assert.ThrowsAsync<BusinessRuleException>(() => trade.Receive(Guid.NewGuid(), partialOrder, [new(partialLine.Id, 3)]));
            await trade.Receive(Guid.NewGuid(), partialOrder, [new(partialLine.Id, 2)]);
            var received = await queries.Postings(partialOrder, OrderKind.Purchase);
            Assert.Equal(36m, received.Sum(x => x.Amount));
            Assert.NotEqual(purchaseOrder.Number, (await queries.Order(partialOrder, OrderKind.Purchase)).Number);

            var xlsx = Path.Combine(files.FullName, "products.xlsx");
            Documents.Save(await documents.ProductTemplate(), xlsx);
            using (var input = new ClosedXML.Excel.XLWorkbook(xlsx))
            {
                var sheet = input.Worksheet(1);
                sheet.Cell(2, 1).Value = "P-XLSX";
                sheet.Cell(2, 2).Value = "XLSX1";
                sheet.Cell(2, 4).Value = "Imported product";
                for (var col = 5; col <= 8; col++)
                    sheet.Cell(2, col).Value = 0;
                sheet.Cell(2, 5).FormulaA1 = "1+1";
                input.Save();
            }
            Assert.NotEmpty(Assert.Single(await documents.PreviewProducts(xlsx)).Error);
            using (var input = new ClosedXML.Excel.XLWorkbook(xlsx))
            {
                input.Worksheet(1).Cell(2, 5).Value = 2;
                input.Save();
            }
            var imported = await documents.PreviewProducts(xlsx);
            Assert.Equal("", Assert.Single(imported).Error);
            Assert.Equal(1, await documents.ImportProducts(imported));
            Assert.Single((await catalog.Products("XLSX1")).Items);

            var partners = Path.Combine(files.FullName, "customers.csv");
            await File.WriteAllTextAsync(partners, "Code,Name,Contact,Tax number,Email,Phone,Address\nIMPORT,Imported client,,,,,");
            var batch = await documents.PreviewBatch(ImportKind.Customers, partners);
            Assert.Equal("", Assert.Single(batch).Error);
            await documents.ImportBatch(Guid.NewGuid(), ImportKind.Customers, batch, stock);
            Assert.Single((await queries.Records<Partner>(Permission.Sell, "Imported client", 0)).Items);
        }
        finally { files.Delete(recursive: true); }

        await using (var migrationDb = await factory.CreateDbContextAsync())
        {
            var migrator = migrationDb.GetService<IMigrator>();
            var postingCount = await migrationDb.PostingLines.CountAsync();
            await migrator.MigrateAsync("20261202114855_CatalogAndCompanySettings");
            await migrator.MigrateAsync();
            Assert.Equal(postingCount, await migrationDb.PostingLines.CountAsync());
            Assert.All(await migrationDb.PostingLines.AsNoTracking().ToListAsync(), line => Assert.NotEqual(Guid.Empty, line.OrderId));
        }
        var originalPayment = Assert.Single((await queries.Payments("", 0)).Items, x => x.Amount == -100);
        var correctionKey = Guid.NewGuid();
        Assert.Equal(correctionKey, await trade.ReversePayment(correctionKey, originalPayment.PostingId, "Correct duplicate receipt"));
        Assert.Equal(correctionKey, await trade.ReversePayment(correctionKey, originalPayment.PostingId, "Correct duplicate receipt"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => trade.ReversePayment(Guid.NewGuid(), originalPayment.PostingId, "Second correction"));
        Assert.Equal(139, Assert.Single((await queries.Balances(PartnerType.Customer, "Example customer", 0)).Items).Balance);
        Assert.Contains((await queries.Payments("", 0)).Items, x => x.Kind == PostingKind.PaymentReversal && x.Amount == 100);
        Assert.Contains((await queries.Payments("", 0)).Items, x => x.PostingId == originalPayment.PostingId && x.Reversed);

        var openingKey = Guid.NewGuid();
        await queries.PostAccountDocument(openingKey, customer, "TRY", AccountDocumentKind.OpeningBalance, 100m, "Opening balance");
        Assert.Equal(openingKey, await queries.PostAccountDocument(openingKey, customer, "TRY", AccountDocumentKind.OpeningBalance, 100m, "Opening balance"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => queries.PostAccountDocument(Guid.NewGuid(), customer, "TRY", AccountDocumentKind.OpeningBalance, 1m, "Duplicate"));
        await queries.PostAccountDocument(Guid.NewGuid(), customer, "TRY", AccountDocumentKind.Adjustment, -20m, "Correct opening amounts");
        Assert.Equal(219m, Assert.Single((await queries.Balances(PartnerType.Customer, "Example customer", 0)).Items).Balance);
        Assert.Contains((await documents.Statement(customer, "TRY")).Rows, row => Equals(row[2], PostingKind.OpeningBalance));
        Assert.Contains((await documents.Statement(customer, "TRY")).Rows, row => Equals(row[2], PostingKind.AccountAdjustment));

        var unrecorded = await catalog.SaveProduct(new ProductInput(null, "PHYSICAL", "PHYS-1", null, "Physically found", 7, 9, 0, 0, true));
        var physicalCount = await warehouseService.StartCount(Guid.NewGuid(), second);
        await warehouseService.AddUnrecordedCountProduct(Guid.NewGuid(), physicalCount, unrecorded);
        var physicalSnapshot = await queries.Count(physicalCount);
        await warehouseService.SubmitCount(Guid.NewGuid(), physicalCount,
            physicalSnapshot.Lines.Select(line => new QuantityInput(line.Id, line.ProductId == unrecorded ? 3 : line.Expected)).ToArray());
        await warehouseService.FinalizeCount(Guid.NewGuid(), physicalCount, false);
        var found = Assert.Single((await queries.Inventory("PHYS-1", 0, warehouseId: second)).Items);
        Assert.Equal(3m, found.OnHand);
        Assert.Equal(7m, found.Cost);
        await Assert.ThrowsAsync<BusinessRuleException>(() => catalog.SaveProduct(
            new ProductInput(unrecorded, "PHYSICAL", "PHYS-1", null, "Physically found", 7, 9, 0, 0, true, UnitId: meter)));

        var staleQuote = new NewOrder(OrderKind.Sale, customer, warehouse,
            [new OrderItemInput(productId, 1, ExpectedUnitPrice: 20, ExpectedTaxRate: 0, ExpectedCurrency: "TRY")]);
        await Assert.ThrowsAsync<BusinessRuleException>(() => trade.Create(Guid.NewGuid(), staleQuote));
        Assert.Equal(productId, (await catalog.FindScannedProduct("SF-001"))?.Id);

        await identity.SaveUser(null, "salesmanager", "salesmanager@example.test", "Sales manager", Role.SalesManager, true, password);
        await identity.SaveUser(null, "salesclerk", "salesclerk@example.test", "Sales clerk", Role.SalesClerk, true, password);
        await identity.SaveUser(null, "auditor", "auditor@example.test", "Auditor", Role.WarehouseManager, true, password);
        await identity.SaveUser(null, "operator", "operator@example.test", "Admin", Role.Admin, true, password);
        await identity.SetPermissions(Role.WarehouseManager, new HashSet<Permission> { Permission.View, Permission.Warehouse, Permission.Audit });
        await identity.SetPermissions(Role.Admin, Authorization.Defaults(Role.Admin).Append(Permission.Roles).ToHashSet());
        await identity.Login("operator", password);
        await Assert.ThrowsAsync<BusinessRuleException>(() => identity.SetPermissions(Role.Admin, Authorization.Defaults(Role.Admin).Append(Permission.Audit).ToHashSet()));
        await Assert.ThrowsAsync<BusinessRuleException>(() => identity.SaveUser(null, "another-audit", "another-audit@example.test",
            "Another auditor", Role.WarehouseManager, true, password));

        await identity.Login("salesmanager", password);
        Assert.NotEmpty((await queries.Report(OrderKind.Sale, from, to, "", 0)).Items);
        await Assert.ThrowsAsync<BusinessRuleException>(() => queries.Report(OrderKind.Purchase, from, to, "", 0));
        await Assert.ThrowsAsync<BusinessRuleException>(() => documents.Inventory(""));
        await Assert.ThrowsAsync<BusinessRuleException>(() => queries.ReportOptions("Partner", OrderKind.Purchase));

        await identity.Login("salesclerk", password);
        Assert.Empty((await queries.Orders(OrderKind.Sale, "", 0)).Items);
        Assert.Empty((await queries.Dashboard(from, to)).Sales);
        await Assert.ThrowsAsync<BusinessRuleException>(() => trade.ChangeDraft(Guid.NewGuid(), competing, OrderKind.Sale, true));
        Assert.Empty(await queries.DashboardChart(new ChartReport(from, to, "Top-selling products")));
        await identity.Login("admin", password);

        var category = await catalog.SaveCategory(new Category { Code = "AUD", Name = "Audit root" });
        var child = await catalog.SaveCategory(new Category { Code = "AUD-CHILD", Name = "Audit child", ParentId = category });
        await Assert.ThrowsAsync<BusinessRuleException>(() => catalog.SaveCategory(new Category
        { Id = category, Code = "AUD", Name = "Audit root", ParentId = child }));
        Assert.Contains((await queries.Records<Category>(Permission.View, "Audit child", 0)).Items, x => x.ParentId == category);
        var brand = await catalog.SaveBrand(new Brand { Name = "Audit brand" });
        var catalogRecord = await catalog.SaveProduct(new ProductInput(null, "AUD-CAT", "AUD-CAT", null, "Audited catalog item",
            4m, 9m, 20m, 1m, true, CategoryId: child, BrandId: brand));
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aRDsAAAAASUVORK5CYII=");
        await catalog.SavePicture(catalogRecord, png);
        Assert.Equal(png, (await catalog.Details(catalogRecord)).Picture);
        await catalog.SavePicture(catalogRecord, null);
        Assert.Null((await catalog.Details(catalogRecord)).Picture);
        await catalog.SaveBrand(new Brand { Id = brand, Name = "Audit brand", IsActive = false });
        Assert.DoesNotContain(await catalog.Choices("Brands"), x => x.Id == brand);
        Assert.Contains(await catalog.Choices("Brands", includeArchived: true), x => x.Id == brand);
        Assert.Equal(catalogRecord, Assert.Single((await catalog.Products("", includeArchived: true,
            filter: new ProductFilter(Category: child, Brand: brand, Sort: ProductSort.Sku, Descending: true))).Items).Id);
        var reviewedWarehouse = await catalog.SaveWarehouse(new Warehouse { Code = "AUD-WH", Name = "Audit warehouse", ManagerId = admin });
        Assert.Equal(admin, Assert.Single((await queries.Records<Warehouse>(Permission.View, "Audit warehouse", 0)).Items).ManagerId);
        await catalog.SaveWarehouse(new Warehouse { Id = reviewedWarehouse, Code = "AUD-WH", Name = "Audit warehouse", ManagerId = admin, IsActive = false });
        Assert.DoesNotContain(await catalog.Choices("Warehouses"), x => x.Id == reviewedWarehouse);
        var sFile = Path.Combine(Path.GetTempPath(), $"audit-suppliers-{Guid.NewGuid():N}.csv");
        try
        {
            await File.WriteAllTextAsync(sFile, "Code,Name,Contact,Tax number,Email,Phone,Address\nAUDSUP,Audit supplier,,,,,");
            var imported = await documents.PreviewBatch(ImportKind.Suppliers, sFile);
            Assert.Equal("", Assert.Single(imported).Error);
            await documents.ImportBatch(Guid.NewGuid(), ImportKind.Suppliers, imported, stock);
            Assert.Contains((await documents.PartnerExport(PartnerType.Supplier)).Rows, row => Equals(row[0], "AUDSUP"));
        }
        finally { File.Delete(sFile); }

        var viewer = await identity.SaveUser(null, "viewer", "viewer@example.test", "Viewer", Role.Viewer, true, password);
        Assert.Equal(viewer, (await identity.Login("viewer", password)).Id);
        var viewerDashboard = await queries.Dashboard(from, to);
        Assert.Empty(viewerDashboard.Receivables);
        Assert.Empty(viewerDashboard.Payables);
        Assert.Empty(viewerDashboard.Purchases);
        Assert.Empty(viewerDashboard.Sales);
        await Assert.ThrowsAsync<BusinessRuleException>(() => queries.DashboardChart(new ChartReport(from, to, "Purchase trends")));
        await Assert.ThrowsAsync<BusinessRuleException>(() => catalog.SaveProduct(product with { Code = "P4", Sku = "SKU4" }));
        for (var attempt = 0; attempt < 5; attempt++)
            await Assert.ThrowsAsync<BusinessRuleException>(() => identity.Login("viewer", "incorrect"));
        await Assert.ThrowsAsync<BusinessRuleException>(() => identity.Login("viewer", password));
        var newSession = new Session(TimeProvider.System);
        var clock = new OffsetTimeProvider(TimeSpan.FromMinutes(16));
        var unlocked = new IdentityService(new SqlWork(factory, newSession, clock), newSession);
        Assert.Equal(viewer, (await unlocked.Login("viewer", password)).Id);


        async Task<Guid?> Complete(Guid id, Guid key)
        {
            try { return await trade.CompleteSale(key, id, [new(PaymentMethod.Cash, 5)]); }
            catch (BusinessRuleException) { return null; }
        }

        async Task<bool> Pay(decimal amount)
        {
            try { await trade.RecordPayment(Guid.NewGuid(), winnerOrder, new(PaymentMethod.Cash, amount), false); return true; }
            catch (BusinessRuleException) { return false; }
        }

        async Task<bool> Approve(Guid id)
        {
            try { await warehouseService.TransitionTransfer(Guid.NewGuid(), id, TransferStatus.Approved); return true; }
            catch (BusinessRuleException) { return false; }
        }

        async Task Submit(Guid id, decimal quantity)
        {
            var snapshot = await queries.Count(id);
            await warehouseService.SubmitCount(Guid.NewGuid(), id, [new(snapshot.Lines.Single().Id, quantity)]);
        }
    }
    private sealed class OffsetTimeProvider(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + offset;
    }
}
