namespace StockFlow.Domain;

public sealed class BusinessRuleException(string message) : Exception(message);

public enum MovementType
{
    OpeningStock, Purchase, Sale, SalesReturn, PurchaseReturn, TransferIn, TransferOut,
    AdjustmentIn, AdjustmentOut, StocktakingAdjustment, Reservation, ReservationRelease
}

public sealed class Inventory
{
    public Guid ProductId { get; init; }
    public Guid WarehouseId { get; init; }
    public decimal QuantityOnHand { get; private set; }
    public decimal ReservedQuantity { get; private set; }
    public decimal AverageUnitCost { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public byte[] RowVersion { get; private set; } = [];
    public decimal Available => QuantityOnHand - ReservedQuantity;

    public (decimal Before, decimal After, decimal Cost) Adjust(decimal quantity, decimal? inboundCost, DateTime utc)
    {
        Rules.Quantity(Math.Abs(quantity));
        if (quantity < 0 && -quantity > Available)
            throw new BusinessRuleException("Insufficient available stock.");

        var before = QuantityOnHand;
        var cost = AverageUnitCost;
        if (quantity > 0)
        {
            cost = inboundCost ?? AverageUnitCost;
            Rules.Price(cost);
            AverageUnitCost = Rules.RoundCost((before * AverageUnitCost + quantity * cost) / (before + quantity));
        }

        QuantityOnHand += quantity;
        UpdatedAtUtc = utc;
        return (before, QuantityOnHand, cost);
    }

    public void Reserve(decimal quantity, DateTime utc)
    {
        if (quantity >= 0)
        {
            Rules.Quantity(quantity);
            if (quantity > Available)
                throw new BusinessRuleException("Insufficient available stock for reservation.");
        }
        else
        {
            Rules.Quantity(-quantity);
            if (-quantity > ReservedQuantity)
                throw new BusinessRuleException("Cannot release more than the reserved stock.");
        }

        ReservedQuantity += quantity;
        UpdatedAtUtc = utc;
    }
}

public static class Rules
{
    public static void Quantity(decimal value)
    {
        if (value <= 0 || value > 1_000_000_000 || decimal.Round(value, 4) != value)
            throw new BusinessRuleException("Quantity must be positive and have at most four decimal places.");
    }

    public static void Price(decimal value)
    {
        if (value < 0 || value > 1_000_000_000 || decimal.Round(value, 6) != value)
            throw new BusinessRuleException("Price or cost must be nonnegative and have at most six decimal places.");
    }

    public static decimal Money(decimal amount) => decimal.Round(amount, 2, MidpointRounding.AwayFromZero);
    public static decimal RoundCost(decimal amount) => decimal.Round(amount, 6, MidpointRounding.AwayFromZero);

    public static (decimal Net, decimal Tax, decimal Total) LineTotals(
        decimal quantity, decimal unitPrice, decimal discount, decimal taxRate)
    {
        Quantity(quantity);
        Price(unitPrice);
        var gross = Money(unitPrice * quantity);
        if (discount < 0 || discount > gross || Money(discount) != discount || taxRate is < 0 or > 100)
            throw new BusinessRuleException("Invalid discount or tax rate.");

        var net = gross - discount;
        var tax = Money(net * taxRate / 100);
        return (net, tax, net + tax);
    }

    public static decimal Allocate(decimal original, decimal quantity, decimal previouslyPosted, decimal quantityToDate) =>
        Money(original * quantityToDate / quantity) - previouslyPosted;
}
