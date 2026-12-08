namespace JamiiPos.Domain.Calculations;

public sealed record SaleLineInput(int Quantity, long UnitPriceKes, long DiscountKes);

public sealed record SaleTotals(
    long SubtotalKes,
    long LineDiscountKes,
    long SaleDiscountKes,
    long TotalKes);

public static class SaleCalculator
{
    public static SaleTotals Calculate(IEnumerable<SaleLineInput> lines, long saleDiscountKes)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (saleDiscountKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(saleDiscountKes));
        }

        long subtotal = 0;
        long lineDiscounts = 0;
        var hasLines = false;

        foreach (var line in lines)
        {
            hasLines = true;
            if (line.Quantity <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(lines), "Quantities must be greater than zero.");
            }

            if (line.UnitPriceKes < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(lines), "Unit prices cannot be negative.");
            }

            var lineSubtotal = checked(line.Quantity * line.UnitPriceKes);
            if (line.DiscountKes < 0 || line.DiscountKes > lineSubtotal)
            {
                throw new ArgumentOutOfRangeException(nameof(lines), "A line discount must be between zero and its line subtotal.");
            }

            subtotal = checked(subtotal + lineSubtotal);
            lineDiscounts = checked(lineDiscounts + line.DiscountKes);
        }

        if (!hasLines)
        {
            throw new ArgumentException("A sale must contain at least one line.", nameof(lines));
        }

        var amountBeforeSaleDiscount = subtotal - lineDiscounts;
        if (saleDiscountKes > amountBeforeSaleDiscount)
        {
            throw new ArgumentOutOfRangeException(nameof(saleDiscountKes), "A sale discount cannot exceed the remaining sale value.");
        }

        return new SaleTotals(
            subtotal,
            lineDiscounts,
            saleDiscountKes,
            amountBeforeSaleDiscount - saleDiscountKes);
    }
}
