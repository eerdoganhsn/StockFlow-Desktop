using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed partial class Queries
{
    private static async Task<IQueryable<Notification>> VisibleNotifications(StockFlowDb db, User actor, CancellationToken ct)
    {
        var grants = await SqlWork.Permissions(db, actor.Role, ct);
        var permitted = new List<string> { "Stock", "System" };
        if (grants.Contains(Permission.Warehouse))
            permitted.AddRange(["Transfer", "Count"]);
        if (grants.Contains(Permission.Purchase))
            permitted.Add("PurchaseReceipt");
        if (grants.Contains(Permission.Finance))
            permitted.Add("Overdue");
        if (grants.Contains(Permission.Backup))
            permitted.Add("Backup");
        return db.Notifications.Where(x => x.Active && permitted.Contains(x.Kind));
    }

    public Task RefreshDueNotices(StockEngine stock, CancellationToken ct = default) => work.Atomic(async db =>
    {
        await work.Actor(db, Permission.Finance, ct);
        var now = work.Now;
        var overdue = await (from order in db.Orders
                             join entry in db.Ledger on order.Id equals entry.OrderId
                             join partner in db.Partners on order.PartnerId equals partner.Id
                             where order.Kind == OrderKind.Sale && order.PaymentDueUtc.HasValue && order.PaymentDueUtc < now
                             group entry by new { order.Id, order.Number, order.Currency, partner.Name } into g
                             where g.Sum(x => x.Amount) > 0
                             orderby g.Key.Number
                             select new { g.Key.Id, g.Key.Number, g.Key.Name, g.Key.Currency, Balance = g.Sum(x => x.Amount) })
            .Take(1001).ToListAsync(ct);
        if (overdue.Count > 1000)
            throw new BusinessRuleException("Too many overdue orders to refresh notices in one operation.");
        var active = overdue.Select(x => x.Id).ToHashSet();
        foreach (var notice in await db.Notifications.Where(x => x.Kind == "Overdue" && x.Active).ToListAsync(ct))
            if (!active.Contains(notice.ReferenceId))
                notice.Active = false;
        foreach (var row in overdue)
            await stock.Notify(db, "Overdue", row.Id, true, $"{row.Name} · {row.Balance:N2} {row.Currency} · {row.Number}", ct);
        return true;
    }, ct);
}
