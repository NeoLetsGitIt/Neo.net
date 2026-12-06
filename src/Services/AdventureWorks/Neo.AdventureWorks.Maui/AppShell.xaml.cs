using Neo.AdventureWorks.App.ViewModels;
using Neo.AdventureWorks.Maui.Pages;

namespace Neo.AdventureWorks.Maui;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute(AppRoutes.ProductDetail, typeof(ProductDetailPage));
    }
}
