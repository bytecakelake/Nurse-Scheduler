using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.Services.Scheduler;
using SQLite.Framework;
using SQLite.Framework.Enums;

namespace NurseScheduler.Services;

public class DatabaseService : IDisposable
{
    private readonly SQLiteDatabase _db;
    private readonly string _dbPath;

    public DatabaseService(string? customPath = null)
    {
        if (string.IsNullOrWhiteSpace(customPath))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var appDir = Path.Combine(appData, "NurseScheduler");
            Directory.CreateDirectory(appDir);
            _dbPath = Path.Combine(appDir, "nurse_scheduler.db");
        }
        else
        {
            _dbPath = customPath;
            var dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
        }

        // SQLite.Framework는 여러 스레드의 읽기를 SQLite의 직렬화 모드에 맡긴다. macOS의 시스템 SQLite는
        // 직렬화 모드가 기본이 아니어서, FullMutex로 켜지 않으면 동시에 읽을 때 프로세스가 강제 종료된다.
        var options = new SQLiteOptionsBuilder(_dbPath)
            .UseOpenFlags(SQLiteOpenFlags.ReadWrite | SQLiteOpenFlags.Create | SQLiteOpenFlags.FullMutex)
            .Build();

        _db = new SQLiteDatabase(options);
        Initialize();
    }

    private void Initialize()
    {
        _db.OpenConnection();
        _db.Schema.CreateTable<StaffMemberEntity>();
        _db.Schema.CreateTable<WantedOffEntity>();
        _db.Schema.CreateTable<ConfirmedScheduleEntity>();
        _db.Schema.CreateTable<ShiftColorEntity>();

        SeedInitialStaffIfEmpty();
    }

    private void SeedInitialStaffIfEmpty()
    {
        var staffTable = _db.Table<StaffMemberEntity>();
        if (!staffTable.Any())
        {
            // Seed a realistic default roster
            // Team 1: 1 Leader, 3 Generals, 1 Newbie
            // Team 2: 1 Leader, 3 Generals, 1 Newbie
            var initialStaff = new List<StaffMemberEntity>
            {
                new() { Name = "김수간 (L1)", Role = NurseRole.Leader, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
                new() { Name = "이간호 (G1)", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
                new() { Name = "박간호 (G2)", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
                new() { Name = "최간호 (G3)", Role = NurseRole.General, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },
                new() { Name = "정신규 (N1)", Role = NurseRole.Newbie, Team = NurseTeam.Team1, MaxConsecutiveDays = 4 },

                new() { Name = "한수간 (L2)", Role = NurseRole.Leader, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
                new() { Name = "윤간호 (G4)", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
                new() { Name = "장간호 (G5)", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
                new() { Name = "임간호 (G6)", Role = NurseRole.General, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
                new() { Name = "강신규 (N2)", Role = NurseRole.Newbie, Team = NurseTeam.Team2, MaxConsecutiveDays = 4 },
            };

            foreach (var staff in initialStaff)
            {
                staffTable.Add(staff);
            }
        }
    }

    public List<StaffMemberEntity> GetAllStaff()
    {
        return _db.Table<StaffMemberEntity>().OrderBy(s => s.Team).ThenBy(s => s.Role).ThenBy(s => s.Id).ToList();
    }

    public void AddStaff(StaffMemberEntity staff)
    {
        _db.Table<StaffMemberEntity>().Add(staff);
    }

    public void UpdateStaff(StaffMemberEntity staff)
    {
        _db.Table<StaffMemberEntity>().Update(staff);
    }

    public void DeleteStaff(uint id)
    {
        var staff = _db.Table<StaffMemberEntity>().FirstOrDefault(s => s.Id == id);
        if (staff != null)
        {
            _db.Table<StaffMemberEntity>().Remove(staff);

            // Clean up related wanted-off and confirmed schedule records
            var wanted = _db.Table<WantedOffEntity>().Where(w => w.StaffMemberId == id).ToList();
            foreach (var w in wanted)
            {
                _db.Table<WantedOffEntity>().Remove(w);
            }

            var confirmed = _db.Table<ConfirmedScheduleEntity>().Where(c => c.StaffMemberId == id).ToList();
            foreach (var c in confirmed)
            {
                _db.Table<ConfirmedScheduleEntity>().Remove(c);
            }
        }
    }

    public List<WantedOffEntity> GetWantedOffs(int year, int month)
    {
        return _db.Table<WantedOffEntity>()
            .Where(w => w.Year == year && w.Month == month)
            .ToList();
    }

    public void SetWantedOff(uint staffId, int year, int month, int day, string shiftCode = ShiftCodes.Off)
    {
        var existing = _db.Table<WantedOffEntity>()
            .FirstOrDefault(w => w.StaffMemberId == staffId && w.Year == year && w.Month == month && w.Day == day);

        if (existing != null)
        {
            existing.ShiftCode = shiftCode;
            _db.Table<WantedOffEntity>().Update(existing);
        }
        else
        {
            _db.Table<WantedOffEntity>().Add(new WantedOffEntity
            {
                StaffMemberId = staffId,
                Year = year,
                Month = month,
                Day = day,
                ShiftCode = shiftCode
            });
        }
    }

    public void RemoveWantedOff(uint staffId, int year, int month, int day)
    {
        var existing = _db.Table<WantedOffEntity>()
            .FirstOrDefault(w => w.StaffMemberId == staffId && w.Year == year && w.Month == month && w.Day == day);

        if (existing != null)
        {
            _db.Table<WantedOffEntity>().Remove(existing);
        }
    }

    public void ClearWantedOffs(int year, int month)
    {
        var list = _db.Table<WantedOffEntity>()
            .Where(w => w.Year == year && w.Month == month)
            .ToList();

        foreach (var item in list)
        {
            _db.Table<WantedOffEntity>().Remove(item);
        }
    }

    public List<ConfirmedScheduleEntity> GetConfirmedSchedule(int year, int month)
    {
        return _db.Table<ConfirmedScheduleEntity>()
            .Where(c => c.Year == year && c.Month == month)
            .OrderBy(c => c.StaffMemberId)
            .ThenBy(c => c.Day)
            .ToList();
    }

    public void SaveConfirmedSchedule(
        int year,
        int month,
        Dictionary<uint, Dictionary<int, string>> assignments,
        Dictionary<uint, HashSet<int>>? manualEdits = null)
    {
        // Delete existing confirmed schedule for this month
        var existing = _db.Table<ConfirmedScheduleEntity>()
            .Where(c => c.Year == year && c.Month == month)
            .ToList();

        foreach (var item in existing)
        {
            _db.Table<ConfirmedScheduleEntity>().Remove(item);
        }

        // Insert new records
        foreach (var (staffId, dayMap) in assignments)
        {
            foreach (var (day, shiftCode) in dayMap)
            {
                bool isManual = manualEdits != null &&
                                manualEdits.TryGetValue(staffId, out var days) &&
                                days.Contains(day);

                _db.Table<ConfirmedScheduleEntity>().Add(new ConfirmedScheduleEntity
                {
                    Year = year,
                    Month = month,
                    StaffMemberId = staffId,
                    Day = day,
                    ShiftCode = shiftCode,
                    IsManualEdit = isManual
                });
            }
        }
    }

    /// <summary>사용자가 바꾼 근무 코드 색(코드 → 저장된 값). 값이 올바른지는 읽는 쪽에서 확인한다.</summary>
    public Dictionary<string, string> GetShiftColors()
    {
        return _db.Table<ShiftColorEntity>().ToList().ToDictionary(c => c.Code, c => c.Color);
    }

    public void SetShiftColor(string code, RgbColor color)
    {
        var existing = _db.Table<ShiftColorEntity>().FirstOrDefault(c => c.Code == code);
        if (existing != null)
        {
            existing.Color = color.Hex;
            _db.Table<ShiftColorEntity>().Update(existing);
        }
        else
        {
            _db.Table<ShiftColorEntity>().Add(new ShiftColorEntity { Code = code, Color = color.Hex });
        }
    }

    public void ResetShiftColor(string code)
    {
        var existing = _db.Table<ShiftColorEntity>().FirstOrDefault(c => c.Code == code);
        if (existing != null)
        {
            _db.Table<ShiftColorEntity>().Remove(existing);
        }
    }

    public void ResetShiftColors()
    {
        foreach (var item in _db.Table<ShiftColorEntity>().ToList())
        {
            _db.Table<ShiftColorEntity>().Remove(item);
        }
    }

    /// <summary>
    /// Computes carryover context from the previous month's confirmed schedule.
    /// </summary>
    public Dictionary<uint, PreviousMonthCarryover> GetCarryover(int targetYear, int targetMonth, IEnumerable<StaffMemberEntity> staffMembers)
    {
        int prevYear = targetMonth == 1 ? targetYear - 1 : targetYear;
        int prevMonth = targetMonth == 1 ? 12 : targetMonth - 1;
        int prevMonthDays = DateTime.DaysInMonth(prevYear, prevMonth);

        var prevSchedule = GetConfirmedSchedule(prevYear, prevMonth);
        var staffScheduleMap = prevSchedule
            .GroupBy(c => c.StaffMemberId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(c => c.Day, c => c.ShiftCode));

        var result = new Dictionary<uint, PreviousMonthCarryover>();
        var noSchedule = new Dictionary<int, string>();

        foreach (var staff in staffMembers)
        {
            // 전월 근무표가 없는 직원은 모두 휴무였던 것으로 본다.
            var dayMap = staffScheduleMap.TryGetValue(staff.Id, out var map) ? map : noSchedule;
            result[staff.Id] = CarryoverCalculator.Calculate(staff.Id, dayMap, prevMonthDays);
        }

        return result;
    }

    public void Dispose()
    {
        _db?.Dispose();
        GC.SuppressFinalize(this);
    }
}
