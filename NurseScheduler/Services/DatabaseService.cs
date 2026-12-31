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
using SQLite.Framework.Exceptions;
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
            Directory.CreateDirectory(AppFolders.Data);
            _dbPath = Path.Combine(AppFolders.Data, "roster.db");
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

    // 다른 연결이 쓰는 동안 기다리는 시간. 쓰기 하나는 밀리초 단위라 넉넉하다. 연결에 남아 연 뒤의 읽기와 쓰기에도 적용된다.
    private const int BusyTimeoutMilliseconds = 10_000;

    // BeginTransaction은 지연 SAVEPOINT라, 트랜잭션 안에서 먼저 읽고 나중에 쓰면 쓰기 잠금으로 승격하는 순간
    // busy handler를 기다리지 않고 바로 "database is locked"로 실패한다(#54). 그래서 트랜잭션을 열자마자
    // 노옵 쓰기로 쓰기 잠금을 먼저 잡아, 다른 연결의 잠금이 풀릴 때까지 BusyTimeout만큼 기다리게 한다.
    // 트랜잭션 안에서 읽기와 쓰기를 함께 하는 메서드는 BeginTransaction 직후에 반드시 부른다.
    private void AcquireWriteLock() => _db.Execute("DELETE FROM ConfirmedScheduleEntity WHERE 0");

    private const string FirstTeamName = "1팀";
    private const string SecondTeamName = "2팀";

    /// <summary>
    /// 표를 만들고 첫 팀을 채우는 일을 한 트랜잭션으로 한다. 도중에 실패하면 이 열기에서 한 일이 모두 취소되고,
    /// 이미 채워진 파일은 다시 열어도 아무것도 바뀌지 않는다.
    /// </summary>
    private void Initialize()
    {
        _db.OpenConnection();

        // 앱을 두 번 실행하면 같은 파일을 같은 순간에 열 수 있다. 쓰기 잠금을 처음부터 잡으면(BEGIN IMMEDIATE) 나중에 온 쪽은
        // 제한 시간까지 기다린다. 읽다가 쓰기로 올리려는 연결은 서로 기다리다 멈추지 않도록 기다리지 않고 바로 "database is locked"로 실패하기 때문이다.
        _db.Pragmas.BusyTimeout = BusyTimeoutMilliseconds;
        _db.Execute("BEGIN IMMEDIATE");

        _db.Schema.CreateTable<StaffMemberEntity>();
        AddMissingStaffColumns();
        _db.Schema.CreateTable<WantedOffEntity>();
        _db.Schema.CreateTable<ConfirmedScheduleEntity>();
        _db.Schema.CreateTable<SavedRosterInfoEntity>();
        AddMissingRosterInfoColumns();
        _db.Schema.CreateTable<ShiftColorEntity>();
        _db.Schema.CreateTable<AppSettingEntity>();
        _db.Schema.CreateTable<TeamEntity>();

        SeedInitialTeamsIfEmpty();

        // 도중에 실패하면 COMMIT에 이르지 않고, 생성자가 연결을 닫을 때 SQLite가 이 열기에서 한 일을 모두 되돌린다.
        _db.Execute("COMMIT");
    }

    // CreateTable은 이미 있는 표에 열을 더하지 않으므로, 이전 버전이 만든 직원 표에 없는 열은 여기서 더한다.
    // 더하는 열은 기본값이 비어 있어(NULL) 이전 파일의 직원이 그대로 열린다. 근속 월수는 모두 입력하지 않은 것으로 시작한다.
    private void AddMissingStaffColumns()
    {
        var columns = _db.Query<string>("SELECT name FROM pragma_table_info('StaffMemberEntity')");
        if (!columns.Contains(nameof(StaffMemberEntity.TenureMonths)))
        {
            _db.Execute("ALTER TABLE StaffMemberEntity ADD COLUMN TenureMonths INTEGER");
        }
    }

    // 완화 기록 열은 2.1.0이 더한다. 기본값이 빈 글인 추가 열이라 이전 파일의 근무표 정보가 그대로 열리고 완화 없음으로 읽힌다.
    // 완화 종류가 늘어도 이 글의 항목만 늘어 열은 더하지 않는다.
    private void AddMissingRosterInfoColumns()
    {
        var columns = _db.Query<string>("SELECT name FROM pragma_table_info('SavedRosterInfoEntity')");
        if (!columns.Contains(nameof(SavedRosterInfoEntity.Relaxations)))
        {
            _db.Execute("ALTER TABLE SavedRosterInfoEntity ADD COLUMN Relaxations TEXT NOT NULL DEFAULT ''");
        }
    }

    // 새 파일은 1팀과 2팀으로 시작한다. 직원은 넣지 않는다.
    private void SeedInitialTeamsIfEmpty()
    {
        if (!_db.Table<TeamEntity>().Any())
        {
            InsertTeam(1, FirstTeamName);
            InsertTeam(2, SecondTeamName);
        }
    }

    // 새 파일의 첫 팀은 언제나 번호 1과 2다.
    private void InsertTeam(int id, string name) =>
        _db.Execute(
            "INSERT INTO TeamEntity (Id, Name, IsDeleted) VALUES (@id, @name, 0)",
            new SQLiteParameter { Name = "@id", Value = id },
            new SQLiteParameter { Name = "@name", Value = name });

    /// <summary>퇴사한 직원까지 모든 직원을 팀 번호, 역할, 직원 번호 순으로 돌려주며 소속 팀의 이름을 채운다.</summary>
    public virtual List<StaffMemberEntity> GetAllStaff()
    {
        var teams = GetTeams();
        var byId = teams.ToDictionary(t => t.Id);
        var staff = _db.Table<StaffMemberEntity>().ToList();
        foreach (var member in staff)
        {
            bool known = byId.TryGetValue(member.TeamId, out var team);
            member.TeamDisplayName = known ? team!.Name : string.Empty;
            member.TeamLabel = known ? TeamRoster.Label(team!, teams) : string.Empty;
        }

        return staff
            .OrderBy(s => s.TeamId)
            .ThenBy(s => s.Role)
            .ThenBy(s => s.Id)
            .ToList();
    }

    /// <summary>그 달에 일하는 직원을 <see cref="GetAllStaff"/>와 같은 순서로 돌려준다.</summary>
    public List<StaffMemberEntity> GetStaffWorkingIn(int year, int month) =>
        StaffRoster.WorkingIn(GetAllStaff(), year, month);

    /// <summary>직원을 재직 중으로 등록한다. 팀이 없거나 지운 팀이면 등록하지 않고 오류를 돌려준다.</summary>
    public AppError? AddStaff(StaffMemberEntity staff)
    {
        if (!IsSelectableTeam(staff.TeamId))
        {
            return TeamErrors.NotFound(staff.TeamId);
        }

        if (IsInvalidTenure(staff.TenureMonths))
        {
            return StaffErrors.TenureInvalid(staff.Id, staff.TenureMonths!.Value);
        }

        staff.LastWorkMonth = null;
        _db.Table<StaffMemberEntity>().Add(staff);
        return null;
    }

    private static bool IsInvalidTenure(int? months) => months is < 0 or > StaffMemberEntity.MaxTenureMonths;

    /// <summary>
    /// 직원의 이름, 역할, 팀, 최대 연속 근무일, 근속 월수만 고친다. 저장된 마지막 근무 달은 건드리지 않는다(<see cref="RetireStaff"/>와 <see cref="ReinstateStaff"/>만 바꾼다).
    /// 팀이 없거나 직원이 없으면 고치지 않고 오류를 돌려준다. 지운 팀으로는 옮길 수 없고, 지운 팀에 속한 퇴사한 직원은 그 팀에 그대로 둘 수 있다.
    /// </summary>
    public AppError? UpdateStaff(StaffMemberEntity staff)
    {
        try
        {
            using var transaction = _db.BeginTransaction();
            AcquireWriteLock();

            var stored = _db.Table<StaffMemberEntity>().FirstOrDefault(s => s.Id == staff.Id);
            bool keepsTeam = stored is { IsRetired: true } && stored.TeamId == staff.TeamId;
            if (!_db.Table<TeamEntity>().Any(t => t.Id == staff.TeamId && (keepsTeam || !t.IsDeleted)))
            {
                return TeamErrors.NotFound(staff.TeamId);
            }

            if (stored is null)
            {
                return StaffErrors.NotFound(staff.Id);
            }

            if (IsInvalidTenure(staff.TenureMonths))
            {
                return StaffErrors.TenureInvalid(staff.Id, staff.TenureMonths!.Value);
            }

            int previousTeamId = stored.TeamId;
            stored.Name = staff.Name;
            stored.Role = staff.Role;
            stored.TeamId = staff.TeamId;
            stored.MaxConsecutiveDays = staff.MaxConsecutiveDays;
            stored.TenureMonths = staff.TenureMonths;
            _db.Table<StaffMemberEntity>().Update(stored);
            RemoveDeletedTeamIfUnused(previousTeamId);
            transaction.Commit();
            return null;
        }
        catch (SQLiteException e)
        {
            return StaffErrors.SaveFailed(e);
        }
    }

    /// <summary>
    /// 직원을 퇴사 처리한다. 마지막으로 근무하는 달까지 근무표에 들어가고 그다음 달부터 빠진다. 지난 근무표와 희망 휴무는 그대로다.
    /// 이미 퇴사 처리한 직원은 마지막 근무 달을 바꾼다. 없는 직원이나 올바르지 않은 달이면 바꾸지 않고 오류를 돌려준다.
    /// </summary>
    public AppError? RetireStaff(uint id, int lastWorkYear, int lastWorkMonth)
    {
        if (!StaffRoster.IsValidMonth(lastWorkYear, lastWorkMonth))
        {
            return StaffErrors.LastWorkMonthInvalid(id, lastWorkYear, lastWorkMonth);
        }

        return ChangeLastWorkMonth(id, StaffRoster.MonthKey(lastWorkYear, lastWorkMonth));
    }

    /// <summary>
    /// 퇴사 처리를 되돌려 다시 재직 중으로 둔다. 재직 중인 직원에게는 아무것도 바꾸지 않는다.
    /// 지운 팀의 직원이면 팀도 다시 쓸 수 있게 되돌린다. 그동안 다른 팀이 같은 이름을 가졌으면 되돌리지 않고 오류를 돌려준다.
    /// </summary>
    public AppError? ReinstateStaff(uint id) => ChangeLastWorkMonth(id, null);

    private AppError? ChangeLastWorkMonth(uint id, int? lastWorkMonth)
    {
        try
        {
            using var transaction = _db.BeginTransaction();
            AcquireWriteLock();

            var staff = _db.Table<StaffMemberEntity>().FirstOrDefault(s => s.Id == id);
            if (staff is null)
            {
                return StaffErrors.NotFound(id);
            }

            if (lastWorkMonth is null && _db.Table<TeamEntity>().FirstOrDefault(t => t.Id == staff.TeamId && t.IsDeleted) is { } team)
            {
                var same = FindSameName(GetSelectableTeams(), team.Name, exceptTeamId: null);
                if (same is not null)
                {
                    return TeamErrors.RestoreNameTaken(team.Id, team.Name, same.Id, staff.Id, staff.Name);
                }

                team.IsDeleted = false;
                _db.Table<TeamEntity>().Update(team);
            }

            staff.LastWorkMonth = lastWorkMonth;
            _db.Table<StaffMemberEntity>().Update(staff);
            transaction.Commit();
            return null;
        }
        catch (SQLiteException e)
        {
            return StaffErrors.SaveFailed(e);
        }
    }

    private bool IsSelectableTeam(int teamId) => _db.Table<TeamEntity>().Any(t => t.Id == teamId && !t.IsDeleted);

    // 지운 팀은 그 팀에 속했던 직원이 남아 있는 동안만 기록을 둔다. 마지막 직원이 떠나면 기록도 지운다.
    private void RemoveDeletedTeamIfUnused(int teamId)
    {
        if (!_db.Table<StaffMemberEntity>().Any(s => s.TeamId == teamId))
        {
            _db.Table<TeamEntity>().Where(t => t.Id == teamId && t.IsDeleted).ExecuteDelete();
        }
    }

    /// <summary>
    /// 지운 팀까지 모든 팀을 번호 순서(만든 순서)로 돌려준다. 지난 근무표가 팀 이름을 보여 주려면 지운 팀이 필요하다.
    /// 그 달에 어느 팀이 있는지는 <see cref="StaffRoster.TeamsIn"/>이 정한다.
    /// </summary>
    public List<TeamEntity> GetTeams() =>
        _db.Table<TeamEntity>().OrderBy(t => t.Id).ToList();

    // 직원이 속할 팀으로 고를 수 있는 팀, 곧 지우지 않은 팀을 번호 순서로 돌려준다.
    private List<TeamEntity> GetSelectableTeams() =>
        _db.Table<TeamEntity>().Where(t => !t.IsDeleted).OrderBy(t => t.Id).ToList();

    /// <summary>
    /// 팀을 지우면 기록이 남는지. 퇴사한 직원이 속했던 팀은 지난 근무표가 이름과 직원을 보여 주도록 기록을 남기고, 아무도 속한 적 없는 팀은 기록까지 지운다.
    /// </summary>
    public bool IsKeptWhenDeleted(int teamId) => _db.Table<StaffMemberEntity>().Any(s => s.TeamId == teamId);

    /// <summary>새 팀을 만든다. 이름이 올바르지 않거나 지우지 않은 팀과 겹치면 만들지 않고 오류를 돌려준다.</summary>
    public AppError? AddTeam(string name)
    {
        try
        {
            using var transaction = _db.BeginTransaction();
            AcquireWriteLock();

            if (ValidateTeamName(name, GetSelectableTeams(), exceptTeamId: null) is { } error)
            {
                return error;
            }

            _db.Table<TeamEntity>().Add(new TeamEntity { Name = name.Trim() });
            transaction.Commit();
            return null;
        }
        catch (SQLiteException e)
        {
            return TeamErrors.SaveFailed(e);
        }
    }

    /// <summary>팀 이름을 바꾼다. 직원은 팀 번호로 팀을 가리키므로 따라서 바뀐다. 지운 팀은 바꿀 수 없다.</summary>
    public AppError? RenameTeam(int teamId, string name)
    {
        try
        {
            using var transaction = _db.BeginTransaction();
            AcquireWriteLock();

            var teams = GetSelectableTeams();
            var team = teams.FirstOrDefault(t => t.Id == teamId);
            if (team is null)
            {
                return TeamErrors.NotFound(teamId);
            }

            if (ValidateTeamName(name, teams, exceptTeamId: teamId) is { } error)
            {
                return error;
            }

            team.Name = name.Trim();
            _db.Table<TeamEntity>().Update(team);
            transaction.Commit();
            return null;
        }
        catch (SQLiteException e)
        {
            return TeamErrors.SaveFailed(e);
        }
    }

    /// <summary>
    /// 팀을 지운다. 재직 중인 직원이 있는 팀과 마지막 팀은 지우지 않고 오류를 돌려준다. 직원은 지우지도 옮기지도 않으므로
    /// 부르는 쪽이 먼저 직원을 퇴사 처리하거나 다른 팀으로 옮겨야 한다. 아무도 속한 적 없는 팀은 기록까지 지우고,
    /// 퇴사한 직원이 속했던 팀은 기록을 남겨 지운 팀으로만 표시한다(<see cref="IsKeptWhenDeleted"/>).
    /// </summary>
    public AppError? DeleteTeam(int teamId)
    {
        try
        {
            using var transaction = _db.BeginTransaction();
            AcquireWriteLock();

            var teams = GetSelectableTeams();
            var team = teams.FirstOrDefault(t => t.Id == teamId);
            if (team is null)
            {
                return TeamErrors.NotFound(teamId);
            }

            if (teams.Count == 1)
            {
                return TeamErrors.LastTeam(teamId, team.Name);
            }

            int activeCount = _db.Table<StaffMemberEntity>().Count(s => s.TeamId == teamId && s.LastWorkMonth == null);
            if (activeCount > 0)
            {
                return TeamErrors.HasStaff(teamId, team.Name, activeCount);
            }

            if (IsKeptWhenDeleted(teamId))
            {
                team.IsDeleted = true;
                _db.Table<TeamEntity>().Update(team);
            }
            else
            {
                _db.Table<TeamEntity>().Where(t => t.Id == teamId).ExecuteDelete();
            }

            transaction.Commit();
            return null;
        }
        catch (SQLiteException e)
        {
            return TeamErrors.SaveFailed(e);
        }
    }

    /// <summary>
    /// 팀 추가, 이름 바꾸기, 지우기를 한 트랜잭션으로 저장한다. <paramref name="edits"/>는 저장 뒤의 지우지 않은 팀 전부이고(순서는 상관없다),
    /// 번호가 있는 항목은 그 팀의 새 이름, 번호가 없는 항목은 새 팀이다. 목록에 없는 팀은 지운다.
    /// 규칙은 <see cref="AddTeam"/>, <see cref="RenameTeam"/>, <see cref="DeleteTeam"/>과 같고, 이름은 저장한 뒤의 모습으로 겹치는지 본다.
    /// 그래서 두 팀의 이름을 맞바꾸거나 지우는 팀의 이름을 새 팀이 바로 쓸 수 있다. 하나라도 어긋나거나 저장소가 거부하면 아무것도 바뀌지 않는다.
    /// </summary>
    public AppError? SaveTeams(IReadOnlyList<TeamEdit> edits)
    {
        try
        {
            using var transaction = _db.BeginTransaction();
            AcquireWriteLock();

            var teams = GetSelectableTeams();
            var names = edits.Select(e => e.Name.Trim()).ToList();
            foreach (string name in names)
            {
                if (ValidateTeamNameText(name) is { } nameError)
                {
                    return nameError;
                }
            }

            var kept = new HashSet<int>();
            foreach (var edit in edits.Where(e => e.Id is not null))
            {
                if (teams.All(t => t.Id != edit.Id) || !kept.Add(edit.Id!.Value))
                {
                    return TeamErrors.NotFound(edit.Id!.Value);
                }
            }

            for (int i = 0; i < names.Count; i++)
            {
                for (int j = i + 1; j < names.Count; j++)
                {
                    if (string.Equals(names[i], names[j], StringComparison.OrdinalIgnoreCase))
                    {
                        return TeamErrors.NameTaken(names[j], edits[i].Id ?? 0);
                    }
                }
            }

            var removed = teams.Where(t => !kept.Contains(t.Id)).ToList();
            if (edits.Count == 0)
            {
                return teams.Count == 0 ? TeamErrors.NotFound(0) : TeamErrors.LastTeam(teams[0].Id, teams[0].Name);
            }

            foreach (var team in removed)
            {
                int activeCount = _db.Table<StaffMemberEntity>().Count(s => s.TeamId == team.Id && s.LastWorkMonth == null);
                if (activeCount > 0)
                {
                    return TeamErrors.HasStaff(team.Id, team.Name, activeCount);
                }
            }

            foreach (var team in removed)
            {
                if (IsKeptWhenDeleted(team.Id))
                {
                    team.IsDeleted = true;
                    _db.Table<TeamEntity>().Update(team);
                }
                else
                {
                    _db.Table<TeamEntity>().Where(t => t.Id == team.Id).ExecuteDelete();
                }
            }

            for (int i = 0; i < edits.Count; i++)
            {
                if (edits[i].Id is { } id)
                {
                    var team = teams.First(t => t.Id == id);
                    if (team.Name != names[i])
                    {
                        team.Name = names[i];
                        _db.Table<TeamEntity>().Update(team);
                    }
                }
                else
                {
                    _db.Table<TeamEntity>().Add(new TeamEntity { Name = names[i] });
                }
            }

            transaction.Commit();
            return null;
        }
        catch (SQLiteException e)
        {
            return TeamErrors.SaveFailed(e);
        }
    }

    // 엑셀(XML)에 쓸 수 없는 글자: 제어 문자(줄바꿈 포함), 짝이 없는 대리 글자(읽으면 U+FFFD), 문자가 아닌 U+FFFE·U+FFFF.
    private static bool HasUnwritableCharacter(string text) =>
        text.EnumerateRunes().Any(rune => Rune.IsControl(rune) || rune.Value is 0xFFFD or 0xFFFE or 0xFFFF);

    private static AppError? ValidateTeamName(string name, IReadOnlyList<TeamEntity> teams, int? exceptTeamId)
    {
        if (ValidateTeamNameText(name) is { } error)
        {
            return error;
        }

        string trimmed = name.Trim();
        var same = FindSameName(teams, trimmed, exceptTeamId);
        return same is null ? null : TeamErrors.NameTaken(trimmed, same.Id);
    }

    // 이름 한 개만 보고 알 수 있는 오류: 비었음, 너무 김, 쓸 수 없는 글자.
    private static AppError? ValidateTeamNameText(string name)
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

        return HasUnwritableCharacter(trimmed) ? TeamErrors.NameInvalid() : null;
    }

    // 같은 이름(대소문자 무시)의 팀을 찾는다. 지운 팀의 이름은 다시 쓸 수 있으므로 부르는 쪽이 지우지 않은 팀만 넘긴다.
    private static TeamEntity? FindSameName(IEnumerable<TeamEntity> teams, string name, int? exceptTeamId) =>
        teams.FirstOrDefault(t => t.Id != exceptTeamId && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 퇴사 처리한 직원과 그 직원의 희망 휴무, 저장된 모든 달의 근무 기록을 한 트랜잭션으로 지운다. 재직 중인 직원은 지우지 않고 오류를 돌려준다.
    /// 지운 팀에 속한 마지막 직원이면 그 팀의 기록도 같은 트랜잭션에서 지운다.
    /// 도중에 실패하면 아무것도 지워지지 않고 예외가 호출한 쪽으로 전달된다.
    /// </summary>
    public AppError? DeleteStaff(uint id)
    {
        using var transaction = _db.BeginTransaction();
        AcquireWriteLock();

        var staff = _db.Table<StaffMemberEntity>().FirstOrDefault(s => s.Id == id);
        if (staff is { IsRetired: false })
        {
            return StaffErrors.DeleteActive(id, staff.Name);
        }

        _db.Table<WantedOffEntity>().Where(w => w.StaffMemberId == id).ExecuteDelete();
        _db.Table<ConfirmedScheduleEntity>().Where(c => c.StaffMemberId == id).ExecuteDelete();
        _db.Table<StaffMemberEntity>().Where(s => s.Id == id).ExecuteDelete();
        if (staff is not null)
        {
            RemoveDeletedTeamIfUnused(staff.TeamId);
        }

        transaction.Commit();
        return null;
    }

    public virtual List<WantedOffEntity> GetWantedOffs(int year, int month)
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

    /// <summary>그 직원의 근무 기록이 저장된 달(연 × 100 + 월)을 작은 달부터 돌려준다.</summary>
    public List<int> GetSavedMonthsOf(uint staffId) =>
        _db.Table<ConfirmedScheduleEntity>()
            .Where(c => c.StaffMemberId == staffId)
            .Select(c => new { c.Year, c.Month })
            .Distinct()
            .ToList()
            .Select(c => StaffRoster.MonthKey(c.Year, c.Month))
            .Order()
            .ToList();

    public virtual bool HasSavedSchedule(int year, int month)
    {
        return _db.Table<ConfirmedScheduleEntity>().Any(c => c.Year == year && c.Month == month);
    }

    // 한 번 저장할 때마다 모든 칸을 새 자동 증가 번호로 넣는다. 직원 삭제로 일부 칸만 지워진 경우는 개수로 구별한다.
    public readonly record struct RosterRevision(uint LastCellId, int Count);

    public virtual RosterRevision GetRosterRevision(int year, int month)
    {
        var ids = _db.Table<ConfirmedScheduleEntity>().Where(c => c.Year == year && c.Month == month)
            .Select(c => new { c.Id }).ToList();
        return ids.Count == 0 ? default : new(ids.Max(c => c.Id), ids.Count);
    }

    /// <summary>그 달 근무표의 부가 정보. 개발 중인 빌드가 저장해 기록이 없는 달이면 null이다.</summary>
    public SavedRosterInfoEntity? GetSavedRosterInfo(int year, int month) =>
        _db.Table<SavedRosterInfoEntity>().Where(i => i.Year == year && i.Month == month).ToList().LastOrDefault();

    /// <summary>
    /// 그 달의 근무표를 새 근무표로 바꿔 저장한다. 지우기와 넣기를 한 트랜잭션으로 처리하므로
    /// 도중에 실패하면 기존 근무표가 그대로 남고 예외가 호출한 쪽으로 전달된다.
    /// <paramref name="info"/>도 같은 트랜잭션에 쓴다. 없으면 이전 기록만 지워, 새 근무표에 옛 근무표의 기록이 남지 않는다.
    /// </summary>
    public void ReplaceSavedSchedule(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments, SavedRosterInfoEntity? info = null)
        => ReplaceRosterCore(year, month, assignments, info, null, null);

    public virtual AppError? TryReplaceSavedSchedule(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments,
        SavedRosterInfoEntity info, RosterRevision expected, Func<AppError?>? validate = null)
        => ReplaceRosterCore(year, month, assignments, info, expected, validate);

    private AppError? ReplaceRosterCore(int year, int month, Dictionary<uint, Dictionary<int, string>> assignments,
        SavedRosterInfoEntity? info, RosterRevision? expected, Func<AppError?>? validate)
    {
        using var transaction = _db.BeginTransaction();
        AcquireWriteLock();
        if (expected.HasValue)
        {
            // 쓰기 잠금으로 확인과 교체 사이에 다른 연결이 쓸 수 없게 한다.
            if (GetRosterRevision(year, month) != expected.Value) return StorageErrors.RosterChanged(year, month);
            if (validate?.Invoke() is { } error) return error;
        }

        _db.Table<ConfirmedScheduleEntity>()
            .Where(c => c.Year == year && c.Month == month)
            .ExecuteDelete();
        _db.Table<SavedRosterInfoEntity>()
            .Where(i => i.Year == year && i.Month == month)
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

        if (info is not null)
        {
            info.Year = year;
            info.Month = month;
            _db.Table<SavedRosterInfoEntity>().Add(info);
        }

        transaction.Commit();
        return null;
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

    /// <summary>바꾼 앱 설정(이름 → 저장된 글자). 값이 올바른지는 <see cref="AppSettings.FromStored"/>가 확인한다.</summary>
    public Dictionary<string, string> GetSettings() =>
        _db.Table<AppSettingEntity>().ToList().ToDictionary(s => s.Name, s => s.Value);

    /// <summary>설정 하나를 저장한다. <paramref name="value"/>가 null이면 저장된 값을 지워 기본값으로 돌린다. 저장소가 거부하면 오류를 돌려준다.</summary>
    public AppError? SetSetting(string name, string? value)
    {
        try
        {
            using var transaction = _db.BeginTransaction();
            AcquireWriteLock();
            WriteSetting(name, value);
            transaction.Commit();
            return null;
        }
        catch (SQLiteException e)
        {
            return SettingsErrors.SaveFailed(name, e);
        }
    }

    /// <summary>
    /// 여러 설정을 지워 기본값으로 돌린다. 한 트랜잭션이라 도중에 실패하면 아무것도 바뀌지 않는다.
    /// 실패 오류는 설정 하나가 아니라 <paramref name="group"/>을 가리킨다.
    /// </summary>
    public AppError? ResetSettings(string group, IEnumerable<string> names)
    {
        try
        {
            using var transaction = _db.BeginTransaction();
            AcquireWriteLock();
            foreach (string name in names)
            {
                WriteSetting(name, null);
            }

            transaction.Commit();
            return null;
        }
        catch (SQLiteException e)
        {
            return SettingsErrors.SaveFailed(group, e);
        }
    }

    private void WriteSetting(string name, string? value)
    {
        var existing = _db.Table<AppSettingEntity>().FirstOrDefault(s => s.Name == name);
        if (value is null)
        {
            if (existing != null)
            {
                _db.Table<AppSettingEntity>().Remove(existing);
            }
        }
        else if (existing != null)
        {
            existing.Value = value;
            _db.Table<AppSettingEntity>().Update(existing);
        }
        else
        {
            _db.Table<AppSettingEntity>().Add(new AppSettingEntity { Name = name, Value = value });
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
