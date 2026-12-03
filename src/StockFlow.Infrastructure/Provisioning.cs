using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class Provisioning(IDbContextFactory<StockFlowDb> factory, SqlWork work)
{
    public async Task Migrate(CancellationToken ct = default)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        await db.Database.MigrateAsync(ct);
    }

    public Task<Guid> Bootstrap(string email, string password, CancellationToken ct = default) =>
        work.Atomic(async db =>
        {
            if (await db.Users.AnyAsync(ct))
                throw new BusinessRuleException("An administrator has already been configured.");
            var normalized = email.Trim().ToUpperInvariant();
            if (normalized.Length > 254 || !System.Net.Mail.MailAddress.TryCreate(normalized, out var address)
                || address.Address != normalized)
                throw new BusinessRuleException("Enter a valid administrator email.");
            var admin = new User { Username = "ADMIN", Email = normalized, Name = "StockFlow Administrator", Role = Role.SuperAdmin };
            await IdentityService.SetPassword(admin, password, ct);
            db.Users.Add(admin);
            db.Settings.Add(new CompanySettings());
            db.RoleGrants.AddRange(Enum.GetValues<Role>().Where(role => role != Role.SuperAdmin)
                .SelectMany(role => Authorization.Defaults(role).Select(permission => new RoleGrant { Role = role, Permission = permission })));
            work.Audit(db, admin.Id, "System.Bootstrap", "User", admin.Id);
            return admin.Id;
        }, ct);

    public async Task SeedDemo(string password, CancellationToken ct = default)
    {
        await using var connectionCheck = await factory.CreateDbContextAsync(ct);
        if (!connectionCheck.Database.GetDbConnection().Database.Contains("Demo", StringComparison.OrdinalIgnoreCase))
            throw new BusinessRuleException("Use a fresh development database with Demo in its name.");
        var admin = await Bootstrap("admin@stockflow.local", password, ct);
        var categories = new[] { "Electronics", "Computers", "Accessories", "Office Supplies", "Tools",
            "Industrial Equipment", "Home Appliances", "Networking", "Consumables", "Other" }
            .Select((name, i) => new Category { Name = name, Code = $"CAT-{i + 1:00}" }).ToArray();
        var brands = new[] { "Arden", "Bellpoint", "Crestline", "Deltaro", "Elmstead", "Fieldwell", "Gridley",
            "Harborline", "Irongate", "Juniper Works" }.Select(name => new Brand { Name = name }).ToArray();
        var unit = new Unit { Name = "Piece", Precision = 0 };
        var warehouses = new[] { "Central Distribution", "North Depot", "South Depot", "Retail Hub", "Service Center" }
            .Select((name, i) => new Warehouse { Name = name, Code = $"WH-{i + 1:00}" }).ToArray();
        var products = new[] { "USB-C Adapter", "Compact Keyboard", "Cable Organizer", "Archive Box", "Torque Driver",
            "Safety Relay", "Water Filter", "Patch Cable", "Label Roll", "Storage Tray" };
        var catalog = Enumerable.Range(1, 100).Select(i =>
        {
            var n = (i - 1) % 10;
            return new Product
            {
                Code = $"P-{i:000}",
                Sku = $"SF-{i:000}",
                Barcode = $"SF2026-{i:000}",
                Name = $"{products[n]} {i:000}",
                CategoryId = categories[n].Id,
                BrandId = brands[(i / 10) % 10].Id,
                UnitId = unit.Id,
                PurchasePrice = 20 + i,
                SellingPrice = 35 + 2 * i,
                TaxRate = 20,
                MinimumStock = 10,
                ReorderLevel = 15,
                MaximumStock = 500,
                CreatedAtUtc = work.Now,
                UpdatedAtUtc = work.Now
            };
        }).ToArray();
        var customers = Enumerable.Range(1, 30).Select(i => new Partner
        {
            Type = PartnerType.Customer,
            Code = $"CUS-{i:000}",
            Name = $"Sample Retail {i:00}",
            CreatedAtUtc = work.Now.AddDays(-30),
            PaymentTermsDays = i % 5 + 7
        }).ToArray();
        var suppliers = Enumerable.Range(1, 15).Select(i => new Partner
        {
            Type = PartnerType.Supplier,
            Code = $"SUP-{i:000}",
            Name = $"Example Supply {i:00}",
            CreatedAtUtc = work.Now.AddDays(-30)
        }).ToArray();

        await work.Atomic(async db =>
        {
            foreach (var (name, role) in new[] { ("warehouse", Role.WarehouseManager), ("sales", Role.SalesClerk),
                ("accountant", Role.Accountant), ("viewer", Role.Viewer) })
            {
                var user = new User
                {
                    Name = $"Demo {role}",
                    Username = name.ToUpperInvariant(),
                    Email = $"{name.ToUpperInvariant()}@STOCKFLOW.LOCAL",
                    Role = role
                };
                await IdentityService.SetPassword(user, password, ct);
                db.Users.Add(user);
            }
            db.AddRange(categories);
            db.AddRange(brands);
            db.Add(unit);
            db.AddRange(warehouses);
            db.AddRange(catalog);
            db.AddRange(customers);
            db.AddRange(suppliers);
            work.Audit(db, admin, "System.SeedDemo", "Company");
            return true;
        }, ct);

        var seedClock = new DemoClock(work.Now);
        var seedSession = new Session(TimeProvider.System);
        var seedWork = new SqlWork(factory, seedSession, seedClock);
        var seedStock = new StockEngine(seedWork);
        var trade = new TradeService(seedWork, seedStock);
        var identity = new IdentityService(seedWork, seedSession);
        await identity.Login("admin@stockflow.local", password, ct);
        try
        {
            for (var i = 0; i < 10; i++)
            {
                seedClock.DayOffset = -(9 - i) * 3;
                var warehouse = warehouses[i % warehouses.Length].Id;
                var items = catalog.Skip(i * 10).Take(10)
                    .Select((product, position) => new OrderItemInput(product.Id, position == 0 ? 5 : 50)).ToArray();
                var purchaseId = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Purchase, suppliers[i].Id, warehouse, items), ct);
                await trade.ChangeDraft(Guid.NewGuid(), purchaseId, OrderKind.Purchase, false, ct);
                await using var db = await factory.CreateDbContextAsync(ct);
                var lines = await db.OrderLines.Where(x => x.OrderId == purchaseId).Select(x => new QuantityInput(x.Id, x.Quantity)).ToListAsync(ct);
                await trade.Receive(Guid.NewGuid(), purchaseId, lines, ct);
                var sale = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Sale, customers[i].Id, warehouse,
                    [new OrderItemInput(items[0].ProductId, i % 2 == 0 ? 5 : 2)]), ct);
                await trade.CompleteSale(Guid.NewGuid(), sale, [new PaymentInput(PaymentMethod.Cash, 10)], ct);
            }
            var pending = await trade.Create(Guid.NewGuid(), new NewOrder(OrderKind.Purchase, suppliers[10].Id, warehouses[0].Id,
                [new OrderItemInput(catalog[4].Id, 20)]), ct);
            await trade.ChangeDraft(Guid.NewGuid(), pending, OrderKind.Purchase, false, ct);
            await new Queries(seedWork).RefreshDueNotices(seedStock, ct);
        }
        finally
        {
            identity.Logout();
        }
    }

    private sealed class DemoClock(DateTime latest) : TimeProvider
    {
        public int DayOffset { get; set; }
        public override DateTimeOffset GetUtcNow() => new DateTimeOffset(latest.AddDays(DayOffset), TimeSpan.Zero);
    }
}
