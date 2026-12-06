using Neo.Heroes.App.ViewModels;
using Neo.Heroes.Maui.Pages;

namespace Neo.Heroes.Maui;

public partial class AppShell : Shell
{
    public AppShell()
    {
        InitializeComponent();
        Routing.RegisterRoute(AppRoutes.HeroDetail, typeof(HeroDetailPage));
    }
}
