using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using NurseScheduler.Models;
using Xunit;
namespace NurseScheduler.Tests;
public sealed class StressTmp
{
    [Fact]
    public void Loop()
    {
        var sb = new StringBuilder();
        int bad = 0, n = 0;
        var end = DateTime.UtcNow.AddSeconds(150);
        while (DateTime.UtcNow < end && bad < 3)
        {
            for (int k = 0; k < 200; k++)
            {
                n++;
                var members = Enumerable.Range(1, 10).Select(id => new StaffMemberEntity { Id = (uint)id, Name = "n" + id, Role = NurseRole.General, TeamId = (uint)(1 + id % 2) }).ToList();
                members.Add(new StaffMemberEntity { Id = 11, Name = "x", Role = NurseRole.General, TeamId = 3, LastWorkMonth = 202604 });
                members[0].LastWorkMonth = 202604;
                var req = new ScheduleRequest { Year = 2026, Month = 5, StaffMembers = members,
                    Teams = [new TeamEntity { Id = 1, Name = "a" }, new TeamEntity { Id = 2, Name = "b" }],
                    WantedRequests = [new WantedOffEntity { StaffMemberId = 1, Year = 2026, Month = 5, Day = 1 }, new WantedOffEntity { StaffMemberId = 11, Year = 2026, Month = 5, Day = 9 }],
                    LeaderNightDelegates = new HashSet<uint> { 1, 2, 3, 11 } };
                var w = req.WorkingStaff; var ids = w.Select(s => s.Id).ToHashSet();
                int staff = w.Count, teams = req.MonthTeams.Count;
                int wanted = req.WantedRequests.Count(x => x.Year == req.Year && x.Month == req.Month && ids.Contains(x.StaffMemberId));
                int extra = req.LeaderNightDelegates.Count(ids.Contains);
                if (staff != 9 || teams != 2 || wanted != 0 || extra != 2)
                {
                    bad++; sb.AppendLine($"BAD iter={n} staff={staff} teams={teams} wanted={wanted} extra={extra} wsIds={string.Join(',', w.Select(s => s.Id))} ids={string.Join(',', ids.OrderBy(x=>x))}");
                }
            }
            Thread.Sleep(5);
        }
        Assert.True(bad == 0, "STRESS_RESULT iterations=" + n + " bad=" + bad + "\n" + sb);
        Console.WriteLine("STRESS_OK iterations=" + n);
    }
}
