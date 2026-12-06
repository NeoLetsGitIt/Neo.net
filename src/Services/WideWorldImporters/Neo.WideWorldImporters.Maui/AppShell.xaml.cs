using Neo.WideWorldImporters.App.ViewModels;
using Neo.WideWorldImporters.Maui.Pages;

namespace Neo.WideWorldImporters.Maui;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute(AppRoutes.StockItemDetail, typeof(StockItemDetailPage));
    }
}
