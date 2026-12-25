using System;
using System.Collections.Generic;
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
/// 앱 설정(표 밀도, 공정성 기본값, 고급 만들기 설정). 바꾸면 곧바로 SQLite에 저장하지만 앱은 시작할 때 읽은 값(<see cref="Applied"/>)을 계속 쓰고,
/// 바뀐 값은 앱을 다시 시작하면 적용된다. 저장하지 못했거나 범위를 벗어난 값은 저장하지 않고 <see cref="Current"/>를 그대로 둔다.
/// 데이터베이스는 UI 스레드에서만 읽고 쓴다.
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
        Applied = AppSettings.FromStored(databaseService.GetSettings(), _processorCount);
        _current = Applied;
    }

    /// <summary>앱이 시작할 때 읽어 지금 쓰고 있는 설정.</summary>
    public AppSettings Applied { get; }

    /// <summary>저장된 설정. 앱을 다시 시작하면 이 값을 쓴다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RestartRequired))]
    [NotifyPropertyChangedFor(nameof(TableDensity))]
    [NotifyPropertyChangedFor(nameof(DefaultFairness))]
    [NotifyPropertyChangedFor(nameof(Workers))]
    [NotifyPropertyChangedFor(nameof(FixedSeed))]
    [NotifyPropertyChangedFor(nameof(FairnessBudget))]
    private AppSettings _current;

    /// <summary>저장된 설정이 지금 쓰는 설정과 달라 다시 시작해야 적용된다.</summary>
    public bool RestartRequired => Current != Applied;

    public TableDensity TableDensity => Current.TableDensity;

    public FairnessEffort DefaultFairness => Current.DefaultFairness;

    /// <summary>CPU 작업 수. null이면 자동.</summary>
    public int? Workers => Current.Workers;

    /// <summary>고정 시드. null이면 만들 때마다 새로 정한다.</summary>
    public int? FixedSeed => Current.FixedSeed;

    /// <summary>공정성 계산량. null이면 공정성 단계의 기본값.</summary>
    public double? FairnessBudget => Current.FairnessBudget;

    /// <summary>CPU 작업 수로 정할 수 있는 가장 큰 값.</summary>
    public int MaxWorkers => _processorCount;

    public double MinFairnessBudget => CpSatSolverSettings.MinFairnessBudget;

    public double MaxFairnessBudget => CpSatSolverSettings.MaxFairnessBudget;

    /// <summary>마지막으로 저장하지 못한 이유. 없으면 빈 문자열이다. 다음에 저장에 성공하면 지운다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    public bool HasError => ErrorMessage.Length > 0;

    public bool SetTableDensity(TableDensity value) =>
        !Enum.IsDefined(value)
            ? Fail(SettingsErrors.InvalidValue(AppSettings.TableDensityName, [$"알 수 없는 표 밀도입니다({(int)value})."]))
            : Save(AppSettings.TableDensityName, Current with { TableDensity = value });

    /// <summary>기본값을 바꾼다. 만들 때 이번에만 고른 단계(<see cref="RosterViewModel.FairnessEffort"/>)는 이 값을 바꾸지 않는다.</summary>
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

    [RelayCommand]
    private void ResetFairness() =>
        Reset([AppSettings.DefaultFairnessName], Current with { DefaultFairness = AppSettings.Default.DefaultFairness });

    /// <summary>CPU 코어, 난수 시드, 계산량을 기본값으로 되돌린다. 공정성 기본값과 표 밀도는 그대로다.</summary>
    [RelayCommand]
    private void ResetAdvanced() =>
        Reset(AppSettings.AdvancedNames, Current with
        {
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

    private void Reset(IReadOnlyList<string> names, AppSettings next)
    {
        if (_databaseService.ResetSettings(names) is { } error)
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
