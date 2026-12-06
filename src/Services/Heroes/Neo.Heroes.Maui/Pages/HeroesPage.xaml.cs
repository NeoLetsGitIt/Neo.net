using Neo.Maui;
using Neo.Heroes.App.ViewModels;

namespace Neo.Heroes.Maui.Pages;

public partial class HeroesPage : ViewModelPage<HeroListViewModel>
{
    public HeroesPage(HeroListViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
    }
}
