using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

public static class RosterValidator
{
    /// <summary>그 달에 일하지 않는 직원의 줄이 근무표에 남아 있다는 경고의 규칙 이름.</summary>
    public const string RetiredStaffRule = "퇴사한 직원";

    /// <summary>희망 휴무일에 근무가 있다는 경고의 규칙 이름.</summary>
    public const string WantedOffRule = "희망 휴무일 근무 금지";

    /// <summary>밤 근무 묶음이 끝난 뒤 휴무만 지나 밤 근무가 다시 시작되었다는 경고의 규칙 이름.</summary>
    public const string NightGapRule = "밤 근무 묶음 사이 근무일";

    /// <summary>전월 말 밤 근무 묶음이 끝난 뒤 휴무만 지나 이번 달 밤 근무가 시작되었다는 경고의 규칙 이름.</summary>
    public const string CarryoverNightGapRule = "전월 말 밤 근무 뒤 근무일";

    /// <summary>한 달 휴무가 휴무 기준(토요일과 일요일 수 + 1일)에 못 미친다는 경고의 규칙 이름.</summary>
    public const string OffDayBasisRule = "월 휴무 기준(토·일 + 1일)";

    /// <summary>한 달 휴무가 합계를 고르게 나눈 범위를 벗어났다는 경고의 규칙 이름.</summary>
    public const string OffDayEvenRule = "월 휴무일 고르게 나누기";

    /// <summary>휴무 기준을 줄인 일수가 한도를 넘었다는 경고의 규칙 이름.</summary>
    public const string OffDayLimitRule = "휴무 기준 완화 한도";

    /// <summary>한 사람의 한 달 밤 근무가 상한을 넘었다는 경고의 규칙 이름.</summary>
    public const string NightCapRule = "한 달 밤 근무 상한";

    /// <summary>같은 팀 추가 밤 근무자 사이에서 근속이 긴 사람이 더 많이 밤 근무를 한다는 경고의 규칙 이름.</summary>
    public const string TenureOrderRule = "추가 밤 근무자 근속 순서";

    /// <param name="rules">검사할 규칙 모음. 저장된 근무표는 <see cref="RosterRuleSets.For"/>가 정한 값을 넘기고, <see cref="RosterRuleSet.Legacy"/>는 2.0.0 이전에 저장된 근무표를 그 시절 규칙으로만 검사한다
    /// (밤 근무 묶음 사이 근무일, 밤 근무 월 7회 제한, 근속 순서를 보지 않는다). 새로 만든 근무표는 항상 <see cref="RosterRuleSet.Current"/>다.</param>
    /// <param name="relaxation">휴무 기준 완화로 만든 근무표가 쓴 완화(저장된 근무표는 부가 정보의 기록). <see cref="RosterRuleSet.Current"/>에서만 보며,
    /// 기록한 만큼 휴무가 기준보다 적거나 M이 없는 것은 위반으로 보지 않는다. 없으면 완화 없음이다.</param>
    /// <param name="savedRoster">저장했거나 가져온 근무표이면 true. 추가 밤 근무자 선택을 알 수 없으므로 근속 순서는 밤 근무가 1회 이상인 사람끼리만 견주고,
    /// <paramref name="leaderNightDelegates"/>(리더가 아닌 모든 직원)는 밤 근무 허용 범위로만 쓴다. false이면 선택을 아는 근무표다.</param>
    public static List<ValidationWarning> ValidateRoster(
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> allStaff,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments,
        RosterRuleSet rules,
        IReadOnlyList<WantedOffEntity>? wantedRequests = null,
        IReadOnlySet<uint>? leaderNightDelegates = null,
        IReadOnlyDictionary<uint, PreviousMonthCarryover>? carryover = null,
        IReadOnlyList<TeamEntity>? teamList = null,
        bool savedRoster = false,
        RosterRelaxation? relaxation = null)
    {
        var warnings = new List<ValidationWarning>();
        int daysInMonth = DateTime.DaysInMonth(year, month);

        // 그 달에 일하는 직원과, 퇴사를 나중에 입력해 더는 일하지 않는데도 근무표에 줄이 남은 직원을 검사한다.
        // 줄이 남은 직원은 근무표가 저장될 때의 모습대로 세어 가짜 위반이 생기지 않게 하고, 일하지 않는다는 것은 따로 알린다.
        var staffMembers = StaffRoster.InRoster(allStaff, year, month, assignments.Keys);
        foreach (var staff in staffMembers.Where(s => !StaffRoster.WorksIn(s, year, month)))
        {
            warnings.Add(new ValidationWarning
            {
                StaffMemberId = staff.Id,
                StaffName = staff.Name,
                RuleName = RetiredStaffRule,
                Message = $"'{staff.Name}'은(는) {year}년 {month}월에는 퇴사한 직원입니다(마지막 근무 달: {staff.LastWorkMonthLabel}). " +
                          "저장된 근무표에는 이 직원의 근무가 남아 있으니 새로 만들어 다시 맞춰 주세요.",
                IsHardViolation = true
            });
        }

        var staffMap = staffMembers.ToDictionary(s => s.Id);

        // 1. 팀별 일일 인원과 M 근무
        var teams = TeamRoster.ResolveSaved(teamList, allStaff, year, month, assignments.Keys);
        bool midRemoved = rules == RosterRuleSet.Current && relaxation is { MidRemoved: true };
        int totalWorkingShiftsNeeded = RosterMath.TotalWorkingShifts(year, month, teams.Count, midRemoved);
        for (int day = 1; day <= daysInMonth; day++)
        {
            var date = new DateTime(year, month, day);
            bool isMonOrFri = date.DayOfWeek == DayOfWeek.Monday || date.DayOfWeek == DayOfWeek.Friday;

            var shiftsByTeam = teams.ToDictionary(t => t.Id, _ => new List<(StaffMemberEntity Staff, string Shift)>());
            int mCount = 0;

            foreach (var staff in staffMembers)
            {
                if (assignments.TryGetValue(staff.Id, out var dayMap) && dayMap.TryGetValue(day, out var shift))
                {
                    // 팀 목록에 없는 팀을 가리키는 퇴사한 직원은 위에서 이미 알렸으므로 팀별 인원에 세지 않는다.
                    if (shiftsByTeam.TryGetValue(staff.TeamId, out var teamShiftList))
                    {
                        teamShiftList.Add((staff, shift));
                    }

                    if (shift == ShiftCodes.Mid)
                        mCount++;
                }
            }

            // 팀마다 D, E, N이 1명씩이어야 한다. 직원이 없는 팀은 0명이라 위반이다.
            foreach (var team in teams)
            {
                var teamShifts = shiftsByTeam[team.Id];
                int d = teamShifts.Count(x => x.Shift == ShiftCodes.Day);
                int e = teamShifts.Count(x => x.Shift == ShiftCodes.Evening);
                int n = teamShifts.Count(x => x.Shift == ShiftCodes.Night);

                if (d != 1 || e != 1 || n != 1)
                {
                    // 규칙 이름은 로그에 남을 수 있으므로 사용자가 정한 팀 이름을 넣지 않는다.
                    warnings.Add(new ValidationWarning
                    {
                        Day = day,
                        RuleName = "팀 일일 근무 인원",
                        Message = $"{day}일 {TeamRoster.Label(team, teams)} 근무 인원이 맞지 않습니다(낮 {d}명, 저녁 {e}명, 밤 {n}명). 각 1명이어야 합니다.",
                        IsHardViolation = true
                    });
                }
            }

            // Check M shift requirement
            if (isMonOrFri && midRemoved)
            {
                if (mCount > 0)
                {
                    warnings.Add(new ValidationWarning
                    {
                        Day = day,
                        RuleName = "M 근무가 없는 달",
                        Message = $"{day}일({date:ddd})은 휴무 기준 완화로 M 근무를 없앤 달인데 M 근무가 {mCount}명입니다.",
                        IsHardViolation = true
                    });
                }
            }
            else if (isMonOrFri && mCount != 1)
            {
                warnings.Add(new ValidationWarning
                {
                    Day = day,
                    RuleName = "M 근무(월·금) 인원",
                    Message = $"{day}일({date:ddd}) M 근무가 {mCount}명입니다. 정확히 1명이어야 합니다.",
                    IsHardViolation = true
                });
            }
            else if (!isMonOrFri && mCount > 0)
            {
                warnings.Add(new ValidationWarning
                {
                    Day = day,
                    RuleName = "M 근무가 없는 날",
                    Message = $"{day}일({date:ddd})은 M 근무가 없는 날인데 {mCount}명이 배정되었습니다.",
                    IsHardViolation = true
                });
            }

            // 서로 다른 팀의 신규 간호사는 같은 날 같은 근무를 하지 않는다. 모든 팀 사이에 적용한다.
            var workingNewbies = shiftsByTeam.Values.SelectMany(list => list)
                .Where(x => x.Staff.Role == NurseRole.Newbie && ShiftCodes.IsWorking(x.Shift))
                .ToList();
            for (int i = 0; i < workingNewbies.Count; i++)
            {
                for (int j = i + 1; j < workingNewbies.Count; j++)
                {
                    var first = workingNewbies[i];
                    var second = workingNewbies[j];
                    if (first.Staff.TeamId != second.Staff.TeamId && first.Shift == second.Shift)
                    {
                        warnings.Add(new ValidationWarning
                        {
                            Day = day,
                            StaffMemberId = first.Staff.Id,
                            StaffName = $"{first.Staff.Name}, {second.Staff.Name}",
                            RuleName = "서로 다른 팀 신규 간호사 같은 근무 금지",
                            Message = $"{day}일 {first.Shift} 근무에 서로 다른 팀의 신규 간호사가 함께 배정되었습니다({TeamNameOf(teams, first.Staff)} '{first.Staff.Name}', {TeamNameOf(teams, second.Staff)} '{second.Staff.Name}').",
                            IsHardViolation = true
                        });
                    }
                }
            }
        }

        // 2. Individual staff rules
        foreach (var staff in staffMembers)
        {
            if (!assignments.TryGetValue(staff.Id, out var dayMap))
                continue;

            PreviousMonthCarryover? staffCarry = null;
            carryover?.TryGetValue(staff.Id, out staffCarry);

            int totalNights = 0;
            var nightDays = new List<int>();
            int totalOffDays = 0;

            for (int day = 1; day <= daysInMonth; day++)
            {
                string shift = dayMap.GetValueOrDefault(day, ShiftCodes.Off);

                // Rule: Leader cannot receive E
                if (staff.Role == NurseRole.Leader && shift == ShiftCodes.Evening)
                {
                    warnings.Add(new ValidationWarning
                    {
                        StaffMemberId = staff.Id,
                        StaffName = staff.Name,
                        Day = day,
                        RuleName = "리더 저녁(E) 근무 금지",
                        Message = $"리더 '{staff.Name}'에게 {day}일 저녁(E) 근무가 배정되었습니다.",
                        IsHardViolation = true
                    });
                }

                // Rule: E -> D forbidden
                if (day > 1)
                {
                    string prevShift = dayMap.GetValueOrDefault(day - 1, ShiftCodes.Off);
                    if (prevShift == ShiftCodes.Evening && shift == ShiftCodes.Day)
                    {
                        warnings.Add(new ValidationWarning
                        {
                            StaffMemberId = staff.Id,
                            StaffName = staff.Name,
                            Day = day,
                            RuleName = "저녁 다음 날 낮 근무 금지",
                            Message = $"'{staff.Name}'에게 {day - 1}일 저녁(E) 다음 날인 {day}일에 낮(D) 근무가 배정되었습니다.",
                            IsHardViolation = true
                        });
                    }
                }
                else if (day == 1 && staffCarry != null && staffCarry.Last4DaysShifts.Count > 0)
                {
                    string prevShift = staffCarry.Last4DaysShifts[^1];
                    if (prevShift == ShiftCodes.Evening && shift == ShiftCodes.Day)
                    {
                        warnings.Add(new ValidationWarning
                        {
                            StaffMemberId = staff.Id,
                            StaffName = staff.Name,
                            Day = 1,
                            RuleName = "전월 말 저녁 다음 날 낮 근무 금지",
                            Message = $"'{staff.Name}'에게 전월 마지막 날 저녁(E) 다음 날인 1일에 낮(D) 근무가 배정되었습니다.",
                            IsHardViolation = true
                        });
                    }
                }

                if (shift == ShiftCodes.Night)
                {
                    totalNights++;
                    nightDays.Add(day);
                }

                if (ShiftCodes.IsOff(shift))
                {
                    totalOffDays++;
                }

                if (wantedRequests != null && day > 1 &&
                    wantedRequests.Any(w => w.StaffMemberId == staff.Id && w.Year == year && w.Month == month && w.Day == day) &&
                    dayMap.GetValueOrDefault(day - 1, ShiftCodes.Off) == ShiftCodes.Night)
                {
                    warnings.Add(new ValidationWarning
                    {
                        StaffMemberId = staff.Id,
                        StaffName = staff.Name,
                        Day = day,
                        RuleName = "희망 휴무 전날 밤 근무 금지",
                        Message = $"'{staff.Name}'의 {day}일 희망 휴무(W) 전날인 {day - 1}일에 밤(N) 근무가 배정되었습니다.",
                        IsHardViolation = true
                    });
                }
            }

            if (wantedRequests != null && wantedRequests.Any(w => w.StaffMemberId == staff.Id && w.Year == year && w.Month == month && w.Day == 1) &&
                staffCarry?.Last4DaysShifts.LastOrDefault() == ShiftCodes.Night)
            {
                warnings.Add(new ValidationWarning
                {
                    StaffMemberId = staff.Id,
                    StaffName = staff.Name,
                    Day = 1,
                    RuleName = "희망 휴무 전날(전월 말) 밤 근무 금지",
                    Message = $"'{staff.Name}'의 1일 희망 휴무(W) 전날인 전월 마지막 날에 밤(N) 근무가 있습니다.",
                    IsHardViolation = true
                });
            }

            // Rule: 한 달 밤 근무는 누구나 7회까지(이번 달 날짜만 센다)
            if (rules == RosterRuleSet.Current && totalNights > RosterMath.MaxNightsPerMonth)
            {
                warnings.Add(new ValidationWarning
                {
                    StaffMemberId = staff.Id,
                    StaffName = staff.Name,
                    RuleName = NightCapRule,
                    Message = $"'{staff.Name}'의 밤(N) 근무가 {totalNights}회입니다. 한 달에 {RosterMath.MaxNightsPerMonth}회까지만 할 수 있습니다.",
                    IsHardViolation = true
                });
            }

            // Rule: Leader 4 Nights (two 2-night blocks)
            if (staff.Role == NurseRole.Leader)
            {
                if (totalNights != 4)
                {
                    warnings.Add(new ValidationWarning
                    {
                        StaffMemberId = staff.Id,
                        StaffName = staff.Name,
                        RuleName = "리더 밤 근무 4회",
                        Message = $"리더 '{staff.Name}'의 밤 근무가 {totalNights}회입니다. 정확히 4회여야 합니다.",
                        IsHardViolation = true
                    });
                }

                // Check 2 consecutive night blocks
                int blocksOfTwo = 0;
                for (int i = 0; i < nightDays.Count - 1; i++)
                {
                    if (nightDays[i + 1] == nightDays[i] + 1)
                    {
                        blocksOfTwo++;
                        i++; // skip pair
                    }
                }

                if (blocksOfTwo != 2 || nightDays.Count != 4)
                {
                    warnings.Add(new ValidationWarning
                    {
                        StaffMemberId = staff.Id,
                        StaffName = staff.Name,
                        RuleName = "리더 밤 근무 2일 연속 2번",
                        Message = $"리더 '{staff.Name}'의 밤 근무가 2일 연속 2번(N-N, N-N)으로 나뉘어 있지 않습니다(현재 2일 연속 {blocksOfTwo}번).",
                        IsHardViolation = true
                    });
                }
            }
            else
            {
                // Non-leader night delegates rule
                bool isDelegate = leaderNightDelegates != null && leaderNightDelegates.Contains(staff.Id);
                if (!isDelegate && totalNights > 0)
                {
                    warnings.Add(new ValidationWarning
                    {
                        StaffMemberId = staff.Id,
                        StaffName = staff.Name,
                        RuleName = "추가 밤 근무자 외 밤 근무 금지",
                        Message = $"추가 밤 근무자로 선택하지 않은 '{staff.Name}'에게 밤(N) 근무 {totalNights}회가 배정되었습니다.",
                        IsHardViolation = true
                    });
                }
            }

            // Rule: Max 3 consecutive nights for any staff (전월 말부터 이어진 밤 근무 포함)
            int consecutiveNights = staffCarry?.ConsecutiveNightsAtMonthEnd ?? 0;
            for (int day = 1; day <= daysInMonth; day++)
            {
                string shift = dayMap.GetValueOrDefault(day, ShiftCodes.Off);
                if (shift == ShiftCodes.Night)
                {
                    consecutiveNights++;
                    if (consecutiveNights > 3)
                    {
                        warnings.Add(new ValidationWarning
                        {
                            StaffMemberId = staff.Id,
                            StaffName = staff.Name,
                            Day = day,
                            RuleName = "밤 근무 3일 연속까지",
                            Message = $"'{staff.Name}'에게 {day}일까지 밤(N) 근무가 {consecutiveNights}일 연속 배정되었습니다(최대 3일).",
                            IsHardViolation = true
                        });
                    }
                }
                else
                {
                    consecutiveNights = 0;
                }
            }

            // Rule: Night rest (2 consecutive OFF days after night sequence)
            for (int i = 0; i < nightDays.Count; i++)
            {
                int nDay = nightDays[i];
                bool isEndOfNightSequence = (i == nightDays.Count - 1) || (nightDays[i + 1] > nDay + 1);

                if (isEndOfNightSequence)
                {
                    // Check next 2 days
                    if (nDay + 1 <= daysInMonth)
                    {
                        string s1 = dayMap.GetValueOrDefault(nDay + 1, ShiftCodes.Off);
                        if (ShiftCodes.IsWorking(s1))
                        {
                            warnings.Add(new ValidationWarning
                            {
                                StaffMemberId = staff.Id,
                                StaffName = staff.Name,
                                Day = nDay + 1,
                                RuleName = "밤 근무 뒤 이틀 휴무",
                                Message = $"'{staff.Name}'의 {nDay}일 밤 근무가 끝난 다음 날({nDay + 1}일)에 {s1} 근무가 있습니다. 밤 근무 뒤에는 이틀을 쉬어야 합니다.",
                                IsHardViolation = true
                            });
                        }
                    }

                    if (nDay + 2 <= daysInMonth)
                    {
                        string s2 = dayMap.GetValueOrDefault(nDay + 2, ShiftCodes.Off);
                        if (ShiftCodes.IsWorking(s2))
                        {
                            warnings.Add(new ValidationWarning
                            {
                                StaffMemberId = staff.Id,
                                StaffName = staff.Name,
                                Day = nDay + 2,
                                RuleName = "밤 근무 뒤 이틀 휴무",
                                Message = $"'{staff.Name}'의 {nDay}일 밤 근무가 끝나고 이틀째({nDay + 2}일)에 {s2} 근무가 있습니다. 밤 근무 뒤에는 이틀을 쉬어야 합니다.",
                                IsHardViolation = true
                            });
                        }
                    }
                }
            }

            // Carryover night rest check on Month start
            if (staffCarry != null && staffCarry.ConsecutiveNightsAtMonthEnd > 0)
            {
                string day1Shift = dayMap.GetValueOrDefault(1, ShiftCodes.Off);
                if (day1Shift != ShiftCodes.Night)
                {
                    // Night sequence ended at month end
                    if (ShiftCodes.IsWorking(day1Shift))
                    {
                        warnings.Add(new ValidationWarning
                        {
                            StaffMemberId = staff.Id,
                            StaffName = staff.Name,
                            Day = 1,
                            RuleName = "전월 말 밤 근무 뒤 이틀 휴무",
                            Message = $"'{staff.Name}'의 전월 말 밤 근무가 끝난 뒤 1일에 {day1Shift} 근무가 있습니다. 밤 근무 뒤에는 이틀을 쉬어야 합니다.",
                            IsHardViolation = true
                        });
                    }

                    string day2Shift = dayMap.GetValueOrDefault(2, ShiftCodes.Off);
                    if (ShiftCodes.IsWorking(day2Shift))
                    {
                        warnings.Add(new ValidationWarning
                        {
                            StaffMemberId = staff.Id,
                            StaffName = staff.Name,
                            Day = 2,
                            RuleName = "전월 말 밤 근무 뒤 이틀 휴무",
                            Message = $"'{staff.Name}'의 전월 말 밤 근무가 끝난 뒤 2일에 {day2Shift} 근무가 있습니다. 밤 근무 뒤에는 이틀을 쉬어야 합니다.",
                            IsHardViolation = true
                        });
                    }
                }
            }
            else if (staffCarry != null && staffCarry.OffDaysAfterLastNightAtMonthEnd == 1)
            {
                // Month ended with 1 OFF after Night
                string day1Shift = dayMap.GetValueOrDefault(1, ShiftCodes.Off);
                if (ShiftCodes.IsWorking(day1Shift))
                {
                    warnings.Add(new ValidationWarning
                    {
                        StaffMemberId = staff.Id,
                        StaffName = staff.Name,
                        Day = 1,
                        RuleName = "전월 말 밤 근무 뒤 이틀째 휴무",
                        Message = $"'{staff.Name}'의 전월 말 밤 근무 뒤 휴무가 하루뿐이라 1일에도 쉬어야 합니다(현재 {day1Shift}).",
                        IsHardViolation = true
                    });
                }
            }

            // Rule: 밤 근무 묶음 사이에는 낮·저녁·M 근무가 하루 이상 있어야 한다(전월 말 포함)
            if (rules == RosterRuleSet.Current)
            {
                AddNightGapWarnings(warnings, staff, dayMap, daysInMonth, staffCarry);
            }

            // Rule: Max 4 consecutive working days (including carryover). 연속 근무일 늘리기로 만든 근무표는 기록한 일수까지 허용한다.
            int allowedRun = rules == RosterRuleSet.Current && relaxation is not null ? relaxation.AllowedRun(staff) : staff.MaxConsecutiveDays;
            int currentConsecutiveWork = staffCarry?.ConsecutiveWorkDaysAtMonthEnd ?? 0;
            for (int day = 1; day <= daysInMonth; day++)
            {
                string shift = dayMap.GetValueOrDefault(day, ShiftCodes.Off);
                if (ShiftCodes.IsWorking(shift))
                {
                    currentConsecutiveWork++;
                    if (currentConsecutiveWork > allowedRun)
                    {
                        warnings.Add(new ValidationWarning
                        {
                            StaffMemberId = staff.Id,
                            StaffName = staff.Name,
                            Day = day,
                            RuleName = "최대 연속 근무일",
                            Message = $"'{staff.Name}'에게 {day}일까지 {currentConsecutiveWork}일 연속 근무가 배정되었습니다(최대 {allowedRun}일).",
                            IsHardViolation = true
                        });
                    }
                }
                else
                {
                    currentConsecutiveWork = 0;
                }
            }

            // Rule: Wanted-off priority
            if (wantedRequests != null)
            {
                var staffWanted = wantedRequests.Where(w => w.StaffMemberId == staff.Id && w.Year == year && w.Month == month);
                foreach (var w in staffWanted)
                {
                    string actualShift = dayMap.GetValueOrDefault(w.Day, ShiftCodes.Off);
                    if (ShiftCodes.IsWorking(actualShift))
                    {
                        warnings.Add(new ValidationWarning
                        {
                            StaffMemberId = staff.Id,
                            StaffName = staff.Name,
                            Day = w.Day,
                            RuleName = WantedOffRule,
                            Message = $"'{staff.Name}'의 희망 휴무일인 {w.Day}일에 {actualShift} 근무가 배정되었습니다.",
                            IsHardViolation = true
                        });
                    }
                }
            }

            int staffCount = Math.Max(1, staffMembers.Count);
            int totalOffDaysRequired = staffMembers.Count * daysInMonth - totalWorkingShiftsNeeded;
            if (rules == RosterRuleSet.Legacy)
            {
                int minimumOffDays = totalOffDaysRequired / staffCount;
                int maximumOffDays = (totalOffDaysRequired + staffCount - 1) / staffCount;
                if (totalOffDays < minimumOffDays || totalOffDays > maximumOffDays)
                {
                    warnings.Add(new ValidationWarning
                    {
                        StaffMemberId = staff.Id,
                        StaffName = staff.Name,
                        RuleName = OffDayEvenRule,
                        Message = $"'{staff.Name}'의 이번 달 휴무가 {totalOffDays}일입니다. {minimumOffDays}~{maximumOffDays}일이어야 합니다.",
                        IsHardViolation = true
                    });
                }

                continue;
            }

            warnings.AddRange(OffDayWarnings(staff, totalOffDays, totalOffDaysRequired, staffCount, year, month, relaxation));
        }

        if (rules == RosterRuleSet.Current)
        {
            warnings.AddRange(TenureOrderWarnings(staffMembers, assignments, savedRoster ? null : leaderNightDelegates ?? new HashSet<uint>(), daysInMonth));
        }

        return warnings;
    }

    /// <summary>
    /// 한 사람의 한 달 휴무(2.1.0 이후 규칙)를 휴무 기준(토요일과 일요일 수 + 1일)으로 견준다.
    /// 휴무 합계가 기준의 합 이상이면 합계를 고르게 나눈 범위(기준 이상)여야 하고, 모자라면 기준을 넘을 수 없으며 기준보다 적은 것은 완화 기록에 있는 일수까지만 허용한다.
    /// </summary>
    private static IEnumerable<ValidationWarning> OffDayWarnings(
        StaffMemberEntity staff,
        int offDays,
        int totalOff,
        int staffCount,
        int year,
        int month,
        RosterRelaxation? relaxation)
    {
        int weekends = RosterMath.WeekendDays(year, month);
        int basis = weekends + 1;
        int reduction = relaxation?.OffDayReductions.GetValueOrDefault(staff.Id) ?? 0;
        bool shortfall = totalOff < staffCount * basis;

        if (reduction > (relaxation?.OffDayLimit ?? RelaxationOptions.MaxOffDayLimit))
        {
            yield return new ValidationWarning
            {
                StaffMemberId = staff.Id,
                StaffName = staff.Name,
                RuleName = OffDayLimitRule,
                Message = $"'{staff.Name}'의 휴무를 휴무 기준 {basis}일보다 {reduction}일 줄였는데, 한 사람이 줄일 수 있는 한도를 넘었습니다.",
                IsHardViolation = true
            };
        }

        int min = shortfall ? basis - reduction : totalOff / staffCount;
        int max = shortfall ? basis : (totalOff + staffCount - 1) / staffCount;
        if (offDays >= min && offDays <= max)
        {
            yield break;
        }

        string rule = offDays < basis ? OffDayBasisRule : OffDayEvenRule;
        string message = (offDays < basis, shortfall) switch
        {
            (true, true) when reduction == 0 =>
                $"'{staff.Name}'의 이번 달 휴무가 {offDays}일로, 휴무 기준 {basis}일(토·일 {weekends}일 + 1일)에 못 미칩니다. 완화한 기록도 없습니다.",
            (true, true) =>
                $"'{staff.Name}'의 이번 달 휴무가 {offDays}일로, 휴무 기준 {basis}일에서 완화한 기록({reduction}일)보다 더 적습니다.",
            (true, false) =>
                $"'{staff.Name}'의 이번 달 휴무가 {offDays}일로, 휴무 기준 {basis}일(토·일 {weekends}일 + 1일)에 못 미칩니다. {min}~{max}일이어야 합니다.",
            _ => $"'{staff.Name}'의 이번 달 휴무가 {offDays}일입니다. {min}~{max}일이어야 합니다.",
        };
        yield return new ValidationWarning
        {
            StaffMemberId = staff.Id,
            StaffName = staff.Name,
            RuleName = rule,
            Message = message,
            IsHardViolation = true
        };
    }

    // 날짜 순서대로 한 번 훑으며 마지막 밤 근무 묶음이 끝난 뒤 휴무만 이어지는 중인지 따라간다.
    private static void AddNightGapWarnings(
        List<ValidationWarning> warnings,
        StaffMemberEntity staff,
        Dictionary<int, string> dayMap,
        int daysInMonth,
        PreviousMonthCarryover? carry)
    {
        bool previousWasNight = carry is { ConsecutiveNightsAtMonthEnd: > 0 };
        bool offOnlySinceNight = carry is { ConsecutiveNightsAtMonthEnd: 0, OffOnlySinceLastNightAtMonthEnd: true };
        int blockEndDay = previousWasNight ? 0 : -1; // 0 이하는 전월

        for (int day = 1; day <= daysInMonth; day++)
        {
            string shift = dayMap.GetValueOrDefault(day, ShiftCodes.Off);
            if (shift == ShiftCodes.Night)
            {
                if (!previousWasNight && offOnlySinceNight)
                {
                    bool fromPreviousMonth = blockEndDay < 1;
                    string endText = fromPreviousMonth ? "전월 말" : $"{blockEndDay}일";
                    warnings.Add(new ValidationWarning
                    {
                        StaffMemberId = staff.Id,
                        StaffName = staff.Name,
                        Day = day,
                        RuleName = fromPreviousMonth ? CarryoverNightGapRule : NightGapRule,
                        Message = $"'{staff.Name}'의 {endText} 밤 근무가 끝난 뒤 낮·저녁·M 근무 없이 휴무만 지나 {day}일에 밤(N) 근무가 다시 배정되었습니다. " +
                                  "밤 근무 묶음 사이에는 낮(D), 저녁(E), M 근무가 하루 이상 있어야 합니다.",
                        IsHardViolation = true
                    });
                }

                previousWasNight = true;
                offOnlySinceNight = false;
            }
            else if (ShiftCodes.IsOff(shift))
            {
                if (previousWasNight)
                {
                    offOnlySinceNight = true;
                    blockEndDay = day - 1;
                }

                previousWasNight = false;
            }
            else
            {
                previousWasNight = false;
                offOnlySinceNight = false;
            }
        }
    }

    /// <summary>
    /// 같은 팀의 추가 밤 근무자 사이에서 근속이 더 긴 사람이 더 짧은 사람보다 밤 근무를 많이 하면 그 사람마다 경고 하나를 만든다(근속이 같으면 순서가 없다).
    /// 선택한 추가 밤 근무자(<paramref name="delegates"/>)를 알면 그들끼리, <see langword="null"/>이면(저장했거나 가져온 근무표) 같은 팀의 리더가 아닌 직원 중 그 달에
    /// 밤 근무가 1회 이상 있는 사람끼리 지금의 근속 월수로 견준다. 근속 월수가 없는 사람은 견주지 않는다.
    /// </summary>
    private static IEnumerable<ValidationWarning> TenureOrderWarnings(
        IReadOnlyList<StaffMemberEntity> staffMembers,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments,
        IReadOnlySet<uint>? delegates,
        int daysInMonth)
    {
        int NightCount(StaffMemberEntity s) =>
            Enumerable.Range(1, daysInMonth).Count(day => assignments[s.Id].GetValueOrDefault(day, ShiftCodes.Off) == ShiftCodes.Night);

        var candidates = staffMembers
            .Where(s => s.Role != NurseRole.Leader && s.TenureMonths is not null && assignments.ContainsKey(s.Id))
            .Select(s => (Staff: s, Nights: NightCount(s)))
            .Where(c => delegates is null ? c.Nights >= 1 : delegates.Contains(c.Staff.Id))
            .ToList();

        foreach (var team in candidates.GroupBy(c => c.Staff.TeamId))
        {
            foreach (var longer in team.OrderBy(c => c.Staff.Id))
            {
                var shorter = team
                    .Where(c => c.Staff.TenureMonths < longer.Staff.TenureMonths)
                    .OrderBy(c => c.Nights)
                    .ThenBy(c => c.Staff.Id)
                    .Cast<(StaffMemberEntity Staff, int Nights)?>()
                    .FirstOrDefault();
                if (shorter is { } other && longer.Nights > other.Nights)
                {
                    yield return new ValidationWarning
                    {
                        StaffMemberId = longer.Staff.Id,
                        StaffName = longer.Staff.Name,
                        RuleName = TenureOrderRule,
                        Message = $"'{longer.Staff.Name}'(근속 {longer.Staff.TenureMonths}개월)의 밤(N) 근무가 {longer.Nights}회로, 같은 팀에서 근속이 더 짧은 '{other.Staff.Name}'(근속 {other.Staff.TenureMonths}개월)의 {other.Nights}회보다 많습니다. " +
                                  "근속이 긴 추가 밤 근무자는 밤 근무를 더 많이 할 수 없습니다.",
                        IsHardViolation = true
                    };
                }
            }
        }
    }

    private static string TeamNameOf(IReadOnlyList<TeamEntity> teams, StaffMemberEntity staff) =>
        TeamRoster.Label(teams.First(t => t.Id == staff.TeamId), teams);
}
