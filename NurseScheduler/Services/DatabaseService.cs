using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NurseScheduler.Models;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Scheduler;
using SQLite.Framework;
using SQLite.Framework.Enums;
using SQLite.Framework.Extensions;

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
        try
        {
            Initialize();
        }
        catch
        {
            _db.Dispose(); // 만들다 실패하면 부르는 쪽이 닫을 수 없으므로 파일을 잡은 채 남지 않게 여기서 닫는다.
            throw;
        }
    }

    // 예전 버전이 직원에게 저장한 팀 값(열거형 1과 2)이 가리키는 팀의 이름.
    private const string FirstTeamName = "1팀";
    private const string SecondTeamName = "2팀";

    /// <summary>
    /// 표를 만들고 팀과 첫 직원을 채우는 일을 한 트랜잭션으로 한다. 도중에 실패하면 이 열기에서 한 일이 모두 취소되고,
    /// 이미 채워진 파일은 다시 열어도 아무것도 바뀌지 않는다.
    /// </summary>
    private void Initialize()
    {
        _db.OpenConnection();
        using var transaction = _db.BeginTransaction();

        _db.Schema.CreateTable<StaffMemberEntity>();
        _db.Schema.CreateTable<WantedOffEntity>();
        _db.Schema.CreateTable<ConfirmedScheduleEntity>();
        _db.Schema.CreateTable<ShiftColorEntity>();
        _db.Schema.CreateTable<TeamEntity>();

        EnsureTeams();
        SeedInitialStaffIfEmpty();

        transaction.Commit();
    }

    /// <summary>
    /// 팀이 하나도 없으면(새 파일이거나 팀 표가 없던 예전 파일) 1팀과 2팀을 번호 1, 2로 만든다. 예전 버전이 직원에게 저장한 값이
    /// 1과 2였으므로 직원의 팀 값은 바꾸지 않아도 같은 팀을 가리킨다. 직원이 가리키는데 팀 표에 없는 번호는 "{번호}팀"으로 채워 직원을 잃지 않는다.
    /// </summary>
    private void EnsureTeams()
    {
        var teams = _db.Table<TeamEntity>().ToList();
        if (teams.Count == 0)
        {
            InsertTeam(1, FirstTeamName, 1);
            InsertTeam(2, SecondTeamName, 2);
            teams = _db.Table<TeamEntity>().ToList();
        }

        var known = teams.Select(t => t.Id).ToHashSet();
        var names = teams.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int nextOrder = teams.Max(t => t.SortOrder) + 1;
        var used = _db.Table<StaffMemberEntity>().Select(s => s.TeamId).Distinct().ToList();
        foreach (int teamId in used.Where(id => !known.Contains(id)).Order())
        {
            string name = $"{teamId}팀";
            while (!names.Add(name))
            {
                name += "'";
            }

            InsertTeam(teamId, name, nextOrder++);
        }
    }

    // 번호를 정해 넣는다. 직원이 이미 가리키는 번호와 같은 팀이어야 하기 때문이다.
    private void InsertTeam(int id, string name, int sortOrder) =>
        _db.Execute(
            "INSERT INTO TeamEntity (Id, Name, SortOrder) VALUES (@id, @name, @sortOrder)",
            new SQLiteParameter { Name = "@id", Value = id },
            new SQLiteParameter { Name = "@name", Value = name },
            new SQLiteParameter { Name = "@sortOrder", Value = sortOrder });

    private void SeedInitialStaffIfEmpty()
    {
        var staffTable = _db.Table<StaffMemberEntity>();
        if (!staffTable.Any())
        {
            // Seed a realistic default roster
            // 1팀(번호 1): 리더 1, 일반 3, 신규 1
            // 2팀(번호 2): 리더 1, 일반 3, 신규 1
            var initialStaff = new List<StaffMemberEntity>
            {
                new() { Name = "김수간 (L1)", Role = NurseRole.Leader, TeamId = 1, MaxConsecutiveDays = 4 },
                new() { Name = "이간호 (G1)", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
                new() { Name = "박간호 (G2)", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
                new() { Name = "최간호 (G3)", Role = NurseRole.General, TeamId = 1, MaxConsecutiveDays = 4 },
                new() { Name = "정신규 (N1)", Role = NurseRole.Newbie, TeamId = 1, MaxConsecutiveDays = 4 },

                new() { Name = "한수간 (L2)", Role = NurseRole.Leader, TeamId = 2, MaxConsecutiveDays = 4 },
                new() { Name = "윤간호 (G4)", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
                new() { Name = "장간호 (G5)", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
                new() { Name = "임간호 (G6)", Role = NurseRole.General, TeamId = 2, MaxConsecutiveDays = 4 },
                new() { Name = "강신규 (N2)", Role = NurseRole.Newbie, TeamId = 2, MaxConsecutiveDays = 4 },
            };

            foreach (var staff in initialStaff)
            {
                staffTable.Add(staff);
            }
        }
    }

    /// <summary>모든 직원을 팀 순서, 역할, 번호 순으로 돌려주며 소속 팀의 이름을 채운다.</summary>
    public List<StaffMemberEntity> GetAllStaff()
    {
        var teams = GetTeams();
        var position = teams.Select((t, i) => (t.Id, Index: i)).ToDictionary(t => t.Id, t => t.Index);
        var names = teams.ToDictionary(t => t.Id, t => t.Name);
        var staff = _db.Table<StaffMemberEntity>().ToList();
        foreach (var member in staff)
        {
            member.TeamDisplayName = names.GetValueOrDefault(member.TeamId, string.Empty);
        }

        // 팀 표에 없는 번호를 가리키는 직원(다른 버전이 쓴 파일)은 맨 뒤에 둔다.
        return staff
            .OrderBy(s => position.GetValueOrDefault(s.TeamId, int.MaxValue))
            .ThenBy(s => s.TeamId)
            .ThenBy(s => s.Role)
            .ThenBy(s => s.Id)
            .ToList();
    }

    /// <summary>직원을 등록한다. 팀이 없으면 등록하지 않고 오류를 돌려준다.</summary>
    public AppError? AddStaff(StaffMemberEntity staff)
    {
        if (!TeamExists(staff.TeamId))
        {
            return TeamErrors.NotFound(staff.TeamId);
        }

        _db.Table<StaffMemberEntity>().Add(staff);
        return null;
    }

    /// <summary>직원을 고친다. 팀이 없으면 고치지 않고 오류를 돌려준다.</summary>
    public AppError? UpdateStaff(StaffMemberEntity staff)
    {
        if (!TeamExists(staff.TeamId))
        {
            return TeamErrors.NotFound(staff.TeamId);
        }

        _db.Table<StaffMemberEntity>().Update(staff);
        return null;
    }

    private bool TeamExists(int teamId) => _db.Table<TeamEntity>().Any(t => t.Id == teamId);

    /// <summary>팀을 순서대로(순서 값, 번호) 돌려준다.</summary>
    public List<TeamEntity> GetTeams() =>
        _db.Table<TeamEntity>().OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();

    /// <summary>새 팀을 맨 뒤에 만든다. 이름이 올바르지 않거나 겹치면 만들지 않고 오류를 돌려준다.</summary>
    public TeamResult AddTeam(string name)
    {
        using var transaction = _db.BeginTransaction();

        var teams = GetTeams();
        if (ValidateTeamName(name, teams, exceptTeamId: null) is { } error)
        {
            return TeamResult.Failed(error);
        }

        var team = new TeamEntity { Name = name.Trim(), SortOrder = teams.Select(t => t.SortOrder).DefaultIfEmpty(0).Max() + 1 };
        _db.Table<TeamEntity>().Add(team);
        transaction.Commit();

        return TeamResult.Succeeded(_db.Table<TeamEntity>().First(t => t.Name == team.Name));
    }

    /// <summary>팀 이름을 바꾼다. 직원은 팀 번호로 팀을 가리키므로 따라서 바뀐다.</summary>
    public TeamResult RenameTeam(int teamId, string name)
    {
        using var transaction = _db.BeginTransaction();

        var teams = GetTeams();
        var team = teams.FirstOrDefault(t => t.Id == teamId);
        if (team is null)
        {
            return TeamResult.Failed(TeamErrors.NotFound(teamId));
        }

        if (ValidateTeamName(name, teams, exceptTeamId: teamId) is { } error)
        {
            return TeamResult.Failed(error);
        }

        team.Name = name.Trim();
        _db.Table<TeamEntity>().Update(team);
        transaction.Commit();

        return TeamResult.Succeeded(team);
    }

    /// <summary>팀을 <paramref name="toIndex"/>번째(0부터)로 옮긴다. 범위를 벗어나면 처음이나 끝으로 맞춘다.</summary>
    public AppError? MoveTeam(int teamId, int toIndex)
    {
        using var transaction = _db.BeginTransaction();

        var teams = GetTeams();
        var team = teams.FirstOrDefault(t => t.Id == teamId);
        if (team is null)
        {
            return TeamErrors.NotFound(teamId);
        }

        teams.Remove(team);
        teams.Insert(Math.Clamp(toIndex, 0, teams.Count), team);
        for (int i = 0; i < teams.Count; i++)
        {
            teams[i].SortOrder = i + 1;
            _db.Table<TeamEntity>().Update(teams[i]);
        }

        transaction.Commit();
        return null;
    }

    /// <summary>
    /// 팀을 지운다. 직원이 남은 팀과 마지막 팀은 지우지 않고 오류를 돌려준다. 직원은 지우지도 옮기지도 않으므로
    /// 부르는 쪽이 먼저 직원을 다른 팀으로 옮겨야 한다.
    /// </summary>
    public AppError? DeleteTeam(int teamId)
    {
        using var transaction = _db.BeginTransaction();

        var teams = GetTeams();
        var team = teams.FirstOrDefault(t => t.Id == teamId);
        if (team is null)
        {
            return TeamErrors.NotFound(teamId);
        }

        if (teams.Count == 1)
        {
            return TeamErrors.LastTeam(teamId, team.Name);
        }

        int staffCount = _db.Table<StaffMemberEntity>().Count(s => s.TeamId == teamId);
        if (staffCount > 0)
        {
            return TeamErrors.HasStaff(teamId, team.Name, staffCount);
        }

        _db.Table<TeamEntity>().Where(t => t.Id == teamId).ExecuteDelete();
        transaction.Commit();
        return null;
    }

    // 엑셀(XML)에 쓸 수 없는 글자: 제어 문자(줄바꿈 포함), 짝이 없는 대리 글자(읽으면 U+FFFD), 문자가 아닌 U+FFFE·U+FFFF.
    private static bool HasUnwritableCharacter(string text) =>
        text.EnumerateRunes().Any(rune => Rune.IsControl(rune) || rune.Value is 0xFFFD or 0xFFFE or 0xFFFF);

    private static AppError? ValidateTeamName(string name, IReadOnlyList<TeamEntity> teams, int? exceptTeamId)
    {
        string trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            return TeamErrors.NameMissing();
        }

        if (trimmed.Length > TeamEntity.MaxNameLength)
        {
            return TeamErrors.NameTooLong(trimmed.Length, TeamEntity.MaxNameLength);
        }

        if (HasUnwritableCharacter(trimmed))
        {
            return TeamErrors.NameInvalid();
        }

        var same = teams.FirstOrDefault(t => t.Id != exceptTeamId && string.Equals(t.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        return same is null ? null : TeamErrors.NameTaken(trimmed, same.Id);
    }

    /// <summary>
    /// 직원과 그 직원의 희망 휴무, 저장된 모든 달의 근무 기록을 한 트랜잭션으로 지운다.
    /// 도중에 실패하면 아무것도 지워지지 않고 예외가 호출한 쪽으로 전달된다.
    /// </summary>
    public void DeleteStaff(uint id)
    {
        using var transaction = _db.BeginTransaction();

        _db.Table<WantedOffEntity>().Where(w => w.StaffMemberId == id).ExecuteDelete();
        _db.Table<ConfirmedScheduleEntity>().Where(c => c.StaffMemberId == id).ExecuteDelete();
        _db.Table<StaffMemberEntity>().Where(s => s.Id == id).ExecuteDelete();

        transaction.Commit();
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

    public virtual List<ConfirmedScheduleEntity> GetSavedSchedule(int year, int month)
    {
        return _db.Table<ConfirmedScheduleEntity>()
            .Where(c => c.Year == year && c.Month == month)
            .OrderBy(c => c.StaffMemberId)
            .ThenBy(c => c.Day)
            .ToList();
    }

    public bool HasSavedSchedule(int year, int month)
    {
        return _db.Table<ConfirmedScheduleEntity>().Any(c => c.Year == year && c.Month == month);
    }

    /// <summary>
    /// 그 달의 근무표를 새 근무표로 바꿔 저장한다. 지우기와 넣기를 한 트랜잭션으로 처리하므로
    /// 도중에 실패하면 기존 근무표가 그대로 남고 예외가 호출한 쪽으로 전달된다.
    /// </summary>
    public virtual void ReplaceSavedSchedule(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments)
    {
        using var transaction = _db.BeginTransaction();

        _db.Table<ConfirmedScheduleEntity>()
            .Where(c => c.Year == year && c.Month == month)
            .ExecuteDelete();

        foreach (var (staffId, dayMap) in assignments)
        {
            foreach (var (day, shiftCode) in dayMap)
            {
                _db.Table<ConfirmedScheduleEntity>().Add(new ConfirmedScheduleEntity
                {
                    Year = year,
                    Month = month,
                    StaffMemberId = staffId,
                    Day = day,
                    ShiftCode = shiftCode
                });
            }
        }

        transaction.Commit();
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
    /// Computes carryover context from the previous month's saved schedule.
    /// </summary>
    public Dictionary<uint, PreviousMonthCarryover> GetCarryover(int targetYear, int targetMonth, IEnumerable<StaffMemberEntity> staffMembers)
    {
        int prevYear = targetMonth == 1 ? targetYear - 1 : targetYear;
        int prevMonth = targetMonth == 1 ? 12 : targetMonth - 1;
        int prevMonthDays = DateTime.DaysInMonth(prevYear, prevMonth);

        var prevSchedule = GetSavedSchedule(prevYear, prevMonth);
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
