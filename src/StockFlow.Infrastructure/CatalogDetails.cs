using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed record ProductDetail(StockRow[] Stock, StockMovement[] Movements, string[] TradeHistory, byte[]? Picture);
public sealed record PartnerDetail(string[] Orders, string[] Accounts, string[] Payments, string[] Products);

public sealed partial class CatalogService
{
    public Task<decimal> ConvertQuantity(Guid from, Guid to, decimal quantity, CancellationToken ct = default) =>
        work.Read(Permission.View, async (db, _) =>
        {
            Rules.Quantity(quantity);
            var units = await db.Units.AsNoTracking().Where(x => (x.Id == from || x.Id == to) && x.IsActive).ToListAsync(ct);
            var source = units.SingleOrDefault(x => x.Id == from);
            var target = units.SingleOrDefault(x => x.Id == to);
            if (source is null || target is null || (source.BaseUnitId ?? source.Id) != (target.BaseUnitId ?? target.Id))
                throw new BusinessRuleException("Select active units of the same measure.");
            if (decimal.Round(quantity, source.Precision) != quantity)
                throw new BusinessRuleException("Quantity exceeds the source unit precision.");
            var converted = quantity * source.FactorToBase / target.FactorToBase;
            Rules.Quantity(converted);
            if (decimal.Round(converted, target.Precision) != converted)
                throw new BusinessRuleException("Converted quantity exceeds the target unit precision.");
            return converted;
        }, ct);

    public Task SavePicture(Guid productId, byte[]? bytes, CancellationToken ct = default) =>
        work.Atomic(async db =>
        {
            var actor = await work.Actor(db, Permission.Catalog, ct);
            var product = await db.Products.FindAsync([productId], ct) ?? throw new BusinessRuleException("Product was not found.");
            var picture = await db.ProductImages.FindAsync([productId], ct);
            if (bytes is null)
            {
                if (picture is not null)
                    db.ProductImages.Remove(picture);
                product.ImagePath = null;
            }
            else
            {
                if (bytes.Length is < 24 or > 2_000_000 || !bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                    throw new BusinessRuleException("Use a normalized PNG image of at most 2 MB.");
                if (picture is null)
                    db.ProductImages.Add(new ProductImage { ProductId = productId, Data = bytes });
                else
                    picture.Data = bytes;
                product.ImagePath = $"db://products/{productId:N}/picture";
            }
            product.UpdatedAtUtc = work.Now;
            work.Audit(db, actor.Id, bytes is null ? "Product.RemovePicture" : "Product.SetPicture", "Product", productId);
            return true;
        }, ct);

    public Task<ProductDetail> Details(Guid id, CancellationToken ct = default) =>
        work.Read(Permission.View, async (db, actor) =>
        {
            var grants = await SqlWork.Permissions(db, actor.Role, ct);
            var stock = await Queries.StockQuery(db, "", false, null, [id]).Take(50).ToArrayAsync(ct);
            var movements = await db.StockMovements.AsNoTracking().Where(x => x.ProductId == id)
                .OrderByDescending(x => x.CreatedAtUtc).Take(15).ToArrayAsync(ct);
            var trades = await (from line in db.OrderLines
                                join order in db.Orders on line.OrderId equals order.Id
                                where line.ProductId == id && (order.Kind == OrderKind.Purchase && grants.Contains(Permission.Purchase)
                                    || order.Kind == OrderKind.Sale && (grants.Contains(Permission.SalesHistory)
                                        || grants.Contains(Permission.Sell) && order.ActorId == actor.Id))
                                orderby order.CreatedAtUtc descending
                                select new { order.CreatedAtUtc, order.Kind, line.Quantity, order.Currency, line.Total }).Take(15).ToListAsync(ct);
            var picture = await db.ProductImages.AsNoTracking().Where(x => x.ProductId == id).Select(x => x.Data).SingleOrDefaultAsync(ct);
            return new ProductDetail(stock, movements, trades.Select(x =>
                $"{x.CreatedAtUtc.ToLocalTime():g} · {x.Kind} · {x.Quantity:0.####} · {x.Total:N2} {x.Currency}").ToArray(), picture);
        }, ct);

    public Task<PartnerDetail> PartnerDetails(PartnerType type, Guid id, CancellationToken ct = default) =>
        work.Read(type == PartnerType.Customer ? Permission.Sell : Permission.Purchase, async (db, actor) =>
        {
            var grants = await SqlWork.Permissions(db, actor.Role, ct);
            var all = type == PartnerType.Supplier || grants.Contains(Permission.SalesHistory) || grants.Contains(Permission.Finance);
            var orders = db.Orders.AsNoTracking().Where(x => x.PartnerId == id && (all || x.ActorId == actor.Id));
            if (!await db.Partners.AnyAsync(x => x.Id == id && x.Type == type, ct))
                throw new BusinessRuleException("Account was not found.");

            var list = await orders.OrderByDescending(x => x.CreatedAtUtc).Take(15).Select(x => new
            { x.Number, x.Status, x.CreatedAtUtc, x.Currency, Total = x.Lines.Sum(l => l.Total) }).ToListAsync(ct);
            var balances = await (from ledger in db.Ledger
                                  join order in orders on ledger.OrderId equals order.Id
                                  group ledger by ledger.Currency into g
                                  select new { Currency = g.Key, Amount = g.Sum(x => x.Amount) }).ToListAsync(ct);
            var payments = await (from posting in db.Postings
                                  join order in orders on posting.OrderId equals order.Id
                                  where posting.Kind == PostingKind.Payment || posting.Kind == PostingKind.Refund
                                  orderby posting.CreatedAtUtc descending
                                  select new { posting.CreatedAtUtc, posting.Kind, posting.Method, posting.Amount, order.Currency }).Take(15).ToListAsync(ct);
            var products = await (from item in db.OrderLines
                                  join order in orders on item.OrderId equals order.Id
                                  where item.Posted > 0
                                  select item.ProductName).Distinct().OrderBy(x => x).Take(25).ToArrayAsync(ct);
            return new PartnerDetail(list.Select(x => $"{x.CreatedAtUtc.ToLocalTime():d} · {x.Status} · {x.Total:N2} {x.Currency} · {x.Number}").ToArray(),
                balances.Select(x => $"{x.Amount:N2} {x.Currency}").ToArray(),
                payments.Select(x => $"{x.CreatedAtUtc.ToLocalTime():d} · {x.Kind} · {x.Amount:N2} {x.Currency} · {x.Method}").ToArray(), products);
        }, ct);
}
