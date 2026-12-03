using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed record TradeFilter(Guid? Product = null, Guid? Category = null, Guid? Warehouse = null, Guid? Partner = null, Guid? Employee = null);
public enum TradeAnalysis { Detail, Daily, Monthly, Product, Category, Partner, Employee, Returns, Payments, GrossProfit, PendingPurchases }
public enum InventoryAnalysis { CurrentStock, LowStock, OutOfStock, Movements, FastMoving, SlowMoving, CountDiscrepancies }

public sealed partial class Queries
{
    public Task<Choice[]> ReportOptions(string field, OrderKind kind, CancellationToken ct = default, bool inventory = false) =>
        work.ReadReport(grants => inventory ? Authorization.CanReadInventoryReport(grants) && field is "Product" or "Category" or "Warehouse"
            : kind == OrderKind.Sale ? Authorization.CanReadSalesReport(grants) : Authorization.CanReadPurchaseReport(grants), async (db, _) =>
        {
            var query = field switch
            {
                "Product" => db.Products.Select(x => new { x.Id, Name = x.Sku + " · " + x.Name }),
                "Category" => db.Categories.Select(x => new { x.Id, x.Name }),
                "Warehouse" => db.Warehouses.Select(x => new { x.Id, x.Name }),
                "Partner" => db.Partners.Where(x => x.Type == (kind == OrderKind.Sale ? PartnerType.Customer : PartnerType.Supplier))
                    .Select(x => new { x.Id, x.Name }),
                "Employee" => db.Users.Select(x => new { x.Id, x.Name }),
                _ => throw new BusinessRuleException("Unknown report filter.")
            };
            return (await query.AsNoTracking().OrderBy(x => x.Name).ThenBy(x => x.Id).Take(2000).ToListAsync(ct))
                .Select(x => new Choice(x.Id, x.Name)).ToArray();
        }, ct);
}

public sealed partial class Documents
{
    public Task<ExportTable> TradeSummary(OrderKind kind, TradeAnalysis dimension, TradeFilter filter,
        DateTime start, DateTime end, CancellationToken ct = default) => work.ReadTradeReport(kind, async (db, _) =>
    {
        Queries.DateRange(start, end);
        if (dimension == TradeAnalysis.Payments)
        {
            var payments = await (from p in db.Postings
                                  join order in db.Orders on p.OrderId equals order.Id
                                  join entry in db.Ledger on p.Id equals entry.PostingId
                                  where order.Kind == kind && p.CreatedAtUtc >= start && p.CreatedAtUtc < end &&
                                      (p.Kind == PostingKind.Payment || p.Kind == PostingKind.Refund || p.Kind == PostingKind.PaymentReversal) &&
                                      (filter.Partner == null || filter.Partner == order.PartnerId) &&
                                      (filter.Warehouse == null || filter.Warehouse == order.WarehouseId) &&
                                      (filter.Employee == null || filter.Employee == p.ActorId) &&
                                      (filter.Product == null || order.Lines.Any(l => l.ProductId == filter.Product)) &&
                                      (filter.Category == null || order.Lines.Any(l => db.Products.Any(x => x.Id == l.ProductId && x.CategoryId == filter.Category)))
                                  group entry by new { p.Method, order.Currency } into g
                                  orderby g.Key.Currency, g.Key.Method
                                  select new
                                  {
                                      g.Key.Method,
                                      g.Key.Currency,
                                      Count = g.Count(),
                                      Total = g.Sum(x => -x.Amount)
                                  }).ToListAsync(ct);
            return new ExportTable("Payment method distribution", ["Payment method", "Currency", "Count", "Amount"], payments.Select(x =>
                new object?[] { x.Method, x.Currency, x.Count, x.Total }).ToArray());
        }
        if (dimension == TradeAnalysis.PendingPurchases)
        {
            var pending = await (from order in db.Orders
                                 join supplier in db.Partners on order.PartnerId equals supplier.Id
                                 join warehouse in db.Warehouses on order.WarehouseId equals warehouse.Id
                                 where order.Kind == OrderKind.Purchase && (order.Status == OrderStatus.Ordered || order.Status == OrderStatus.PartiallyReceived)
                                     && order.CreatedAtUtc >= start && order.CreatedAtUtc < end
                                     && (filter.Partner == null || filter.Partner == order.PartnerId)
                                     && (filter.Warehouse == null || filter.Warehouse == order.WarehouseId)
                                     && (filter.Employee == null || filter.Employee == order.ActorId)
                                 from line in order.Lines
                                 where line.Posted < line.Quantity && (filter.Product == null || filter.Product == line.ProductId) &&
                                     (filter.Category == null || db.Products.Any(p => p.Id == line.ProductId && p.CategoryId == filter.Category))
                                 orderby order.CreatedAtUtc, order.Id, line.Id
                                 select new
                                 {
                                     order.Number,
                                     supplier.Name,
                                     Warehouse = warehouse.Name,
                                     line.ProductName,
                                     Remaining = line.Quantity - line.Posted
                                 }).Take(10001).ToListAsync(ct);
            Limit(pending.Count);
            return new ExportTable("Pending purchase orders", ["Document", "Supplier", "Warehouse", "Product", "Pending quantity"],
                pending.Select(x => new object?[] { x.Number, x.Name, x.Warehouse, x.ProductName, x.Remaining }).ToArray());
        }

        var flow = from line in db.PostingLines
                   join entry in db.Postings on line.PostingId equals entry.Id
                   join item in db.OrderLines on line.OrderLineId equals item.Id
                   join order in db.Orders on entry.OrderId equals order.Id
                   join product in db.Products on item.ProductId equals product.Id
                   join supplier in db.Partners on order.PartnerId equals supplier.Id
                   join employee in db.Users on entry.ActorId equals employee.Id
                   join category in db.Categories on product.CategoryId equals (Guid?)category.Id into parent
                   from category in parent.DefaultIfEmpty()
                   where order.Kind == kind && entry.CreatedAtUtc >= start && entry.CreatedAtUtc < end
                       && (filter.Partner == null || filter.Partner == order.PartnerId)
                       && (filter.Warehouse == null || filter.Warehouse == order.WarehouseId)
                       && (filter.Product == null || filter.Product == item.ProductId)
                       && (filter.Category == null || filter.Category == product.CategoryId)
                       && (filter.Employee == null || filter.Employee == entry.ActorId)
                   select new
                   {
                       order.Currency,
                       entry.CreatedAtUtc,
                       entry.Kind,
                       item.Sku,
                       item.ProductName,
                       Partner = supplier.Code + " · " + supplier.Name,
                       Employee = employee.Username,
                       Category = category == null ? "" : category.Name,
                       line.Net,
                       line.Tax,
                       line.Quantity,
                       line.UnitCost,
                       line.Sellable
                   };
        if (dimension == TradeAnalysis.Returns)
            flow = flow.Where(x => x.Kind == PostingKind.SaleReturn || x.Kind == PostingKind.PurchaseReturn);
        var statements = await flow.Select(x => new
        {
            Key = dimension == TradeAnalysis.Product || dimension == TradeAnalysis.Returns ? x.Sku + " · " + x.ProductName :
                dimension == TradeAnalysis.Category ? x.Category :
                dimension == TradeAnalysis.Partner ? x.Partner :
                dimension == TradeAnalysis.Employee ? x.Employee : "",
            Day = dimension == TradeAnalysis.Daily ? (DateTime?)x.CreatedAtUtc.Date : null,
            Year = dimension == TradeAnalysis.Monthly ? (int?)x.CreatedAtUtc.Year : null,
            Month = dimension == TradeAnalysis.Monthly ? (int?)x.CreatedAtUtc.Month : null,
            x.Currency,
            x.Kind,
            x.Net,
            x.Tax,
            x.Quantity,
            x.UnitCost,
            x.Sellable
        }).GroupBy(x => new { x.Key, x.Day, x.Year, x.Month, x.Currency })
            .Select(g => new
            {
                g.Key.Key,
                g.Key.Day,
                g.Key.Year,
                g.Key.Month,
                g.Key.Currency,
                Quantity = g.Sum(x => x.Kind == PostingKind.SaleReturn || x.Kind == PostingKind.PurchaseReturn ? -x.Quantity : x.Quantity),
                Net = g.Sum(x => x.Kind == PostingKind.SaleReturn || x.Kind == PostingKind.PurchaseReturn ? -x.Net : x.Net),
                Tax = g.Sum(x => x.Kind == PostingKind.SaleReturn || x.Kind == PostingKind.PurchaseReturn ? -x.Tax : x.Tax),
                Cogs = g.Sum(x => x.Kind == PostingKind.Sale ? x.UnitCost * x.Quantity :
                    x.Kind == PostingKind.SaleReturn && x.Sellable ? -x.UnitCost * x.Quantity : 0)
            })
            .OrderBy(x => x.Day).ThenBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Key).ThenBy(x => x.Currency).Take(10001).ToListAsync(ct);
        Limit(statements.Count);
        return new ExportTable($"{kind} — {dimension}", ["Period or group", "Currency", "Quantity", "Net", "Tax", "Gross profit"],
            statements.Select(x => new object?[]
            {
                x.Day?.ToString("yyyy-MM-dd") ?? (x.Year is int year && x.Month is int month ? $"{year:0000}-{month:00}" :
                    x.Key.Length > 0 ? x.Key : "Total"),
                x.Currency, x.Quantity, x.Net, x.Tax, kind == OrderKind.Sale ? x.Net - x.Cogs : null
            }).ToArray());
    }, ct, financialSummary: dimension == TradeAnalysis.GrossProfit);

    public Task<ExportTable> InventorySummary(InventoryAnalysis mode, TradeFilter filter, DateTime start, DateTime end, string search,
        CancellationToken ct = default) => work.ReadReport(Authorization.CanReadInventoryReport, async (db, _) =>
    {
        Queries.DateRange(start, end);
        switch (mode)
        {
            case InventoryAnalysis.Movements:
                var history = await (from movement in db.StockMovements
                                     join product in db.Products on movement.ProductId equals product.Id
                                     join warehouse in db.Warehouses on movement.WarehouseId equals warehouse.Id
                                     where movement.CreatedAtUtc >= start && movement.CreatedAtUtc < end
                                         && (filter.Product == null || product.Id == filter.Product) && (filter.Category == null || product.CategoryId == filter.Category)
                                         && (filter.Warehouse == null || warehouse.Id == filter.Warehouse)
                                         && (search == "" || product.Name.Contains(search) || warehouse.Name.Contains(search))
                                     orderby movement.CreatedAtUtc descending, movement.Id
                                     select new
                                     {
                                         movement.CreatedAtUtc,
                                         product.Sku,
                                         product.Name,
                                         Warehouse = warehouse.Name,
                                         movement.Type,
                                         movement.Quantity,
                                         movement.Before,
                                         movement.After,
                                         movement.UnitCost,
                                         movement.ReferenceId
                                     }).Take(10001).ToListAsync(ct);
                Limit(history.Count);
                return new ExportTable("Stock movements", ["UTC date", "SKU", "Product", "Warehouse", "Type", "Quantity", "Before", "After", "Unit cost", "Reference"],
                    history.Select(x => new object?[] { x.CreatedAtUtc, x.Sku, x.Name, x.Warehouse, x.Type,
                        x.Quantity, x.Before, x.After, x.UnitCost, x.ReferenceId }).ToArray());
            case InventoryAnalysis.CountDiscrepancies:
                var discrepancies = await (from line in db.CountLines
                                           join count in db.Counts on line.CountId equals count.Id
                                           join warehouse in db.Warehouses on count.WarehouseId equals warehouse.Id
                                           join product in db.Products on line.ProductId equals product.Id
                                           where line.Counted != null && line.Counted != line.Expected && count.CreatedAtUtc >= start && count.CreatedAtUtc < end
                                               && (filter.Product == null || product.Id == filter.Product) && (filter.Category == null || product.CategoryId == filter.Category)
                                               && (filter.Warehouse == null || warehouse.Id == filter.Warehouse)
                                               && (search == "" || product.Name.Contains(search) || warehouse.Name.Contains(search))
                                           orderby count.CreatedAtUtc descending, line.Id
                                           select new { count.Id, product.Sku, product.Name, Warehouse = warehouse.Name, line.Expected, line.Counted, count.Status })
                    .Take(10001).ToListAsync(ct);
                Limit(discrepancies.Count);
                return new ExportTable("Stocktaking discrepancies", ["Count", "SKU", "Product", "Warehouse", "Expected", "Counted", "Difference", "Status"],
                    discrepancies.Select(x => new object?[] { x.Id, x.Sku, x.Name, x.Warehouse, x.Expected, x.Counted, x.Counted - x.Expected, x.Status }).ToArray());
            case InventoryAnalysis.FastMoving:
            case InventoryAnalysis.SlowMoving:
                var quantities = db.Products.Where(x => x.IsActive && (filter.Product == null || x.Id == filter.Product) &&
                    (filter.Category == null || x.CategoryId == filter.Category) && (search == "" || x.Name.Contains(search) || x.Sku.Contains(search)))
                    .Select(p => new
                    {
                        p.Sku,
                        p.Name,
                        Units = db.StockMovements.Where(m => m.ProductId == p.Id &&
                        m.CreatedAtUtc >= start && m.CreatedAtUtc < end && (filter.Warehouse == null || m.WarehouseId == filter.Warehouse)
                        && (m.Type == MovementType.Sale || m.Type == MovementType.SalesReturn)).Sum(m => -m.Quantity)
                    });
                var sorted = mode == InventoryAnalysis.FastMoving ? quantities.OrderByDescending(x => x.Units) : quantities.OrderBy(x => x.Units);
                var velocity = await sorted.ThenBy(x => x.Sku).Take(100).ToListAsync(ct);
                return new ExportTable(mode.ToString(), ["SKU", "Product", "Net stock units sold"],
                    velocity.Select(x => new object?[] { x.Sku, x.Name, x.Units }).ToArray());
            default:
                var inventory = from product in db.Products
                                from warehouse in db.Warehouses
                                join item in db.Inventory on new { ProductId = product.Id, WarehouseId = warehouse.Id }
                                    equals new { item.ProductId, item.WarehouseId } into stock
                                from row in stock.DefaultIfEmpty()
                                let onHand = row == null ? 0 : row.QuantityOnHand
                                let reserved = row == null ? 0 : row.ReservedQuantity
                                where product.IsActive && warehouse.IsActive &&
                                    (filter.Product == null || product.Id == filter.Product) && (filter.Category == null || product.CategoryId == filter.Category) &&
                                    (filter.Warehouse == null || warehouse.Id == filter.Warehouse) &&
                                    (search == "" || product.Name.Contains(search) || product.Sku.Contains(search) || warehouse.Name.Contains(search)) &&
                                    (mode == InventoryAnalysis.OutOfStock ? onHand == 0 : row != null &&
                                        (mode != InventoryAnalysis.LowStock || onHand - reserved <= product.MinimumStock))
                                orderby product.Sku, warehouse.Code
                                select new
                                {
                                    product.Sku,
                                    product.Name,
                                    Warehouse = warehouse.Name,
                                    OnHand = onHand,
                                    Reserved = reserved,
                                    Cost = row == null ? 0 : row.AverageUnitCost,
                                    product.Currency
                                };
                var stockRows = await inventory.Take(10001).ToListAsync(ct);
                Limit(stockRows.Count);
                return new ExportTable(mode.ToString(), ["SKU", "Product", "Warehouse", "On hand", "Reserved", "Unit cost", "Value", "Currency"],
                    stockRows.Select(x => new object?[] { x.Sku, x.Name, x.Warehouse, x.OnHand, x.Reserved, x.Cost,
                        Rules.Money(x.OnHand * x.Cost), x.Currency }).ToArray());
        }
    }, ct);
}
