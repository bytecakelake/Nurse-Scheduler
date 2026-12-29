using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NurseScheduler.ViewModels;

/// <summary>계산하는 동안의 대답: 취소(아무것도 바뀌지 않음), 지금 결과로 저장.</summary>
public enum RunningChoice
{
    None,
    Discard,
    SaveNow,
}

/// <summary>
/// 근무표를 만드는 중임을 보이는 대화상자. 단계, 지난 시간, 지금까지 찾은 근무표의 가장 큰 횟수 차이를 알리고
/// 취소(저장된 근무표는 그대로)와 지금 결과로 저장을 고르게 한다. 계산하는 동안에는 Esc로 닫을 수 없다.
/// </summary>
public sealed partial class RunningDialogViewModel : DialogContent
{
    private readonly Action<RunningChoice> _choose;
    private readonly DialogButton _saveNow;

    public RunningDialogViewModel(Action<RunningChoice> choose)
    {
        _choose = choose;
        Title = "근무표를 만드는 중입니다";
        var cancel = new DialogButton("생성 취소", DialogButtonKind.Normal, () => _choose(RunningChoice.Discard));
        _saveNow = new DialogButton("지금 결과로 저장", DialogButtonKind.Primary, () => _choose(RunningChoice.SaveNow), isEnabled: false);
        Buttons.Add(cancel);
        Buttons.Add(_saveNow);
        InitialFocus = cancel;
    }

    public override bool IsWide => false;

    public override bool CanEscape => false;

    /// <summary>규칙을 모두 지키는 근무표를 하나라도 찾았는지. 찾은 뒤에만 지금 결과로 저장할 수 있다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Phase))]
    [NotifyPropertyChangedFor(nameof(Best))]
    private bool _hasRoster;

    /// <summary>지금까지 찾은 근무표의 가장 큰 근무 횟수 차이(회).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Best))]
    private int _bestSpread;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Elapsed))]
    private double _seconds;

    public string Phase => HasRoster ? "더 공정한 근무표를 찾는 중" : "규칙을 지키는 첫 근무표를 찾는 중";

    public string Elapsed => $"{Seconds:0.0}초";

    public string Best => HasRoster ? $"지금까지 찾은 근무표: 근무 횟수 차이 최대 {BestSpread}회" : "아직 찾은 근무표가 없습니다";

    public override string? Description => $"{Phase}. {Elapsed}. {Best}";

    /// <summary>솔버가 근무표를 찾을 때마다 부른다.</summary>
    public void Found(int spread)
    {
        BestSpread = HasRoster ? Math.Min(BestSpread, spread) : spread;
        HasRoster = true;
        _saveNow.IsEnabled = true;
        OnPropertyChanged(nameof(Description));
    }

    public void Tick(double seconds)
    {
        Seconds = seconds;
        OnPropertyChanged(nameof(Description));
    }

    /// <summary>끝났거나 이미 대답했으면 버튼을 잠근다.</summary>
    public void Lock()
    {
        foreach (var button in Buttons)
        {
            button.IsEnabled = false;
        }
    }
}
