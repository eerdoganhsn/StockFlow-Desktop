using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed record ChartValue(string Label, string Series, decimal Value);
public sealed record DashboardSection(string Label, string[] Items);
public sealed record ChartReport(DateTime Start, DateTime End, string Chart);

public sealed partial class Queries
{
    public Task<ChartValue[]> DashboardChart(ChartReport filter, CancellationToken ct = default) => work.Read(Permission.View, async (db, actor) =>
    {
        var grants = await SqlWork.Permissions(db, actor.Role, ct);
        var finance = grants.Contains(Permission.Finance);
        var allSales = finance || grants.Contains(Permission.SalesHistory);
        DateRange(filter.Start, filter.End);
        var flow = from line in db.PostingLines.AsNoTracking()
                   join posting in db.Postings.AsNoTracking() on line.PostingId equals posting.Id
                   join order in db.Orders.AsNoTracking() on posting.OrderId equals order.Id
                   join tradeLine in db.OrderLines.AsNoTracking() on line.OrderLineId equals tradeLine.Id
                   join product in db.Products.AsNoTracking() on tradeLine.ProductId equals product.Id
                   join category in db.Categories.AsNoTracking() on product.CategoryId equals (Guid?)category.Id into categories
                   from category in categories.DefaultIfEmpty()
                   where posting.CreatedAtUtc >= filter.Start && posting.CreatedAtUtc < filter.End
                   select new
                   {
                       posting.Kind,
                       posting.CreatedAtUtc,
                       order.Currency,
                       Product = tradeLine.Sku + " · " + tradeLine.ProductName,
                       Category = category == null ? "" : category.Name,
                       order.ActorId,
                       line.Quantity,
                       line.Net,
                       line.UnitCost,
                       line.Sellable
                   };
        switch (filter.Chart)
        {
            case "Sales by category":
            case "Top-selling products":
                Authorization.Demand(finance || grants.Contains(Permission.Sell));
                var top = filter.Chart == "Top-selling products";
                var breakdown = await flow.Where(x => (x.Kind == PostingKind.Sale || x.Kind == PostingKind.SaleReturn) && (allSales || x.ActorId == actor.Id))
                    .GroupBy(x => new { Label = top ? x.Product : x.Category, x.Currency })
                    .Select(g => new { g.Key.Label, g.Key.Currency, Value = g.Sum(x => x.Kind == PostingKind.Sale ? x.Net : -x.Net) })
                    .OrderByDescending(x => x.Value).ThenBy(x => x.Label).Take(12).ToListAsync(ct);
                return breakdown.Select(x => new ChartValue(x.Label.Length == 0 ? "Uncategorized" : x.Label, x.Currency, x.Value)).ToArray();
            case "Inventory distribution":
                Authorization.Demand(finance || grants.Contains(Permission.Warehouse) || grants.Contains(Permission.Catalog));
                var distribution = await (from row in db.Inventory
                                          join warehouse in db.Warehouses on row.WarehouseId equals warehouse.Id
                                          join product in db.Products on row.ProductId equals product.Id
                                          group row by new { warehouse.Name, warehouse.Code, product.Currency } into g
                                          select new { Name = g.Key.Code + " · " + g.Key.Name, g.Key.Currency, Value = g.Sum(x => x.QuantityOnHand * x.AverageUnitCost) })
                    .OrderByDescending(x => x.Value).ThenBy(x => x.Name).Take(12).ToListAsync(ct);
                return distribution.Select(x => new ChartValue(x.Name, x.Currency, x.Value)).ToArray();
            case "Purchase trends":
                Authorization.Demand(finance || grants.Contains(Permission.Purchase));
                var trends = await flow.Where(x => x.Kind == PostingKind.Receipt || x.Kind == PostingKind.PurchaseReturn)
                    .GroupBy(x => new { x.CreatedAtUtc.Year, x.CreatedAtUtc.Month, x.Currency })
                    .Select(g => new
                    {
                        g.Key.Year,
                        g.Key.Month,
                        g.Key.Currency,
                        Value = g.Sum(x => x.Kind == PostingKind.Receipt ? x.Net : -x.Net)
                    })
                    .OrderBy(x => x.Year).ThenBy(x => x.Month).ToListAsync(ct);
                return trends.Select(x => new ChartValue(new DateTime(x.Year, x.Month, 1).ToString("MMM yyyy"), x.Currency, x.Value)).ToArray();
            default:
                throw new BusinessRuleException("Unknown chart.");
        }
    }, ct);

    public Task<DashboardSection[]> DashboardHighlights(CancellationToken ct = default) =>
        work.Read(Permission.View, async (db, actor) =>
        {
            var grants = await SqlWork.Permissions(db, actor.Role, ct);
            var sections = new List<DashboardSection>();
            if (grants.Contains(Permission.Sell))
            {
                var all = grants.Contains(Permission.SalesHistory);
                var rows = await db.Orders.Where(x => x.Kind == OrderKind.Sale && (all || x.ActorId == actor.Id)
                        && x.Status != OrderStatus.Draft && x.Status != OrderStatus.Confirmed && x.Status != OrderStatus.Ordered && x.Status != OrderStatus.Cancelled)
                    .OrderByDescending(x => x.CreatedAtUtc).Take(5).Select(x => new
                    { x.Number, x.Currency, x.Status, Total = x.Lines.Sum(l => l.Total) }).ToListAsync(ct);
                sections.Add(new DashboardSection("Recent sales", rows.Select(x => $"{x.Total:N2} {x.Currency}  ·  {x.Status}  ·  {x.Number}").ToArray()));
            }
            if (grants.Contains(Permission.Purchase))
            {
                var rows = await db.Orders.Where(x => x.Kind == OrderKind.Purchase)
                    .OrderByDescending(x => x.CreatedAtUtc).Take(5).Select(x => new { x.Number, x.Status, x.Currency, Total = x.Lines.Sum(l => l.Total) }).ToListAsync(ct);
                sections.Add(new DashboardSection("Recent purchases", rows.Select(x => $"{x.Total:N2} {x.Currency}  ·  {x.Status}  ·  {x.Number}").ToArray()));
                var pending = await (from order in db.Orders
                                     join partner in db.Partners on order.PartnerId equals partner.Id
                                     where order.Kind == OrderKind.Purchase && (order.Status == OrderStatus.Ordered || order.Status == OrderStatus.PartiallyReceived)
                                     orderby order.CreatedAtUtc
                                     select new { partner.Name, order.Number }).Take(5).ToListAsync(ct);
                sections.Add(new DashboardSection("Pending purchase orders", pending.Select(x => $"{x.Name}  ·  {x.Number}").ToArray()));
            }
            if (grants.Contains(Permission.Finance))
            {
                var balances = await (from entry in db.Ledger
                                      join partner in db.Partners on entry.PartnerId equals partner.Id
                                      where partner.Type == PartnerType.Customer
                                      group entry by new { partner.Id, partner.Name, entry.Currency } into g
                                      where g.Sum(x => x.Amount) > 0
                                      orderby g.Sum(x => x.Amount) descending
                                      select new { g.Key.Name, g.Key.Currency, Balance = g.Sum(x => x.Amount) }).Take(5).ToListAsync(ct);
                sections.Add(new DashboardSection("Outstanding customer balances", balances.Select(x => $"{x.Name}  ·  {x.Balance:N2} {x.Currency}").ToArray()));
            }
            var movements = await (from m in db.StockMovements
                                   join product in db.Products on m.ProductId equals product.Id
                                   join warehouse in db.Warehouses on m.WarehouseId equals warehouse.Id
                                   orderby m.CreatedAtUtc descending, m.Id
                                   select new { product.Name, Warehouse = warehouse.Name, m.Quantity, m.Type }).Take(5).ToListAsync(ct);
            var low = await (from row in db.Inventory
                             join product in db.Products on row.ProductId equals product.Id
                             join warehouse in db.Warehouses on row.WarehouseId equals warehouse.Id
                             where product.IsActive && warehouse.IsActive && row.QuantityOnHand - row.ReservedQuantity <= product.MinimumStock
                             orderby row.QuantityOnHand - row.ReservedQuantity, product.Name
                             select new { product.Name, Warehouse = warehouse.Name, Available = row.QuantityOnHand - row.ReservedQuantity }).Take(5).ToListAsync(ct);
            sections.Add(new DashboardSection("Recent stock movements",
                movements.Select(x => $"{x.Quantity:+0.####;-0.####;0}  ·  {x.Name}  ·  {x.Warehouse}").ToArray()));
            sections.Add(new DashboardSection("Low stock alerts",
                low.Select(x => $"{x.Available:0.####}  ·  {x.Name}  ·  {x.Warehouse}").ToArray()));
            return sections.ToArray();
        }, ct);
}
