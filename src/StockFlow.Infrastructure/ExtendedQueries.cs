using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed partial class Queries
{
    public Task<IReadOnlyList<StockRow>> StockForProducts(Guid warehouse, Guid[] products, CancellationToken ct = default) =>
        work.Read<IReadOnlyList<StockRow>>(Permission.View, async (db, _) =>
            await StockQuery(db, "", false, warehouse, products).ToListAsync(ct), ct);

    public Task<IReadOnlyList<Choice>> PaymentOrders(Guid? partner, bool refund, CancellationToken ct = default, PartnerType? type = null) =>
        work.Read<IReadOnlyList<Choice>>(Permission.Finance, async (db, _) =>
        {
            var entries = await (from ledger in db.Ledger
                                 join order in db.Orders on ledger.OrderId equals order.Id
                                 join account in db.Partners on order.PartnerId equals account.Id
                                 where (!partner.HasValue || order.PartnerId == partner) && (!type.HasValue || account.Type == type)
                                 group ledger by new { order.Id, order.Number, order.Currency, account.Name } into g
                                 where refund ? g.Sum(x => x.Amount) < 0 : g.Sum(x => x.Amount) > 0
                                 orderby g.Key.Number descending
                                 select new { g.Key.Id, g.Key.Number, g.Key.Currency, g.Key.Name, Balance = g.Sum(x => x.Amount) })
                .Take(500).ToListAsync(ct);
            return entries.Select(x => new Choice(x.Id, $"{x.Name} · {x.Balance:N2} {x.Currency} · {x.Number}")).ToArray();
        }, ct);

    public Task<Choice?> CustomerForNotice(Guid orderId, CancellationToken ct = default) =>
        work.Read(Permission.Finance, async (db, _) =>
            await (from order in db.Orders.AsNoTracking()
                   join partner in db.Partners.AsNoTracking() on order.PartnerId equals partner.Id
                   where order.Id == orderId && order.Kind == OrderKind.Sale
                   select new Choice(partner.Id, partner.Name)).SingleOrDefaultAsync(ct), ct);

    public Task<string?> ProductSkuForNotice(Guid productId, CancellationToken ct = default) =>
        work.Read(Permission.View, (db, _) => db.Products.AsNoTracking().Where(x => x.Id == productId)
            .Select(x => x.Sku).SingleOrDefaultAsync(ct), ct);

    public Task<Page<AuditRow>> Backups(int offset, CancellationToken ct = default) =>
        work.Read(Permission.Backup, (db, _) => CatalogService.ToPage(
            from log in db.AuditLog.AsNoTracking()
            join user in db.Users.AsNoTracking() on log.UserId equals (Guid?)user.Id into joined
            from actor in joined.DefaultIfEmpty()
            where log.Action.StartsWith("Backup.")
            orderby log.CreatedAtUtc descending, log.Id
            select new AuditRow(log.CreatedAtUtc, actor == null ? "" : actor.Name, log.Action, log.Entity,
                log.EntityId, log.OldValues, log.NewValues, log.CorrelationId, log.Workstation), offset, ct), ct);
}

public sealed partial class Documents
{
    public Task<ExportTable> Statement(Guid partnerId, string currency, CancellationToken ct = default, DateTime? start = null, DateTime? end = null) =>
        work.Read(Permission.Finance, async (db, _) =>
        {
            var partner = await db.Partners.AsNoTracking().SingleAsync(x => x.Id == partnerId, ct);
            var rows = await db.AccountActivity.AsNoTracking().Where(entry => entry.PartnerId == partnerId && entry.Currency == currency
                    && (!start.HasValue || entry.CreatedAtUtc >= start) && (!end.HasValue || entry.CreatedAtUtc < end))
                .OrderBy(entry => entry.CreatedAtUtc).ThenBy(entry => entry.Kind).ThenBy(entry => entry.EntryId)
                .Take(10001).ToListAsync(ct);
            Limit(rows.Count);
            var balance = start.HasValue ? await db.AccountActivity.Where(x => x.PartnerId == partnerId && x.Currency == currency &&
                x.CreatedAtUtc < start).SumAsync(x => x.Amount, ct) : 0m;
            return new ExportTable($"{partner.Name} · Account statement · {currency}", ["UTC date", "Document", "Type", "Change", "Balance"],
                [[start, null, "Opening balance", null, balance],
                    .. rows.Select(x => new object?[] { x.CreatedAtUtc, x.Number, x.Kind, x.Amount, balance += x.Amount }),
                    [end, null, "Closing balance", null, balance]]);
        }, ct);

    public Task<ExportTable> PaymentReport(string search, DateTime start, DateTime end, CancellationToken ct = default) =>
        work.Read(Permission.Finance, async (db, _) =>
        {
            Queries.DateRange(start, end);
            var payments = await Queries.PaymentQuery(db, search, start, end).Take(10001).ToListAsync(ct);
            Limit(payments.Count);
            return new ExportTable("Payment history", ["UTC date", "Document", "Partner", "Type", "Payment method", "Amount", "Currency"],
                payments.Select(x => new object?[] { x.CreatedAtUtc, x.Document, x.Partner, x.Kind, x.Method, x.Amount, x.Currency }).ToArray());
        }, ct);

    public Task<ExportTable> BalanceReport(PartnerType type, string search, CancellationToken ct = default) =>
        work.Read(Permission.Finance, async (db, _) =>
        {
            var rows = await (from ledger in db.AccountActivity
                              join partner in db.Partners on ledger.PartnerId equals partner.Id
                              where partner.Type == type && (search == "" || partner.Name.Contains(search))
                              group ledger by new { partner.Name, partner.Code, ledger.Currency } into g
                              orderby g.Key.Name
                              select new { g.Key.Name, g.Key.Code, g.Key.Currency, Balance = g.Sum(x => x.Amount) }).Take(10001).ToListAsync(ct);
            Limit(rows.Count);
            return new ExportTable($"{type} balances", ["Name", "Code", "Currency", "Balance"],
                rows.Select(x => new object?[] { x.Name, x.Code, x.Currency, x.Balance }).ToArray());
        }, ct);
}
