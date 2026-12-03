using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed record SearchResult(string Module, string Label, string SearchText, string Detail);

public sealed partial class Queries
{
    public Task<SearchResult[]> Search(string text, CancellationToken ct = default) => work.Read(Permission.View, async (db, actor) =>
    {
        if (text.Length < 2)
            return [];
        var grants = await SqlWork.Permissions(db, actor.Role, ct);
        var products = await db.Products.AsNoTracking().Where(x => x.Name.Contains(text) || x.Sku.Contains(text) || x.Barcode == text)
            .OrderBy(x => x.Sku).Take(15).Select(x => new { x.Name, x.Sku, x.Code }).ToListAsync(ct);
        var results = products.Select(x => new SearchResult("Products", x.Name, x.Sku, x.Code)).ToList();
        if (grants.Contains(Permission.Sell) || grants.Contains(Permission.Purchase))
        {
            var sell = grants.Contains(Permission.Sell);
            var allSales = grants.Contains(Permission.SalesHistory);
            var buy = grants.Contains(Permission.Purchase);
            var orders = await db.Orders.AsNoTracking().Where(x => x.Number.Contains(text) &&
                (x.Kind == OrderKind.Sale && sell && (allSales || x.ActorId == actor.Id) || x.Kind == OrderKind.Purchase && buy))
                .OrderByDescending(x => x.CreatedAtUtc).Take(15).Select(x => new { x.Number, x.Kind, x.Status }).ToListAsync(ct);
            results.AddRange(orders.Select(x => new SearchResult(x.Kind == OrderKind.Sale ? "Sales orders" : "Purchase orders",
                x.Number, x.Number, x.Status.ToString())));
            var partners = await db.Partners.AsNoTracking().Where(x => (x.Name.Contains(text) || x.Code == text) &&
                (x.Type == PartnerType.Customer && sell || x.Type == PartnerType.Supplier && buy))
                .OrderBy(x => x.Name).Take(15).Select(x => new { x.Name, x.Code, x.Type }).ToListAsync(ct);
            results.AddRange(partners.Select(x => new SearchResult(x.Type == PartnerType.Customer ? "Customers" : "Suppliers",
                x.Name, x.Name, x.Code)));
        }
        var warehouses = await db.Warehouses.AsNoTracking().Where(x => x.Name.Contains(text) || x.Code == text)
            .OrderBy(x => x.Name).Take(5).Select(x => new { x.Name, x.Code }).ToListAsync(ct);
        results.AddRange(warehouses.Select(x => new SearchResult("Warehouses", x.Name, x.Name, x.Code)));
        return results.ToArray();
    }, ct);
}
