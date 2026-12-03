using Moq;
using StockFlow.Application;
using StockFlow.Domain;
using Xunit;

namespace StockFlow.UnitTests;

public sealed class BusinessRulesTests
{
    [Fact]
    public void TotalsApplyDiscountBeforeTax()
    {
        Assert.Equal((27m, 5.4m, 32.4m), Rules.LineTotals(3, 10, 3, 20));
        Assert.Throws<BusinessRuleException>(() => Rules.LineTotals(1, 10, 11, 20));
    }

    [Fact]
    public void HistoricalAllocationsReconcileExactly()
    {
        var first = Rules.Allocate(10, 3, 0, 1);
        var second = Rules.Allocate(10, 3, first, 2);
        var third = Rules.Allocate(10, 3, first + second, 3);
        Assert.Equal(new[] { 3.33m, 3.34m, 3.33m }, new[] { first, second, third });
    }

    [Fact]
    public void WeightedAverageAndReservationsProtectStock()
    {
        var stock = new Inventory();
        stock.Adjust(10, 8, DateTime.UnixEpoch);
        stock.Adjust(5, 14, DateTime.UnixEpoch);
        stock.Reserve(8, DateTime.UnixEpoch);
        Assert.Equal(10, stock.AverageUnitCost);
        Assert.Equal(7, stock.Available);
        Assert.Throws<BusinessRuleException>(() => stock.Adjust(-8, null, DateTime.UnixEpoch));
        Assert.Throws<BusinessRuleException>(() => stock.Reserve(8, DateTime.UnixEpoch));
        Assert.Equal((15m, 8m, 10m), stock.Adjust(-7, null, DateTime.UnixEpoch));
    }

    [Theory]
    [InlineData("4006381333931", true)]
    [InlineData("4006381333932", false)]
    [InlineData("SF-2026-A", true)]
    public void ValidatesBarcodes(string barcode, bool expected) => Assert.Equal(expected, BarcodeRules.IsValid(barcode));

    [Fact]
    public void RejectsInvalidCatalogInput() =>
        Assert.False(new ProductValidator().Validate(new ProductInput(null, "", "", "", "", -1, 0, 101, 0, true)).IsValid);

    [Fact]
    public void RoleDefaultsLimitClerksAndViewers()
    {
        Assert.Contains(Permission.Sell, Authorization.Defaults(Role.SalesClerk));
        Assert.DoesNotContain(Permission.SalesHistory, Authorization.Defaults(Role.SalesClerk));
        Assert.Throws<BusinessRuleException>(() => Authorization.Demand(Authorization.Defaults(Role.Viewer), Permission.Sell));
    }

    [Fact]
    public void AuthorizationUsesTheSuppliedGrants()
    {
        var grants = new Mock<IReadOnlySet<Permission>>();
        grants.Setup(x => x.Contains(Permission.Purchase)).Returns(true);
        Authorization.Demand(grants.Object, Permission.Purchase);
        grants.Verify(x => x.Contains(Permission.Purchase), Times.Once);
    }
}
