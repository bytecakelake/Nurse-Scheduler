using System;
using System.Collections.Generic;
using System.Linq;

namespace NurseScheduler.Models;

/// <summary>
/// 근무 코드별 색. 사용자가 바꾼 색만 담고, 바꾸지 않은 코드는 화면과 엑셀이 각자의 기본색을 쓴다.
/// 바꾼 코드는 화면과 엑셀에 같은 색이 적용된다. 값을 바꾸면 새 팔레트를 돌려주는 불변 객체다.
/// </summary>
public sealed class ShiftPalette
{
    /// <summary>색을 바꿀 수 있는 근무 코드. 설정 화면의 행 순서이기도 하다.</summary>
    public static readonly IReadOnlyList<string> Codes =
        [ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night, ShiftCodes.Mid, ShiftCodes.Off, ShiftCodes.WantedOff];

    // 화면 기본색. 이전 버전의 Styles/Tokens.axaml 값이다.
    private static readonly Dictionary<string, RgbColor> ScreenDefaults = new()
    {
        [ShiftCodes.Day] = new(0xE6, 0xF4, 0xEA),
        [ShiftCodes.Evening] = new(0xFF, 0x99, 0x00),
        [ShiftCodes.Night] = new(0xFF, 0xFF, 0x00),
        [ShiftCodes.Mid] = new(0x2F, 0x55, 0x97),
        [ShiftCodes.Off] = new(0xEC, 0xED, 0xF2),
        [ShiftCodes.WantedOff] = new(0xFF, 0xCD, 0xD2),
    };

    // 엑셀 기본색. docs/requirements.md의 서식 표와 같다. D는 색을 입히지 않는다.
    private static readonly Dictionary<string, RgbColor> ExcelDefaults = new()
    {
        [ShiftCodes.Evening] = new(0xFF, 0x99, 0x00),
        [ShiftCodes.Night] = new(0xFF, 0xFF, 0x00),
        [ShiftCodes.Mid] = new(0x2F, 0x55, 0x97),
        [ShiftCodes.Off] = new(0xD9, 0xD9, 0xD9),
        [ShiftCodes.WantedOff] = new(0xC6, 0xE0, 0xB4),
    };

    /// <summary>설정 화면의 견본 색(#RRGGBB)과 한국어 색 이름. 어두운 색과 밝은 색을 고르게 둔다.</summary>
    public static readonly IReadOnlyList<(string Hex, string Name)> Swatches =
    [
        ("#E53935", "빨강"), ("#FB8C00", "주황"), ("#FDD835", "노랑"), ("#43A047", "초록"), ("#00897B", "청록"), ("#1E88E5", "파랑"),
        ("#3949AB", "남색"), ("#8E24AA", "보라"), ("#F8BBD0", "연분홍"), ("#C6E0B4", "연두"), ("#BBDEFB", "연파랑"), ("#D9D9D9", "회색"),
    ];

    public static ShiftPalette Default { get; } = new(new Dictionary<string, RgbColor>());

    private readonly IReadOnlyDictionary<string, RgbColor> _custom;

    private ShiftPalette(IReadOnlyDictionary<string, RgbColor> custom) => _custom = custom;

    /// <summary>저장된 값에서 팔레트를 만든다. 알 수 없는 코드나 색으로 읽을 수 없는 값은 건너뛰어 기본색을 쓴다.</summary>
    public static ShiftPalette FromStored(IEnumerable<KeyValuePair<string, string>> stored)
    {
        var custom = new Dictionary<string, RgbColor>();
        foreach (var (code, text) in stored)
        {
            if (Codes.Contains(code) && RgbColor.TryParse(text, out var color))
            {
                custom[code] = color;
            }
        }

        return new ShiftPalette(custom);
    }

    public bool IsCustom(string code) => _custom.ContainsKey(code);

    public bool HasCustom => _custom.Count > 0;

    public ShiftPalette With(string code, RgbColor color) =>
        new(new Dictionary<string, RgbColor>(_custom) { [code] = color });

    public ShiftPalette Without(string code)
    {
        var custom = new Dictionary<string, RgbColor>(_custom);
        custom.Remove(code);
        return new ShiftPalette(custom);
    }

    /// <summary>화면에서 코드 칸의 배경색.</summary>
    public RgbColor Screen(string code) =>
        _custom.TryGetValue(code, out var color) ? color : ScreenDefaults[code];

    /// <summary>엑셀에서 코드 칸의 채우기 색. 색을 입히지 않으면 null이다.</summary>
    public RgbColor? ExcelFill(string code) =>
        _custom.TryGetValue(code, out var color) ? color
        : ExcelDefaults.TryGetValue(code, out var fallback) ? fallback
        : null;

    /// <summary>엑셀 글자색. 기본 서식은 M만 흰색이고 나머지는 엑셀의 자동 색을 쓰며(null), 바꾼 색은 대비가 높은 쪽을 쓴다.</summary>
    public RgbColor? ExcelFont(string code)
    {
        if (_custom.TryGetValue(code, out var color))
        {
            return color.PrefersLightText ? RgbColor.White : RgbColor.DarkText;
        }

        return code == ShiftCodes.Mid ? RgbColor.White : null;
    }

    /// <summary>화면에서 코드 칸 위에 흰 글자와 밝은 표시를 쓸지(어두운 배경) 여부.</summary>
    public bool ScreenPrefersLightText(string code) => Screen(code).PrefersLightText;

    /// <summary>화면이나 엑셀에서 색이 같아 구분되지 않는 코드 쌍.</summary>
    public IReadOnlyList<(string First, string Second)> SameColorPairs()
    {
        var pairs = new List<(string, string)>();
        for (int i = 0; i < Codes.Count; i++)
        {
            for (int j = i + 1; j < Codes.Count; j++)
            {
                string a = Codes[i], b = Codes[j];
                if (Screen(a) == Screen(b) || (ExcelFill(a) is { } fa && fa == ExcelFill(b)))
                {
                    pairs.Add((a, b));
                }
            }
        }

        return pairs;
    }
}
