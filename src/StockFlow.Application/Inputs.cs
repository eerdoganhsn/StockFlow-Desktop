using FluentValidation;
using StockFlow.Domain;

namespace StockFlow.Application;

public enum ProductSort { Name, Sku, SellingPrice, Updated }
public sealed record ProductFilter(Guid? Category = null, Guid? Brand = null, Guid? Unit = null, bool? Active = null,
    ProductSort Sort = ProductSort.Name, bool Descending = false);

public sealed record ProductInput(Guid? Id, string Code, string Sku, string? Barcode, string Name,
    decimal PurchasePrice, decimal SellingPrice, decimal TaxRate, decimal MinimumStock, bool Active,
    Guid? CategoryId = null, Guid? BrandId = null, Guid? UnitId = null, string Description = "",
    decimal MaximumStock = 0, decimal ReorderLevel = 0, string Currency = "TRY");

public sealed class ProductValidator : AbstractValidator<ProductInput>
{
    public ProductValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Sku).NotEmpty().MaximumLength(64);
        RuleFor(x => x.Name).NotEmpty().MaximumLength(160);
        RuleFor(x => x.Barcode).MaximumLength(96).Must(BarcodeRules.IsValid);
        RuleFor(x => x.Description).MaximumLength(500);
        RuleFor(x => x.PurchasePrice).InclusiveBetween(0, 1_000_000_000).Must(value => decimal.Round(value, 6) == value);
        RuleFor(x => x.SellingPrice).InclusiveBetween(0, 1_000_000_000).Must(value => decimal.Round(value, 6) == value);
        RuleFor(x => x.TaxRate).InclusiveBetween(0, 100).Must(x => decimal.Round(x, 4) == x);
        RuleFor(x => x.MinimumStock).InclusiveBetween(0, 1_000_000_000).Must(value => decimal.Round(value, 4) == value);
        RuleFor(x => x.MaximumStock).InclusiveBetween(0, 1_000_000_000).Must(value => decimal.Round(value, 4) == value)
            .Must((input, value) => value == 0 || value >= input.MinimumStock);
        RuleFor(x => x.ReorderLevel).InclusiveBetween(0, 1_000_000_000).Must(value => decimal.Round(value, 4) == value);
        RuleFor(x => x.Currency).Matches("^[A-Z]{3}$");
    }
}

public static class BarcodeRules
{
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;
        if (value.Any(ch => ch < ' ' || ch > '~'))
            return false;
        if (value.Length != 13 || !value.All(char.IsAsciiDigit))
            return true;

        var sum = value[..12].Select((ch, index) => (ch - '0') * (index % 2 == 0 ? 1 : 3)).Sum();
        return (10 - sum % 10) % 10 == value[12] - '0';
    }
}

public sealed record OrderItemInput(Guid ProductId, decimal Quantity, decimal? UnitPrice = null, decimal Discount = 0,
    decimal? ExpectedUnitPrice = null, decimal? ExpectedTaxRate = null, string? ExpectedCurrency = null);
public sealed record QuantityInput(Guid Id, decimal Quantity);
public sealed record PaymentInput(PaymentMethod Method, decimal Amount);
public sealed record NewOrder(OrderKind Kind, Guid PartnerId, Guid WarehouseId, IReadOnlyList<OrderItemInput> Items);
public sealed record Page<T>(IReadOnlyList<T> Items, int Offset, bool HasMore);
public sealed record Choice(Guid Id, string Name)
{
    public override string ToString() => Name;
}
