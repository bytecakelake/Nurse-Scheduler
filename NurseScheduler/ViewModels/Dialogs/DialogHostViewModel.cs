using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 창 안에 띄우는 대화상자 하나. 뒤 화면과 위쪽 메뉴를 막고, 한 번에 하나만 보인다.
/// 근무표 만들기처럼 이어지는 단계는 같은 자리에서 내용만 바꿔 끼운다.
/// </summary>
public sealed partial class DialogHostViewModel : ObservableObject
{
    public const double WideWidth = 816;
    public const double NarrowWidth = 608;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOpen))]
    [NotifyPropertyChangedFor(nameof(Width))]
    private DialogContent? _current;

    public bool IsOpen => Current is not null;

    public double Width => Current is { IsWide: false } ? NarrowWidth : WideWidth;

    /// <summary>내용을 띄운다. 이미 떠 있으면 그 자리에서 바꾼다.</summary>
    public void Show(DialogContent content) => Current = content;

    /// <summary>그 내용이 떠 있으면 닫는다. 이미 다른 내용으로 바뀌었으면 건드리지 않는다.</summary>
    public void Close(DialogContent content)
    {
        if (ReferenceEquals(Current, content))
        {
            Current = null;
        }
    }

    [RelayCommand]
    private void Escape()
    {
        if (Current is { CanEscape: true } content)
        {
            content.Cancel();
        }
    }
}
