using System;
using System.ComponentModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 설정 화면의 "생성" 항목: 공정성 수준 기본값과, 고급의 CPU 코어, 난수 시드, 계산량.
/// 고르는 값은 저장된 설정(<see cref="SettingsViewModel.Current"/>)에서 읽으므로, 저장하지 못하면 고른 것이 지금 쓰는 값으로 돌아온다.
/// "직접 정하기"를 고르면 곧바로 쓸 수 있는 시작값을 저장하고 숫자 입력칸을 보이며, 입력은 범위를 확인한 뒤에 저장한다.
/// </summary>
public partial class GenerationSettingsViewModel : ViewModelBase
{
    /// <summary>"고정"을 처음 고를 때의 시드.</summary>
    public const int StartSeed = 1;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly SettingsViewModel _settings;

    public GenerationSettingsViewModel(SettingsViewModel settings)
    {
        _settings = settings;
        Workers = new SettingEntryViewModel("CPU 코어 수", () => _settings.Workers?.ToString(Invariant) ?? string.Empty, ApplyWorkers);
        Seed = new SettingEntryViewModel("난수 시드", () => _settings.FixedSeed?.ToString(Invariant) ?? string.Empty, ApplySeed);
        Budget = new SettingEntryViewModel("계산량", () => _settings.FairnessBudget?.ToString("R", Invariant) ?? string.Empty, ApplyBudget);
        _settings.PropertyChanged += SettingsChanged;
    }

    public SettingEntryViewModel Workers { get; }

    public SettingEntryViewModel Seed { get; }

    public SettingEntryViewModel Budget { get; }

    /// <summary>공정성 수준 기본값의 선택(0 빠르게, 1 보통, 2 꼼꼼하게).</summary>
    public int FairnessIndex
    {
        get => (int)_settings.DefaultFairness - 1;
        set
        {
            if (value is >= 0 and <= 2)
            {
                _settings.SetDefaultFairness((FairnessEffort)(value + 1));
            }

            OnPropertyChanged();
        }
    }

    /// <summary>CPU 코어의 선택(0 자동, 1 직접 정하기).</summary>
    public int WorkersChoice
    {
        get => _settings.Workers is null ? 0 : 1;
        set
        {
            if (value == 0)
            {
                _settings.SetWorkers(null);
            }
            else if (value == 1 && _settings.Workers is null)
            {
                _settings.SetWorkers(Math.Min(CpSatSolverSettings.ResolveWorkerCount(_settings.MaxWorkers), _settings.MaxWorkers));
            }

            OnPropertyChanged();
        }
    }

    /// <summary>난수 시드의 선택(0 매번 다르게, 1 고정).</summary>
    public int SeedChoice
    {
        get => _settings.FixedSeed is null ? 0 : 1;
        set
        {
            if (value == 0)
            {
                _settings.SetFixedSeed(null);
            }
            else if (value == 1 && _settings.FixedSeed is null)
            {
                _settings.SetFixedSeed(StartSeed);
            }

            OnPropertyChanged();
        }
    }

    /// <summary>계산량의 선택(0 기본값, 1 직접 정하기).</summary>
    public int BudgetChoice
    {
        get => _settings.FairnessBudget is null ? 0 : 1;
        set
        {
            if (value == 0)
            {
                _settings.SetFairnessBudget(null);
            }
            else if (value == 1 && _settings.FairnessBudget is null)
            {
                _settings.SetFairnessBudget(CpSatSolverSettings.FairnessBudget(_settings.DefaultFairness));
            }

            OnPropertyChanged();
        }
    }

    /// <summary>휴무 기준 완화의 선택(0 대화상자에서 켤 때만, 1 자동).</summary>
    public int RelaxationModeIndex
    {
        get => (int)_settings.RelaxationMode;
        set
        {
            if (Enum.IsDefined((RelaxationMode)value))
            {
                _settings.SetRelaxationMode((RelaxationMode)value);
            }

            OnPropertyChanged();
        }
    }

    /// <summary>먼저 쓸 완화의 선택(0 휴무 줄이기, 1 연속 근무일 늘리기, 2 M 없애기). 나머지는 이 순서로 뒤따른다.</summary>
    public int RelaxFirstIndex
    {
        get => _settings.RelaxFirst switch { RelaxationKind.ConsecutiveDays => 1, RelaxationKind.MidRemoval => 2, _ => 0 };
        set
        {
            if (value is >= 0 and <= 2)
            {
                _settings.SetRelaxFirst(value switch { 1 => RelaxationKind.ConsecutiveDays, 2 => RelaxationKind.MidRemoval, _ => RelaxationKind.OffDayDeviation });
            }

            OnPropertyChanged();
        }
    }

    /// <summary>휴무 줄이기 한도의 선택(0 1일, 1 2일, 2 3일).</summary>
    public int RelaxLimitIndex
    {
        get => _settings.RelaxOffDayLimit - RelaxationOptions.MinOffDayLimit;
        set
        {
            if (value >= 0 && value <= RelaxationOptions.MaxOffDayLimit - RelaxationOptions.MinOffDayLimit)
            {
                _settings.SetRelaxOffDayLimit(value + RelaxationOptions.MinOffDayLimit);
            }

            OnPropertyChanged();
        }
    }

    public bool IsWorkersOwn => _settings.Workers is not null;

    public bool IsSeedFixed => _settings.FixedSeed is not null;

    public bool IsBudgetOwn => _settings.FairnessBudget is not null;

    /// <summary>CPU 코어를 직접 정할 때의 범위 안내.</summary>
    public string WorkersRange => $"1에서 {_settings.MaxWorkers} 사이";

    /// <summary>계산량이 무엇이고 어떻게 정하는지 풀어 쓴 설명.</summary>
    public string BudgetHelp =>
        $"공정성을 다듬는 데 쓰는 계산의 양입니다. 클수록 더 공정한 근무표를 찾지만 오래 걸립니다. " +
        $"기본값은 빠르게 {Number(CpSatSolverSettings.FairnessBudget(FairnessEffort.Fast))}, 보통 {Number(CpSatSolverSettings.FairnessBudget(FairnessEffort.Normal))}, " +
        $"꼼꼼하게 {Number(CpSatSolverSettings.FairnessBudget(FairnessEffort.Thorough))}이고, 직접 정하면 {BudgetRange} 안에서 모든 수준에 같이 적용됩니다. " +
        "시간이 아니라 계산한 양이라서, 느린 PC는 더 오래 걸릴 뿐 결과의 공정성은 같습니다.";

    private static string BudgetRange =>
        $"{Number(CpSatSolverSettings.MinFairnessBudget)}에서 {Number(CpSatSolverSettings.MaxFairnessBudget)} 사이";

    /// <summary>공정성 수준 기본값, CPU 코어, 난수 시드, 계산량, 휴무 기준 완화 세 가지를 한 번에 기본값으로 되돌린다. 표 밀도와 근무 색상은 그대로다.</summary>
    [RelayCommand]
    private void Reset()
    {
        _settings.ResetGenerationCommand.Execute(null);
        Workers.Refresh();
        Seed.Refresh();
        Budget.Refresh();
    }

    /// <summary>화면에 들어오거나 항목을 옮길 때 입력칸의 입력과 오류를 지금 쓰는 값으로 되돌린다.</summary>
    public void Refresh()
    {
        Workers.Refresh();
        Seed.Refresh();
        Budget.Refresh();
    }

    // 저장된 설정이 바뀌면 고른 것을 다시 읽는다. 다른 입력칸에 쓰던 입력은 건드리지 않는다.
    private void SettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SettingsViewModel.Current))
        {
            return;
        }

        OnPropertyChanged(nameof(FairnessIndex));
        OnPropertyChanged(nameof(WorkersChoice));
        OnPropertyChanged(nameof(SeedChoice));
        OnPropertyChanged(nameof(BudgetChoice));
        OnPropertyChanged(nameof(RelaxationModeIndex));
        OnPropertyChanged(nameof(RelaxFirstIndex));
        OnPropertyChanged(nameof(RelaxLimitIndex));
        OnPropertyChanged(nameof(IsWorkersOwn));
        OnPropertyChanged(nameof(IsSeedFixed));
        OnPropertyChanged(nameof(IsBudgetOwn));
        RefreshIdle(Workers);
        RefreshIdle(Seed);
        RefreshIdle(Budget);
    }

    private static void RefreshIdle(SettingEntryViewModel entry)
    {
        if (!entry.HasError)
        {
            entry.Refresh();
        }
    }

    private string? ApplyWorkers(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, Invariant, out int workers) ||
            CpSatSolverSettings.Validate(new GenerationOptions { Workers = workers }, _settings.MaxWorkers).Count > 0)
        {
            return $"{WorkersRange}의 정수를 입력해 주세요.";
        }

        _settings.SetWorkers(workers);
        return null;
    }

    private string? ApplySeed(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, Invariant, out int seed))
        {
            return $"{int.MinValue.ToString("N0", Invariant)}에서 {int.MaxValue.ToString("N0", Invariant)} 사이의 정수를 입력해 주세요.";
        }

        _settings.SetFixedSeed(seed);
        return null;
    }

    private string? ApplyBudget(string text)
    {
        if (!double.TryParse(text.Trim(), NumberStyles.Float, Invariant, out double budget) ||
            CpSatSolverSettings.Validate(new GenerationOptions { FairnessBudget = budget }, _settings.MaxWorkers).Count > 0)
        {
            return $"{BudgetRange}의 숫자를 입력해 주세요.";
        }

        _settings.SetFairnessBudget(budget);
        return null;
    }

    private static string Number(double value) => value.ToString("0.##", Invariant);
}
