namespace JamiiPos.Domain.Calculations;

public sealed record CashDrawerMovement(long AmountKes, long ChangeKes, bool IsRefund);

public static class CashDrawerCalculator
{
    public static long ExpectedCash(long openingFloatKes, IEnumerable<CashDrawerMovement> movements)
    {
        ArgumentNullException.ThrowIfNull(movements);
        if (openingFloatKes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(openingFloatKes));
        }

        var expected = openingFloatKes;
        foreach (var movement in movements)
        {
            if (movement.AmountKes < 0 || movement.ChangeKes < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(movements), "Cash amounts cannot be negative.");
            }

            if (movement.IsRefund && movement.ChangeKes != 0)
            {
                throw new ArgumentException("Refunds cannot also give sale change.", nameof(movements));
            }

            if (!movement.IsRefund && movement.ChangeKes > movement.AmountKes)
            {
                throw new ArgumentException("Change cannot exceed the cash tendered.", nameof(movements));
            }

            var netMovement = movement.IsRefund
                ? -movement.AmountKes
                : movement.AmountKes - movement.ChangeKes;
            expected = checked(expected + netMovement);
        }

        if (expected < 0)
        {
            throw new InvalidOperationException("The expected cash balance cannot be negative.");
        }

        return expected;
    }
}
