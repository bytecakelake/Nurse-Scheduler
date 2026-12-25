using System;
using System.Collections.ObjectModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NurseScheduler.ViewModels;

/// <summary>대화상자 아래 버튼의 모양.</summary>
public enum DialogButtonKind
{
    Normal,
    Primary,
    Danger,
}

/// <summary>대화상자 아래의 버튼 하나. 아래 줄은 내용이 길어도 언제나 보인다.</summary>
public sealed partial class DialogButton : ObservableObject
{
    private readonly Action _invoke;
    private readonly RelayCommand _command;

    public DialogButton(string text, DialogButtonKind kind, Action invoke, bool isEnabled = true)
    {
        _text = text;
        _isEnabled = isEnabled;
        Kind = kind;
        _invoke = invoke;
        _command = new RelayCommand(() => _invoke(), () => IsEnabled);
    }

    public DialogButtonKind Kind { get; }

    public bool IsPrimary => Kind == DialogButtonKind.Primary;

    public bool IsDanger => Kind == DialogButtonKind.Danger;

    public ICommand Command => _command;

    [ObservableProperty]
    private string _text;

    [ObservableProperty]
    private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value) => _command.NotifyCanExecuteChanged();

    public void Invoke()
    {
        if (IsEnabled)
        {
            _invoke();
        }
    }
}

/// <summary>
/// <see cref="DialogHostViewModel"/>에 띄우는 내용 하나. 제목, 가운데 내용(화면이 형식에 맞는 서식으로 보임), 아래 버튼을 담는다.
/// 너비는 816(기본)과 608(짧은 질문) 두 가지뿐이다.
/// </summary>
public abstract partial class DialogContent : ObservableObject
{
    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>true면 너비 816, false면 608.</summary>
    public virtual bool IsWide => true;

    /// <summary>Esc로 닫을 수 있는지. 계산하는 동안처럼 바쁠 때는 false다.</summary>
    public virtual bool CanEscape => true;

    public ObservableCollection<DialogButton> Buttons { get; } = [];

    /// <summary>열릴 때 포커스를 받는 버튼. 없으면 누를 수 있는 첫 주요 버튼, 그것도 없으면 첫 버튼이다.</summary>
    public DialogButton? InitialFocus { get; protected set; }

    /// <summary>true면 열릴 때 아래 버튼이 아니라 내용의 첫 입력칸에 포커스를 둔다(고르는 칸이 하나뿐인 질문).</summary>
    public virtual bool FocusesInput => false;

    /// <summary>낭독기가 제목과 함께 읽는 설명.</summary>
    public virtual string? Description => null;

    /// <summary>Esc의 동작. 보통 취소다.</summary>
    public virtual void Cancel()
    {
    }
}

/// <summary>
/// 결과를 돌려주는 대화상자 내용. 흐름이 <see cref="Result"/>를 기다리고, 버튼이 <see cref="Complete"/>로 대답한다.
/// Esc는 <see cref="CancelResult"/>로 대답한다.
/// </summary>
public abstract class DialogContent<TResult> : DialogContent
{
    private readonly System.Threading.Tasks.TaskCompletionSource<TResult> _result = new();

    public System.Threading.Tasks.Task<TResult> Result => _result.Task;

    /// <summary>Esc나 창 닫기로 취소했을 때의 결과.</summary>
    protected abstract TResult CancelResult { get; }

    protected void Complete(TResult result) => _result.TrySetResult(result);

    public override void Cancel() => Complete(CancelResult);
}
