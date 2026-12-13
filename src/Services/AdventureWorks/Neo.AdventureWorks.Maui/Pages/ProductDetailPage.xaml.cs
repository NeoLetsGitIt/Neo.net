using Neo.Maui;
using System.Globalization;
using Neo.AdventureWorks.App.ViewModels;

namespace Neo.AdventureWorks.Maui.Pages;

public partial class ProductDetailPage : ViewModelPage<ProductDetailViewModel>
{
    public ProductDetailPage(ProductDetailViewModel viewModel) : base(viewModel)
    {
        Resources.Add("InvertBool", new InvertBoolConverter());
        InitializeComponent();
    }
}

public sealed class InvertBoolConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => value is not true;
}
