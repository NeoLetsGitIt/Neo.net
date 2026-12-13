using System.Collections.ObjectModel;
using Neo.App.Mvvm;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.WideWorldImporters.App.Api;
using Neo.WideWorldImporters.Contracts;

namespace Neo.WideWorldImporters.App.ViewModels;

public sealed class StockItemDetailViewModel : ViewModelBase
{
    private readonly StockItemsApiClient _api;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private int? _id;
    private string _name = string.Empty;
    private LookupOption? _selectedSupplier;
    private LookupOption? _selectedColor;
    private string? _brand;
    private string? _size;
    private decimal _unitPrice;
    private decimal? _recommendedRetailPrice;
    private decimal _taxRate = 15m;
    private int _leadTimeDays = 7;
    private int _quantityPerOuter = 1;
    private bool _isChillerStock;

    public StockItemDetailViewModel(StockItemsApiClient api, INavigationService navigation, IDialogService dialogs)
    {
        _api = api;
        _navigation = navigation;
        _dialogs = dialogs;

        SaveCommand = new AsyncRelayCommand(() => SaveAsync());
        DeleteCommand = new AsyncRelayCommand(() => DeleteAsync(), () => !IsNew);
    }

    public bool IsNew => _id is null;

    public ObservableCollection<LookupOption> Suppliers { get; } = new();
    public ObservableCollection<LookupOption> Colors { get; } = new();

    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public LookupOption? SelectedSupplier { get => _selectedSupplier; set => SetProperty(ref _selectedSupplier, value); }
    public LookupOption? SelectedColor { get => _selectedColor; set => SetProperty(ref _selectedColor, value); }
    public string? Brand { get => _brand; set => SetProperty(ref _brand, value); }
    public string? Size { get => _size; set => SetProperty(ref _size, value); }
    public decimal UnitPrice { get => _unitPrice; set => SetProperty(ref _unitPrice, value); }
    public decimal? RecommendedRetailPrice { get => _recommendedRetailPrice; set => SetProperty(ref _recommendedRetailPrice, value); }
    public decimal TaxRate { get => _taxRate; set => SetProperty(ref _taxRate, value); }
    public int LeadTimeDays { get => _leadTimeDays; set => SetProperty(ref _leadTimeDays, value); }
    public int QuantityPerOuter { get => _quantityPerOuter; set => SetProperty(ref _quantityPerOuter, value); }
    public bool IsChillerStock { get => _isChillerStock; set => SetProperty(ref _isChillerStock, value); }

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }

    /// <summary>매개변수 "id"(int?) — 없으면 새 품목.</summary>
    public override async Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters)
    {
        _id = parameters.TryGetValue("id", out var raw) ? ToInt(raw) : null;
        OnPropertyChanged(nameof(IsNew));
        DeleteCommand.NotifyCanExecuteChanged();
        Title = NeoText.Get(IsNew ? "app.item.new_title" : "app.item.edit_title");

        await RunBusyAsync(async () =>
        {
            var lookups = await _api.GetLookupsAsync();
            if (lookups.IsFailure) return Result.Failure(lookups.Error);
            Suppliers.Clear();
            Suppliers.Add(new LookupOption(null, NeoText.Get("app.item.select_supplier")));
            foreach (var s in lookups.Value.Suppliers) Suppliers.Add(new LookupOption(s.Id, s.Name));
            Colors.Clear();
            Colors.Add(new LookupOption(null, NeoText.Get("app.item.no_color")));
            foreach (var c in lookups.Value.Colors) Colors.Add(new LookupOption(c.Id, c.Name));

            if (_id is not { } id)
            {
                Apply(null);
                return Result.Success();
            }

            var item = await _api.GetAsync(id);
            if (item.IsFailure) return Result.Failure(item.Error);
            Apply(item.Value);
            return Result.Success();
        });
    }

    public Task<Result> SaveAsync() => RunBusyAsync(async () =>
    {
        var request = new SaveStockItemRequest
        {
            Name = Name,
            SupplierId = SelectedSupplier?.Id ?? 0,
            ColorId = SelectedColor?.Id,
            Brand = Brand,
            Size = Size,
            UnitPrice = UnitPrice,
            RecommendedRetailPrice = RecommendedRetailPrice,
            TaxRate = TaxRate,
            LeadTimeDays = LeadTimeDays,
            QuantityPerOuter = QuantityPerOuter,
            IsChillerStock = IsChillerStock,
        };

        var result = _id is { } id ? await _api.UpdateAsync(id, request) : await _api.CreateAsync(request);
        if (result.IsFailure) return Result.Failure(result.Error);

        await _navigation.GoBackAsync();
        return Result.Success();
    });

    /// <summary>주문·재고 이력이 있는 품목은 서버가 409(stock_item.in_use)로 거절하고, 그 이유가 화면에 보인다.</summary>
    public async Task<Result> DeleteAsync()
    {
        if (_id is not { } id) return Result.Success();
        if (!await _dialogs.ConfirmAsync(NeoText.Get("app.item.delete"), NeoText.Get("app.item.delete_confirm", Name), NeoText.Get("neo.dialog.ok"), NeoText.Get("neo.dialog.cancel"))) return Result.Success();

        return await RunBusyAsync(async () =>
        {
            var result = await _api.RemoveAsync(id);
            if (result.IsFailure) return result;
            await _navigation.GoBackAsync();
            return Result.Success();
        });
    }

    private void Apply(StockItemDto? s)
    {
        Name = s?.Name ?? string.Empty;
        SelectedSupplier = Suppliers.FirstOrDefault(x => x.Id == s?.SupplierId) ?? Suppliers.FirstOrDefault();
        SelectedColor = Colors.FirstOrDefault(x => x.Id == s?.ColorId) ?? Colors.FirstOrDefault();
        Brand = s?.Brand;
        Size = s?.Size;
        UnitPrice = s?.UnitPrice ?? 0;
        RecommendedRetailPrice = s?.RecommendedRetailPrice;
        TaxRate = s?.TaxRate ?? 15m;
        LeadTimeDays = s?.LeadTimeDays ?? 7;
        QuantityPerOuter = s?.QuantityPerOuter ?? 1;
        IsChillerStock = s?.IsChillerStock ?? false;
    }

    private static int? ToInt(object? value) => value switch
    {
        int i => i,
        string s when int.TryParse(s, out var i) => i,
        _ => null,
    };
}
