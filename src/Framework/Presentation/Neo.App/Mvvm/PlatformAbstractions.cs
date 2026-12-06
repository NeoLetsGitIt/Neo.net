namespace Neo.App.Mvvm;

/// <summary>화면 진입/이탈 알림을 받는 ViewModel.</summary>
public interface INavigationAware
{
    Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters);

    Task OnNavigatedFromAsync();
}

/// <summary>화면 전환 추상화. 플랫폼별(MAUI Shell, WPF Frame 등)로 구현한다.</summary>
public interface INavigationService
{
    Task NavigateToAsync(string route, IReadOnlyDictionary<string, object?>? parameters = null);

    Task GoBackAsync();
}

/// <summary>알림/확인 대화상자 추상화.</summary>
public interface IDialogService
{
    Task AlertAsync(string title, string message, string ok = "확인");

    Task<bool> ConfirmAsync(string title, string message, string ok = "확인", string cancel = "취소");

    /// <summary>잠시 표시되는 알림 (토스트/스낵바).</summary>
    Task ToastAsync(string message);
}

/// <summary>네트워크 연결 상태 추상화.</summary>
public interface IConnectivityService
{
    bool IsConnected { get; }

    event EventHandler<bool>? ConnectivityChanged;
}

/// <summary>UI 스레드 실행 추상화.</summary>
public interface IMainThreadDispatcher
{
    Task InvokeAsync(Action action);
}
