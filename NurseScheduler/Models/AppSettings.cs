using System;
using System.Collections.Generic;
using System.Globalization;
using NurseScheduler.Services.Scheduler;

namespace NurseScheduler.Models;

/// <summary>근무표 표의 칸 너비. 자동은 창 크기와 직원 수에 맞춘다.</summary>
public enum TableDensity
{
    Auto = 0,
    Wide = 1,
    Normal = 2,
    Narrow = 3,
}

/// <summary>
/// 앱 설정. SQLite에는 바꾼 설정만 이름과 글자 값으로 저장하고, 없는 설정은 기본값(자동)이다.
/// 저장된 값이 읽을 수 없거나 범위를 벗어나면 그 설정만 기본값으로 읽는다. 읽을 때 저장된 값을 고치지 않는다.
/// 근무표 만들기 설정은 <see cref="GenerationOptions"/>로 옮기고, 범위는 <see cref="CpSatSolverSettings.Validate"/>가 정한다.
/// </summary>
public sealed record AppSettings
{
    public const string TableDensityName = "table-density";
    public const string DefaultFairnessName = "default-fairness";
    public const string WorkersName = "workers";
    public const string FixedSeedName = "fixed-seed";
    public const string FairnessBudgetName = "fairness-budget";
    public const string RelaxationModeName = "relax-mode";
    public const string RelaxFirstName = "relax-first";
    public const string RelaxOffDayLimitName = "relax-off-limit";

    /// <summary>근무표 만들기 설정(공정성 기본값, CPU 코어, 난수 시드, 계산량, 휴무 기준 완화 세 가지)의 설정 이름. 한꺼번에 기본값으로 되돌린다.</summary>
    public static readonly IReadOnlyList<string> GenerationNames =
        [DefaultFairnessName, WorkersName, FixedSeedName, FairnessBudgetName, RelaxationModeName, RelaxFirstName, RelaxOffDayLimitName];

    /// <summary>만들기 설정을 한꺼번에 저장하다 난 오류에 쓰는 이름. 설정 하나의 이름이 아니다.</summary>
    public const string GenerationGroupName = "generation";

    /// <summary>근무 코드 색을 저장하다 난 오류에 쓰는 이름. 색은 코드마다 따로 저장하지만 오류는 하나로 알린다.</summary>
    public const string ShiftColorsName = "shift-colors";

    public static AppSettings Default { get; } = new();

    public TableDensity TableDensity { get; init; } = TableDensity.Auto;

    /// <summary>만들 때마다 따로 고르지 않으면 쓰는 공정성 단계.</summary>
    public FairnessEffort DefaultFairness { get; init; } = FairnessEffort.Normal;

    /// <summary>CPU 작업 수. 없으면 자동.</summary>
    public int? Workers { get; init; }

    /// <summary>고정 시드. 없으면 만들 때마다 새로 정한다.</summary>
    public int? FixedSeed { get; init; }

    /// <summary>공정성 계산량(결정적 시간). 없으면 공정성 단계의 기본값.</summary>
    public double? FairnessBudget { get; init; }

    /// <summary>휴무 기준 완화를 언제 허락하는지. 기본은 생성하기 대화상자에서 켠 만들기에서만이다.</summary>
    public RelaxationMode RelaxationMode { get; init; } = RelaxationMode.DialogOnly;

    /// <summary>완화가 필요할 때 먼저 쓸 완화. 기본은 휴무 줄이기다.</summary>
    public RelaxationKind RelaxFirst { get; init; } = RelaxationKind.OffDayDeviation;

    /// <summary>휴무 줄이기에서 한 직원이 휴무 기준보다 줄어들 수 있는 일수의 한도(1~3).</summary>
    public int RelaxOffDayLimit { get; init; } = RelaxationOptions.MinOffDayLimit;

    /// <summary>저장된 값(설정 이름 → 글자)에서 설정을 만든다. 알 수 없는 이름과 읽을 수 없는 값은 기본값으로 읽는다.</summary>
    /// <param name="processorCount">CPU 작업 수의 범위(1~코어 수)를 정하는 코어 수.</param>
    public static AppSettings FromStored(IReadOnlyDictionary<string, string> stored, int processorCount)
    {
        string? Get(string name) => stored.GetValueOrDefault(name);

        bool IsValid(GenerationOptions options) => CpSatSolverSettings.Validate(options, processorCount).Count == 0;

        return new AppSettings
        {
            TableDensity = Get(TableDensityName) switch
            {
                "wide" => TableDensity.Wide,
                "normal" => TableDensity.Normal,
                "narrow" => TableDensity.Narrow,
                _ => TableDensity.Auto,
            },
            DefaultFairness = Get(DefaultFairnessName) switch
            {
                "fast" => FairnessEffort.Fast,
                "thorough" => FairnessEffort.Thorough,
                _ => FairnessEffort.Normal,
            },
            Workers = ParseInt(Get(WorkersName)) is int workers && IsValid(new GenerationOptions { Workers = workers }) ? workers : null,
            FixedSeed = ParseInt(Get(FixedSeedName)),
            FairnessBudget = ParseDouble(Get(FairnessBudgetName)) is double budget && IsValid(new GenerationOptions { FairnessBudget = budget }) ? budget : null,
            RelaxationMode = Get(RelaxationModeName) == "auto" ? RelaxationMode.Auto : RelaxationMode.DialogOnly,
            RelaxFirst = Get(RelaxFirstName) switch { "mid" => RelaxationKind.MidRemoval, "run" => RelaxationKind.ConsecutiveDays, _ => RelaxationKind.OffDayDeviation },
            RelaxOffDayLimit = ParseInt(Get(RelaxOffDayLimitName)) is int limit && limit is >= RelaxationOptions.MinOffDayLimit and <= RelaxationOptions.MaxOffDayLimit
                ? limit
                : RelaxationOptions.MinOffDayLimit,
        };
    }

    /// <summary>
    /// 근무표를 만들 때 쓰는 설정. <paramref name="fairness"/>를 주면 이번에만 그 공정성 단계를 쓴다.
    /// <paramref name="relaxThisTime"/>은 생성하기 대화상자(명령줄은 <c>--relax</c>)에서 이번 만들기에 완화를 켰는지이며, 설정이 자동이면 켜지 않아도 허락한다.
    /// </summary>
    public GenerationOptions ToGenerationOptions(FairnessEffort? fairness = null, bool relaxThisTime = false) => new()
    {
        FairnessEffort = fairness ?? DefaultFairness,
        Workers = Workers,
        FixedSeed = FixedSeed,
        FairnessBudget = FairnessBudget,
        Relaxation = new RelaxationOptions
        {
            Allowed = relaxThisTime || RelaxationMode == RelaxationMode.Auto,
            First = RelaxFirst,
            OffDayLimit = RelaxOffDayLimit,
        },
    };

    /// <summary>설정 하나를 저장할 글자로 바꾼다. 기본값(자동)이면 저장하지 않으므로 null이다.</summary>
    public string? Encode(string name) => name switch
    {
        TableDensityName => TableDensity switch
        {
            TableDensity.Wide => "wide",
            TableDensity.Normal => "normal",
            TableDensity.Narrow => "narrow",
            _ => null,
        },
        DefaultFairnessName => DefaultFairness switch
        {
            FairnessEffort.Fast => "fast",
            FairnessEffort.Thorough => "thorough",
            _ => null,
        },
        WorkersName => Workers?.ToString(CultureInfo.InvariantCulture),
        FixedSeedName => FixedSeed?.ToString(CultureInfo.InvariantCulture),
        FairnessBudgetName => FairnessBudget?.ToString("R", CultureInfo.InvariantCulture),
        RelaxationModeName => RelaxationMode == RelaxationMode.Auto ? "auto" : null,
        RelaxFirstName => RelaxFirst switch { RelaxationKind.MidRemoval => "mid", RelaxationKind.ConsecutiveDays => "run", _ => null },
        RelaxOffDayLimitName => RelaxOffDayLimit == RelaxationOptions.MinOffDayLimit ? null : RelaxOffDayLimit.ToString(CultureInfo.InvariantCulture),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "알 수 없는 설정입니다."),
    };

    private static int? ParseInt(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : null;

    private static double? ParseDouble(string? text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : null;
}
