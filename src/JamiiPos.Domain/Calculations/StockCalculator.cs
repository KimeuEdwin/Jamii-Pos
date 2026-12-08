namespace JamiiPos.Domain.Calculations;

public static class StockCalculator
{
    public static int ApplyMovement(int currentQuantity, int quantityDelta, bool tracksStock)
    {
        if (currentQuantity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentQuantity));
        }

        if (!tracksStock)
        {
            if (quantityDelta != 0)
            {
                throw new InvalidOperationException("Untracked services cannot have stock movements.");
            }

            return currentQuantity;
        }

        var newQuantity = checked(currentQuantity + quantityDelta);
        if (newQuantity < 0)
        {
            throw new InvalidOperationException("A stock movement cannot make inventory negative.");
        }

        return newQuantity;
    }
}
