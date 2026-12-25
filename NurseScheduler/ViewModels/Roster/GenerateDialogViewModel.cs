using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;

namespace NurseScheduler.ViewModels;

/// <summary>생성하기 대화상자가 끝난 모양.</summary>
public enum GenerateChoice
{
    Cancel,
    Start,
    ExportFirst,
    ImportPrevious,
    GoStaff,
    GoWantedOff,
}

public enum GenerationCheckKind
{
    /// <summary>시작을 막는다.</summary>
    Blocking,

    /// <summary>알리기만 한다.</summary>
    Warning,
}

/// <summary>생성하기 전 확인 한 줄. <see cref="Fix"/>가 있으면 고칠 곳으로 가는 버튼이 붙는다.</summary>
public sealed record GenerationCheck(GenerationCheckKind Kind, string Title, string Detail, GenerateChoice? Fix, string? FixLabel)
{
    public bool IsBlocking => Kind == GenerationCheckKind.Blocking;

    public bool IsWarning => Kind == GenerationCheckKind.Warning;

    public bool HasFix => Fix is not null;
}

public sealed partial class NightPick : ObservableObject
{
    public NightPick(uint staffId, string name, bool isSelected)
    {
        StaffId = staffId;
        Name = name;
        _isSelected = isSelected;
    }

    public uint StaffId { get; }

    public string Name { get; }

    [RelayCommand]
    private void Toggle() => IsSelected = !IsSelected;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>선택한 이름 앞에 체크 표시를 붙여, 색만으로 구분하지 않게 한다.</summary>
    public string Label => IsSelected ? $"✓ {Name}" : Name;

    partial void OnIsSelectedChanged(bool value) => OnPropertyChanged(nameof(Label));
}

/// <summary>한 팀의 추가 밤 근무자 선택. 필요한 인원은 사전 점검과 같은 식(<c>RosterMath.AdditionalNightStaffNeeded</c>)으로 센다.</summary>
public sealed partial class NightGroup : ObservableObject
{
    public NightGroup(string teamName, int needed, IEnumerable<NightPick> members)
    {
        TeamName = teamName;
        Needed = needed;
        Members = new ObservableCollection<NightPick>(members);
    }

    public string TeamName { get; }

    public int Needed { get; }

    public ObservableCollection<NightPick> Members { get; }

    public bool HasMembers => Members.Count > 0;

    public int Chosen => Members.Count(m => m.IsSelected);

    public bool IsShort => Chosen < Needed;

    public string Summary => $"필요 {Needed}명 이상 · {Chosen}명 고름";

    public void Refresh()
    {
        OnPropertyChanged(nameof(Chosen));
        OnPropertyChanged(nameof(IsShort));
        OnPropertyChanged(nameof(Summary));
    }
}

/// <summary>공정성 수준 선택지 하나.</summary>
public sealed partial class FairnessOption : ObservableObject
{
    public FairnessOption(string text, FairnessEffort value, Action<FairnessEffort> select)
    {
        Text = text;
        Value = value;
        SelectCommand = new RelayCommand(() => select(value));
    }

    public ICommand SelectCommand { get; }

    public string Text { get; }

    public FairnessEffort Value { get; }

    [ObservableProperty]
    private bool _isOn;
}

/// <summary>
/// 생성하기 대화상자: 확인(팀 인원, 전월 근무표), 고르기(팀별 추가 밤 근무자, 이번만 쓰는 공정성 수준)를 한 번에 보인다.
/// 확인할 내용은 사전 점검이 정하고 여기서 규칙을 다시 만들지 않는다. 시작은 막는 항목이 있거나 필요한 추가 밤 근무자가 모자라면 누를 수 없다.
/// </summary>
public sealed class GenerateDialogViewModel : DialogContent<GenerateChoice>
{
    private readonly Action<uint, bool> _setNightChoice;
    private readonly DialogButton _start;

    public GenerateDialogViewModel(
        int month,
        bool replaces,
        Func<IReadOnlySet<uint>, IReadOnlyList<GenerationCheck>> evaluate,
        string okSummary,
        IReadOnlyList<NightGroup> nightGroups,
        FairnessEffort defaultFairness,
        Action<uint, bool> setNightChoice)
    {
        Replaces = replaces;
        _evaluate = evaluate;
        _checks = evaluate(nightGroups.SelectMany(g => g.Members).Where(m => m.IsSelected).Select(m => m.StaffId).ToHashSet());
        OkSummary = okSummary;
        NightGroups = nightGroups;
        _setNightChoice = setNightChoice;
        _month = month;
        UpdateTitle();

        FairnessOptions =
        [
            new FairnessOption("빠르게", FairnessEffort.Fast, SelectFairness),
            new FairnessOption("보통", FairnessEffort.Normal, SelectFairness),
            new FairnessOption("꼼꼼하게", FairnessEffort.Thorough, SelectFairness),
        ];
        SelectFairness(defaultFairness);

        foreach (var pick in nightGroups.SelectMany(g => g.Members))
        {
            // _start는 아래에서 만들어지며, 선택이 바뀌는 것은 그 뒤다.
            pick.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(NightPick.IsSelected))
                {
                    _setNightChoice(pick.StaffId, pick.IsSelected);
                    foreach (var group in nightGroups)
                    {
                        group.Refresh();
                    }

                    OnPropertyChanged(nameof(NightSummary));
                    OnPropertyChanged(nameof(NightIsShort));

                    // 고른 사람이 바뀌면 사전 점검을 다시 한다. 시작을 막는지는 점검이 정하고 여기서 규칙을 따로 만들지 않는다.
                    Checks = _evaluate(NightGroups.SelectMany(g => g.Members).Where(m => m.IsSelected).Select(m => m.StaffId).ToHashSet());
                    UpdateTitle();
                    _start!.IsEnabled = CanStart;
                }
            };
        }

        ExportFirstCommand = new RelayCommand(() => Complete(GenerateChoice.ExportFirst));
        FixCommand = new RelayCommand<GenerationCheck>(check =>
        {
            if (check?.Fix is { } fix)
            {
                Complete(fix);
            }
        });
        var cancel = new DialogButton("취소", DialogButtonKind.Normal, () => Complete(GenerateChoice.Cancel));
        _start = new DialogButton(replaces ? "삭제하고 재생성" : "생성 시작", DialogButtonKind.Primary, () => Complete(GenerateChoice.Start), CanStart);
        Buttons.Add(cancel);
        Buttons.Add(_start);
    }

    protected override GenerateChoice CancelResult => GenerateChoice.Cancel;

    /// <summary>지금 근무표가 있어 새 결과로 바뀐다.</summary>
    public bool Replaces { get; }

    private readonly Func<IReadOnlySet<uint>, IReadOnlyList<GenerationCheck>> _evaluate;
    private readonly int _month;
    private IReadOnlyList<GenerationCheck> _checks;

    public IReadOnlyList<GenerationCheck> Checks
    {
        get => _checks;
        private set
        {
            _checks = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasChecks));
            OnPropertyChanged(nameof(Description));
        }
    }

    public bool HasChecks => Checks.Count > 0;

    private void UpdateTitle() =>
        Title = Checks.Any(c => c.IsBlocking) ? $"{_month}월 근무표를 생성할 수 없습니다" : $"{_month}월 근무표 {(Replaces ? "재생성하기" : "생성하기")}";

    /// <summary>이상 없는 항목(직원 수, 희망 휴무 수, 전월 근무표).</summary>
    public string OkSummary { get; }

    public IReadOnlyList<NightGroup> NightGroups { get; }

    public IReadOnlyList<FairnessOption> FairnessOptions { get; }

    /// <summary>이번 만들기에만 쓰는 공정성 수준. 열 때마다 저장된 기본값에서 시작한다.</summary>
    public FairnessEffort Fairness => FairnessOptions.First(o => o.IsOn).Value;

    public string NightSummary => $"{NightGroups.Sum(g => g.Needed)}명 이상 필요 · {NightGroups.Sum(g => g.Chosen)}명 고름";

    public bool NightIsShort => NightGroups.Any(g => g.IsShort);

    public bool CanStart => !Checks.Any(c => c.IsBlocking);

    public void SelectFairness(FairnessEffort value)
    {
        foreach (var option in FairnessOptions)
        {
            option.IsOn = option.Value == value;
        }

        OnPropertyChanged(nameof(Fairness));
    }

    /// <summary>시작 버튼을 누른 것과 같다. 막혀 있으면 아무 일도 없다.</summary>
    public void Start() => _start.Invoke();

    /// <summary>"먼저 내보내기": 새 근무표로 바뀌기 전에 지금 근무표를 내보낸다.</summary>
    public ICommand ExportFirstCommand { get; }

    /// <summary>확인 항목의 고칠 곳으로 가는 버튼.</summary>
    public ICommand FixCommand { get; }

    public override string? Description => Checks.Count == 0 ? null : string.Join(" ", Checks.Select(c => $"{c.Title} {c.Detail}"));
}
