using JamiiPos.Domain.Calculations;
using Xunit;

namespace JamiiPos.Tests;

public sealed class CalculationTests
{
    [Fact]
    public void SaleTotalsCombineLineAndSaleDiscountsInWholeShillings()
    {
        var totals = SaleCalculator.Calculate(
            [
                new SaleLineInput(2, 100, 10),
                new SaleLineInput(1, 75, 0)
            ],
            15);

        Assert.Equal(new SaleTotals(275, 10, 15, 250), totals);
    }

    [Fact]
    public void SaleRejectsDiscountsGreaterThanRemainingValue()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            SaleCalculator.Calculate([new SaleLineInput(1, 100, 20)], 81));
    }

    [Fact]
    public void ExpectedCashIncludesOpeningFloatNetCashTenderAndRefunds()
    {
        var expected = CashDrawerCalculator.ExpectedCash(
            1_000,
            [
                new CashDrawerMovement(500, 50, false),
                new CashDrawerMovement(200, 0, false),
                new CashDrawerMovement(100, 0, true)
            ]);

        Assert.Equal(1_550, expected);
    }

    [Fact]
    public void StockMovementCannotMakeTrackedInventoryNegative()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StockCalculator.ApplyMovement(2, -3, tracksStock: true));
    }

    [Fact]
    public void ServiceCannotReceiveStockMovement()
    {
        Assert.Throws<InvalidOperationException>(() =>
            StockCalculator.ApplyMovement(0, 1, tracksStock: false));
    }
}
