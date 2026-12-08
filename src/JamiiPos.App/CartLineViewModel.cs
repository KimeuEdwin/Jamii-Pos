using System.ComponentModel;
using System.Globalization;
using JamiiPos.Infrastructure.Checkout;

namespace JamiiPos.App;

public sealed class CartLineViewModel : INotifyPropertyChanged
{
    private int _quantity;
    private string _discountText = "0";

    public CartLineViewModel(ProductLookupResult product, int quantity = 1)
    {
        Product = product;
        _quantity = quantity;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ProductLookupResult Product { get; }
    public string Name => Product.Name;
    public long UnitPriceKes => Product.SellingPriceKes;
    public string UnitPriceText => $"KES {UnitPriceKes.ToString("N0", CultureInfo.InvariantCulture)}";

    public int Quantity
    {
        get => _quantity;
        set
        {
            if (_quantity == value)
            {
                return;
            }

            _quantity = value;
            OnPropertyChanged(nameof(Quantity));
            OnPropertyChanged(nameof(LineTotalText));
        }
    }

    public string DiscountText
    {
        get => _discountText;
        set
        {
            if (_discountText == value)
            {
                return;
            }

            _discountText = value;
            OnPropertyChanged(nameof(DiscountText));
            OnPropertyChanged(nameof(LineTotalText));
        }
    }

    public bool TryGetDiscount(out long discountKes) =>
        long.TryParse(
            DiscountText,
            NumberStyles.None,
            CultureInfo.InvariantCulture,
            out discountKes);

    public string LineTotalText
    {
        get
        {
            var discount = TryGetDiscount(out var parsedDiscount) ? parsedDiscount : 0;
            var total = checked((long)Quantity * UnitPriceKes - discount);
            return $"KES {total.ToString("N0", CultureInfo.InvariantCulture)}";
        }
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
