using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

public static class RosterValidator
{
    public static List<ValidationWarning> ValidateRoster(
        int year,
        int month,
        IReadOnlyList<StaffMemberEntity> staffMembers,
        IReadOnlyDictionary<uint, Dictionary<int, string>> assignments,
        IReadOnlyList<WantedOffEntity>? wantedRequests = null,
        IReadOnlySet<uint>? leaderNightDelegates = null,
        IReadOnlyDictionary<uint, PreviousMonthCarryover>? carryover = null)
    {
        var warnings = new List<ValidationWarning>();
        int daysInMonth = DateTime.DaysInMonth(year, month);
        var staffMap = staffMembers.ToDictionary(s => s.Id);

        // 1. Daily staffing per team & M shifts
        for (int day = 1; day <= daysInMonth; day++)
        {
            var date = new DateTime(year, month, day);
            bool isMonOrFri = date.DayOfWeek == DayOfWeek.Monday || date.DayOfWeek == DayOfWeek.Friday;

            var t1Shifts = new List<(StaffMemberEntity Staff, string Shift)>();
            var t2Shifts = new List<(StaffMemberEntity Staff, string Shift)>();
            int mCount = 0;

            foreach (var staff in staffMembers)
            {
                if (assignments.TryGetValue(staff.Id, out var dayMap) && dayMap.TryGetValue(day, out var shift))
                {
                    if (staff.Team == NurseTeam.Team1)
                        t1Shifts.Add((staff, shift));
                    else
                        t2Shifts.Add((staff, shift));

                    if (shift == ShiftCodes.Mid)
                        mCount++;
                }
            }

            // Check Team 1 counts for D, E, N
            int t1D = t1Shifts.Count(x => x.Shift == ShiftCodes.Day);
            int t1E = t1Shifts.Count(x => x.Shift == ShiftCodes.Evening);
            int t1N = t1Shifts.Count(x => x.Shift == ShiftCodes.Night);

            if (t1D != 1 || t1E != 1 || t1N != 1)
            {
                warnings.Add(new ValidationWarning
                {
                    Day = day,
                    RuleName = "1팀 일일 근무 인원",
                    Message = $"{day}일 1팀 근무 인원이 맞지 않습니다(낮 {t1D}명, 저녁 {t1E}명, 밤 {t1N}명). 각 1명이어야 합니다.",
                    IsHardViolation = true
                });
            }

            // Check Team 2 counts for D, E, N
            int t2D = t2Shifts.Count(x => x.Shift == ShiftCodes.Day);
            int t2E = t2Shifts.Count(x => x.Shift == ShiftCodes.Evening);
            int t2N = t2Shifts.Count(x => x.Shift == ShiftCodes.Night);

            if (t2D != 1 || t2E != 1 || t2N != 1)
            {
                warnings.Add(new ValidationWarning
                {
                    Day = day,
                    RuleName = "2팀 일일 근무 인원",
                    Message = $"{day}일 2팀 근무 인원이 맞지 않습니다(낮 {t2D}명, 저녁 {t2E}명, 밤 {t2N}명). 각 1명이어야 합니다.",
                    IsHardViolation = true
                });
            }

            // Check M shift requirement
            if (isMonOrFri && mCount != 1)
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

            // Check Newbie pairing on same shift across teams
            var t1Newbies = t1Shifts.Where(x => x.Staff.Role == NurseRole.Newbie && ShiftCodes.IsWorking(x.Shift)).ToList();
            var t2Newbies = t2Shifts.Where(x => x.Staff.Role == NurseRole.Newbie && ShiftCodes.IsWorking(x.Shift)).ToList();

            foreach (var t1Nwb in t1Newbies)
            {
                foreach (var t2Nwb in t2Newbies)
                {
                    if (t1Nwb.Shift == t2Nwb.Shift)
                    {
                        warnings.Add(new ValidationWarning
                        {
                            Day = day,
                            StaffMemberId = t1Nwb.Staff.Id,
                            StaffName = $"{t1Nwb.Staff.Name}, {t2Nwb.Staff.Name}",
                            RuleName = "1팀·2팀 신규 간호사 같은 근무 금지",
                            Message = $"{day}일 {t1Nwb.Shift} 근무에 두 팀 신규 간호사가 함께 배정되었습니다(1팀 '{t1Nwb.Staff.Name}', 2팀 '{t2Nwb.Staff.Name}').",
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

            // Rule: Max 4 consecutive working days (including carryover)
            int currentConsecutiveWork = staffCarry?.ConsecutiveWorkDaysAtMonthEnd ?? 0;
            for (int day = 1; day <= daysInMonth; day++)
            {
                string shift = dayMap.GetValueOrDefault(day, ShiftCodes.Off);
                if (ShiftCodes.IsWorking(shift))
                {
                    currentConsecutiveWork++;
                    if (currentConsecutiveWork > staff.MaxConsecutiveDays)
                    {
                        warnings.Add(new ValidationWarning
                        {
                            StaffMemberId = staff.Id,
                            StaffName = staff.Name,
                            Day = day,
                            RuleName = "최대 연속 근무일",
                            Message = $"'{staff.Name}'에게 {day}일까지 {currentConsecutiveWork}일 연속 근무가 배정되었습니다(최대 {staff.MaxConsecutiveDays}일).",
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
                            RuleName = "희망 휴무일 근무 금지",
                            Message = $"'{staff.Name}'의 희망 휴무일인 {w.Day}일에 {actualShift} 근무가 배정되었습니다.",
                            IsHardViolation = true
                        });
                    }
                }
            }

            int totalWorkingShiftsNeeded = 6 * daysInMonth + Enumerable.Range(1, daysInMonth).Count(day =>
            {
                var date = new DateTime(year, month, day);
                return date.DayOfWeek == DayOfWeek.Monday || date.DayOfWeek == DayOfWeek.Friday;
            });
            int totalOffDaysRequired = staffMembers.Count * daysInMonth - totalWorkingShiftsNeeded;
            int minimumOffDays = totalOffDaysRequired / Math.Max(1, staffMembers.Count);
            int maximumOffDays = (totalOffDaysRequired + Math.Max(1, staffMembers.Count) - 1) / Math.Max(1, staffMembers.Count);
            if (totalOffDays < minimumOffDays || totalOffDays > maximumOffDays)
            {
                warnings.Add(new ValidationWarning
                {
                    StaffMemberId = staff.Id,
                    StaffName = staff.Name,
                    RuleName = "월 휴무일 고르게 나누기",
                    Message = $"'{staff.Name}'의 이번 달 휴무가 {totalOffDays}일입니다. {minimumOffDays}~{maximumOffDays}일이어야 합니다.",
                    IsHardViolation = true
                });
            }
        }

        return warnings;
    }
}
