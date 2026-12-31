using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Logging;
using NurseScheduler.Services.Scheduler;
using NurseScheduler.ViewModels.Errors;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 앱 설정(표 밀도, 공정성 기본값, 고급 만들기 설정)의 하나뿐인 현재 값. 바꾸면 곧바로 SQLite에 저장하고 <see cref="Current"/>도 바뀌어,
/// 근무표 만들기는 시작할 때마다 이 값을 읽고 표 밀도는 변경 알림으로 화면이 따라간다. 저장하지 못했거나 범위를 벗어난 값은 저장하지 않고
/// <see cref="Current"/>를 그대로 둔다. 데이터베이스는 UI 스레드에서만 읽고 쓴다.
/// </summary>
public partial class SettingsViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;
    private readonly DiagnosticLog _log;
    private readonly int _processorCount;

    /// <param name="processorCount">CPU 작업 수의 범위를 정하는 코어 수. 없으면 이 PC의 코어 수.</param>
    public SettingsViewModel(DatabaseService databaseService, DiagnosticLog? log = null, int? processorCount = null)
    {
        _databaseService = databaseService;
        _log = log ?? DiagnosticLog.Off;
        _processorCount = processorCount ?? Environment.ProcessorCount;
        _current = AppSettings.FromStored(databaseService.GetSettings(), _processorCount);
    }

    /// <summary>저장된 설정. 지금 앱이 쓰는 값이다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TableDensity))]
    [NotifyPropertyChangedFor(nameof(DefaultFairness))]
    [NotifyPropertyChangedFor(nameof(Workers))]
    [NotifyPropertyChangedFor(nameof(FixedSeed))]
    [NotifyPropertyChangedFor(nameof(FairnessBudget))]
    [NotifyPropertyChangedFor(nameof(RelaxationMode))]
    [NotifyPropertyChangedFor(nameof(RelaxFirst))]
    [NotifyPropertyChangedFor(nameof(RelaxOffDayLimit))]
    private AppSettings _current;

    public TableDensity TableDensity => Current.TableDensity;

    public FairnessEffort DefaultFairness => Current.DefaultFairness;

    /// <summary>CPU 작업 수. null이면 자동.</summary>
    public int? Workers => Current.Workers;

    /// <summary>고정 시드. null이면 만들 때마다 새로 정한다.</summary>
    public int? FixedSeed => Current.FixedSeed;

    /// <summary>공정성 계산량. null이면 공정성 단계의 기본값.</summary>
    public double? FairnessBudget => Current.FairnessBudget;

    /// <summary>휴무 기준 완화를 언제 허락하는지.</summary>
    public RelaxationMode RelaxationMode => Current.RelaxationMode;

    /// <summary>완화가 필요할 때 먼저 쓸 완화.</summary>
    public RelaxationKind RelaxFirst => Current.RelaxFirst;

    /// <summary>휴무 줄이기 한도(일).</summary>
    public int RelaxOffDayLimit => Current.RelaxOffDayLimit;

    /// <summary>CPU 작업 수로 정할 수 있는 가장 큰 값.</summary>
    public int MaxWorkers => _processorCount;

    public double MinFairnessBudget => CpSatSolverSettings.MinFairnessBudget;

    public double MaxFairnessBudget => CpSatSolverSettings.MaxFairnessBudget;

    /// <summary>마지막으로 저장하지 못한 이유. 없으면 빈 문자열이다. 다음에 저장에 성공하면 지운다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    public bool HasError => ErrorMessage.Length > 0;

    public void ClearError() => ErrorMessage = string.Empty;

    public bool SetTableDensity(TableDensity value) =>
        !Enum.IsDefined(value)
            ? Fail(SettingsErrors.InvalidValue(AppSettings.TableDensityName, [$"알 수 없는 표 밀도입니다({(int)value})."]))
            : Save(AppSettings.TableDensityName, Current with { TableDensity = value });

    /// <summary>기본값을 바꾼다. 만들 때 이번에만 고른 단계(<see cref="RosterViewModel.OneTimeFairness"/>)는 이 값을 바꾸지 않는다.</summary>
    public bool SetDefaultFairness(FairnessEffort value) =>
        Save(AppSettings.DefaultFairnessName, Current with { DefaultFairness = value }, new GenerationOptions { FairnessEffort = value });

    /// <param name="value">CPU 작업 수. null이면 자동.</param>
    public bool SetWorkers(int? value) =>
        Save(AppSettings.WorkersName, Current with { Workers = value }, new GenerationOptions { Workers = value });

    /// <param name="value">고정할 시드. null이면 만들 때마다 새로 정한다.</param>
    public bool SetFixedSeed(int? value) =>
        Save(AppSettings.FixedSeedName, Current with { FixedSeed = value });

    /// <param name="value">공정성 계산량. null이면 공정성 단계의 기본값.</param>
    public bool SetFairnessBudget(double? value) =>
        Save(AppSettings.FairnessBudgetName, Current with { FairnessBudget = value }, new GenerationOptions { FairnessBudget = value });

    public bool SetRelaxationMode(RelaxationMode value) =>
        !Enum.IsDefined(value)
            ? Fail(SettingsErrors.InvalidValue(AppSettings.RelaxationModeName, [$"알 수 없는 휴무 기준 완화 방법입니다({(int)value})."]))
            : Save(AppSettings.RelaxationModeName, Current with { RelaxationMode = value });

    public bool SetRelaxFirst(RelaxationKind value) =>
        Save(AppSettings.RelaxFirstName, Current with { RelaxFirst = value }, new GenerationOptions { Relaxation = new RelaxationOptions { First = value } });

    public bool SetRelaxOffDayLimit(int value) =>
        Save(AppSettings.RelaxOffDayLimitName, Current with { RelaxOffDayLimit = value }, new GenerationOptions { Relaxation = new RelaxationOptions { OffDayLimit = value } });

    /// <summary>공정성 수준 기본값, CPU 코어, 난수 시드, 계산량, 휴무 기준 완화 세 가지를 한 번에 기본값으로 되돌린다. 표 밀도는 그대로다.</summary>
    [RelayCommand]
    private void ResetGeneration() =>
        Reset(Current with
        {
            RelaxationMode = AppSettings.Default.RelaxationMode,
            RelaxFirst = AppSettings.Default.RelaxFirst,
            RelaxOffDayLimit = AppSettings.Default.RelaxOffDayLimit,
            DefaultFairness = AppSettings.Default.DefaultFairness,
            Workers = AppSettings.Default.Workers,
            FixedSeed = AppSettings.Default.FixedSeed,
            FairnessBudget = AppSettings.Default.FairnessBudget,
        });

    // 범위는 CpSatSolverSettings.Validate가 정한다. 벗어난 값은 저장하지 않는다.
    private bool Save(string name, AppSettings next, GenerationOptions? toValidate = null)
    {
        if (toValidate is not null &&
            CpSatSolverSettings.Validate(toValidate, _processorCount) is { Count: > 0 } issues)
        {
            return Fail(SettingsErrors.InvalidValue(name, issues));
        }

        if (_databaseService.SetSetting(name, next.Encode(name)) is { } error)
        {
            return Fail(error);
        }

        Succeed(next);
        return true;
    }

    private void Reset(AppSettings next)
    {
        if (_databaseService.ResetSettings(AppSettings.GenerationGroupName, AppSettings.GenerationNames) is { } error)
        {
            Fail(error);
            return;
        }

        Succeed(next);
    }

    private bool Fail(AppError error)
    {
        _log.Error(error);
        ErrorMessage = ErrorTexts.Describe(error);
        return false;
    }

    private void Succeed(AppSettings next)
    {
        ErrorMessage = string.Empty;
        Current = next;
    }
}
