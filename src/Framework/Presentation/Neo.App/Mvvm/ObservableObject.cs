using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Neo.App.Mvvm;

/// <summary>INotifyPropertyChanged 기본 구현. 모든 ViewModel/바인딩 모델의 기반.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>값이 바뀌었을 때만 필드를 갱신하고 변경 알림을 보낸다.</summary>
    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    /// <inheritdoc cref="SetProperty{T}(ref T, T, string?)"/>
    protected bool SetProperty<T>(ref T field, T value, Action onChanged, [CallerMemberName] string? propertyName = null)
    {
        if (!SetProperty(ref field, value, propertyName)) return false;
        onChanged();
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
