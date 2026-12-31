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
}

/// <summary>완화를 언제 허락하는지(설정).</summary>
public enum RelaxationMode
{
    /// <summary>생성하기 대화상자에서 이번 만들기에 켠 경우에만 완화한다.</summary>
    DialogOnly = 0,

    /// <summary>완화 없이 만들 수 없으면 자동으로 완화한다.</summary>
    Auto = 1,
}

/// <summary>완화의 시도 순서. 먼저 쓸 완화를 앞에 두고 나머지는 기본 순서를 따른다.</summary>
public static class RelaxationOrder
{
    /// <summary>먼저 쓸 완화를 정하지 않았을 때의 순서.</summary>
    public static readonly IReadOnlyList<RelaxationKind> Default = [RelaxationKind.OffDayDeviation, RelaxationKind.MidRemoval];

    public static IReadOnlyList<RelaxationKind> From(RelaxationKind first) =>
        [first, .. Default.Where(kind => kind != first)];
}

/// <summary>생성하기 요청이 쓰는 완화 설정. 하드 제약을 바꾸지 않고, 휴무 기준을 지킬 수 없을 때만 의미가 있다.</summary>
public sealed class RelaxationOptions
{
    /// <summary>휴무 한도(휴무 줄이기)의 가장 작은 값과 큰 값. 설정과 사전 점검이 같은 범위를 쓴다.</summary>
    public const int MinOffDayLimit = 1;

    public const int MaxOffDayLimit = 3;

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
/// <see cref="Union"/>은 불가능 진단만 쓰는 단계로, 허락한 완화를 모두 합친 가장 느슨한 모델(휴무 범위는 가능한 단계의 합집합, M은 월·금에 0~1명)을 뜻한다.
/// </summary>
public readonly record struct RelaxationStage(bool RemoveMid, int OffDayDeviation, int? MaxReducedPeople = null, bool Union = false)
{
    public static RelaxationStage None => default;

    public bool IsRelaxed => RemoveMid || OffDayDeviation > 0;
}

/// <summary>
/// 만든 근무표가 쓴 완화. 규칙 검사기는 이 기록만큼은 위반으로 보지 않는다.
/// 저장된 부가 정보에는 <see cref="Encode"/>한 글자로 담는다: <c>m</c>(M 없앰)과 <c>off=직원번호:줄인 일수,…</c>를 <c>;</c>로 이은 글이다.
/// 알 수 없는 항목은 읽지 않고(지우지도 않으며), 완화 종류를 더해도 저장 형식과 열은 바뀌지 않는다.
/// </summary>
public sealed class RosterRelaxation
{
    private const string MidToken = "m";
    private const string OffToken = "off=";

    public static RosterRelaxation None { get; } = new(false, new Dictionary<uint, int>(), RelaxationOptions.MaxOffDayLimit);

    public RosterRelaxation(bool midRemoved, IReadOnlyDictionary<uint, int> offDayReductions, int offDayLimit)
    {
        MidRemoved = midRemoved;
        OffDayReductions = offDayReductions;
        OffDayLimit = offDayLimit;
    }

    /// <summary>그 달의 M 근무를 없앴는지.</summary>
    public bool MidRemoved { get; }

    /// <summary>직원 번호 → 휴무 기준보다 줄인 일수.</summary>
    public IReadOnlyDictionary<uint, int> OffDayReductions { get; }

    /// <summary>한 직원이 줄어들 수 있는 일수의 한도. 저장된 기록에는 한도가 없어 가장 큰 값을 쓴다.</summary>
    public int OffDayLimit { get; }

    public bool IsNone => !MidRemoved && OffDayReductions.Count == 0;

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
        foreach (var token in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token == MidToken)
            {
                mid = true;
            }
            else if (token.StartsWith(OffToken, StringComparison.Ordinal))
            {
                foreach (var part in token[OffToken.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var pair = part.Split(':');
                    if (pair.Length == 2 &&
                        uint.TryParse(pair[0], NumberStyles.None, CultureInfo.InvariantCulture, out uint id) &&
                        int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out int days) && days > 0)
                    {
                        reductions[id] = days;
                    }
                }
            }
        }

        return new RosterRelaxation(mid, reductions, RelaxationOptions.MaxOffDayLimit);
    }
}
