using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class AccountDocument : Record
{
    public Guid PartnerId { get; init; }
    public string Currency { get; init; } = "TRY";
    public string Number { get; init; } = "";
    public AccountDocumentKind Kind { get; init; }
    public decimal Amount { get; init; }
    public string Reason { get; init; } = "";
    public Guid ActorId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

public sealed class AccountActivity
{
    public Guid EntryId { get; init; }
    public Guid PartnerId { get; init; }
    public string Currency { get; init; } = "TRY";
    public string Number { get; init; } = "";
    public PostingKind Kind { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public decimal Amount { get; init; }
}

public sealed partial class Queries
{
    public Task<Guid> PostAccountDocument(Guid key, Guid partnerId, string currency, AccountDocumentKind kind, decimal amount,
        string reason, CancellationToken ct = default) =>
        work.Command(Permission.Finance, key, "Account.Post", new { partnerId, currency, kind, amount, reason }, async (db, actor) =>
        {
            if (!Enum.IsDefined(kind) || amount == 0 || amount is < -1_000_000_000_000_000_000m or > 1_000_000_000_000_000_000m
                || Rules.Money(amount) != amount || currency.Length != 3 || currency.Any(ch => ch < 'A' || ch > 'Z'))
                throw new BusinessRuleException("Enter a currency code and a nonzero amount with at most two decimals.");
            if (!await db.Partners.AnyAsync(x => x.Id == partnerId && x.IsActive, ct))
                throw new BusinessRuleException("Select an active customer or supplier.");
            if (kind == AccountDocumentKind.OpeningBalance &&
                await db.AccountDocuments.AnyAsync(x => x.PartnerId == partnerId && x.Currency == currency && x.Kind == kind, ct))
                throw new BusinessRuleException("An opening balance already exists for this account and currency. Use an adjustment.");
            var note = CatalogService.Required(reason, 400);
            var document = new AccountDocument
            {
                Id = key,
                PartnerId = partnerId,
                Currency = currency,
                Number = $"AC-{work.Now:yyyyMMdd}-{key:N}",
                Kind = kind,
                Amount = amount,
                Reason = note,
                ActorId = actor.Id,
                CreatedAtUtc = work.Now
            };
            db.AccountDocuments.Add(document);
            work.Audit(db, actor.Id, "Account.Document", "Partner", partnerId, key,
                newValues: $"{kind}: {amount} {currency}. {note}");
            return key;
        }, ct);

    public Task<Choice[]> AccountChoices(PartnerType type, CancellationToken ct = default) =>
        work.Read(Permission.Finance, async (db, _) =>
            (await db.Partners.AsNoTracking().Where(x => x.Type == type && x.IsActive)
                .OrderBy(x => x.Name).ThenBy(x => x.Id).Take(2000).Select(x => new { x.Id, x.Name, x.Code }).ToListAsync(ct))
            .Select(x => new Choice(x.Id, $"{x.Code} · {x.Name}")).ToArray(), ct);
}
