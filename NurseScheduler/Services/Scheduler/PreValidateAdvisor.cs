using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.ViewModels.Errors;

namespace NurseScheduler.Services.Scheduler;

/// <summary>
/// 사전 점검이 막은 항목마다 무엇을 얼마나 바꿀지 계산한다. 양은 사전 점검의 필요조건과 같은 식에서 거꾸로 구한 "이보다 적게는 그 조건을 채울 수 없는" 최소값이라,
/// 권고를 따라도 근무표가 만들어진다는 보장은 없다(다른 조건이 막을 수 있다). 사전 점검의 막는 판단은 여기서 바꾸지 않는다.
/// 문구는 팀 이름 뒤의 받침에 따라 달라지는 조사를 쓰지 않고, 같은 문장을 대화상자와 명령줄이 함께 보이므로 어느 쪽에서도 맞는 말로 쓴다.
/// </summary>
public static class PreValidateAdvisor
{
    /// <summary>직원 수가 팀마다 낮·저녁·밤 1명씩에 못 미칠 때(생성하기 대화상자와 명령줄이 사전 점검 전에 막는 경우)의 권고.</summary>
    public static PreValidateAdvice TooFewStaff(int staffCount, int minimum) =>
        new($"직원을 {minimum - staffCount}명 더 등록하세요(지금 {staffCount}명, 필요 {minimum}명 이상).", PreValidateAdviceKind.AddStaff, null, minimum - staffCount);

    /// <summary>다른 팀에서 옮길 때의 주의: 사람이 빠지는 팀도 같은 점검을 통과해야 한다.</summary>
    internal const string MoveNote = "새로 등록하는 사람 기준이며, 다른 팀에서 옮기면 사람이 빠지는 팀도 이 점검들(팀 인원, 근무 인원, 밤 근무 인원)을 통과해야 합니다.";

    /// <summary>
    /// 필요 인원이 지금 인원보다 많을 때만 팀에 더 두라는 권고를 만든다. 삭제한 팀은 직원 화면에서 옮길 수 없으므로(저장소가 거절한다) 권고하지 않는다.
    /// <paramref name="note"/>는 인원을 늘릴 때 알아 둘 점이다(없으면 다른 팀에서 옮기거나 새로 등록하라고만 한다).
    /// </summary>
    internal static List<PreValidateAdvice>? TeamMembers(TeamEntity team, string teamName, int current, int required, bool nonLeader = false, string? note = null)
    {
        int more = required - current;
        if (team.IsDeleted || more <= 0)
        {
            return null;
        }

        string who = nonLeader ? "리더가 아닌 간호사" : "간호사";
        return [new($"{teamName}에 {who}를 {more}명 더 두세요(지금 {current}명, 필요 {required}명 이상). {note ?? "다른 팀에서 옮기거나 직원 화면에서 새로 등록하세요."}", PreValidateAdviceKind.TeamMembers, team.Id, more)];
    }

    /// <summary>이 스레드에서 계산한 권고 묶음 수. 권고를 쓰지 않는 사전 점검(엔진)이 권고를 계산하지 않는지 시험이 센다.</summary>
    [ThreadStatic]
    internal static int Computed;

    /// <summary>권고를 쓰는 호출에서만 <paramref name="advice"/>를 계산한다.</summary>
    internal static List<PreValidateAdvice>? Run(bool withAdvice, Func<List<PreValidateAdvice>?> advice)
    {
        if (!withAdvice)
        {
            return null;
        }

        Computed++;
        return advice();
    }

    private const int MaxAddedStaff = 100;

    /// <summary>
    /// 팀에 새로 등록하는 사람이 <paramref name="extra"/>명일 때의 1인당 최소 휴무 일수. 직원이 늘면 전체 휴무 합계가 커져 모두의 최소 휴무가 늘 수 있고,
    /// 그러면 한 사람이 일할 수 있는 날이 줄므로 근무 인원과 밤 근무 인원의 필요 수도 달라진다.
    /// </summary>
    internal static int MinOffWithExtra(ScheduleRequest request, int teamId, int extra)
    {
        if (extra == 0)
        {
            return RelaxationPlanner.OffDayBounds(request).Min;
        }

        var staff = new List<StaffMemberEntity>(request.StaffMembers);
        for (int i = 0; i < extra; i++)
        {
            staff.Add(new StaffMemberEntity { Id = uint.MaxValue - (uint)i, Name = "신규", Role = NurseRole.General, TeamId = teamId, MaxConsecutiveDays = StaffMemberEntity.ConsecutiveDaysLimit });
        }

        var grown = new ScheduleRequest { Year = request.Year, Month = request.Month, StaffMembers = staff, Teams = request.Teams, Options = request.Options };
        return RelaxationPlanner.OffDayBounds(grown).Min;
    }

    /// <summary>
    /// 팀에 새로 등록하는 사람을 1명씩 늘려 가며 <paramref name="enough"/>(등록 수, 그때의 최소 휴무 일수)가 처음 참이 되는 수를 구한다.
    /// <paramref name="from"/>(기본 1)부터 시험하며 더 적게 등록하면 그 조건이 모자란 채이므로 이 수가 최소이고, 100명까지 늘려도 안 되면 null이다.
    /// </summary>
    internal static int? SmallestAdd(ScheduleRequest request, int teamId, Func<int, int, bool> enough, int from = 1)
    {
        for (int k = from; k <= MaxAddedStaff; k++)
        {
            if (enough(k, MinOffWithExtra(request, teamId, k)))
            {
                return k;
            }
        }

        return null;
    }

    /// <summary>
    /// 한 팀에서 새로 등록하는 한 사람이 한 달에 맡을 수 있는 근무 수의 최대(연속 근무 한도가 가장 큰 경우: 새 직원의 기본 한도 4일).
    /// <paramref name="relaxRun"/>이면 연속 근무일 늘리기를 허락한 것이라 한도가 4일인 직원은 늘린 한도로 센다(점검과 같은 식이라 하한이 유지된다).
    /// </summary>
    internal static int MostWorkPerMember(int days, int minOff, bool relaxRun = false) =>
        Math.Min(days - minOff, RosterMath.MaxWorkDaysByConsecutiveLimit(days, RunLimitOfNew(relaxRun)));

    /// <summary>점검 문장에 보이는 휴무 일수. 직원이 너무 적으면 계산식이 음수가 되므로 0일로 보인다(막는 판단은 그대로다).</summary>
    internal static int Shown(int offDays) => Math.Max(0, offDays);

    private static int RunLimitOfNew(bool relaxRun) =>
        relaxRun ? RelaxationOptions.RelaxedConsecutiveDays : StaffMemberEntity.ConsecutiveDaysLimit;

    /// <summary>팀 직원들이 한 달에 맡을 수 있는 근무 수의 합(근무 인원 점검과 같은 식).</summary>
    internal static int MemberCapacity(IEnumerable<StaffMemberEntity> members, int days, int minOff, bool relaxRun) =>
        members.Sum(s => Math.Min(days - minOff, RosterMath.MaxWorkDaysByConsecutiveLimit(days, RelaxationOptions.ConsecutiveLimit(s, relaxRun))));

    private static ScheduleRequest WithRelaxation(ScheduleRequest request, bool allowed, int limit)
    {
        var o = request.Options;
        return new ScheduleRequest
        {
            Year = request.Year, Month = request.Month, StaffMembers = request.StaffMembers, Teams = request.Teams,
            Options = new GenerationOptions
            {
                FairnessEffort = o.FairnessEffort, Workers = o.Workers, FixedSeed = o.FixedSeed, FairnessBudget = o.FairnessBudget,
                Relaxation = new RelaxationOptions { Allowed = allowed, First = o.Relaxation.First, OffDayLimit = limit },
            },
        };
    }

    /// <summary>
    /// 팀 근무 인원 부족의 권고. 완화를 허락하지 않았고 허락하면 점검을 통과하면 완화를 켜라는 권고를 먼저(가장 작은 변경) 보이고(필요하면 휴무 줄이기 한도도),
    /// 그다음 직원을 새로 등록하는 권고(허락한 완화가 있으면 그 완화로 센 근무 수), 마지막으로 최대 연속 근무일이 4일보다 짧은 직원을 4일로 올리는 쪽이
    /// 직원을 늘리는 것보다 적게 바꿀 때 그 인원을 알린다. 삭제한 팀에는 직원을 두라는 권고를 하지 않는다.
    /// </summary>
    internal static List<PreValidateAdvice>? Capacity(ScheduleRequest request, TeamEntity team, string teamName, List<StaffMemberEntity> members, int days, int needed, int minOff)
    {
        bool relax = request.Options.Relaxation.Allowed;
        var advice = new List<PreValidateAdvice>();
        if (!relax)
        {
            // 사용자가 정한 한도보다 낮추라고는 하지 않는다: 한도는 그 값부터 올려 보고, 사용자의 한도에서는 안 풀리고 더 큰 한도에서만 풀리면 한도를 늘리라고 알린다.
            // 최소 휴무는 한도에 따라 단조롭게 변하지 않으므로, 늘리라고 할 때는 그 값부터 최대까지 모두 풀려야 "이상"이라고 하고 아니면 그 값 하나만 말한다.
            int current = Math.Clamp(request.Options.Relaxation.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
            int RelaxedMin(int limit) => RelaxationPlanner.OffDayBounds(WithRelaxation(request, true, limit)).Min;
            bool Clears(int limit) => MemberCapacity(members, days, RelaxedMin(limit), true) >= needed;
            for (int limit = current; limit <= RelaxationOptions.MaxOffDayLimit; limit++)
            {
                if (!Clears(limit))
                {
                    continue;
                }

                int relaxedMin = RelaxedMin(limit);
                string how = MemberCapacity(members, days, minOff, true) >= needed
                    ? $"연속 근무 한도 늘리기({RelaxationOptions.StandardConsecutiveDays}일 → {RelaxationOptions.RelaxedConsecutiveDays}일)로"
                    : MemberCapacity(members, days, relaxedMin, false) >= needed
                        ? $"휴무 기준 완화로 1인당 최소 휴무가 {Shown(minOff)}일에서 {Shown(relaxedMin)}일로 줄어"
                        : $"연속 근무 한도 늘리기와 휴무 기준 완화(1인당 최소 휴무 {Shown(minOff)}일 → {Shown(relaxedMin)}일)로";
                bool upward = Enumerable.Range(limit, RelaxationOptions.MaxOffDayLimit - limit + 1).All(Clears);
                string raise = limit > current
                    ? $" 설정의 휴무 줄이기 한도도 {current}일에서 {limit}일{(upward ? " 이상으로 늘려야" : "로 늘려야")} 합니다."
                    : string.Empty;
                advice.Add(new($"{RelaxationTexts.RowName}를 켜세요({teamName}의 근무 인원 부족이 {how} 풀립니다).{raise}", PreValidateAdviceKind.EnableRelaxation, null, limit));
                break;
            }
        }

        int? add = SmallestAdd(request, team.Id, (k, mo) => MemberCapacity(members, days, mo, relax) + k * MostWorkPerMember(days, mo, relax) >= needed);
        if (add is { } hire && TeamMembers(team, teamName, members.Count, members.Count + hire, note: MoveNote) is { } move)
        {
            advice.AddRange(move);
        }

        // 최대 연속 근무일이 4일보다 짧은 직원을 4일로 올리면 늘어나는 근무 수(허락했으면 늘린 한도로 센다)가 큰 직원부터 골라 가장 적은 인원을 센다.
        var gains = members.Where(s => s.MaxConsecutiveDays < StaffMemberEntity.ConsecutiveDaysLimit)
            .Select(s => (Staff: s, Gain: Math.Min(days - minOff, RosterMath.MaxWorkDaysByConsecutiveLimit(days, RunLimitOfNew(relax))) - Math.Min(days - minOff, RosterMath.MaxWorkDaysByConsecutiveLimit(days, s.MaxConsecutiveDays))))
            .Where(x => x.Gain > 0).OrderByDescending(x => x.Gain).ThenBy(x => x.Staff.Id).ToList();
        int missing = needed - MemberCapacity(members, days, minOff, relax);
        int picked = 0;
        int sum = 0;
        while (picked < gains.Count && sum < missing)
        {
            sum += gains[picked++].Gain;
        }

        if (picked > 0 && sum >= missing && (add is null || picked <= add))
        {
            string names = string.Join(", ", gains.Take(picked).Select(g => $"'{g.Staff.Name}'"));
            advice.Add(new($"또는 {teamName}의 {names}의 최대 연속 근무일을 {StaffMemberEntity.ConsecutiveDaysLimit}일로 올리면 직원을 더 두지 않아도 됩니다(다른 조건이 같을 때).", PreValidateAdviceKind.RaiseMaxConsecutive, team.Id, StaffMemberEntity.ConsecutiveDaysLimit));
        }

        return advice;
    }

    /// <summary>이미 고른 추가 밤 근무자 한 명의 사실: 번호, 이름, 최대 연속 근무일, 이번 달 희망 휴무 일수. 맡을 수 있는 밤 근무 상한은 최소 휴무에 따라 달라진다.</summary>
    internal sealed record DelegateFact(uint Id, string Name, int MaxConsecutiveDays, int Wishes)
    {
        public int CapAt(int days, int minOff) => RosterMath.MaxNightsPerPerson(days, MaxConsecutiveDays, Math.Max(minOff, Wishes));
    }

    /// <summary>
    /// 추가 밤 근무자를 더 고르라는 권고. 사실(고른 사람이 맡을 수 있는 합, 남은 밤 근무)을 그대로 말하고, 양은 고른 사람이 그대로일 때의 최소 인원이다.
    /// 상한이 낮은 사람이 있으면 그 사람 대신 다른 사람을 고를 때의 하한(모두 몇 명 이상 필요한지)도 알린다.
    /// 고를 수 있는 사람이 모자라면 팀에 더 두는 권고를 함께 보이며, 둘 다 필요하고 새로 둔 사람도 추가 밤 근무자로 골라야 한다고 적는다.
    /// </summary>
    internal static List<PreValidateAdvice> Delegates(ScheduleRequest request, TeamEntity team, string teamName, IReadOnlyList<DelegateFact> chosen,
        int remaining, int selectable, int nonLeaders, int days, int minOff)
    {
        int Per(int mo) => RosterMath.MaxNightsPerPerson(days, StaffMemberEntity.ConsecutiveDaysLimit, mo);
        int perNew = Per(minOff);
        int capacity = chosen.Sum(c => c.CapAt(days, minOff));
        int keep = (int)Math.Ceiling((remaining - capacity) / (double)Math.Max(1, perNew));
        int total = (int)Math.Ceiling(remaining / (double)Math.Max(1, perNew));
        string facts = chosen.Count == 0 ? $"남은 밤 근무 {remaining}회" : $"지금 {chosen.Count}명이 최대 {capacity}회, 남은 밤 근무 {remaining}회";
        var weak = chosen.Where(c => c.CapAt(days, minOff) < perNew).ToList();
        string swap = string.Empty;
        if (weak.Count > 0)
        {
            string names = string.Join(", ", weak.Select(c => $"'{c.Name}'(최대 {c.CapAt(days, minOff)}회)"));
            string kind = weak.All(c => c.Wishes > minOff) ? "희망 휴무가 많은" : "밤 근무를 적게 맡는";
            swap = $" {kind} {names} 대신 다른 사람을 고르더라도 추가 밤 근무자는 모두 {total}명 이상 필요합니다.";
        }

        var advice = new List<PreValidateAdvice>();
        int pick = Math.Min(keep, selectable);
        if (pick > 0)
        {
            string text = keep <= selectable
                ? $"{teamName} 추가 밤 근무자를 {pick}명 더 고르세요({facts}).{swap}"
                : $"{teamName} 추가 밤 근무자로 고를 수 있는 {pick}명을 모두 고르세요({facts}).{swap}";
            advice.Add(new(text, PreValidateAdviceKind.SelectDelegate, team.Id, pick));
        }

        if (keep > selectable)
        {
            if (team.IsDeleted)
            {
                if (advice.Count > 0)
                {
                    advice[0] = advice[0] with { Text = $"{advice[0].Text} 삭제한 팀이라 직원을 더 둘 수 없어, 이 선택만으로는 모자랍니다." };
                }

                AddFreeWishAdvice(advice, chosen, selectable, remaining, days, minOff, perNew, null);
            }
            else if (SmallestAdd(request, team.Id, (k, mo) => chosen.Sum(c => c.CapAt(days, mo)) + (selectable + k) * Per(mo) >= remaining) is { } k2)
            {
                // 고른 사람을 바꾸더라도 모두 상한까지 맡는 경우보다 적게는 필요하지 않다: 이 하한도 알린다.
                int? swapAdd = SmallestAdd(request, team.Id, (k, mo) => (nonLeaders + k) * Per(mo) >= remaining, from: 0);
                string swapText = weak.Count > 0 && swapAdd > 0 && swapAdd < k2 ? $" 고른 사람을 바꾸더라도 {swapAdd}명 이상은 더 두어야 합니다." : string.Empty;
                // 고를 사람이 남았으면 위 줄과 함께 필요하고, 남지 않았으면 이 줄만 있으므로 사실을 여기서 말한다.
                string lead = pick > 0 ? "위와 함께 " : string.Empty;
                string both = pick > 0 ? "둘 다 필요하고, " : $"지금 추가 밤 근무자 {chosen.Count}명이 최대 {capacity}회, 남은 밤 근무 {remaining}회입니다. ";
                advice.Add(new($"{lead}{teamName}에 리더가 아닌 간호사를 {k2}명 더 두세요(지금 {nonLeaders}명, 필요 {nonLeaders + k2}명 이상). {both}새로 둔 사람도 추가 밤 근무자로 골라야 합니다.{swapText} {MoveNote}",
                    PreValidateAdviceKind.TeamMembers, team.Id, k2));
                AddFreeWishAdvice(advice, chosen, selectable, remaining, days, minOff, perNew, k2);
            }
            else
            {
                AddFreeWishAdvice(advice, chosen, selectable, remaining, days, minOff, perNew, null);
            }
        }

        return advice;
    }

    // 희망 휴무가 많아 상한이 낮은 사람의 희망 휴무를 줄이면 새로 두지 않아도 되는 경우: 가장 적게 줄이는 사람과 일수를 알린다.
    // 줄이는 일수가 새로 두는 인원 이하일 때(새로 둘 수 없을 때는 항상) 보인다. 최소 휴무는 직원 수가 그대로라 변하지 않는다.
    private static void AddFreeWishAdvice(List<PreValidateAdvice> advice, IReadOnlyList<DelegateFact> chosen, int selectable, int remaining, int days, int minOff,
        int perNew, int? addCount)
    {
        (DelegateFact Person, int Free)? best = null;
        foreach (var person in chosen.Where(c => c.Wishes > minOff && c.CapAt(days, minOff) < perNew))
        {
            for (int free = 1; free <= person.Wishes; free++)
            {
                int others = chosen.Where(c => c.Id != person.Id).Sum(c => c.CapAt(days, minOff));
                if (others + (person with { Wishes = person.Wishes - free }).CapAt(days, minOff) + selectable * perNew >= remaining)
                {
                    if (best is null || free < best.Value.Free)
                    {
                        best = (person, free);
                    }

                    break;
                }
            }
        }

        if (best is { } found && (addCount is null || found.Free <= addCount))
        {
            advice.Add(new($"또는 '{found.Person.Name}'의 희망 휴무 {found.Person.Wishes}일 중 {found.Free}일을 지우면 직원을 더 두지 않아도 됩니다(다른 조건이 같을 때).", PreValidateAdviceKind.ReduceWanted, (int)found.Person.Id, found.Free));
        }
    }

    internal static List<PreValidateAdvice> EnterTenure(IEnumerable<StaffMemberEntity> untenured) =>
        [.. untenured.Select(s => new PreValidateAdvice($"'{s.Name}'의 근속 월수를 입력하세요.", PreValidateAdviceKind.EnterTenure, (int)s.Id, 0))];

    /// <summary>리더 n명이 4회씩 밤 근무를 맡으려면 n × 4 ≤ 일수여야 하므로, 넘는 리더 수가 줄일 인원 그 자체다.</summary>
    internal static List<PreValidateAdvice> ExtraLeaders(TeamEntity team, string teamName, int leaders, int days)
    {
        int extra = leaders - days / RosterMath.LeaderNights;
        return [new($"{teamName} 리더를 {extra}명 줄이세요(지금 {leaders}명, 최대 {days / RosterMath.LeaderNights}명). 다른 팀으로 옮기거나 역할을 바꾸세요.", PreValidateAdviceKind.RemoveLeader, team.Id, extra)];
    }

    /// <summary>한 날 팀에서 근무할 사람이 3명이 되려면 그날 희망 휴무에서 지울(또는 다른 날로 옮길) 건수.</summary>
    internal static List<PreValidateAdvice> WantedOverlap(TeamEntity team, string teamName, int day, int off, int members)
    {
        int clear = off - (members - 3);
        return [new($"{day}일 {teamName} 희망 휴무 {off}건 중 {clear}건을 다른 날로 옮기세요(지금 근무 가능 {members - off}명, 필요 3명).", PreValidateAdviceKind.ReduceWanted, team.Id, clear)];
    }

    internal static List<PreValidateAdvice> WantedOverMax(StaffMemberEntity s, int wanted, int maxOff) =>
        [new($"'{s.Name}'의 희망 휴무 {wanted}일 중 {wanted - Shown(maxOff)}일을 지우세요(최대 {Shown(maxOff)}일).", PreValidateAdviceKind.ReduceWanted, (int)s.Id, wanted - Shown(maxOff))];

    internal static List<PreValidateAdvice> WantedBeforeNight(StaffMemberEntity s) =>
        [new($"'{s.Name}'의 1일 희망 휴무 1건을 다른 날로 옮기세요.", PreValidateAdviceKind.ReduceWanted, (int)s.Id, 1)];

    internal static List<PreValidateAdvice> LeaderRun(StaffMemberEntity s) =>
        [new($"'{s.Name}'의 최대 연속 근무일을 {s.MaxConsecutiveDays}일에서 2일 이상으로 바꾸세요.", PreValidateAdviceKind.RaiseMaxConsecutive, (int)s.Id, 2)];

    /// <summary>
    /// 리더의 밤 근무 자리를 만들려면 희망 휴무를 최소 며칠 지워야 하는지. 첫 묶음 시작일 p(<paramref name="firstStart"/> 이후)와 두 번째 묶음 시작일 q(p + 5 이후, 이번 달 안)를 짝지으면
    /// 드는 비용은 p~p+2일과 q~q+2일의 희망 휴무 수에, 두 묶음 사이 p+4~q-1일이 모두 희망 휴무이면 근무일 하루를 만들 1일을 더한 값이다(<see cref="InfeasibilityDiagnostics.HasRoomForLeaderNights"/>의 조건과 같다).
    /// 짝마다 이 값을 바로 세어 가장 작은 값을 고르므로 조합을 시험하지 않고도 정확하다. 같은 값이면 이른 짝이고, 예로 드는 날은 그 짝에서 지울 희망 휴무다.
    /// </summary>
    internal static List<PreValidateAdvice> LeaderNightRoom(StaffMemberEntity s, int days, IReadOnlySet<int> wanted, int firstStart)
    {
        (int Cost, List<int> Remove)? best = null;
        for (int p = firstStart; p < days; p++)
        {
            for (int q = p + 5; q < days; q++)
            {
                var remove = new List<int>();
                remove.AddRange(Enumerable.Range(p, 3).Where(wanted.Contains));
                remove.AddRange(Enumerable.Range(q, 3).Where(wanted.Contains));
                if (Enumerable.Range(p + 4, q - p - 4).All(wanted.Contains))
                {
                    remove.Add(p + 4);
                }

                if (best is null || remove.Count < best.Value.Cost)
                {
                    best = (remove.Count, remove);
                }
            }
        }

        if (best is not { } found)
        {
            return [];
        }

        return [new($"'{s.Name}'의 희망 휴무 {wanted.Count}일 중 {found.Cost}일을 지우세요(예: {string.Join(", ", found.Remove.Order())}일). 이보다 적게 지우면 밤 근무 자리가 생기지 않습니다.", PreValidateAdviceKind.ReduceWanted, (int)s.Id, found.Cost)];
    }

    /// <summary>
    /// 휴무 합계가 휴무 기준의 합보다 모자란 달의 권고. 직원을 k명 더 등록하면 부족이 k × (일수 − 휴무 기준)일 줄고,
    /// 완화를 허락했다면 휴무 줄이기 한도 몫의 k × 한도일도 더 줄어든다. 완화를 허락하지 않았으면 켰을 때 메워지는지도 같은 식으로 본다.
    /// 완화를 켜는 것(설정 한 번)이 직원 등록보다 작은 변경이라 먼저 보인다.
    /// </summary>
    internal static List<PreValidateAdvice> OffDayBasis(ScheduleRequest request, int staffCount, int basis, int shortfall)
    {
        int days = DateTime.DaysInMonth(request.Year, request.Month);
        int mids = RosterMath.MidShiftDays(request.Year, request.Month);
        var options = request.Options.Relaxation;
        int limit = Math.Clamp(options.OffDayLimit, RelaxationOptions.MinOffDayLimit, RelaxationOptions.MaxOffDayLimit);
        var advice = new List<PreValidateAdvice>();
        int perStaff = days - basis;
        int addStaff;
        if (!options.Allowed)
        {
            // M 없애기로 mids일, 휴무 줄이기로 사람마다 한도일까지 메울 수 있다.
            int limitNeeded = Math.Max(0, (int)Math.Ceiling((shortfall - mids) / (double)staffCount));
            if (limitNeeded == 0)
            {
                advice.Add(new($"{RelaxationTexts.RowName}를 켜세요(M 없애기 {mids}회로 부족한 {shortfall}일을 메울 수 있습니다).", PreValidateAdviceKind.EnableRelaxation, null, 0));
            }
            else if (limitNeeded <= limit)
            {
                advice.Add(new($"{RelaxationTexts.RowName}를 켜세요(M 없애기와 휴무 줄이기(한도 {limit}일)로 부족한 {shortfall}일을 메울 수 있습니다).", PreValidateAdviceKind.EnableRelaxation, null, limitNeeded));
            }
            else if (limitNeeded <= RelaxationOptions.MaxOffDayLimit)
            {
                advice.Add(new($"{RelaxationTexts.RowName}를 켜고 설정의 휴무 줄이기 한도를 {limit}일에서 {limitNeeded}일 이상으로 늘리세요.", PreValidateAdviceKind.EnableRelaxation, null, limitNeeded));
            }

            addStaff = (int)Math.Ceiling(shortfall / (double)perStaff);
        }
        else
        {
            int left = shortfall - mids - staffCount * limit;
            if (limit < RelaxationOptions.MaxOffDayLimit)
            {
                int raise = limit + (int)Math.Ceiling(left / (double)staffCount);
                if (raise <= RelaxationOptions.MaxOffDayLimit)
                {
                    advice.Add(new($"설정의 휴무 줄이기 한도를 {limit}일에서 {raise}일 이상으로 늘리세요.", PreValidateAdviceKind.RaiseOffLimit, null, raise));
                }
            }

            addStaff = (int)Math.Ceiling(left / (double)(perStaff + limit));
        }

        advice.Add(new($"직원을 {addStaff}명 더 등록하세요(지금 {staffCount}명, 필요 {staffCount + addStaff}명 이상).", PreValidateAdviceKind.AddStaff, null, addStaff));
        return advice;
    }
}
