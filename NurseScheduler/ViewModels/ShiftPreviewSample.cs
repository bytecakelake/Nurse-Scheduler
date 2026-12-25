using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;

namespace NurseScheduler.ViewModels;

/// <summary>설정 화면의 미리보기 줄 하나. 이름은 예시이고 실제 직원이 아니다.</summary>
public sealed record ShiftPreviewRow(string Name, IReadOnlyList<string> Codes);

/// <summary>미리보기가 그리는 예시 근무. 근무 코드 여섯 가지가 모두 나오고, 규칙에 맞는 근무표는 아니다.</summary>
public static class ShiftPreviewSample
{
    public const int Days = 14;

    public static IReadOnlyList<ShiftPreviewRow> Rows { get; } =
    [
        Row("예시 1", "D D D O O E E E O N N O O O"),
        Row("예시 2", "E E O O D D D M O O E E N N"),
        Row("예시 3", "N N O O O D D W W D D E E O"),
        Row("예시 4", "O D D D E E O O N N N O O D"),
        Row("예시 5", "M O D D D O O M E E O W O N"),
        Row("예시 6", "D O O N N N O O D D E E E O"),
    ];

    // O는 휴무(OFF)의 줄임이다. 코드 문자열을 줄이려고 여기서만 쓴다.
    private static ShiftPreviewRow Row(string name, string codes) =>
        new(name, [.. codes.Split(' ').Select(code => code == "O" ? ShiftCodes.Off : code)]);
}
