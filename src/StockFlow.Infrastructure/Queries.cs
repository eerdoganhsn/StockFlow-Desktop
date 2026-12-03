using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed record StockRow(Guid ProductId, Guid WarehouseId, string Sku, string Product, string Warehouse,
    decimal OnHand, decimal Reserved, decimal Cost, string Currency, decimal Minimum)
{
    public decimal Available => OnHand - Reserved;
    public decimal Value => Rules.Money(OnHand * Cost);
}
public sealed record PaymentRow(Guid PostingId, Guid OrderId, string Document, string Partner, PostingKind Kind,
    PaymentMethod? Method, DateTime CreatedAtUtc, decimal Amount, string Currency, bool Reversed);
public sealed record BalanceRow(Guid PartnerId, string Partner, string Currency, decimal Balance);
public sealed record AuditRow(DateTime CreatedAtUtc, string Actor, string Action, string Entity,
    Guid? EntityId, string Before, string After, Guid CorrelationId, string Workstation);
public sealed record AuditFilter(string Actor = "", string Entity = "", string Action = "", DateTime? Start = null, DateTime? End = null);
public sealed record UserRow(Guid Id, string Username, string Email, string Name, Role Role, bool Active, DateTime? LastLogin);
public sealed record NotificationRow(Guid Id, string Kind, string Message, DateTime CreatedAtUtc, bool Read,
    Guid ReferenceId, Guid? ProductId, Guid? WarehouseId);
public sealed record DailySales(DateTime Date, decimal Net, decimal Profit);
public sealed record DashboardTradeData(Dictionary<string, decimal> Purchases, Dictionary<string, DailySales[]> Sales);
public sealed record DashboardData(int Products, decimal Units, int Low, int Empty, int Customers,
    Dictionary<string, decimal> StockValue, Dictionary<string, decimal> Receivables, Dictionary<string, decimal> Payables,
    Dictionary<string, decimal> Purchases, Dictionary<string, DailySales[]> Sales);
public sealed record ReportLine(DateTime Date, string Document, string Partner, string Product, string Warehouse, string Currency,
    PostingKind Kind, decimal Quantity, decimal Net, decimal Tax, decimal Cost);

public sealed partial class Queries(SqlWork work)
{
    public Task<CompanySettings> Company(CancellationToken ct = default) => work.Read(Permission.View, async (db, _) =>
        await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new CompanySettings(), ct);

    public Task<Page<StockRow>> Inventory(string query, int offset, bool lowOnly = false, Guid? warehouseId = null, CancellationToken ct = default) =>
        work.Read(Permission.View, (db, _) => CatalogService.ToPage(StockQuery(db, query, lowOnly, warehouseId), offset, ct), ct);

    internal static IQueryable<StockRow> StockQuery(StockFlowDb db, string query, bool lowOnly, Guid? warehouseId, Guid[]? productIds = null) =>
        from inStock in db.Inventory.AsNoTracking()
        join product in db.Products.AsNoTracking() on inStock.ProductId equals product.Id
        join warehouse in db.Warehouses.AsNoTracking() on inStock.WarehouseId equals warehouse.Id
        where (query == "" || product.Name.Contains(query) || product.Sku.Contains(query) || warehouse.Name.Contains(query))
            && (!lowOnly || inStock.QuantityOnHand - inStock.ReservedQuantity <= product.MinimumStock)
            && (!warehouseId.HasValue || inStock.WarehouseId == warehouseId)
            && (productIds == null || productIds.Contains(product.Id))
        orderby product.Sku, warehouse.Code
        select new StockRow(product.Id, warehouse.Id, product.Sku, product.Name, warehouse.Name, inStock.QuantityOnHand,
            inStock.ReservedQuantity, inStock.AverageUnitCost, product.Currency, product.MinimumStock);

    public Task<Page<T>> Records<T>(Permission permission, string search, int offset,
        CancellationToken ct = default, Guid? warehouseId = null) where T : Record
    {
        var requested = typeof(T);
        var required = requested == typeof(Partner) ? permission : requested == typeof(Transfer) || requested == typeof(StockCount)
            ? Permission.Warehouse : Permission.View;
        if (requested != typeof(Category) && requested != typeof(Brand) && requested != typeof(Unit)
            && requested != typeof(Warehouse) && requested != typeof(Partner) && requested != typeof(StockMovement)
            && requested != typeof(Transfer) && requested != typeof(StockCount)
            || requested == typeof(Partner) && permission is not (Permission.Sell or Permission.Purchase))
            throw new BusinessRuleException("Unsupported record type.");
        return work.Read(required, (db, _) =>
        {
            IQueryable<T> all = db.Set<T>().AsNoTracking();
            if (requested == typeof(Partner))
            {
                var kind = permission == Permission.Sell ? PartnerType.Customer : PartnerType.Supplier;
                all = all.Where(x => ((Partner)(Record)x).Type == kind);
            }
            if (search.Length > 0 && (requested == typeof(Category) || requested == typeof(Brand) || requested == typeof(Unit)
                || requested == typeof(Warehouse) || requested == typeof(Partner)))
                all = all.Where(x => EF.Property<string>(x, "Name").Contains(search));
            if (requested == typeof(Transfer) || requested == typeof(StockCount))
            {
                if (warehouseId is Guid warehouse)
                {
                    all = requested == typeof(Transfer)
                        ? all.Where(x => EF.Property<Guid>(x, "SourceId") == warehouse || EF.Property<Guid>(x, "DestinationId") == warehouse)
                        : all.Where(x => EF.Property<Guid>(x, "WarehouseId") == warehouse);
                }
                if (search.Length > 0)
                {
                    all = Guid.TryParse(search, out var reference)
                        ? all.Where(x => x.Id == reference)
                        : all.Where(_ => false);
                }
                return CatalogService.ToPage(all.OrderByDescending(x => EF.Property<DateTime>(x, "CreatedAtUtc")).ThenBy(x => x.Id), offset, ct);
            }
            return CatalogService.ToPage(all.OrderBy(x => x.Id), offset, ct);
        }, ct);
    }

    public Task<Page<TradeOrder>> Orders(OrderKind kind, string search, int offset, CancellationToken ct = default, bool postedOnly = false) =>
        work.Read(kind == OrderKind.Sale ? Permission.Sell : Permission.Purchase, async (db, actor) =>
        {
            var grants = await SqlWork.Permissions(db, actor.Role, ct);
            var all = kind == OrderKind.Purchase || grants.Contains(Permission.SalesHistory);
            return await CatalogService.ToPage(db.Orders.AsNoTracking()
                .Where(x => x.Kind == kind && (all || x.ActorId == actor.Id) && (search == "" || x.Number.Contains(search)) && (!postedOnly || (x.Status != OrderStatus.Draft && x.Status != OrderStatus.Ordered && x.Status != OrderStatus.Confirmed && x.Status != OrderStatus.Cancelled)))
                .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id), offset, ct);
        }, ct);

    public Task<TradeOrder> Order(Guid id, OrderKind kind, CancellationToken ct = default) =>
        work.Read(kind == OrderKind.Sale ? Permission.Sell : Permission.Purchase, async (db, actor) =>
        {
            var grants = await SqlWork.Permissions(db, actor.Role, ct);
            var all = kind == OrderKind.Purchase || grants.Contains(Permission.SalesHistory);
            return await db.Orders.AsNoTracking().Include(x => x.Lines)
                .SingleOrDefaultAsync(x => x.Kind == kind && x.Id == id && (all || x.ActorId == actor.Id), ct)
                ?? throw new BusinessRuleException("Order is unavailable.");
        }, ct);

    public Task<IReadOnlyList<Posting>> Postings(Guid id, OrderKind kind, CancellationToken ct = default) =>
        work.Read<IReadOnlyList<Posting>>(kind == OrderKind.Sale ? Permission.Sell : Permission.Purchase, async (db, actor) =>
        {
            var grants = await SqlWork.Permissions(db, actor.Role, ct);
            var all = kind == OrderKind.Purchase || grants.Contains(Permission.SalesHistory);
            return await db.Postings.AsNoTracking().Include(x => x.Lines).Where(x => x.OrderId == id &&
                db.Orders.Any(order => order.Id == id && order.Kind == kind && (all || order.ActorId == actor.Id)))
                .OrderByDescending(x => x.CreatedAtUtc).Take(200).ToListAsync(ct);
        }, ct);

    public Task<StockCount> Count(Guid id, CancellationToken ct = default) =>
        work.Read(Permission.Warehouse, async (db, _) =>
            await db.Counts.AsNoTracking().Include(x => x.Lines).SingleAsync(x => x.Id == id, ct), ct);

    public Task<Transfer> Transfer(Guid id, CancellationToken ct = default) =>
        work.Read(Permission.Warehouse, async (db, _) =>
            await db.Transfers.AsNoTracking().Include(x => x.Lines).SingleAsync(x => x.Id == id, ct), ct);

    public Task<Page<BalanceRow>> Balances(PartnerType kind, string query, int offset, CancellationToken ct = default) =>
        work.Read(Permission.Finance, (db, _) => CatalogService.ToPage(
            from entry in db.AccountActivity.AsNoTracking()
            join partner in db.Partners.AsNoTracking() on entry.PartnerId equals partner.Id
            where partner.Type == kind && (query == "" || partner.Name.Contains(query))
            group entry by new { partner.Id, partner.Name, entry.Currency } into g
            orderby g.Key.Name, g.Key.Id, g.Key.Currency
            select new BalanceRow(g.Key.Id, g.Key.Name, g.Key.Currency, g.Sum(x => x.Amount)), offset, ct), ct);

    public Task<Page<PaymentRow>> Payments(string search, int offset, CancellationToken ct = default, DateTime? start = null, DateTime? end = null) =>
        work.Read(Permission.Finance, (db, _) => CatalogService.ToPage(PaymentQuery(db, search, start, end), offset, ct), ct);

    internal static IQueryable<PaymentRow> PaymentQuery(StockFlowDb db, string search, DateTime? start, DateTime? end) =>
        from entry in db.Ledger.AsNoTracking()
        join posting in db.Postings.AsNoTracking() on entry.PostingId equals posting.Id
        join order in db.Orders.AsNoTracking() on entry.OrderId equals order.Id
        join partner in db.Partners.AsNoTracking() on entry.PartnerId equals partner.Id
        where (posting.Kind == PostingKind.Payment || posting.Kind == PostingKind.Refund || posting.Kind == PostingKind.PaymentReversal)
            && (search == "" || order.Number.Contains(search) || partner.Name.Contains(search))
            && (!start.HasValue || posting.CreatedAtUtc >= start) && (!end.HasValue || posting.CreatedAtUtc < end)
        orderby entry.CreatedAtUtc descending, entry.Id
        select new PaymentRow(posting.Id, order.Id, order.Number, partner.Name, posting.Kind, posting.Method, entry.CreatedAtUtc,
            entry.Amount, entry.Currency, db.Postings.Any(p => p.ReversesPostingId == posting.Id));

    public Task<Page<AccountActivity>> Statement(Guid partner, string currency, int offset, CancellationToken ct = default) =>
        work.Read(Permission.Finance, (db, _) => CatalogService.ToPage(
            db.AccountActivity.AsNoTracking().Where(x => x.PartnerId == partner && x.Currency == currency)
                .OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.EntryId), offset, ct), ct);

    public Task<Page<AuditRow>> Audit(string query, int offset, CancellationToken ct = default, AuditFilter? filter = null) =>
        work.Read(Permission.Audit, (db, _) =>
        {
            var criteria = filter ?? new AuditFilter();
            return CatalogService.ToPage(
                from log in db.AuditLog.AsNoTracking()
                join user in db.Users.AsNoTracking() on log.UserId equals (Guid?)user.Id into joined
                from actor in joined.DefaultIfEmpty()
                where (query == "" || log.Action.Contains(query) || log.Entity.Contains(query) || (actor != null && actor.Name.Contains(query)))
                    && (criteria.Actor == "" || actor != null && actor.Name.Contains(criteria.Actor))
                    && (criteria.Entity == "" || log.Entity == criteria.Entity)
                    && (criteria.Action == "" || log.Action == criteria.Action)
                    && (!criteria.Start.HasValue || log.CreatedAtUtc >= criteria.Start)
                    && (!criteria.End.HasValue || log.CreatedAtUtc < criteria.End)
                orderby log.CreatedAtUtc descending, log.Id
                select new AuditRow(log.CreatedAtUtc, actor == null ? "" : actor.Name, log.Action, log.Entity,
                    log.EntityId, log.OldValues, log.NewValues, log.CorrelationId, log.Workstation), offset, ct);
        }, ct);

    public Task<Page<UserRow>> Users(string query, int offset, CancellationToken ct = default) =>
        work.Read(Permission.Users, (db, _) => CatalogService.ToPage(db.Users.AsNoTracking()
            .Where(x => query == "" || x.Name.Contains(query) || x.Username.Contains(query))
            .OrderBy(x => x.Name).ThenBy(x => x.Id)
            .Select(x => new UserRow(x.Id, x.Username, x.Email, x.Name, x.Role, x.Active, x.LastLoginUtc)), offset, ct), ct);

    public Task<IReadOnlySet<Permission>> Grants(Role role, CancellationToken ct = default) =>
        work.Read(Permission.Roles, (db, _) => SqlWork.Permissions(db, role, ct), ct);

    public Task<Page<NotificationRow>> Notifications(int offset, CancellationToken ct = default) =>
        work.Read(Permission.View, async (db, actor) => await CatalogService.ToPage(
            (await VisibleNotifications(db, actor, ct)).AsNoTracking().OrderByDescending(x => x.CreatedAtUtc).ThenBy(x => x.Id)
                .Select(x => new NotificationRow(x.Id, x.Kind, x.Message, x.CreatedAtUtc,
                    db.NotificationReads.Any(r => r.NotificationId == x.Id && r.UserId == actor.Id), x.ReferenceId, x.ProductId, x.WarehouseId)), offset, ct), ct);

    public Task<int> Unread(CancellationToken ct = default) => work.Read(Permission.View, async (db, actor) =>
        await (await VisibleNotifications(db, actor, ct)).CountAsync(x =>
            !db.NotificationReads.Any(r => r.NotificationId == x.Id && r.UserId == actor.Id), ct), ct);

    public Task MarkRead(Guid? id, CancellationToken ct = default) => work.Atomic(async db =>
    {
        var actor = await work.Actor(db, Permission.View, ct);
        var notices = await VisibleNotifications(db, actor, ct);
        var ids = await notices.Where(x => (!id.HasValue || x.Id == id) &&
            !db.NotificationReads.Any(r => r.NotificationId == x.Id && r.UserId == actor.Id)).Select(x => x.Id).ToListAsync(ct);
        db.NotificationReads.AddRange(ids.Select(x => new NotificationRead { NotificationId = x, UserId = actor.Id }));
        return true;
    }, ct);

    public Task SaveCompany(CompanySettings input, CancellationToken ct = default) => work.Atomic(async db =>
    {
        var actor = await work.Actor(db, Permission.Settings, ct);
        var settings = await db.Settings.FirstAsync(ct);
        if (input.SessionMinutes is < 1 or > 240 || input.Language is not ("en" or "tr") ||
            input.DefaultTaxRate is < 0 or > 100 || decimal.Round(input.DefaultTaxRate, 4) != input.DefaultTaxRate || !Enum.IsDefined(input.DefaultPaymentMethod) ||
            !System.Text.RegularExpressions.Regex.IsMatch(input.Currency, "^[A-Z]{3}$"))
            throw new BusinessRuleException("Enter a valid currency, language and session duration.");
        if (input.DefaultWarehouseId is Guid warehouse)
            await StockEngine.ActiveWarehouse(db, warehouse, ct);
        var previous = $"Company={settings.Name}, Language={settings.Language}, Currency={settings.Currency}, Timeout={settings.SessionMinutes}";
        settings.Name = CatalogService.Required(input.Name, 160);
        settings.Address = CatalogService.Text(input.Address);
        settings.Email = CatalogService.Text(input.Email, 254);
        settings.TaxNumber = CatalogService.Text(input.TaxNumber, 64);
        settings.Language = input.Language;
        settings.Currency = input.Currency;
        settings.SessionMinutes = input.SessionMinutes;
        settings.Phone = CatalogService.Text(input.Phone, 64);
        settings.TaxOffice = CatalogService.Text(input.TaxOffice, 100);
        settings.LowStockNotices = input.LowStockNotices;
        settings.DefaultWarehouseId = input.DefaultWarehouseId;
        settings.DefaultTaxRate = input.DefaultTaxRate;
        settings.DefaultPaymentMethod = input.DefaultPaymentMethod;
        work.Audit(db, actor.Id, "Settings.Update", "Company", settings.Id, oldValues: previous,
            newValues: $"Company={settings.Name}, Language={settings.Language}, Currency={settings.Currency}, Timeout={settings.SessionMinutes}");
        return true;
    }, ct);

    public Task<DashboardData> Dashboard(DateTime start, DateTime to, CancellationToken ct = default) =>
        work.Read(Permission.View, async (db, actor) =>
        {
            var grants = await SqlWork.Permissions(db, actor.Role, ct);
            var finance = grants.Contains(Permission.Finance);
            var trade = await ReadDashboardTrade(db, actor, grants, start, to, ct);
            var stock = from row in db.Inventory
                        join product in db.Products on row.ProductId equals product.Id
                        select new { row, product };
            var valuation = grants.Contains(Permission.Warehouse) || finance || grants.Contains(Permission.Catalog) ? await stock.GroupBy(x => x.product.Currency).Select(g => new
            { Currency = g.Key, Value = g.Sum(x => x.row.QuantityOnHand * x.row.AverageUnitCost) }).ToDictionaryAsync(x => x.Currency, x => x.Value, ct) : [];
            var openOrders = db.Ledger.GroupBy(x => new { x.OrderId, x.PartnerId, x.Currency })
                .Select(g => new { g.Key.PartnerId, g.Key.Currency, Balance = g.Sum(x => x.Amount) });
            var independent = db.AccountDocuments.GroupBy(x => new { x.PartnerId, x.Currency })
                .Select(g => new { g.Key.PartnerId, g.Key.Currency, Balance = g.Sum(x => x.Amount) });
            var balances = await (from entry in openOrders.Concat(independent)
                                  join partner in db.Partners on entry.PartnerId equals partner.Id
                                  where finance && entry.Balance > 0
                                  group entry by new { partner.Type, entry.Currency } into g
                                  select new { g.Key.Type, g.Key.Currency, Value = g.Sum(x => x.Balance) }).ToListAsync(ct);
            var perProduct = db.Inventory.GroupBy(x => x.ProductId)
                .Select(g => new { ProductId = g.Key, Units = g.Sum(x => x.QuantityOnHand) });
            var activeStock = from product in db.Products
                              join quantity in perProduct on product.Id equals quantity.ProductId into inventory
                              from quantity in inventory.DefaultIfEmpty()
                              where product.IsActive
                              select new { product.MinimumStock, Units = (decimal?)quantity.Units ?? 0m };
            var counts = await activeStock.GroupBy(_ => 1).Select(g => new
            {
                Products = g.Count(),
                Low = g.Sum(x => x.Units > 0 && x.Units <= x.MinimumStock ? 1 : 0),
                Empty = g.Sum(x => x.Units == 0 ? 1 : 0)
            }).SingleOrDefaultAsync(ct);
            return new DashboardData(counts?.Products ?? 0, await db.Inventory.SumAsync(x => x.QuantityOnHand, ct),
                counts?.Low ?? 0, counts?.Empty ?? 0,
                (grants.Contains(Permission.Sell) || finance) ? await db.Partners.CountAsync(x => x.Type == PartnerType.Customer && x.IsActive, ct) : 0,
                valuation,
                balances.Where(x => x.Type == PartnerType.Customer).ToDictionary(x => x.Currency, x => x.Value),
                balances.Where(x => x.Type == PartnerType.Supplier).ToDictionary(x => x.Currency, x => x.Value),
                trade.Purchases, trade.Sales);
        }, ct);

    public Task<DashboardTradeData> DashboardTrade(DateTime start, DateTime to, CancellationToken ct = default) =>
        work.Read(Permission.View, async (db, actor) =>
            await ReadDashboardTrade(db, actor, await SqlWork.Permissions(db, actor.Role, ct), start, to, ct), ct);

    private static async Task<DashboardTradeData> ReadDashboardTrade(StockFlowDb db, User actor, IReadOnlySet<Permission> grants,
        DateTime start, DateTime to, CancellationToken ct)
    {
        DateRange(start, to);
        var finance = grants.Contains(Permission.Finance);
        var canSell = grants.Contains(Permission.Sell);
        var allSales = finance || grants.Contains(Permission.SalesHistory);
        var canPurchase = grants.Contains(Permission.Purchase);
        var series = await (from line in db.PostingLines
                            join posting in db.Postings on line.PostingId equals posting.Id
                            join order in db.Orders on posting.OrderId equals order.Id
                            where (posting.Kind == PostingKind.Sale || posting.Kind == PostingKind.SaleReturn)
                                && (finance || canSell) && (allSales || order.ActorId == actor.Id)
                                && posting.CreatedAtUtc >= start && posting.CreatedAtUtc < to
                            group new { line, posting } by new { order.Currency, Day = posting.CreatedAtUtc.Date } into g
                            select new
                            {
                                g.Key.Currency,
                                g.Key.Day,
                                Net = g.Sum(x => x.posting.Kind == PostingKind.Sale ? x.line.Net : -x.line.Net),
                                Cost = g.Sum(x => x.posting.Kind == PostingKind.Sale ? x.line.Quantity * x.line.UnitCost :
                                    x.line.Sellable ? -x.line.Quantity * x.line.UnitCost : 0)
                            }).ToListAsync(ct);
        var purchases = await (from posting in db.Postings
                               join order in db.Orders on posting.OrderId equals order.Id
                               where (canPurchase || finance) && (posting.Kind == PostingKind.Receipt || posting.Kind == PostingKind.PurchaseReturn)
                                   && posting.CreatedAtUtc >= start && posting.CreatedAtUtc < to
                               group posting by order.Currency into g
                               select new { Currency = g.Key, Value = g.Sum(x => x.Kind == PostingKind.Receipt ? x.Amount : -x.Amount) })
            .ToDictionaryAsync(x => x.Currency, x => x.Value, ct);
        return new DashboardTradeData(purchases, series.GroupBy(x => x.Currency).ToDictionary(g => g.Key,
            g => g.OrderBy(x => x.Day).Select(x => new DailySales(x.Day, x.Net, allSales ? x.Net - x.Cost : 0)).ToArray()));
    }

    public Task<Page<ReportLine>> Report(OrderKind kind, DateTime start, DateTime to, string search,
        int offset, CancellationToken ct = default, TradeFilter? filter = null) => work.ReadTradeReport(kind, async (db, _) =>
    {
        DateRange(start, to);
        return await CatalogService.ToPage(ReportQuery(db, kind, start, to, search, filter ?? new()), offset, ct);
    }, ct);

    internal static IQueryable<ReportLine> ReportQuery(StockFlowDb db, OrderKind kind, DateTime start, DateTime to, string search, TradeFilter filter) =>
        from postingLine in db.PostingLines.AsNoTracking()
        join line in db.OrderLines.AsNoTracking() on postingLine.OrderLineId equals line.Id
        join posting in db.Postings.AsNoTracking() on postingLine.PostingId equals posting.Id
        join order in db.Orders.AsNoTracking() on posting.OrderId equals order.Id
        join partner in db.Partners.AsNoTracking() on order.PartnerId equals partner.Id
        join warehouse in db.Warehouses.AsNoTracking() on order.WarehouseId equals warehouse.Id
        where order.Kind == kind && posting.CreatedAtUtc >= start && posting.CreatedAtUtc < to &&
            (filter.Product == null || filter.Product == line.ProductId) && (filter.Partner == null || filter.Partner == partner.Id) &&
            (filter.Warehouse == null || filter.Warehouse == warehouse.Id) && (filter.Employee == null || filter.Employee == posting.ActorId) &&
            (filter.Category == null || db.Products.Any(x => x.Id == line.ProductId && x.CategoryId == filter.Category)) &&
            (search == "" || line.ProductName.Contains(search) || partner.Name.Contains(search) || warehouse.Name.Contains(search))
        orderby posting.CreatedAtUtc descending, postingLine.Id
        select new ReportLine(posting.CreatedAtUtc, order.Number, partner.Name, line.ProductName, warehouse.Name, order.Currency,
            posting.Kind,
            posting.Kind == PostingKind.SaleReturn || posting.Kind == PostingKind.PurchaseReturn ? -postingLine.Quantity : postingLine.Quantity,
            posting.Kind == PostingKind.SaleReturn || posting.Kind == PostingKind.PurchaseReturn ? -postingLine.Net : postingLine.Net,
            posting.Kind == PostingKind.SaleReturn || posting.Kind == PostingKind.PurchaseReturn ? -postingLine.Tax : postingLine.Tax,
            postingLine.UnitCost);

    internal static void DateRange(DateTime start, DateTime to)
    {
        if (start >= to || (to - start).TotalDays > 366)
            throw new BusinessRuleException("Choose a date range between one day and one year.");
    }
}
