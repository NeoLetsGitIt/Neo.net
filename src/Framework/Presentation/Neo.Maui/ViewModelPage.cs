using Neo.App.Mvvm;

namespace Neo.Maui;

/// <summary>
/// ViewModel 을 BindingContext 로 두고, Shell 쿼리 매개변수와 화면 진입/이탈을 ViewModel 에 전달하는 기반 페이지.
/// </summary>
public abstract class ViewModelPage<TViewModel> : ContentPage, IQueryAttributable
    where TViewModel : ViewModelBase
{
    private IReadOnlyDictionary<string, object?> _parameters = new Dictionary<string, object?>();

    protected ViewModelPage(TViewModel viewModel)
    {
        ViewModel = viewModel;
        BindingContext = viewModel;
        SetBinding(TitleProperty, new Binding(nameof(ViewModelBase.Title)));
    }

    protected TViewModel ViewModel { get; }

    public void ApplyQueryAttributes(IDictionary<string, object> query)
        => _parameters = query.ToDictionary(p => p.Key, p => (object?)p.Value);

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await ViewModel.OnNavigatedToAsync(_parameters);
    }

    protected override async void OnDisappearing()
    {
        base.OnDisappearing();
        await ViewModel.OnNavigatedFromAsync();
    }
}
