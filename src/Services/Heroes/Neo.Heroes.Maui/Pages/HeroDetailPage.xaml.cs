using Neo.Maui;
using System.Globalization;
using Neo.Heroes.App.ViewModels;

namespace Neo.Heroes.Maui.Pages;

public partial class HeroDetailPage : ViewModelPage<HeroDetailViewModel>
{
    public HeroDetailPage(HeroDetailViewModel viewModel) : base(viewModel)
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
