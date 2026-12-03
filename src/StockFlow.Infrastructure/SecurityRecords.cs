using StockFlow.Application;
using StockFlow.Domain;

namespace StockFlow.Infrastructure;

public sealed class User : Record
{
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string Name { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public Role Role { get; set; }
    public bool Active { get; set; } = true;
    public int FailedAttempts { get; set; }
    public DateTime? LockedUntilUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }
    public Guid SecurityStamp { get; set; } = Guid.NewGuid();
}

public sealed class RoleGrant
{
    public Role Role { get; init; }
    public Permission Permission { get; init; }
}

public sealed class Operation : Record
{
    public Guid ActorId { get; init; }
    public string Action { get; init; } = "";
    public string Fingerprint { get; init; } = "";
    public Guid ResultId { get; init; }
}

public sealed class AuditEvent : Record
{
    public Guid? UserId { get; init; }
    public string Action { get; init; } = "";
    public string Entity { get; init; } = "";
    public Guid? EntityId { get; init; }
    public string OldValues { get; init; } = "";
    public string NewValues { get; init; } = "";
    public string Workstation { get; init; } = Environment.MachineName;
    public Guid CorrelationId { get; init; } = Guid.NewGuid();
    public DateTime CreatedAtUtc { get; init; }
}

public sealed class CompanySettings : Record
{
    public string Name { get; set; } = "StockFlow";
    public string Address { get; set; } = "";
    public string Email { get; set; } = "";
    public string TaxNumber { get; set; } = "";
    public string Phone { get; set; } = "";
    public string TaxOffice { get; set; } = "";
    public byte[]? Logo { get; set; }
    public Guid? DefaultWarehouseId { get; set; }
    public decimal DefaultTaxRate { get; set; }
    public PaymentMethod DefaultPaymentMethod { get; set; }
    public bool LowStockNotices { get; set; } = true;
    public string Language { get; set; } = "en";
    public string Currency { get; set; } = "TRY";
    public int SessionMinutes { get; set; } = 30;
}

public sealed class Notification : Record
{
    public string Kind { get; init; } = "";
    public Guid ReferenceId { get; init; }
    public Guid? ProductId { get; set; }
    public Guid? WarehouseId { get; set; }
    public string Message { get; set; } = "";
    public bool Active { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class NotificationRead
{
    public Guid NotificationId { get; init; }
    public Guid UserId { get; init; }
}
