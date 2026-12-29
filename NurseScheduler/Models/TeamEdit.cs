namespace NurseScheduler.Models;

/// <summary>팀 저장(<c>DatabaseService.SaveTeams</c>)에서 지우지 않을 팀 하나. 번호가 없으면 새 팀이다.</summary>
public sealed record TeamEdit(int? Id, string Name);
