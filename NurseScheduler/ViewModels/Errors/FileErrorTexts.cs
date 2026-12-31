using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Services.Errors;

namespace NurseScheduler.ViewModels.Errors;

/// <summary>엑셀 파일 오류의 문구. 코드와 값은 <see cref="FileErrors"/>가 정한다.</summary>
public static class FileErrorTexts
{
    // 불러오기가 실패해도 화면과 저장된 근무표는 바뀌지 않는다는 말.
    private const string ScreenKept = " 화면의 스케줄은 그대로 두었습니다.";

    public static string? Describe(AppError error) => error.Code switch
    {
        FileErrors.ExportEmptyCode => "내보낼 스케줄이 없습니다.",
        FileErrors.ExportWriteFailedCode =>
            $"스케줄 파일을 저장하지 못했습니다. 다른 프로그램에서 파일을 열어 두었거나 저장 권한이 없는지 확인해 주세요: {error.Screen["path"]}",
        FileErrors.OpenFailedCode => $"파일이나 폴더를 열지 못했습니다. 직접 찾아서 열어 주세요: {error.Screen["path"]}",
        FileErrors.ImportBusyCode => "스케줄을 계산하는 중이거나 다른 파일을 읽는 중에는 파일을 불러올 수 없습니다.",
        FileErrors.ImportNotFoundCode => "지정한 파일이 존재하지 않습니다.",
        FileErrors.ImportReadFailedCode =>
            $"스케줄 파일을 읽지 못했습니다. 다른 프로그램에서 파일을 잠가 두었거나 읽기 권한이 없는지 확인해 주세요: {error.Screen["path"]}{ScreenKept}",
        FileErrors.ImportNotXlsxCode => $"엑셀(.xlsx) 파일이 아니거나 손상되어 읽을 수 없습니다.{ScreenKept}",
        FileErrors.ImportTooManyRowsCode =>
            $"행이 {(int)error.Screen["maxRows"]:N0}개를 넘어 근무표 파일로 보지 않고 읽기를 멈췄습니다.{ScreenKept}",
        FileErrors.ImportEmptyCode => $"파일이 비어 있어 근무표 파일로 읽을 수 없습니다.{ScreenKept}",
        FileErrors.ImportDuplicateDayColumnCode =>
            $"'{error.Screen["day"]}일' 열이 두 번 이상 있어 어느 열이 맞는지 알 수 없어 불러오지 않았습니다.{ScreenKept}",
        FileErrors.ImportNoNameOrIdColumnCode => $"'이름' 또는 'ID' 열이 없어 근무표 파일로 읽을 수 없습니다.{ScreenKept}",
        FileErrors.ImportNoDayColumnsCode =>
            $"'1일', '2일'처럼 1일부터 이어지는 날짜 열이 없어 근무표 파일로 읽을 수 없습니다.{ScreenKept}",
        FileErrors.ImportWrongMonthCode =>
            $"파일은 {error.Screen["fileDays"]}일까지 있는데 선택한 달은 {error.Screen["daysInMonth"]}일까지여서 다른 달의 파일로 보고 불러오지 않았습니다.{ScreenKept}",
        FileErrors.ImportNoStaffRowsCode => $"파일에 직원 행이 없어 불러오지 않았습니다.{ScreenKept}",
        FileErrors.ImportNoMatchingStaffCode =>
            $"파일의 이름·ID와 일치하는 직원이 없어 불러오지 않았습니다. (맞지 않는 행 {error.Screen["skippedRows"]}개){NoMatchConflicts(error)}{ScreenKept}",
        FileErrors.ImportSavedButNotShownCode =>
            $"{error.Screen["month"]}월 근무표는 저장했지만 화면에 보이지 못했습니다. 다른 달로 갔다가 다시 열어 주세요.{(error.Screen["warning"] is string { Length: > 0 } warning ? $" {warning}." : string.Empty)}",
        FileErrors.ImportChangedWhileReadingCode =>
            $"파일을 읽는 동안 달이나 직원이 바뀌었거나 계산이 시작되어 불러오지 않았습니다.{ScreenKept}",
        FileErrors.ImportPromptOpenCode => "다른 질문이 열려 있어 파일을 불러오지 않았습니다. 질문에 답한 뒤 다시 불러와 주세요.",
        FileErrors.ImportChangedWhileAskingCode => ChangedWhileAsking((GenerationErrors.ChangedInput)error.Screen["changed"]),
        _ => null,
    };

    // ID와 이름이 서로 다른 직원을 가리켜 건너뛴 행은 어느 쪽 이름인지 알 수 있게 두 이름을 모두 보인다.
    private static string NoMatchConflicts(AppError error) =>
        error.Screen["conflictRows"] is string { Length: > 0 } rows ? $" ID와 이름이 서로 다른 직원을 가리켜 건너뛴 행: {rows}." : string.Empty;

    // 바뀐 입력을 그대로 짚는다. 직원 정보, 팀, 희망 휴무 순이다.
    private static string ChangedWhileAsking(GenerationErrors.ChangedInput changed)
    {
        var names = new List<(string Name, string Josa)>();
        if (changed.HasFlag(GenerationErrors.ChangedInput.Staff))
        {
            names.Add(("직원 정보", "가"));
        }

        if (changed.HasFlag(GenerationErrors.ChangedInput.Teams))
        {
            names.Add(("팀", "이"));
        }

        if (changed.HasFlag(GenerationErrors.ChangedInput.WantedOffs))
        {
            names.Add(("희망 휴무", "가"));
        }

        if (changed.HasFlag(GenerationErrors.ChangedInput.Carryover))
        {
            names.Add(("전월 말 근무", "가"));
        }

        return $"불러오는 동안 {string.Join(", ", names.Select(n => n.Name))}{names[^1].Josa} 바뀌어 저장하지 않았습니다. 다시 불러와 주세요.";
    }}
