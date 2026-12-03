using StockFlow.Domain;

namespace StockFlow.Application;

public enum Role { SuperAdmin, Admin, WarehouseManager, SalesManager, SalesClerk, PurchasingManager, Accountant, Viewer }
public enum Permission { View, Catalog, Warehouse, Sell, SalesHistory, SalesReturn, Discount, Purchase, Finance, Reports, Users, Roles, Audit, Backup, Settings }

public static class Authorization
{
    public static bool CanReadSalesReport(IReadOnlySet<Permission> permissions) =>
        permissions.Contains(Permission.Reports) && permissions.Contains(Permission.Sell) && permissions.Contains(Permission.SalesHistory);

    public static bool CanReadPurchaseReport(IReadOnlySet<Permission> permissions) =>
        permissions.Contains(Permission.Reports) && permissions.Contains(Permission.Purchase);

    public static bool CanReadInventoryReport(IReadOnlySet<Permission> permissions) =>
        permissions.Contains(Permission.Reports) && permissions.Contains(Permission.Warehouse);

    public static IReadOnlySet<Permission> Defaults(Role role) => role switch
    {
        Role.SuperAdmin => Enum.GetValues<Permission>().ToHashSet(),
        Role.Admin => new HashSet<Permission> { Permission.View, Permission.Catalog, Permission.Warehouse, Permission.Sell,
            Permission.SalesHistory, Permission.SalesReturn, Permission.Discount, Permission.Purchase,
            Permission.Finance, Permission.Reports, Permission.Users },
        Role.WarehouseManager => new HashSet<Permission> { Permission.View, Permission.Warehouse },
        Role.SalesManager => new HashSet<Permission> { Permission.View, Permission.Sell, Permission.SalesHistory,
            Permission.SalesReturn, Permission.Discount, Permission.Reports },
        Role.SalesClerk => new HashSet<Permission> { Permission.View, Permission.Sell },
        Role.PurchasingManager => new HashSet<Permission> { Permission.View, Permission.Purchase },
        Role.Accountant => new HashSet<Permission> { Permission.View, Permission.Finance, Permission.Reports },
        _ => new HashSet<Permission> { Permission.View }
    };

    public static void Demand(IReadOnlySet<Permission> permissions, Permission required)
    {
        Demand(permissions.Contains(required));
    }

    public static void Demand(bool allowed)
    {
        if (!allowed)
            throw new BusinessRuleException("Your account is not authorized for this action.");
    }
}

public interface IActorSession
{
    Guid? UserId { get; }
}

public sealed record SignedInUser(Guid Id, string Name, DateTime? PreviousLoginUtc, IReadOnlySet<Permission> Permissions);
