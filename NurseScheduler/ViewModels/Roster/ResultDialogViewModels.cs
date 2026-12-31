using System;
using System.Collections.Generic;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NurseScheduler.ViewModels;

public enum FailureChoice
{
    Close,
    GoStaff,
    GoWantedOff,
    GoNightStaff,
}

/// <summary>
/// 근무표를 만들지 못했을 때의 이유. 사람과 날짜로 알리는 원인 목록과, 고칠 수 있는 곳으로 가는 버튼을 보인다.
/// 저장된 근무표는 그대로다.
/// </summary>
public sealed class GenerationFailedDialogViewModel : DialogContent<FailureChoice>
{
    public GenerationFailedDialogViewModel(int month, string message, IReadOnlyList<string> causes, bool savedRosterKept, string hint = "")
    {
        Title = $"{month}월 근무표를 만들지 못했습니다";
        Message = message;
        Causes = causes;
        Hint = hint;
        KeptText = savedRosterKept ? $"{month}월에 저장된 근무표는 그대로 있습니다." : string.Empty;
        Buttons.Add(new DialogButton("직원으로", DialogButtonKind.Normal, () => Complete(FailureChoice.GoStaff)));
        Buttons.Add(new DialogButton("희망 휴무로", DialogButtonKind.Normal, () => Complete(FailureChoice.GoWantedOff)));
        Buttons.Add(new DialogButton("추가 밤 근무자 고르기", DialogButtonKind.Normal, () => Complete(FailureChoice.GoNightStaff)));
        var close = new DialogButton("닫기", DialogButtonKind.Primary, () => Complete(FailureChoice.Close));
        Buttons.Add(close);
        InitialFocus = close;
    }

    protected override FailureChoice CancelResult => FailureChoice.Close;

    public string Message { get; }

    public IReadOnlyList<string> Causes { get; }

    public bool HasCauses => Causes.Count > 0;

    /// <summary>원인에 맞춰 다음에 할 일을 알리는 말(없으면 빈 글).</summary>
    public string Hint { get; }

    public bool HasHint => Hint.Length > 0;

    public string KeptText { get; }

    public bool HasKeptText => KeptText.Length > 0;

    public override string? Description => string.Join(" ", new[] { Message }.Concat(Causes).Concat(HasHint ? [Hint] : []));
}

public enum SaveChoice
{
    Retry,
    Discard,
}

/// <summary>
/// 만든 근무표를 저장하지 못했다. 결과는 메모리에 남아 있고, 다시 저장하거나 버릴 수 있다. 어느 쪽도 고르지 않고 닫을 수 없다(Esc도 막는다).
/// 창을 닫으려 하면 결과가 사라진다고 한 번 더 묻는다.
/// </summary>
public sealed partial class SaveFailedDialogViewModel : DialogContent
{
    private System.Threading.Tasks.TaskCompletionSource<SaveChoice> _answer = new();

    /// <summary>다음 대답. 다시 저장하다 또 실패하면 같은 대화상자에서 새로 기다린다.</summary>
    public System.Threading.Tasks.Task<SaveChoice> Result => _answer.Task;

    private void Complete(SaveChoice choice) => _answer.TrySetResult(choice);

    public override void Cancel() => Complete(SaveChoice.Retry);

    /// <summary>다시 저장했지만 또 실패했다. 이유를 바꿔 보이고 다음 대답을 기다린다.</summary>
    public void Retry(string cause)
    {
        _answer = new();
        Failed(cause);
    }

    private readonly Action _closeApp;
    private readonly DialogButton _retry;
    private readonly DialogButton _discard;
    private readonly DialogButton _back;
    private readonly DialogButton _discardAndClose;

    public SaveFailedDialogViewModel(string cause, bool savedRosterKept, Action closeApp)
    {
        _closeApp = closeApp;
        Title = "근무표를 저장하지 못했습니다";
        Cause = cause;
        Explanation = savedRosterKept
            ? "만든 결과는 아직 남아 있어 처음부터 다시 만들지 않아도 됩니다. 이전 근무표도 그대로 있습니다."
            : "만든 결과는 아직 남아 있어 처음부터 다시 만들지 않아도 됩니다.";
        _discard = new DialogButton("결과 버리기", DialogButtonKind.Normal, () => Complete(SaveChoice.Discard));
        _retry = new DialogButton("다시 저장", DialogButtonKind.Primary, () => Complete(SaveChoice.Retry));
        _back = new DialogButton("돌아가기", DialogButtonKind.Normal, () => IsClosing = false);
        _discardAndClose = new DialogButton("버리고 닫기", DialogButtonKind.Danger, () =>
        {
            Complete(SaveChoice.Discard);
            _closeApp();
        });
        ShowButtons();
        InitialFocus = _retry;
    }

    public override bool IsWide => false;

    public override bool CanEscape => false;

    /// <summary>저장하지 못한 이유(화면용 문구).</summary>
    [ObservableProperty]
    private string _cause;

    public string Explanation { get; }

    /// <summary>창을 닫으려 해서 결과가 사라져도 되는지 묻는 중.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotClosing))]
    private bool _isClosing;

    public bool IsNotClosing => !IsClosing;

    public string ClosingText => "창을 닫으면 만든 결과가 사라집니다. 그래도 닫을까요?";

    public override string? Description => IsClosing ? ClosingText : $"{Cause} {Explanation}";

    partial void OnIsClosingChanged(bool value)
    {
        ShowButtons();
        OnPropertyChanged(nameof(Description));
        InitialFocus = value ? _back : _retry;
    }

    /// <summary>창을 닫으려 할 때 부른다. 결과를 버려도 되는지 한 번 더 묻는다.</summary>
    public void AskBeforeClosing() => IsClosing = true;

    /// <summary>다시 저장하다 또 실패했을 때 이유를 바꿔 보인다.</summary>
    public void Failed(string cause)
    {
        Cause = cause;
        OnPropertyChanged(nameof(Description));
    }

    private void ShowButtons()
    {
        Buttons.Clear();
        if (IsClosing)
        {
            Buttons.Add(_back);
            Buttons.Add(_discardAndClose);
        }
        else
        {
            Buttons.Add(_discard);
            Buttons.Add(_retry);
        }
    }
}

/// <summary>화면에 알릴 안내 하나를 확인 버튼과 함께 보이는 대화상자. 오류를 놓치지 않게 한다.</summary>
public sealed class NoticeDialogViewModel : DialogContent<bool>
{
    public NoticeDialogViewModel(string title, string message)
    {
        Title = title;
        Message = message;
        var ok = new DialogButton("확인", DialogButtonKind.Primary, () => Complete(true));
        Buttons.Add(ok);
        InitialFocus = ok;
    }

    public override bool IsWide => false;

    protected override bool CancelResult => true;

    public string Message { get; }

    public override string? Description => Message;
}
