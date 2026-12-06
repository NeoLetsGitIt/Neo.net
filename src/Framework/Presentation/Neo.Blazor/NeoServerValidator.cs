using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Neo.Core.Results;

namespace Neo.Blazor;

/// <summary>
/// 서비스 계층 검증 오류(Error.Details)를 EditForm 의 필드별 메시지로 표시한다.
/// 사용자가 해당 필드를 고치면 그 필드의 서버 오류는 지워진다.
/// <code>
/// &lt;EditForm Model="model" OnValidSubmit="SaveAsync"&gt;
///     &lt;NeoServerValidator Error="LastError" /&gt;
///     &lt;InputText @bind-Value="model.Name" /&gt; &lt;ValidationMessage For="() =&gt; model.Name" /&gt;
/// </code>
/// </summary>
public sealed class NeoServerValidator : ComponentBase, IDisposable
{
    private ValidationMessageStore? _store;
    private EditContext? _subscribedContext;
    private Error? _applied;

    [CascadingParameter]
    private EditContext? CurrentEditContext { get; set; }

    [Parameter]
    public Error? Error { get; set; }

    protected override void OnParametersSet()
    {
        if (CurrentEditContext is null)
            throw new InvalidOperationException($"{nameof(NeoServerValidator)} 는 EditForm 안에서 사용해야 합니다.");

        if (!ReferenceEquals(CurrentEditContext, _subscribedContext))
        {
            Unsubscribe();
            _subscribedContext = CurrentEditContext;
            _store = new ValidationMessageStore(CurrentEditContext);
            CurrentEditContext.OnFieldChanged += OnFieldChanged;
            CurrentEditContext.OnValidationRequested += OnValidationRequested;
            _applied = null;
        }

        if (ReferenceEquals(Error, _applied)) return;
        _applied = Error;
        _store!.Clear();

        if (Error?.Details is { Count: > 0 } details)
        {
            foreach (var (field, messages) in details)
            {
                var identifier = string.IsNullOrEmpty(field)
                    ? new FieldIdentifier(CurrentEditContext.Model, string.Empty)
                    : CurrentEditContext.Field(field);
                _store.Add(identifier, messages);
            }
        }

        CurrentEditContext.NotifyValidationStateChanged();
    }

    private void OnFieldChanged(object? sender, FieldChangedEventArgs e)
    {
        _store?.Clear(e.FieldIdentifier);
        _subscribedContext?.NotifyValidationStateChanged();
    }

    private void OnValidationRequested(object? sender, ValidationRequestedEventArgs e) => _store?.Clear();

    private void Unsubscribe()
    {
        if (_subscribedContext is null) return;
        _subscribedContext.OnFieldChanged -= OnFieldChanged;
        _subscribedContext.OnValidationRequested -= OnValidationRequested;
    }

    public void Dispose() => Unsubscribe();
}
