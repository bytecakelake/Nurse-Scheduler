using System;
using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using Xunit;

namespace NurseScheduler.Tests;

public class SchedulerEngineTests
{
    private List<StaffMemberEntity> CreateStandardStaffRoster()
    {
        return
        [
            new StaffMemberEntity { TenureMonths = 24, Id = 1, Name = "김수간", Role = NurseRole.Leader, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 2, Name = "이간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 3, Name = "박간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 4, Name = "최간호", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 5, Name = "정신규", Role = NurseRole.Newbie, TeamId = 1, MaxConsecutiveDays = 4 },

            new StaffMemberEntity { TenureMonths = 24, Id = 6, Name = "한수간", Role = NurseRole.Leader, TeamId = 2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 7, Name = "윤간호", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 8, Name = "장간호", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 9, Name = "임간호", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
            new StaffMemberEntity { TenureMonths = 24, Id = 10, Name = "강신규", Role = NurseRole.Newbie, TeamId = 2, MaxConsecutiveDays = 4 },
        ];
    }

    [Fact]
    public void GenerateSchedule_StandardRoster_MustBeFeasibleWithZeroViolations()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 5,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 100
        };

        var result = engine.GenerateSchedule(request);

        Assert.True(result.IsFeasible, result.ErrorMessage ?? "Solver should find feasible solution");
        Assert.Empty(result.Warnings);
        Assert.Equal(31, result.DaysInMonth);
    }

    [Fact]
    public void DailyStaffing_MustHaveExactD_E_N_PerTeam_And_M_OnMonFri()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 6,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 1234,
            Options = TestRosters.Quick()
        };

        var result = engine.GenerateSchedule(request);
        Assert.True(result.IsFeasible);

        int daysInMonth = DateTime.DaysInMonth(2026, 6);
        for (int d = 1; d <= daysInMonth; d++)
        {
            var date = new DateTime(2026, 6, d);
            bool isMonOrFri = date.DayOfWeek == DayOfWeek.Monday || date.DayOfWeek == DayOfWeek.Friday;

            int t1D = 0, t1E = 0, t1N = 0;
            int t2D = 0, t2E = 0, t2N = 0;
            int totalM = 0;

            foreach (var s in staff)
            {
                string shift = result.Assignments[s.Id][d];
                if (s.TeamId == 1)
                {
                    if (shift == ShiftCodes.Day) t1D++;
                    if (shift == ShiftCodes.Evening) t1E++;
                    if (shift == ShiftCodes.Night) t1N++;
                }
                else
                {
                    if (shift == ShiftCodes.Day) t2D++;
                    if (shift == ShiftCodes.Evening) t2E++;
                    if (shift == ShiftCodes.Night) t2N++;
                }

                if (shift == ShiftCodes.Mid) totalM++;
            }

            Assert.Equal(1, t1D);
            Assert.Equal(1, t1E);
            Assert.Equal(1, t1N);

            Assert.Equal(1, t2D);
            Assert.Equal(1, t2E);
            Assert.Equal(1, t2N);

            if (isMonOrFri)
            {
                Assert.Equal(1, totalM);
            }
            else
            {
                Assert.Equal(0, totalM);
            }
        }
    }

    [Fact]
    public void LeaderRole_MustNeverReceiveEveningAndMustHaveFourNightsInTwo2NightBlocks()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 7,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 777,
            Options = TestRosters.Quick()
        };

        var result = engine.GenerateSchedule(request);
        Assert.True(result.IsFeasible);

        var leaders = staff.Where(s => s.Role == NurseRole.Leader).ToList();
        int daysInMonth = DateTime.DaysInMonth(2026, 7);

        foreach (var leader in leaders)
        {
            var shifts = Enumerable.Range(1, daysInMonth).Select(d => result.Assignments[leader.Id][d]).ToList();

            // 1. Leader must never receive Evening (E)
            Assert.DoesNotContain(ShiftCodes.Evening, shifts);

            // 2. Exactly 4 Night shifts
            int nightCount = shifts.Count(s => s == ShiftCodes.Night);
            Assert.Equal(4, nightCount);

            // 3. Structured as two 2-consecutive-night blocks
            var nightDays = Enumerable.Range(1, daysInMonth).Where(d => result.Assignments[leader.Id][d] == ShiftCodes.Night).ToList();
            int pairs = 0;
            for (int i = 0; i < nightDays.Count - 1; i++)
            {
                if (nightDays[i + 1] == nightDays[i] + 1)
                {
                    pairs++;
                    i++;
                }
            }
            Assert.Equal(2, pairs);
        }
    }

    [Fact]
    public void NonDelegates_MustNeverReceiveNightShifts()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        // 한 사람이 한 달에 밤 근무를 7회까지만 하므로 팀마다 추가 밤 근무자가 4명 이상 필요하다. 11, 12번(팀마다 일반 한 명)을 추가 밤 근무자에서 뺀다.
        staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = 11, Name = "추가1", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 });
        staff.Add(new StaffMemberEntity { TenureMonths = 24, Id = 12, Name = "추가2", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 });
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 8,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 888,
            Options = TestRosters.Quick()
        };

        var result = engine.GenerateSchedule(request);
        Assert.True(result.IsFeasible, result.ErrorMessage);

        var nonDelegates = staff.Where(s => s.Role != NurseRole.Leader && !delegates.Contains(s.Id)).ToList();
        int daysInMonth = DateTime.DaysInMonth(2026, 8);

        foreach (var nd in nonDelegates)
        {
            for (int d = 1; d <= daysInMonth; d++)
            {
                Assert.NotEqual(ShiftCodes.Night, result.Assignments[nd.Id][d]);
            }
        }
    }

    [Fact]
    public void WantedOff_MustBeAbsolutePriority()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var wanted = new List<WantedOffEntity>
        {
            new() { StaffMemberId = 1, Year = 2026, Month = 9, Day = 5 },
            new() { StaffMemberId = 2, Year = 2026, Month = 9, Day = 10 },
            new() { StaffMemberId = 5, Year = 2026, Month = 9, Day = 15 },
            new() { StaffMemberId = 6, Year = 2026, Month = 9, Day = 20 },
        };

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 9,
            StaffMembers = staff,
            WantedRequests = wanted,
            LeaderNightDelegates = delegates,
            RandomSeed = 999,
            Options = TestRosters.Quick()
        };

        var result = engine.GenerateSchedule(request);
        Assert.True(result.IsFeasible);

        foreach (var w in wanted)
        {
            string assigned = result.Assignments[w.StaffMemberId][w.Day];
            Assert.True(ShiftCodes.IsOff(assigned), $"Staff {w.StaffMemberId} on Day {w.Day} must be OFF/W but was {assigned}");
        }
    }

    [Fact]
    public void WantedOff_MustNotFollowNight()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };
        var wanted = new List<WantedOffEntity>
        {
            new() { StaffMemberId = 2, Year = 2026, Month = 9, Day = 10 }
        };

        var result = engine.GenerateSchedule(new ScheduleRequest
        {
            Year = 2026,
            Month = 9,
            StaffMembers = staff,
            WantedRequests = wanted,
            LeaderNightDelegates = delegates,
            RandomSeed = 1001,
            Options = TestRosters.Quick()
        });

        Assert.True(result.IsFeasible, result.ErrorMessage);
        Assert.Equal(ShiftCodes.WantedOff, result.Assignments[2][10]);
        Assert.NotEqual(ShiftCodes.Night, result.Assignments[2][9]);
    }

    [Fact]
    public void MonthlyOffDays_MustBeDistributedWithinOneDay()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var result = engine.GenerateSchedule(new ScheduleRequest
        {
            Year = 2026,
            Month = 9,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 1002,
            Options = TestRosters.Quick()
        });

        Assert.True(result.IsFeasible, result.ErrorMessage);
        var offCounts = staff.Select(member => result.Assignments[member.Id].Values.Count(ShiftCodes.IsOff)).ToList();
        Assert.InRange(offCounts.Max() - offCounts.Min(), 0, 1);
    }

    [Fact]
    public void MonthlyOffDays_AreBalancedAcrossAllStaff()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var result = engine.GenerateSchedule(new ScheduleRequest
        {
            Year = 2026,
            Month = 5,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 42,
            Options = TestRosters.Quick()
        });

        Assert.True(result.IsFeasible, result.ErrorMessage);

        var offCounts = staff
            .Select(member => result.Assignments[member.Id].Values.Count(ShiftCodes.IsOff))
            .ToList();

        Assert.InRange(offCounts.Max() - offCounts.Min(), 0, 1);
    }

    private static void AssertBalanced(
        IEnumerable<StaffMemberEntity> staff,
        string shift,
        ScheduleResult result)
    {
        var counts = staff
            .Select(member => result.Assignments[member.Id].Values.Count(value => value == shift))
            .ToList();

        Assert.InRange(counts.Max() - counts.Min(), 0, 1);
    }

    [Fact]
    public void TransitionsAndNightRest_NoEtoD_And_TwoOffsAfterNight()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 10,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 1010,
            Options = TestRosters.Quick()
        };

        var result = engine.GenerateSchedule(request);
        Assert.True(result.IsFeasible);

        int daysInMonth = DateTime.DaysInMonth(2026, 10);

        foreach (var s in staff)
        {
            for (int d = 1; d <= daysInMonth; d++)
            {
                string shift = result.Assignments[s.Id][d];

                // Check E -> D
                if (d < daysInMonth && shift == ShiftCodes.Evening)
                {
                    string next = result.Assignments[s.Id][d + 1];
                    Assert.NotEqual(ShiftCodes.Day, next);
                }

                // Check 2 OFFs after Night sequence ends
                if (shift == ShiftCodes.Night)
                {
                    bool isNightEnd = (d == daysInMonth) || (result.Assignments[s.Id][d + 1] != ShiftCodes.Night);
                    if (isNightEnd)
                    {
                        if (d + 1 <= daysInMonth)
                        {
                            Assert.True(ShiftCodes.IsOff(result.Assignments[s.Id][d + 1]), $"Day {d + 1} must be OFF after night sequence end on day {d}");
                        }
                        if (d + 2 <= daysInMonth)
                        {
                            Assert.True(ShiftCodes.IsOff(result.Assignments[s.Id][d + 2]), $"Day {d + 2} must be OFF after night sequence end on day {d}");
                        }
                    }
                }
            }
        }
    }

    [Fact]
    public void NewbiePairing_CannotWorkSameShiftOnSameDay()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 11,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 1111,
            Options = TestRosters.Quick()
        };

        var result = engine.GenerateSchedule(request);
        Assert.True(result.IsFeasible);

        var t1Newbie = staff.First(s => s.TeamId == 1 && s.Role == NurseRole.Newbie);
        var t2Newbie = staff.First(s => s.TeamId == 2 && s.Role == NurseRole.Newbie);
        int daysInMonth = DateTime.DaysInMonth(2026, 11);

        for (int d = 1; d <= daysInMonth; d++)
        {
            string s1 = result.Assignments[t1Newbie.Id][d];
            string s2 = result.Assignments[t2Newbie.Id][d];

            if (ShiftCodes.IsWorking(s1) && ShiftCodes.IsWorking(s2))
            {
                Assert.NotEqual(s1, s2);
            }
        }
    }

    [Fact]
    public void Carryover_WorkingDaysAndNightRestEvaluatedCorrectly()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var carryover = new Dictionary<uint, PreviousMonthCarryover>
        {
            // Staff 2 worked 4 consecutive days at month end -> Day 1 MUST be OFF
            [2] = new() { StaffMemberId = 2, ConsecutiveWorkDaysAtMonthEnd = 4 },
            // Staff 3 ended month on Evening -> Day 1 CANNOT be Day (D)
            [3] = new() { StaffMemberId = 3, Last4DaysShifts = [ShiftCodes.Off, ShiftCodes.Off, ShiftCodes.Off, ShiftCodes.Evening] },
            // Staff 4 ended month on Night -> Day 1 must either be Night (if streak <=3) or OFF (and Day 2 OFF)
            [4] = new() { StaffMemberId = 4, ConsecutiveNightsAtMonthEnd = 2, OffDaysAfterLastNightAtMonthEnd = 0 }
        };

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 12,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            Carryover = carryover,
            RandomSeed = 1212,
            Options = TestRosters.Quick()
        };

        var result = engine.GenerateSchedule(request);
        Assert.True(result.IsFeasible);

        // Staff 2 must be OFF on Day 1
        Assert.True(ShiftCodes.IsOff(result.Assignments[2][1]));

        // Staff 3 must NOT be Day on Day 1
        Assert.NotEqual(ShiftCodes.Day, result.Assignments[3][1]);

        // Staff 4: If Day 1 is not Night, then Day 1 and 2 must be OFF
        string s4Day1 = result.Assignments[4][1];
        if (s4Day1 != ShiftCodes.Night)
        {
            Assert.True(ShiftCodes.IsOff(s4Day1));
            Assert.True(ShiftCodes.IsOff(result.Assignments[4][2]));
        }
    }

    [Fact]
    public void SeedVariation_ProducesDiverseSchedules()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster();
        var delegates = new HashSet<uint> { 2, 3, 4, 5, 7, 8, 9, 10 };

        var req1 = new ScheduleRequest
        {
            Year = 2026,
            Month = 5,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 1,
            Options = TestRosters.Quick()
        };

        var req2 = new ScheduleRequest
        {
            Year = 2026,
            Month = 5,
            StaffMembers = staff,
            LeaderNightDelegates = delegates,
            RandomSeed = 99999,
            Options = TestRosters.Quick()
        };

        var res1 = engine.GenerateSchedule(req1);
        var res2 = engine.GenerateSchedule(req2);

        Assert.True(res1.IsFeasible);
        Assert.True(res2.IsFeasible);

        // Count differences
        int diffCount = 0;
        foreach (var s in staff)
        {
            for (int d = 1; d <= 31; d++)
            {
                if (res1.Assignments[s.Id][d] != res2.Assignments[s.Id][d])
                {
                    diffCount++;
                }
            }
        }

        Assert.True(diffCount > 0, "Different random seeds should generate different valid schedules");
    }

    [Fact]
    public void InfeasibilityDiagnostics_ReportsDetailedConflict()
    {
        var engine = new CpSatSchedulerEngine();
        var staff = CreateStandardStaffRoster().Take(3).ToList(); // only 3 staff total for both teams!

        var request = new ScheduleRequest
        {
            Year = 2026,
            Month = 5,
            StaffMembers = staff,
            Teams = [new TeamEntity { Id = 1, Name = "1팀" }, new TeamEntity { Id = 2, Name = "2팀" }],
            RandomSeed = 42,
            Options = TestRosters.Quick()
        };

        var result = engine.GenerateSchedule(request);

        Assert.False(result.IsFeasible);
        Assert.NotEmpty(result.DiagnosticBottlenecks);
        Assert.Contains(result.DiagnosticBottlenecks, b => b.Contains("인력 부족"));
        Assert.Contains(result.DiagnosticBottlenecks, b => b.StartsWith("[2팀 인력 부족]") && b.Contains("현재 0명")); // 직원이 없는 팀도 이름과 함께 알린다.
    }
}

