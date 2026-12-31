using System;

namespace NurseScheduler.Services.Errors;

/// <summary>저장소(SQLite)를 읽고 쓰다 난 오류의 코드와 값. 문구는 <c>ViewModels/Errors/StorageErrorTexts.cs</c>가 만든다.</summary>
public static class StorageErrors
{
    public const string SaveRosterFailedCode = "storage.save-roster-failed";
    public const string RosterChangedCode = "storage.roster-changed";

    public static AppError RosterChanged(int year, int month) => new(RosterChangedCode,
        screen: AppError.Values(("year", year), ("month", month)), log: AppError.Values(("year", year), ("month", month)));

    public const string ReadRosterFailedCode = "storage.read-roster-failed";

    /// <summary>
    /// 그 달의 근무표(직원, 희망 휴무 포함)를 저장소에서 읽지 못했다. 아무것도 쓰지 않았다.
    /// <paramref name="generating"/>이면 생성하기를 시작하지 않았고, 아니면 화면을 '읽지 못함'으로 두었다.
    /// </summary>
    public static AppError ReadRosterFailed(int year, int month, bool generating, Exception cause) =>
        new(ReadRosterFailedCode,
            screen: AppError.Values(("year", year), ("month", month), ("generating", generating)),
            log: AppError.Values(("year", year), ("month", month), ("generating", generating)),
            cause: cause);

    public const string DeleteStaffFailedCode = "storage.delete-staff-failed";
    public const string SaveWantedOffFailedCode = "storage.save-wanted-off-failed";

    /// <summary>근무표를 저장하고 난 뒤 화면에 남은 것.</summary>
    public enum ShownAfterSaveFailure
    {
        /// <summary>저장된 근무표가 없어 아무것도 보여 줄 것이 없다.</summary>
        Nothing,

        /// <summary>이전에 저장된 근무표를 그대로 보여 준다.</summary>
        PreviousRoster,

        /// <summary>저장소를 읽지도 못해 화면을 비웠다.</summary>
        Cleared,
    }

    public static AppError SaveRosterFailed(int year, int month, ShownAfterSaveFailure shown, Exception cause) =>
        new(SaveRosterFailedCode,
            screen: AppError.Values(("shown", shown)),
            log: AppError.Values(("year", year), ("month", month), ("shown", shown.ToString())),
            cause: cause);

    public static AppError DeleteStaffFailed(uint staffId, string staffName, Exception cause) =>
        new(DeleteStaffFailedCode,
            screen: AppError.Values(("staffName", staffName)),
            log: AppError.Values(("staffId", staffId)),
            cause: cause);

    /// <summary>희망 휴무 한 칸을 저장하지 못했다. 칸은 저장된 값 그대로다.</summary>
    public static AppError SaveWantedOffFailed(uint staffId, string staffName, int year, int month, int day, Exception cause) =>
        new(SaveWantedOffFailedCode,
            screen: AppError.Values(("staffName", staffName), ("month", month), ("day", day)),
            log: AppError.Values(("staffId", staffId), ("year", year), ("month", month), ("day", day)),
            cause: cause);
}
