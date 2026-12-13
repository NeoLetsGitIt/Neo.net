using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Neo.Core.Results;
using Neo.Web.Security;

namespace Neo.Blazor;

/// <summary>
/// Blazor 화면 컴포넌트 기반 클래스.
///
/// Blazor Server 는 회로(브라우저 탭)가 살아 있는 동안 DI 스코프가 유지되므로, 스코프 서비스(DbContext 등)를
/// 그대로 주입하면 오래된 데이터·동시성 오류가 생긴다. 이 클래스는 서비스 호출마다 새 스코프를 만들고
/// 로그인 사용자를 그 스코프의 ICurrentUser 로 전달한다.
/// <code>
/// var result = await Use&lt;IHeroService&gt;().RunAsync(s =&gt; s.CreateAsync(model));
/// </code>
/// RunAsync 는 IsBusy, ErrorMessage, LastError(필드별 오류 → NeoServerValidator)를 자동으로 관리한다.
/// </summary>
public abstract class NeoComponentBase : ComponentBase
{
    [Inject]
    private IServiceScopeFactory ScopeFactory { get; set; } = default!;

    [CascadingParameter]
    private Task<AuthenticationState>? AuthenticationStateTask { get; set; }

    protected bool IsBusy { get; private set; }

    protected string? ErrorMessage { get; set; }

    /// <summary>마지막 실패 오류. EditForm 안의 &lt;NeoServerValidator Error="LastError" /&gt; 에 넘긴다.</summary>
    protected Error? LastError { get; private set; }

    protected ServiceInvoker<TService> Use<TService>() where TService : notnull => new(this);

    protected void ClearError()
    {
        ErrorMessage = null;
        LastError = null;
    }

    internal async Task<TResult> InScopeAsync<TService, TResult>(Func<TService, Task<TResult>> action) where TService : notnull
    {
        await using var scope = ScopeFactory.CreateAsyncScope();
        if (AuthenticationStateTask is not null && scope.ServiceProvider.GetService<CurrentPrincipalAccessor>() is { } accessor)
            accessor.Principal = (await AuthenticationStateTask).User;

        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    internal async Task<TResult> TrackAsync<TResult>(Func<Task<TResult>> action) where TResult : Result
    {
        IsBusy = true;
        ClearError();
        StateHasChanged();
        try
        {
            var result = await action();
            if (result.IsFailure)
            {
                LastError = result.Error;
                ErrorMessage = result.Error.Message;
            }

            return result;
        }
        finally
        {
            IsBusy = false;
            StateHasChanged();
        }
    }

    /// <summary>서비스 호출 도우미 (형식 유추를 위해 구조체로 분리).</summary>
    protected readonly struct ServiceInvoker<TService> where TService : notnull
    {
        private readonly NeoComponentBase _component;

        internal ServiceInvoker(NeoComponentBase component) => _component = component;

        /// <summary>상태(IsBusy/오류)를 관리하며 호출한다 — 저장·삭제 같은 사용자 동작용.</summary>
        public Task<Result<T>> RunAsync<T>(Func<TService, Task<Result<T>>> action)
        {
            var c = _component;
            return c.TrackAsync(() => c.InScopeAsync(action));
        }

        /// <inheritdoc cref="RunAsync{T}(Func{TService, Task{Result{T}}})"/>
        public Task<Result> RunAsync(Func<TService, Task<Result>> action)
        {
            var c = _component;
            return c.TrackAsync(() => c.InScopeAsync(action));
        }

        /// <summary>상태 표시 없이 조회만 한다 — 화면 초기 로딩용.</summary>
        public Task<T> GetAsync<T>(Func<TService, Task<T>> action) => _component.InScopeAsync(action);
    }
}
