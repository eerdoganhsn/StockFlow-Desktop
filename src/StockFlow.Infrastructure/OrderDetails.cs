using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed record OrderDisplay(Guid Id, string Partner, decimal Total, decimal Balance, decimal Charges, bool Posted, bool Refunded)
{
    public string PaymentStatus => !Posted ? "Not posted"
        : Balance < 0 ? "Credit due"
        : Refunded && Balance == 0 ? "Refunded"
        : Balance == 0 ? "Paid"
        : Balance >= Charges ? "Unpaid"
        : "Partially paid";
}
public sealed record ReturnItem(Guid PostingId, Guid LineId, string Product, decimal Remaining);

public sealed partial class Queries
{
    public Task<IReadOnlyDictionary<Guid, OrderDisplay>> OrderDisplayInfo(OrderKind kind, Guid[] ids, CancellationToken ct = default) =>
        work.Read<IReadOnlyDictionary<Guid, OrderDisplay>>(kind == OrderKind.Sale ? Permission.Sell : Permission.Purchase, async (db, actor) =>
        {
            var all = kind == OrderKind.Purchase || (await SqlWork.Permissions(db, actor.Role, ct)).Contains(Permission.SalesHistory);
            var entries = await (from order in db.Orders.AsNoTracking()
                                 join partner in db.Partners.AsNoTracking() on order.PartnerId equals partner.Id
                                 where order.Kind == kind && (all || order.ActorId == actor.Id) && ids.Contains(order.Id)
                                 select new
                                 {
                                     order.Id,
                                     partner.Name,
                                     order.Status,
                                     Total = order.Lines.Sum(x => x.Total),
                                     Balance = db.Ledger.Where(e => e.OrderId == order.Id).Sum(x => x.Amount),
                                     Charges = (from entry in db.Ledger
                                                join posting in db.Postings on entry.PostingId equals posting.Id
                                                where entry.OrderId == order.Id && (posting.Kind == PostingKind.Sale || posting.Kind == PostingKind.SaleReturn
                                                    || posting.Kind == PostingKind.Receipt || posting.Kind == PostingKind.PurchaseReturn)
                                                select entry.Amount).Sum(),
                                     Refund = db.Postings.Any(p => p.OrderId == order.Id && p.Kind == PostingKind.Refund &&
                                         !db.Postings.Any(rev => rev.ReversesPostingId == p.Id))
                                 }).ToListAsync(ct);
            return entries.ToDictionary(x => x.Id, x => new OrderDisplay(x.Id, x.Name, x.Total, x.Balance, x.Charges,
                x.Status is not (OrderStatus.Draft or OrderStatus.Ordered or OrderStatus.Confirmed or OrderStatus.Cancelled), x.Refund));
        }, ct);

    public Task<Page<Posting>> ReturnSources(Guid orderId, OrderKind kind, int offset, CancellationToken ct = default) =>
        work.Read(kind == OrderKind.Sale ? Permission.SalesReturn : Permission.Purchase, (db, _) =>
            CatalogService.ToPage(db.Postings.AsNoTracking().Where(p => p.OrderId == orderId &&
                p.Kind == (kind == OrderKind.Sale ? PostingKind.Sale : PostingKind.Receipt) &&
                p.Lines.Any(line => db.PostingLines.Where(prior => prior.OriginalLineId == line.Id).Sum(prior => prior.Quantity) < line.Quantity))
                .OrderByDescending(p => p.CreatedAtUtc).ThenBy(p => p.Id), offset, ct), ct);

    public Task<ReturnItem[]> ReturnItems(Guid postingId, OrderKind kind, CancellationToken ct = default) =>
        work.Read(kind == OrderKind.Sale ? Permission.SalesReturn : Permission.Purchase, async (db, _) =>
        {
            var entries = from original in db.PostingLines.AsNoTracking()
                          join posting in db.Postings.AsNoTracking() on original.PostingId equals posting.Id
                          join line in db.OrderLines.AsNoTracking() on original.OrderLineId equals line.Id
                          where posting.Id == postingId && posting.Kind == (kind == OrderKind.Sale ? PostingKind.Sale : PostingKind.Receipt)
                          let remaining = original.Quantity - db.PostingLines.Where(prior => prior.OriginalLineId == original.Id).Sum(prior => prior.Quantity)
                          where remaining > 0
                          orderby original.Id
                          select new ReturnItem(posting.Id, original.Id, line.ProductName, remaining);
            return await entries.ToArrayAsync(ct);
        }, ct);
}
