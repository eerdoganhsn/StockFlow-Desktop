namespace StockFlow.Domain;

public abstract class Record
{
    public Guid Id { get; init; } = Guid.NewGuid();
}

public sealed class Product : Record
{
    public string Code { get; set; } = "";
    public string Sku { get; set; } = "";
    public string? Barcode { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public Guid? CategoryId { get; set; }
    public Guid? BrandId { get; set; }
    public Guid? UnitId { get; set; }
    public decimal PurchasePrice { get; set; }
    public decimal SellingPrice { get; set; }
    public decimal TaxRate { get; set; }
    public decimal MinimumStock { get; set; }
    public decimal MaximumStock { get; set; }
    public decimal ReorderLevel { get; set; }
    public string Currency { get; set; } = "TRY";
    public string? ImagePath { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class ProductImage
{
    public Guid ProductId { get; init; }
    public byte[] Data { get; set; } = [];
}

public sealed class Category : Record
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public Guid? ParentId { get; set; }
    public bool IsActive { get; set; } = true;
}

public sealed class Brand : Record
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsActive { get; set; } = true;
}

public sealed class Unit : Record
{
    public string Name { get; set; } = "";
    public int Precision { get; set; }
    public Guid? BaseUnitId { get; set; }
    public decimal FactorToBase { get; set; } = 1;
    public bool IsActive { get; set; } = true;
}

public sealed class Warehouse : Record
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Description { get; set; } = "";
    public Guid? ManagerId { get; set; }
    public bool IsActive { get; set; } = true;
}

public enum PartnerType { Customer, Supplier }
public enum CustomerType { Corporate, Individual }

public sealed class Partner : Record
{
    public PartnerType Type { get; init; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string Contact { get; set; } = "";
    public string TaxNumber { get; set; } = "";
    public string Email { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Address { get; set; } = "";
    public string Notes { get; set; } = "";
    public CustomerType CustomerType { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string TaxOffice { get; set; } = "";
    public string City { get; set; } = "";
    public string Country { get; set; } = "";
    public decimal CreditLimit { get; set; }
    public string CreditCurrency { get; set; } = "TRY";
    public int PaymentTermsDays { get; set; } = 30;
    public DateTime CreatedAtUtc { get; init; }
    public bool IsActive { get; set; } = true;
}

public sealed class StockMovement : Record
{
    public Guid ProductId { get; init; }
    public Guid WarehouseId { get; init; }
    public MovementType Type { get; init; }
    public decimal Quantity { get; init; }
    public decimal Before { get; init; }
    public decimal After { get; init; }
    public decimal UnitCost { get; init; }
    public Guid ReferenceId { get; init; }
    public string Description { get; init; } = "";
    public Guid ActorId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

public enum OrderKind { Sale, Purchase }
public enum OrderStatus { Draft, Ordered, PartiallyReceived, Completed, Cancelled, PartiallyReturned, Returned, Confirmed }
public enum PostingKind { Sale, Receipt, SaleReturn, PurchaseReturn, Payment, Refund, PaymentReversal, OpeningBalance, AccountAdjustment }
public enum AccountDocumentKind { OpeningBalance, Adjustment }
public enum PaymentMethod { Cash, CardRecord, BankTransfer }
public enum TransferStatus { Draft, Approved, InTransit, Completed, Cancelled }
public enum CountStatus { InProgress, AwaitingApproval, Completed, Cancelled }

public sealed class TradeOrder : Record
{
    public string Number { get; init; } = "";
    public OrderKind Kind { get; init; }
    public OrderStatus Status { get; set; }
    public Guid PartnerId { get; init; }
    public Guid WarehouseId { get; init; }
    public string Currency { get; init; } = "TRY";
    public Guid ActorId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? PaymentDueUtc { get; set; }
    public List<TradeLine> Lines { get; init; } = [];
}

public sealed class TradeLine : Record
{
    public Guid OrderId { get; init; }
    public Guid ProductId { get; init; }
    public string ProductName { get; init; } = "";
    public string Sku { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal UnitPrice { get; init; }
    public decimal Discount { get; init; }
    public decimal TaxRate { get; init; }
    public decimal Net { get; init; }
    public decimal Tax { get; init; }
    public decimal Total { get; init; }
    public decimal Posted { get; set; }
    public decimal Returned { get; set; }
    public decimal UnitCost { get; set; }
}

public sealed class Posting : Record
{
    public Guid OrderId { get; init; }
    public PostingKind Kind { get; init; }
    public Guid ActorId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public string Note { get; init; } = "";
    public PaymentMethod? Method { get; init; }
    public Guid? ReversesPostingId { get; init; }
    public decimal Amount { get; init; }
    public List<PostingLine> Lines { get; init; } = [];
}

public sealed class PostingLine : Record
{
    public Guid PostingId { get; init; }
    public Guid OrderId { get; init; }
    public Guid OrderLineId { get; init; }
    public Guid? OriginalLineId { get; init; }
    public decimal Quantity { get; init; }
    public decimal UnitCost { get; init; }
    public decimal Net { get; init; }
    public decimal Tax { get; init; }
    public bool Sellable { get; init; }
}

public sealed class AccountEntry : Record
{
    public Guid PartnerId { get; init; }
    public Guid PostingId { get; init; }
    public Guid OrderId { get; init; }
    public string Currency { get; init; } = "TRY";
    public decimal Amount { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

public sealed class Transfer : Record
{
    public Guid SourceId { get; init; }
    public Guid DestinationId { get; init; }
    public TransferStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public List<TransferLine> Lines { get; init; } = [];
}

public sealed class TransferLine : Record
{
    public Guid TransferId { get; init; }
    public Guid ProductId { get; init; }
    public decimal Quantity { get; init; }
    public decimal Cost { get; set; }
}

public sealed class StockCount : Record
{
    public Guid WarehouseId { get; init; }
    public CountStatus Status { get; set; }
    public DateTime CreatedAtUtc { get; init; }
    public List<CountLine> Lines { get; init; } = [];
}

public sealed class CountLine : Record
{
    public Guid CountId { get; init; }
    public Guid ProductId { get; init; }
    public decimal Expected { get; init; }
    public decimal? Counted { get; set; }
    public byte[] InventoryVersion { get; init; } = [];
}
