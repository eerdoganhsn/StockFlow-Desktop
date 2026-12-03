using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed partial class Queries
{
    public Task SetCompanyLogo(byte[]? logo, CancellationToken ct = default) => work.Atomic(async db =>
    {
        var actor = await work.Actor(db, Permission.Settings, ct);
        if (logo is not null && (logo.Length is < 24 or > 2_000_000 ||
            !logo.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })))
            throw new BusinessRuleException("Use a normalized PNG image of at most 2 MB.");
        var settings = await db.Settings.FirstAsync(ct);
        settings.Logo = logo;
        work.Audit(db, actor.Id, "Settings.Logo", "Company", settings.Id);
        return true;
    }, ct);
}
