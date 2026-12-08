using System.Windows;

namespace JamiiPos.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ProductCountText.Text = $"{App.Database.GetProductCount()} sample products are ready in the local catalogue.";
    }
}
