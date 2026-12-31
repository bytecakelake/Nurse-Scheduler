using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NurseScheduler.Models;

/// <summary>
/// 휴무 기준(토요일과 일요일 수 + 1일)을 지킬 수 없는 달에 쓸 수 있는 완화의 종류. 값은 설정에 글자로 저장하므로 번호를 바꾸지 않는다.
/// 완화를 더할 때는 여기에 값을 더하고 <see cref="RelaxationOrder"/>의 기본 순서에 넣는다(설정과 저장 형식은 그대로다).
/// </summary>
public enum RelaxationKind
{
    /// <summary>일부 직원의 휴무를 휴무 기준보다 한도 안에서 적게 둔다.</summary>
    OffDayDeviation = 1,

    /// <summary>그 달의 M 근무를 모두 없앤다.</summary>
    MidRemoval = 2,

    /// <summary>한도가 4일인 직원의 연속 근무 한도를 <see cref="RelaxationOptions.RelaxedConsecutiveDays"/>일로 늘린다. 규칙을 지키는 근무표가 없다고 증명된 달에만 쓴다.</summary>
    ConsecutiveDays = 3,
}

/// <summary>완화를 언제 허락하는지(설정).</summary>
public enum RelaxationMode
{
    /// <summary>생성하기 대화상자에서 이번 만들기에 켠 경우에만 완화한다.</summary>
    DialogOnly = 0,

    /// <summary>완화 없이 만들 수 없으면 자동으로 완화한다.</summary>
    Auto = 1,
}

/// <summary>
/// 휴무 기준 완화(휴무 줄이기, M 없애기)의 시도 순서. 먼저 쓸 완화를 앞에 두고 나머지는 기본 순서를 따른다.
/// 연속 근무일 늘리기는 순서에 없다: 항상 마지막에, 앞의 시도가 모두 불가능으로 증명된 뒤에만 쓴다.
/// </summary>
public static class RelaxationOrder
{
    /// <summary>먼저 쓸 완화를 정하지 않았을 때의 순서.</summary>
    public static readonly IReadOnlyList<RelaxationKind> Default = [RelaxationKind.OffDayDeviation, RelaxationKind.MidRemoval];

    public static IReadOnlyList<RelaxationKind> From(RelaxationKind first) =>
        first == RelaxationKind.MidRemoval ? [RelaxationKind.MidRemoval, RelaxationKind.OffDayDeviation] : Default;
}

/// <summary>생성하기 요청이 쓰는 완화 설정. 하드 제약을 바꾸지 않고, 휴무 기준을 지킬 수 없을 때만 의미가 있다.</summary>
public sealed class RelaxationOptions
{
    /// <summary>휴무 한도(휴무 줄이기)의 가장 작은 값과 큰 값. 설정과 사전 점검이 같은 범위를 쓴다.</summary>
    public const int MinOffDayLimit = 1;

    public const int MaxOffDayLimit = 3;

    /// <summary>연속 근무 한도를 늘릴 때의 한도(일). 사실상 4일 한도를 없애는 값이며 바꿀 때는 이 상수 하나만 고친다.</summary>
    public const int RelaxedConsecutiveDays = 30;

    /// <summary>직원이 연속 근무 한도를 따로 정하지 않았을 때의 한도(일). 이 한도인 직원만 늘린다.</summary>
    public const int StandardConsecutiveDays = 4;

    /// <summary>직원 한 명의 연속 근무 한도. 완화 단계가 연속 근무일 늘리기를 쓰고 직원의 한도가 4일이면 늘린 한도, 그렇지 않으면 직원의 한도다.</summary>
    public static int ConsecutiveLimit(StaffMemberEntity staff, bool relaxed) =>
        relaxed && staff.MaxConsecutiveDays == StandardConsecutiveDays ? RelaxedConsecutiveDays : staff.MaxConsecutiveDays;

    /// <summary>이번 만들기가 완화를 허락했는지. 설정이 자동이거나 대화상자에서 켠 경우 true다.</summary>
    public bool Allowed { get; set; }

    /// <summary>먼저 쓸 완화.</summary>
    public RelaxationKind First { get; set; } = RelaxationKind.OffDayDeviation;

    /// <summary>한 직원이 휴무 기준보다 줄어들 수 있는 일수의 한도.</summary>
    public int OffDayLimit { get; set; } = MinOffDayLimit;
}

/// <summary>
/// 만들기가 시도하는 완화의 한 단계. <see cref="None"/>이 완화 없음이다.
/// <see cref="MaxReducedPeople"/>은 휴무 줄이기에서 휴무가 줄어드는 사람 수의 상한이며 모르면 null이다(제한 없음).
/// <see cref="RelaxRun"/>은 한도가 4일인 직원의 연속 근무 한도를 늘리는 단계다.
/// <see cref="Union"/>은 불가능 진단만 쓰는 단계로, 허락한 완화를 모두 합친 가장 느슨한 모델(휴무 범위는 가능한 단계의 합집합, M은 월·금에 0~1명)을 뜻한다.
/// </summary>
public readonly record struct RelaxationStage(bool RemoveMid, int OffDayDeviation, int? MaxReducedPeople = null, bool Union = false, bool RelaxRun = false)
{
    public static RelaxationStage None => default;

    public bool IsRelaxed => RemoveMid || OffDayDeviation > 0 || RelaxRun;
}

/// <summary>
/// 만든 근무표가 쓴 완화. 규칙 검사기는 이 기록만큼은 위반으로 보지 않는다.
/// 저장된 부가 정보에는 <see cref="Encode"/>한 글자로 담는다: <c>m</c>(M 없앰), <c>off=직원번호:줄인 일수,…</c>, <c>run=직원번호:가장 긴 연속 근무일,…</c>을 <c>;</c>로 이은 글이다.
/// 알 수 없는 항목은 읽지 않고(지우지도 않으며), 완화 종류를 더해도 저장 형식과 열은 바뀌지 않는다.
/// </summary>
public sealed class RosterRelaxation
{
    private const string MidToken = "m";
    private const string OffToken = "off=";
    private const string RunToken = "run=";

    public static RosterRelaxation None { get; } = new(false, new Dictionary<uint, int>(), RelaxationOptions.MaxOffDayLimit);

    public RosterRelaxation(bool midRemoved, IReadOnlyDictionary<uint, int> offDayReductions, int offDayLimit, IReadOnlyDictionary<uint, int>? runLengths = null)
    {
        MidRemoved = midRemoved;
        OffDayReductions = offDayReductions;
        OffDayLimit = offDayLimit;
        RunLengths = runLengths ?? new Dictionary<uint, int>();
    }

    /// <summary>그 달의 M 근무를 없앴는지.</summary>
    public bool MidRemoved { get; }

    /// <summary>직원 번호 → 휴무 기준보다 줄인 일수.</summary>
    public IReadOnlyDictionary<uint, int> OffDayReductions { get; }

    /// <summary>한 직원이 줄어들 수 있는 일수의 한도. 저장된 기록에는 한도가 없어 가장 큰 값을 쓴다.</summary>
    public int OffDayLimit { get; }

    /// <summary>직원 번호 → 연속 근무일 늘리기로 근무하게 한 가장 긴 연속 근무일(전월에서 이어진 일수 포함). 5일 이상인 직원만 담는다.</summary>
    public IReadOnlyDictionary<uint, int> RunLengths { get; }

    public bool IsNone => !MidRemoved && OffDayReductions.Count == 0 && RunLengths.Count == 0;

    /// <summary>휴무 기준 완화(휴무 줄이기, M 없애기)를 썼는지. 연속 근무일 늘리기만 쓴 근무표는 false다.</summary>
    public bool HasOffDayRelaxation => MidRemoved || OffDayReductions.Count > 0;

    /// <summary>
    /// 직원이 연속 근무할 수 있는 일수: 기록한 직원은 기록한 일수(늘린 한도를 넘지 못한다), 아니면 직원의 한도다.
    /// 한도가 4일보다 짧은 직원은 기록이 있어도 늘리지 않는다.
    /// </summary>
    public int AllowedRun(StaffMemberEntity staff) =>
        staff.MaxConsecutiveDays == RelaxationOptions.StandardConsecutiveDays && RunLengths.TryGetValue(staff.Id, out int recorded)
            ? Math.Clamp(recorded, staff.MaxConsecutiveDays, RelaxationOptions.RelaxedConsecutiveDays)
            : staff.MaxConsecutiveDays;

    /// <summary>저장할 글. 완화가 없으면 빈 글이다.</summary>
    public string Encode()
    {
        var tokens = new List<string>();
        if (MidRemoved)
        {
            tokens.Add(MidToken);
        }

        if (OffDayReductions.Count > 0)
        {
            tokens.Add(OffToken + string.Join(',', OffDayReductions.OrderBy(pair => pair.Key)
                .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}:{pair.Value}"))));
        }

        if (RunLengths.Count > 0)
        {
            tokens.Add(RunToken + string.Join(',', RunLengths.OrderBy(pair => pair.Key)
                .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}:{pair.Value}"))));
        }

        return string.Join(';', tokens);
    }

    /// <summary>저장된 글을 읽는다. 없거나 읽을 수 없는 글은 완화 없음이고, 알 수 없는 항목은 건너뛴다.</summary>
    public static RosterRelaxation Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return None;
        }

        bool mid = false;
        var reductions = new Dictionary<uint, int>();
        var runs = new Dictionary<uint, int>();
        foreach (var token in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token == MidToken)
            {
                mid = true;
            }
            else if (token.StartsWith(OffToken, StringComparison.Ordinal))
            {
                ParsePairs(token[OffToken.Length..], reductions);
            }
            else if (token.StartsWith(RunToken, StringComparison.Ordinal))
            {
                ParsePairs(token[RunToken.Length..], runs);
            }
        }

        return new RosterRelaxation(mid, reductions, RelaxationOptions.MaxOffDayLimit, runs);
    }

    // "직원번호:일수,…"를 읽는다. 읽을 수 없거나 0일인 항목은 건너뛴다.
    private static void ParsePairs(string text, Dictionary<uint, int> into)
    {
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split(':');
            if (pair.Length == 2 &&
                uint.TryParse(pair[0], NumberStyles.None, CultureInfo.InvariantCulture, out uint id) &&
                int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out int days) && days > 0)
            {
                into[id] = days;
            }
        }
    }
}
