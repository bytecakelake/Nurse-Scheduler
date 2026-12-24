using NurseScheduler.Services.Errors;
using NurseScheduler.Models;

namespace NurseScheduler.Services;

/// <summary>팀을 만들거나 이름을 바꾼 결과. 실패하면 <see cref="Team"/>은 비고 <see cref="Error"/>가 있다.</summary>
public sealed class TeamResult
{
    public TeamEntity? Team { get; private init; }

    public AppError? Error { get; private init; }

    public bool IsSuccess => Error is null;

    public static TeamResult Succeeded(TeamEntity team) => new() { Team = team };

    public static TeamResult Failed(AppError error) => new() { Error = error };
}
