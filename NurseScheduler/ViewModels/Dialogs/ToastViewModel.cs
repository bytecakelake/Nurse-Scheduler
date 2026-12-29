using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NurseScheduler.ViewModels;

/// <summary>알림에 붙는 버튼. 누르면 동작을 하고 알림을 닫는다.</summary>
public sealed class ToastAction
{
    public ToastAction(string text, Action invoke, ToastViewModel toast)
    {
        Text = text;
        Command = new RelayCommand(() =>
        {
            toast.Dismiss();
            invoke();
        });
    }

    public string Text { get; }

    public ICommand Command { get; }
}

/// <summary>
/// 화면 아래 가운데에 잠깐 보이는 알림 하나. 버튼이 없으면 5초, 있으면 10초 뒤에 사라지고, 언제든 닫을 수 있다.
/// 새 알림은 이전 알림 자리에 바꿔 보인다. 시간은 화면이 재므로 이 클래스는 <see cref="Seconds"/>만 알려 준다.
/// 낭독기는 알림을 공손하게(하던 낭독을 끊지 않고) 읽는다.
/// </summary>
public sealed partial class ToastViewModel : ObservableObject
{
    public const double PlainSeconds = 5;
    public const double ActionSeconds = 10;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _text = string.Empty;

    /// <summary>알림을 새로 띄울 때마다 늘어난다. 화면은 이 값이 바뀌면 사라질 시간을 다시 잰다.</summary>
    [ObservableProperty]
    private int _version;

    public ObservableCollection<ToastAction> Actions { get; } = [];

    /// <summary>사라지기까지의 시간(초).</summary>
    public double Seconds => Actions.Count > 0 ? ActionSeconds : PlainSeconds;

    /// <summary>알림을 띄운다. <paramref name="actions"/>는 이름과 동작의 쌍이다.</summary>
    public void Show(string text, params (string Text, Action Invoke)[] actions)
    {
        Actions.Clear();
        foreach (var (label, invoke) in actions)
        {
            Actions.Add(new ToastAction(label, invoke, this));
        }

        Text = text;
        IsOpen = true;
        Version++;
        OnPropertyChanged(nameof(Seconds));
    }

    [RelayCommand]
    public void Dismiss() => IsOpen = false;
}
