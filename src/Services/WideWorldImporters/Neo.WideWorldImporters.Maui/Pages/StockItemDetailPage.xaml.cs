using Neo.Maui;
using System.Globalization;
using Neo.WideWorldImporters.App.ViewModels;

namespace Neo.WideWorldImporters.Maui.Pages;

public partial class StockItemDetailPage : ViewModelPage<StockItemDetailViewModel>
{
    public StockItemDetailPage(StockItemDetailViewModel viewModel) : base(viewModel)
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
