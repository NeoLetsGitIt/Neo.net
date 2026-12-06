using Neo.Maui;
using Neo.AdventureWorks.App.ViewModels;

namespace Neo.AdventureWorks.Maui.Pages;

public partial class ProductsPage : ViewModelPage<ProductListViewModel>
{
    public ProductsPage(ProductListViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
    }
}
