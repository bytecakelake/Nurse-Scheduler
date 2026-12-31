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

    /// <summary>저장소를 읽지 못한 때. 어느 때든 아무것도 쓰지 않았다.</summary>
    public enum ReadFailedWhile
    {
        /// <summary>달을 보이거나 다시 불러올 때. 화면은 '읽지 못함'이다.</summary>
        Showing,

        /// <summary>생성하기를 시작할 때. 대화상자를 열거나 계산하지 않았다.</summary>
        StartingGeneration,

        /// <summary>만든 근무표를 확인하거나 보일 때. 만든 근무표를 저장하지 않았다.</summary>
        CheckingResult,

        /// <summary>파일을 불러올 때. 불러온 근무표를 저장하지 않았다.</summary>
        Importing,
    }

    /// <summary>그 달의 근무표나 그것을 확인할 입력(직원, 팀, 희망 휴무, 이월)을 저장소에서 읽지 못했다. 아무것도 쓰지 않았다.</summary>
    public static AppError ReadRosterFailed(int year, int month, ReadFailedWhile during, Exception cause) =>
        new(ReadRosterFailedCode,
            screen: AppError.Values(("year", year), ("month", month), ("during", during)),
            log: AppError.Values(("year", year), ("month", month), ("during", during.ToString())),
            cause: cause);

    public const string ReadWantedOffsFailedCode = "storage.read-wanted-offs-failed";

    /// <summary>희망 휴무 화면에서 그 달의 직원이나 희망 휴무를 읽지 못했다. 칸을 비웠고 아무것도 쓰지 않았다.</summary>
    public static AppError ReadWantedOffsFailed(int year, int month, Exception cause) =>
        new(ReadWantedOffsFailedCode,
            screen: AppError.Values(("year", year), ("month", month)),
            log: AppError.Values(("year", year), ("month", month)),
            cause: cause);

    public const string SavedButNotShownCode = "storage.saved-but-not-shown";

    /// <summary>근무표를 저장했지만 화면을 채우지 못했다. <paramref name="saved"/>는 저장했다는 안내 그대로다(완화 안내 포함).</summary>
    public static AppError SavedButNotShown(int year, int month, string saved, Exception cause) =>
        new(SavedButNotShownCode,
            screen: AppError.Values(("saved", saved)),
            log: AppError.Values(("year", year), ("month", month)),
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
