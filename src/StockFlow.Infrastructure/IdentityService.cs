using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class IdentityService(SqlWork work, Session session)
{
    private static readonly PasswordHasher<User> Hasher = new();
    private static readonly User Dummy = new() { Username = "_unknown_" };
    private static readonly Lazy<string> DummyHash = new(() => Hasher.HashPassword(Dummy, Guid.NewGuid().ToString()));

    public async Task<SignedInUser> Login(string identity, string password, CancellationToken ct = default)
    {
        session.Clear();
        var normalized = identity.Trim().ToUpperInvariant();
        if (normalized.Length is 0 or > 254 || password.Length > 256)
            throw new BusinessRuleException("Invalid sign-in details.");

        var candidate = await work.FindLogin(normalized, ct);
        var verified = await VerifyPassword(candidate, password, ct);
        var result = await work.Atomic(async db =>
        {
            var now = work.Now;
            var user = await db.Users.SingleOrDefaultAsync(x => x.Username == normalized || x.Email == normalized, ct);
            // A password reset or rehash may have raced the verification outside the write lock.
            var hashResult = candidate?.Id == user?.Id && candidate?.PasswordHash == user?.PasswordHash
                ? verified
                : await VerifyPassword(user, password, ct);
            if (user is null || !user.Active || user.LockedUntilUtc > now || hashResult == PasswordVerificationResult.Failed)
            {
                if (user is { Active: true } && !(user.LockedUntilUtc > now))
                {
                    if (user.LockedUntilUtc.HasValue)
                        user.FailedAttempts = 0;
                    user.FailedAttempts++;
                    if (user.FailedAttempts >= 5)
                        user.LockedUntilUtc = now.AddMinutes(15);
                }
                work.Audit(db, user?.Id, "Authentication.Failed", "User", user?.Id);
                return (User: (User?)null, Snapshot: (SignedInUser?)null);
            }
            if (hashResult == PasswordVerificationResult.SuccessRehashNeeded)
                user.PasswordHash = await Task.Run(() => Hasher.HashPassword(user, password), ct);

            var previous = user.LastLoginUtc;
            user.FailedAttempts = 0;
            user.LockedUntilUtc = null;
            user.LastLoginUtc = now;
            work.Audit(db, user.Id, "Authentication.Login", "User", user.Id);
            return (User: (User?)user,
                Snapshot: (SignedInUser?)new SignedInUser(user.Id, user.Name, previous, await SqlWork.Permissions(db, user.Role, ct)));
        }, ct);

        if (result.User is null || result.Snapshot is null)
            throw new BusinessRuleException("Invalid sign-in details or account temporarily unavailable.");
        session.Start(result.User);
        return result.Snapshot;
    }

    private static Task<PasswordVerificationResult> VerifyPassword(User? user, string password, CancellationToken ct) =>
        Task.Run(() => Hasher.VerifyHashedPassword(user ?? Dummy, user?.PasswordHash ?? DummyHash.Value, password), ct);

    public bool HasSession => session.UserId.HasValue;

    public bool ExpireIfIdle(int minutes) => session.ExpireIfIdle(minutes);

    public void Logout() => session.Clear();

    public async Task ChangePassword(string current, string replacement, CancellationToken ct = default)
    {
        ValidatePassword(replacement);
        var user = await work.Atomic(async db =>
        {
            var actor = await work.Actor(db, Permission.View, ct);
            var tracked = (await db.Users.FindAsync([actor.Id], ct))!;
            if (current.Length > 256 || await Task.Run(() =>
                Hasher.VerifyHashedPassword(tracked, tracked.PasswordHash, current), ct) == PasswordVerificationResult.Failed)
                throw new BusinessRuleException("Invalid current password.");
            await SetPassword(tracked, replacement, ct);
            work.Audit(db, tracked.Id, "User.ChangePassword", "User", tracked.Id);
            return tracked;
        }, ct);
        session.Start(user);
    }

    public Task<Guid> SaveUser(Guid? id, string username, string email, string name, Role role,
        bool active, string? password, CancellationToken ct = default) => work.Atomic(async db =>
    {
        var actor = await work.Actor(db, Permission.Users, ct);
        var user = id is null ? new User() : await db.Users.FindAsync([id.Value], ct)
            ?? throw new BusinessRuleException("User was not found.");
        if (!Enum.IsDefined(role) || actor.Id == id && (actor.Role != role || !active)
            || actor.Role != Role.SuperAdmin && (role is Role.Admin or Role.SuperAdmin || user.Role is Role.Admin or Role.SuperAdmin && id.HasValue))
            throw new BusinessRuleException("You cannot assign or modify this role.");
        if (actor.Role != Role.SuperAdmin)
        {
            var grants = await SqlWork.Permissions(db, actor.Role, ct);
            var requested = await SqlWork.Permissions(db, role, ct);
            var existing = id.HasValue ? await SqlWork.Permissions(db, user.Role, ct) : requested;
            Authorization.Demand(requested.IsSubsetOf(grants) && existing.IsSubsetOf(grants));
        }
        if (user.Role == Role.SuperAdmin && id.HasValue && (role != Role.SuperAdmin || !active)
            && !await db.Users.AnyAsync(x => x.Id != id && x.Active && x.Role == Role.SuperAdmin, ct))
            throw new BusinessRuleException("Keep at least one active SuperAdmin.");

        var login = username.Trim().ToUpperInvariant();
        var mail = email.Trim().ToUpperInvariant();
        if (login.Length is < 3 or > 96 || login.Contains('@') || mail.Length > 254 || !System.Net.Mail.MailAddress.TryCreate(mail, out var address)
            || address.Address != mail || string.IsNullOrWhiteSpace(name) || name.Trim().Length > 160)
            throw new BusinessRuleException("Enter a valid username, email and display name.");

        var oldValues = id.HasValue ? $"Role={user.Role}, Active={user.Active}" : "";
        user.Username = login;
        user.Email = mail;
        user.Name = name.Trim();
        user.Role = role;
        user.Active = active;
        user.SecurityStamp = Guid.NewGuid();
        if (id is null || !string.IsNullOrEmpty(password))
            await SetPassword(user, password ?? "", ct);
        if (id is null)
            db.Users.Add(user);
        work.Audit(db, actor.Id, "User.Save", "User", user.Id, oldValues: oldValues, newValues: $"Role={role}, Active={active}");
        return user.Id;
    }, ct);

    public Task SetPermissions(Role role, IReadOnlySet<Permission> permissions, CancellationToken ct = default) =>
        work.Atomic(async db =>
        {
            var actor = await work.Actor(db, Permission.Roles, ct);
            if (actor.Role != Role.SuperAdmin || !Enum.IsDefined(role) || role == Role.SuperAdmin ||
                !permissions.Contains(Permission.View) || permissions.Any(x => !Enum.IsDefined(x)) ||
                permissions.Contains(Permission.SalesReturn) &&
                !(permissions.Contains(Permission.Sell) && permissions.Contains(Permission.SalesHistory)))
                throw new BusinessRuleException("These permissions cannot be changed.");
            var previous = await db.RoleGrants.Where(x => x.Role == role).ToListAsync(ct);
            db.RoleGrants.RemoveRange(previous.Where(x => !permissions.Contains(x.Permission)));
            db.RoleGrants.AddRange(permissions.Except(previous.Select(x => x.Permission)).Select(x => new RoleGrant { Role = role, Permission = x }));
            work.Audit(db, actor.Id, "Role.SetPermissions", "Role", oldValues: $"{role}: {string.Join(", ", previous.Select(x => x.Permission))}",
                newValues: $"{role}: {string.Join(", ", permissions)}");
            return true;
        }, ct);

    internal static async Task SetPassword(User user, string password, CancellationToken ct)
    {
        ValidatePassword(password);
        user.PasswordHash = await Task.Run(() => Hasher.HashPassword(user, password), ct);
        user.SecurityStamp = Guid.NewGuid();
        user.FailedAttempts = 0;
        user.LockedUntilUtc = null;
    }

    private static void ValidatePassword(string password)
    {
        if (password.Length is < 12 or > 256 || string.IsNullOrWhiteSpace(password))
            throw new BusinessRuleException("Use a password of 12 to 256 characters.");
    }
}
