using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.App.Mvvm;

/// <summary>
/// 화면 ViewModel 기반 클래스. 로딩 상태(IsBusy), 오류 메시지, 화면 진입/이탈 훅을 제공한다.
/// </summary>
public abstract class ViewModelBase : ObservableObject, INavigationAware
{
    private bool _isBusy;
    private string? _title;
    private string? _errorMessage;

    public bool IsBusy
    {
        get => _isBusy;
        protected set
        {
            if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(IsNotBusy));
        }
    }

    public bool IsNotBusy => !IsBusy;

    public string? Title
    {
        get => _title;
        set => SetProperty(ref _title, value);
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        protected set
        {
            if (SetProperty(ref _errorMessage, value)) OnPropertyChanged(nameof(HasError));
        }
    }

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>화면 진입 시 호출된다 (내비게이션 매개변수 전달).</summary>
    public virtual Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters) => Task.CompletedTask;

    /// <summary>화면 이탈 시 호출된다.</summary>
    public virtual Task OnNavigatedFromAsync() => Task.CompletedTask;

    /// <summary>IsBusy 를 켠 상태로 작업을 실행하고, 실패 Result 는 ErrorMessage 에 표시한다.</summary>
    protected async Task<Result<T>> RunBusyAsync<T>(Func<Task<Result<T>>> action)
    {
        if (IsBusy) return Result.Failure<T>(Error.Failure("busy", NeoText.Get("neo.error.busy")));

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var result = await action();
            if (result.IsFailure) ErrorMessage = result.Error.Message;
            return result;
        }
        finally
        {
            IsBusy = false;
        }
    }

    protected async Task<Result> RunBusyAsync(Func<Task<Result>> action)
    {
        if (IsBusy) return Result.Failure(Error.Failure("busy", NeoText.Get("neo.error.busy")));

        IsBusy = true;
        ErrorMessage = null;
        try
        {
            var result = await action();
            if (result.IsFailure) ErrorMessage = result.Error.Message;
            return result;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
