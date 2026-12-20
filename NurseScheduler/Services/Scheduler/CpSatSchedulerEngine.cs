using System;
using System.Collections.Generic;
using System.Linq;
using Google.OrTools.Sat;
using NurseScheduler.Models;

namespace NurseScheduler.Services.Scheduler;

public class CpSatSchedulerEngine
{
    public ScheduleResult GenerateSchedule(ScheduleRequest request)
    {
        var result = new ScheduleResult
        {
            Year = request.Year,
            Month = request.Month
        };

        // 1. Pre-validation
        var (isValid, issues) = InfeasibilityDiagnostics.PreValidate(request);
        if (!isValid)
        {
            result.IsFeasible = false;
            result.ErrorMessage = "스케줄 생성 전제 조건 불일치";
            result.DiagnosticBottlenecks = issues;
            return result;
        }

        int daysInMonth = DateTime.DaysInMonth(request.Year, request.Month);
        var model = new CpModel();

        var staffList = request.StaffMembers;
        var shifts = ShiftCodes.AllShifts; // D, E, N, M, OFF

        // Decision Variables: x[staffId, day, shift]
        var x = new Dictionary<(uint StaffId, int Day, string Shift), BoolVar>();

        foreach (var staff in staffList)
        {
            for (int d = 1; d <= daysInMonth; d++)
            {
                foreach (var shift in shifts)
                {
                    x[(staff.Id, d, shift)] = model.NewBoolVar($"x_{staff.Id}_{d}_{shift}");
                }
            }
        }

        // 1. Exactly one shift per staff member per day
        foreach (var staff in staffList)
        {
            for (int d = 1; d <= daysInMonth; d++)
            {
                var staffDayShifts = shifts.Select(s => x[(staff.Id, d, s)]).ToList();
                model.Add(LinearExpr.Sum(staffDayShifts) == 1);
            }
        }

        // 2. Daily team staffing: Team 1 has 1 D, 1 E, 1 N; Team 2 has 1 D, 1 E, 1 N
        var t1Staff = staffList.Where(s => s.Team == NurseTeam.Team1).ToList();
        var t2Staff = staffList.Where(s => s.Team == NurseTeam.Team2).ToList();

        for (int d = 1; d <= daysInMonth; d++)
        {
            // Team 1
            model.Add(LinearExpr.Sum(t1Staff.Select(s => x[(s.Id, d, ShiftCodes.Day)])) == 1);
            model.Add(LinearExpr.Sum(t1Staff.Select(s => x[(s.Id, d, ShiftCodes.Evening)])) == 1);
            model.Add(LinearExpr.Sum(t1Staff.Select(s => x[(s.Id, d, ShiftCodes.Night)])) == 1);

            // Team 2
            model.Add(LinearExpr.Sum(t2Staff.Select(s => x[(s.Id, d, ShiftCodes.Day)])) == 1);
            model.Add(LinearExpr.Sum(t2Staff.Select(s => x[(s.Id, d, ShiftCodes.Evening)])) == 1);
            model.Add(LinearExpr.Sum(t2Staff.Select(s => x[(s.Id, d, ShiftCodes.Night)])) == 1);
        }

        // 3. M shift: Exactly 1 on Mon and Fri; 0 on Tue, Wed, Thu, Sat, Sun
        for (int d = 1; d <= daysInMonth; d++)
        {
            var date = new DateTime(request.Year, request.Month, d);
            bool isMonOrFri = date.DayOfWeek == DayOfWeek.Monday || date.DayOfWeek == DayOfWeek.Friday;

            var mShifts = staffList.Select(s => x[(s.Id, d, ShiftCodes.Mid)]).ToList();
            if (isMonOrFri)
            {
                model.Add(LinearExpr.Sum(mShifts) == 1);
            }
            else
            {
                model.Add(LinearExpr.Sum(mShifts) == 0);
            }
        }

        // 4. Leader role restrictions
        foreach (var staff in staffList)
        {
            if (staff.Role == NurseRole.Leader)
            {
                // Leader CANNOT receive E
                for (int d = 1; d <= daysInMonth; d++)
                {
                    model.Add(x[(staff.Id, d, ShiftCodes.Evening)] == 0);
                }

                // Leader receives strictly 4 N shifts total
                var leaderNights = Enumerable.Range(1, daysInMonth).Select(d => x[(staff.Id, d, ShiftCodes.Night)]).ToList();
                model.Add(LinearExpr.Sum(leaderNights) == 4);

                // Exactly two 2-consecutive-night blocks (N-N, N-N)
                var pairVars = new List<BoolVar>();
                for (int d = 1; d <= daysInMonth - 1; d++)
                {
                    var pair = model.NewBoolVar($"leader_pair_{staff.Id}_{d}");
                    pairVars.Add(pair);

                    // pair <=> x[d, N] and x[d+1, N]
                    model.Add(pair <= x[(staff.Id, d, ShiftCodes.Night)]);
                    model.Add(pair <= x[(staff.Id, d + 1, ShiftCodes.Night)]);
                    model.Add(pair >= x[(staff.Id, d, ShiftCodes.Night)] + x[(staff.Id, d + 1, ShiftCodes.Night)] - 1);
                }

                // Exactly 2 pairs total
                model.Add(LinearExpr.Sum(pairVars) == 2);

                // No overlapping pairs (no 3 consecutive nights for Leader)
                for (int d = 0; d < pairVars.Count - 1; d++)
                {
                    model.Add(pairVars[d] + pairVars[d + 1] <= 1);
                }
            }
            else
            {
                // Non-leader night delegates rule:
                // Only selected night delegates can work N. Non-delegates receive 0 N.
                bool isDelegate = request.LeaderNightDelegates.Contains(staff.Id);
                if (!isDelegate)
                {
                    for (int d = 1; d <= daysInMonth; d++)
                    {
                        model.Add(x[(staff.Id, d, ShiftCodes.Night)] == 0);
                    }
                }
            }
        }

        // 5. Wanted-off requests: Absolute hard priority -> forces OFF
        foreach (var w in request.WantedRequests)
        {
            if (w.Year == request.Year && w.Month == request.Month && w.Day >= 1 && w.Day <= daysInMonth)
            {
                if (x.ContainsKey((w.StaffMemberId, w.Day, ShiftCodes.Off)))
                {
                    model.Add(x[(w.StaffMemberId, w.Day, ShiftCodes.Off)] == 1);

                    // A wanted-off day may not immediately follow a Night shift.
                    if (w.Day > 1)
                    {
                        model.Add(x[(w.StaffMemberId, w.Day - 1, ShiftCodes.Night)] == 0);
                    }
                    else if (request.Carryover.TryGetValue(w.StaffMemberId, out var carry) &&
                             carry.Last4DaysShifts.LastOrDefault() == ShiftCodes.Night)
                    {
                        // The previous month's final Night is the day before day 1.
                        model.Add(x[(w.StaffMemberId, w.Day, ShiftCodes.Off)] == 0);
                    }
                }
            }
        }

        // 6. Monthly OFF + wanted-off days are distributed as evenly as possible.
        int totalWorkingShiftsNeeded = 6 * daysInMonth + Enumerable.Range(1, daysInMonth).Count(d =>
        {
            var date = new DateTime(request.Year, request.Month, d);
            return date.DayOfWeek == DayOfWeek.Monday || date.DayOfWeek == DayOfWeek.Friday;
        });
        int totalOffDays = staffList.Count * daysInMonth - totalWorkingShiftsNeeded;
        int minimumOffDays = totalOffDays / Math.Max(1, staffList.Count);
        int maximumOffDays = (totalOffDays + Math.Max(1, staffList.Count) - 1) / Math.Max(1, staffList.Count);

        foreach (var staff in staffList)
        {
            var offCount = LinearExpr.Sum(Enumerable.Range(1, daysInMonth)
                .Select(day => x[(staff.Id, day, ShiftCodes.Off)]));
            model.Add(offCount >= minimumOffDays);
            model.Add(offCount <= maximumOffDays);
        }

        // 7. Working-day continuity: Max 4 consecutive working days, with mandatory OFF after 4
        // Working shifts: D, E, N, M
        foreach (var staff in staffList)
        {
            // Work indicator variables: W[s, d]
            var workIndicators = new List<LinearExpr>();
            for (int d = 1; d <= daysInMonth; d++)
            {
                var workExpr = x[(staff.Id, d, ShiftCodes.Day)] +
                               x[(staff.Id, d, ShiftCodes.Evening)] +
                               x[(staff.Id, d, ShiftCodes.Night)] +
                               x[(staff.Id, d, ShiftCodes.Mid)];
                workIndicators.Add(workExpr);
            }

            // Window of 5 consecutive days inside month: sum <= 4
            for (int d = 0; d <= daysInMonth - 5; d++)
            {
                var window = workIndicators.Skip(d).Take(5).ToList();
                model.Add(LinearExpr.Sum(window) <= staff.MaxConsecutiveDays);
            }

            // Carryover working days: C_prev + C_curr <= 4
            if (request.Carryover.TryGetValue(staff.Id, out var carry) && carry.ConsecutiveWorkDaysAtMonthEnd > 0)
            {
                int cPrev = carry.ConsecutiveWorkDaysAtMonthEnd;
                int maxAllowedInStart = Math.Max(0, staff.MaxConsecutiveDays - cPrev);
                int checkWindow = Math.Min(daysInMonth, staff.MaxConsecutiveDays + 1 - cPrev);

                if (checkWindow > 0)
                {
                    var startWindow = workIndicators.Take(checkWindow).ToList();
                    model.Add(LinearExpr.Sum(startWindow) <= maxAllowedInStart);
                }
            }
        }

        // 8. Max 3 consecutive N shifts for any nurse
        foreach (var staff in staffList)
        {
            for (int d = 1; d <= daysInMonth - 3; d++)
            {
                var nWindow = new List<BoolVar>
                {
                    x[(staff.Id, d, ShiftCodes.Night)],
                    x[(staff.Id, d + 1, ShiftCodes.Night)],
                    x[(staff.Id, d + 2, ShiftCodes.Night)],
                    x[(staff.Id, d + 3, ShiftCodes.Night)]
                };
                model.Add(LinearExpr.Sum(nWindow) <= 3);
            }

            // Carryover consecutive nights
            if (request.Carryover.TryGetValue(staff.Id, out var carry) && carry.ConsecutiveNightsAtMonthEnd > 0)
            {
                int nPrev = carry.ConsecutiveNightsAtMonthEnd;
                if (nPrev >= 3)
                {
                    model.Add(x[(staff.Id, 1, ShiftCodes.Night)] == 0);
                }
                else if (nPrev == 2 && daysInMonth >= 2)
                {
                    model.Add(x[(staff.Id, 1, ShiftCodes.Night)] + x[(staff.Id, 2, ShiftCodes.Night)] <= 1);
                }
                else if (nPrev == 1 && daysInMonth >= 3)
                {
                    model.Add(x[(staff.Id, 1, ShiftCodes.Night)] + x[(staff.Id, 2, ShiftCodes.Night)] + x[(staff.Id, 3, ShiftCodes.Night)] <= 2);
                }
            }
        }

        // 9. Night rest: Exactly 2 consecutive OFF days forced immediately after every night sequence
        foreach (var staff in staffList)
        {
            for (int d = 1; d <= daysInMonth - 1; d++)
            {
                var endNight = model.NewBoolVar($"end_night_{staff.Id}_{d}");
                // endNight is true when x[d, N] == 1 and x[d+1, N] == 0
                model.Add(endNight >= x[(staff.Id, d, ShiftCodes.Night)] - x[(staff.Id, d + 1, ShiftCodes.Night)]);

                // If endNight is true, day d+1 must be OFF
                model.Add(x[(staff.Id, d + 1, ShiftCodes.Off)] >= endNight);

                // and day d+2 must be OFF (if within month)
                if (d + 2 <= daysInMonth)
                {
                    model.Add(x[(staff.Id, d + 2, ShiftCodes.Off)] >= endNight);
                }
            }

            // Carryover night rest
            if (request.Carryover.TryGetValue(staff.Id, out var carry))
            {
                if (carry.ConsecutiveNightsAtMonthEnd > 0)
                {
                    // Previous month ended on Night.
                    // If Day 1 is not Night, then Day 1 and Day 2 must be OFF.
                    var day1Night = x[(staff.Id, 1, ShiftCodes.Night)];
                    var day1Off = x[(staff.Id, 1, ShiftCodes.Off)];
                    model.Add(day1Off >= 1 - day1Night);

                    if (daysInMonth >= 2)
                    {
                        var day2Off = x[(staff.Id, 2, ShiftCodes.Off)];
                        model.Add(day2Off >= 1 - day1Night);
                    }
                }
                else if (carry.OffDaysAfterLastNightAtMonthEnd == 1)
                {
                    // Previous month ended with 1 OFF after Night -> Day 1 must be OFF.
                    model.Add(x[(staff.Id, 1, ShiftCodes.Off)] == 1);
                }
            }
        }

        // 10. E -> D strictly forbidden
        foreach (var staff in staffList)
        {
            for (int d = 1; d <= daysInMonth - 1; d++)
            {
                model.Add(x[(staff.Id, d, ShiftCodes.Evening)] + x[(staff.Id, d + 1, ShiftCodes.Day)] <= 1);
            }

            // Carryover E -> D
            if (request.Carryover.TryGetValue(staff.Id, out var carry) && carry.Last4DaysShifts.Count > 0)
            {
                string lastShift = carry.Last4DaysShifts[^1];
                if (lastShift == ShiftCodes.Evening)
                {
                    model.Add(x[(staff.Id, 1, ShiftCodes.Day)] == 0);
                }
            }
        }

        // 11. Newbie cross-team pairing prohibition
        var t1Newbies = staffList.Where(s => s.Team == NurseTeam.Team1 && s.Role == NurseRole.Newbie).ToList();
        var t2Newbies = staffList.Where(s => s.Team == NurseTeam.Team2 && s.Role == NurseRole.Newbie).ToList();

        if (t1Newbies.Count > 0 && t2Newbies.Count > 0)
        {
            for (int d = 1; d <= daysInMonth; d++)
            {
                foreach (var shift in ShiftCodes.WorkingShifts)
                {
                    var t1Expr = LinearExpr.Sum(t1Newbies.Select(s => x[(s.Id, d, shift)]));
                    var t2Expr = LinearExpr.Sum(t2Newbies.Select(s => x[(s.Id, d, shift)]));
                    model.Add(t1Expr + t2Expr <= 1);
                }
            }
        }

        // 12. Objective / Soft Constraints for Fairness
        // Balance each shift type before balancing total working days.
        int avgWorkingShiftsPerStaff = totalWorkingShiftsNeeded / Math.Max(1, staffList.Count);

        var shiftPenalties = new List<IntVar>();

        AddShiftFairness(ShiftCodes.Day, staffList.GroupBy(s => s.Team));
        AddShiftFairness(ShiftCodes.Evening, staffList.Where(s => s.Role != NurseRole.Leader).GroupBy(s => s.Team));
        AddShiftFairness(
            ShiftCodes.Night,
            staffList.Where(s => s.Role == NurseRole.Leader || request.LeaderNightDelegates.Contains(s.Id)).GroupBy(s => s.Team));
        AddShiftFairness(ShiftCodes.Mid, [staffList]);

        void AddShiftFairness(
            string shift,
            IEnumerable<IEnumerable<StaffMemberEntity>> groups)
        {
            foreach (var group in groups)
            {
                var eligible = group.ToList();
                if (eligible.Count == 0)
                {
                    continue;
                }

                int required = shift == ShiftCodes.Mid
                    ? Enumerable.Range(1, daysInMonth).Count(day =>
                    {
                        var date = new DateTime(request.Year, request.Month, day);
                        return date.DayOfWeek == DayOfWeek.Monday || date.DayOfWeek == DayOfWeek.Friday;
                    })
                    : daysInMonth;

                foreach (var staff in eligible)
                {
                    var count = LinearExpr.Sum(Enumerable.Range(1, daysInMonth)
                        .Select(day => x[(staff.Id, day, shift)]));
                    var deviation = model.NewIntVar(0, daysInMonth * eligible.Count, $"{shift}_fairness_{staff.Id}");
                    var scaledCount = count * eligible.Count;
                    model.Add(deviation >= scaledCount - required);
                    model.Add(deviation >= required - scaledCount);
                    shiftPenalties.Add(deviation);
                }
            }
        }

        var workPenalties = new List<IntVar>();
        foreach (var staff in staffList)
        {
            var workCount = model.NewIntVar(0, daysInMonth, $"work_count_{staff.Id}");
            var workList = Enumerable.Range(1, daysInMonth).Select(d =>
                x[(staff.Id, d, ShiftCodes.Day)] +
                x[(staff.Id, d, ShiftCodes.Evening)] +
                x[(staff.Id, d, ShiftCodes.Night)] +
                x[(staff.Id, d, ShiftCodes.Mid)]
            ).ToList();

            model.Add(workCount == LinearExpr.Sum(workList));

            // Deviation from average
            var dev = model.NewIntVar(0, daysInMonth, $"work_dev_{staff.Id}");
            model.Add(dev >= workCount - avgWorkingShiftsPerStaff);
            model.Add(dev >= avgWorkingShiftsPerStaff - workCount);
            workPenalties.Add(dev);
        }

        model.Minimize(
            LinearExpr.Sum(shiftPenalties) * (daysInMonth + 1) +
            LinearExpr.Sum(workPenalties));

        // Solver Setup & Random Seed
        var solver = new CpSolver();
        int fairnessSafeGap = CpSatSolverSettings.ComputeFairnessSafeGap(
            daysInMonth, staffList.Count, totalWorkingShiftsNeeded, minimumOffDays, maximumOffDays);
        solver.StringParameters = CpSatSolverSettings.Build(
            request.RandomSeed,
            CpSatSolverSettings.ResolveWorkerCount(Environment.ProcessorCount),
            fairnessSafeGap);

        var status = solver.Solve(model);

        if (status == CpSolverStatus.Optimal || status == CpSolverStatus.Feasible)
        {
            result.IsFeasible = true;
            result.Assignments = [];

            foreach (var staff in staffList)
            {
                result.Assignments[staff.Id] = [];
                for (int d = 1; d <= daysInMonth; d++)
                {
                    string assignedShift = ShiftCodes.Off;
                    foreach (var shift in shifts)
                    {
                        if (solver.Value(x[(staff.Id, d, shift)]) == 1)
                        {
                            assignedShift = shift;
                            break;
                        }
                    }

                    if (assignedShift == ShiftCodes.Off && request.WantedRequests.Any(w =>
                        w.StaffMemberId == staff.Id && w.Year == request.Year && w.Month == request.Month && w.Day == d))
                    {
                        assignedShift = ShiftCodes.WantedOff;
                    }
                    result.Assignments[staff.Id][d] = assignedShift;
                }
            }

            // Real-time validation verification
            result.Warnings = RosterValidator.ValidateRoster(
                request.Year,
                request.Month,
                request.StaffMembers,
                result.Assignments,
                request.WantedRequests,
                request.LeaderNightDelegates,
                request.Carryover
            );
        }
        else
        {
            result.IsFeasible = false;
            result.ErrorMessage = $"스케줄 생성 불가능 (CP-SAT 상태: {status})";
            result.DiagnosticBottlenecks = InfeasibilityDiagnostics.DiagnoseSolverFailure(request);
        }

        return result;
    }
}

