using Neo.Maui;
using Neo.WideWorldImporters.App.ViewModels;

namespace Neo.WideWorldImporters.Maui.Pages;

public partial class StockItemsPage : ViewModelPage<StockItemListViewModel>
{
    public StockItemsPage(StockItemListViewModel viewModel) : base(viewModel)
    {
        InitializeComponent();
    }
}
