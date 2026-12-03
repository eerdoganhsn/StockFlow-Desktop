using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class Session(TimeProvider time) : IActorSession
{
    private sealed record State(Guid User, Guid Stamp, DateTimeOffset Activity);
    private State? _current;
    public Guid? UserId => Volatile.Read(ref _current)?.User;

    internal void Start(User user) => Volatile.Write(ref _current, new State(user.Id, user.SecurityStamp, time.GetUtcNow()));
    public void Clear() => Volatile.Write(ref _current, null);

    internal Guid GetUser(int timeout)
    {
        while (true)
        {
            var current = Volatile.Read(ref _current);
            var now = time.GetUtcNow();
            if (current is null || now - current.Activity >= TimeSpan.FromMinutes(timeout))
            {
                Interlocked.CompareExchange(ref _current, null, current);
                throw new BusinessRuleException("Your session has expired. Sign in again.");
            }

            if (Interlocked.CompareExchange(ref _current, current with { Activity = now }, current) == current)
                return current.User;
        }
    }

    internal bool ExpireIfIdle(int timeout)
    {
        var current = Volatile.Read(ref _current);
        return current is not null && time.GetUtcNow() - current.Activity >= TimeSpan.FromMinutes(timeout) &&
            ReferenceEquals(Interlocked.CompareExchange(ref _current, null, current), current);
    }

    internal bool Matches(User user) => Volatile.Read(ref _current) is { } state &&
        state.User == user.Id && state.Stamp == user.SecurityStamp;
}

public sealed class SqlWork(IDbContextFactory<StockFlowDb> factory, Session session, TimeProvider time)
{
    internal DateTime Now => time.GetUtcNow().UtcDateTime;

    internal async Task<User> Actor(StockFlowDb db, Permission permission, CancellationToken ct)
    {
        if (session.UserId is not Guid candidate)
            throw new BusinessRuleException("Your session has expired. Sign in again.");
        var access = await db.Users.AsNoTracking().Where(x => x.Id == candidate && x.Active)
            .Select(x => new
            {
                User = x,
                Timeout = db.Settings.Select(settings => (int?)settings.SessionMinutes).FirstOrDefault() ?? 30
            }).SingleOrDefaultAsync(ct);
        var id = session.GetUser(access?.Timeout ?? 30);
        if (access is null || id != candidate || !session.Matches(access.User))
        {
            if (id == candidate)
                session.Clear();
            throw new BusinessRuleException("Your session has expired. Sign in again.");
        }

        Authorization.Demand(await Permissions(db, access.User.Role, ct), permission);
        return access.User;
    }

    internal async Task<User?> FindLogin(string normalized, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        return await db.Users.AsNoTracking().SingleOrDefaultAsync(x => x.Username == normalized || x.Email == normalized, ct);
    }

    internal static async Task<IReadOnlySet<Permission>> Permissions(StockFlowDb db, Role role, CancellationToken ct) =>
        role == Role.SuperAdmin
            ? Authorization.Defaults(role)
            : (await db.RoleGrants.AsNoTracking().Where(x => x.Role == role).Select(x => x.Permission).ToListAsync(ct)).ToHashSet();

    internal async Task<T> Read<T>(Permission permission, Func<StockFlowDb, User, Task<T>> body, CancellationToken ct)
    {
        await using var db = await factory.CreateDbContextAsync(ct);
        var actor = await Actor(db, permission, ct);
        return await body(db, actor);
    }

    internal Task<T> ReadReport<T>(Func<IReadOnlySet<Permission>, bool> policy, Func<StockFlowDb, User, Task<T>> body,
        CancellationToken ct) => Read(Permission.Reports, async (db, actor) =>
    {
        Authorization.Demand(policy(await Permissions(db, actor.Role, ct)));
        return await body(db, actor);
    }, ct);

    internal Task<T> ReadTradeReport<T>(StockFlow.Domain.OrderKind kind, Func<StockFlowDb, User, Task<T>> body,
        CancellationToken ct, bool financialSummary = false) =>
        Read(Permission.View, async (db, actor) =>
        {
            var grants = await Permissions(db, actor.Role, ct);
            Authorization.Demand(kind switch
            {
                OrderKind.Sale => Authorization.CanReadSalesReport(grants) || financialSummary && grants.Contains(Permission.Finance),
                OrderKind.Purchase => Authorization.CanReadPurchaseReport(grants),
                _ => false
            });
            return await body(db, actor);
        }, ct);

    internal async Task<T> Atomic<T>(Func<StockFlowDb, Task<T>> body, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await using var db = await factory.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            try
            {
                await db.Database.ExecuteSqlRawAsync("""
                    DECLARE @result int;
                    EXEC @result = sys.sp_getapplock @Resource = N'StockFlow.Write',
                        @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
                    IF @result < 0 THROW 51001, 'StockFlow write lock unavailable.', 1;
                    """, ct);
                var result = await body(db);
                await db.SaveChangesAsync(ct);
                await transaction.CommitAsync(CancellationToken.None);
                return result;
            }
            catch (Exception error) when (Retryable(error) && attempt < 2)
            {
                try { await transaction.RollbackAsync(CancellationToken.None); }
                catch (InvalidOperationException) when (error is SqlException { Number: 1205 }
                    or DbUpdateException { InnerException: SqlException { Number: 1205 } })
                {
                    // SQL Server may have rolled back the deadlock victim before notifying the client.
                }
                await Task.Delay(75 * (attempt + 1), ct);
            }
            catch (Exception error) when (Retryable(error))
            {
                throw new BusinessRuleException("Another operation changed these records. Refresh and retry.");
            }
            catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 })
            {
                throw new BusinessRuleException("A record already uses this code, SKU, barcode or name.");
            }
        }
    }

    private static bool Retryable(Exception error) => error is DbUpdateConcurrencyException
        or SqlException { Number: 1205 or 51001 }
        or DbUpdateException { InnerException: SqlException { Number: 1205 } };

    internal Task<Guid> Command(Permission permission, Guid key, string action, object payload,
        Func<StockFlowDb, User, Task<Guid>> body, CancellationToken ct)
    {
        if (key == Guid.Empty)
            throw new BusinessRuleException("An operation key is required.");
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(payload)));
        return Atomic(async db =>
        {
            var actor = await Actor(db, permission, ct);
            var existing = await db.Operations.FindAsync([key], ct);
            if (existing is not null)
            {
                if (existing.ActorId != actor.Id || existing.Action != action || existing.Fingerprint != fingerprint)
                    throw new BusinessRuleException("This operation key has already been used with different inputs.");
                return existing.ResultId;
            }
            var id = await body(db, actor);
            db.Operations.Add(new Operation { Id = key, ActorId = actor.Id, Action = action, Fingerprint = fingerprint, ResultId = id });
            Audit(db, actor.Id, action, action.Split('.')[0], id, key);
            return id;
        }, ct);
    }

    internal void Audit(StockFlowDb db, Guid? actorId, string action, string entity,
        Guid? id = null, Guid? correlation = null, string oldValues = "", string newValues = "") =>
        db.AuditLog.Add(new AuditEvent
        {
            UserId = actorId,
            Action = action,
            Entity = entity,
            EntityId = id,
            CorrelationId = correlation ?? Guid.NewGuid(),
            CreatedAtUtc = Now,
            OldValues = oldValues,
            NewValues = newValues
        });
}
