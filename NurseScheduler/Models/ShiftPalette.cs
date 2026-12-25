using System;
using System.Collections.Generic;
using System.Linq;

namespace NurseScheduler.Models;

/// <summary>
/// 근무 코드별 색. 사용자가 바꾼 색만 담고, 바꾸지 않은 코드는 기본색을 쓴다.
/// 화면과 엑셀이 같은 색(기본색과 바꾼 색)을 쓴다. 값을 바꾸면 새 팔레트를 돌려주는 불변 객체다.
/// </summary>
public sealed class ShiftPalette
{
    /// <summary>색을 바꿀 수 있는 근무 코드. 설정 화면의 행 순서이기도 하다.</summary>
    public static readonly IReadOnlyList<string> Codes =
        [ShiftCodes.Day, ShiftCodes.Evening, ShiftCodes.Night, ShiftCodes.Mid, ShiftCodes.Off, ShiftCodes.WantedOff];

    // 기본색. 화면과 엑셀이 같은 값을 쓴다.
    private static readonly Dictionary<string, RgbColor> Defaults = new()
    {
        [ShiftCodes.Day] = new(0x4A, 0xDE, 0x80),
        [ShiftCodes.Evening] = new(0xFF, 0x99, 0x00),
        [ShiftCodes.Night] = new(0xFF, 0xFF, 0x00),
        [ShiftCodes.Mid] = new(0x2F, 0x55, 0x97),
        [ShiftCodes.Off] = new(0xEC, 0xED, 0xF2),
        [ShiftCodes.WantedOff] = new(0xFF, 0x7A, 0xA8),
    };

    /// <summary>설정 화면의 견본 색(#RRGGBB)과 한국어 색 이름. 어두운 색과 밝은 색을 고르게 둔다.</summary>
    public static readonly IReadOnlyList<(string Hex, string Name)> Swatches =
    [
        // 앞의 여섯은 기본색이라, 바꾼 색을 하나씩 되돌릴 수도 있다.
        ("#4ADE80", "초록"), ("#FF9900", "주황"), ("#FFFF00", "노랑"), ("#2F5597", "남색"), ("#ECEDF2", "회색"), ("#FF7AA8", "분홍"),
        ("#E53935", "빨강"), ("#00897B", "청록"), ("#1E88E5", "파랑"), ("#8E24AA", "보라"), ("#C6E0B4", "연두"), ("#BBDEFB", "연파랑"),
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

    /// <summary>화면과 엑셀에서 코드 칸의 배경색.</summary>
    public RgbColor Fill(string code) =>
        _custom.TryGetValue(code, out var color) ? color : Defaults[code];

    /// <summary>코드 칸 위의 글자색. 배경과 대비가 높은 쪽(흰색 또는 어두운 색)이며 화면과 엑셀이 같다.</summary>
    public RgbColor TextColor(string code) => PrefersLightText(code) ? RgbColor.White : RgbColor.DarkText;

    /// <summary>코드 칸 위에 흰 글자와 밝은 표시를 쓸지(어두운 배경) 여부.</summary>
    public bool PrefersLightText(string code) => Fill(code).PrefersLightText;

    /// <summary>색이 같아 구분되지 않는 코드 쌍.</summary>
    public IReadOnlyList<(string First, string Second)> SameColorPairs()
    {
        var pairs = new List<(string, string)>();
        for (int i = 0; i < Codes.Count; i++)
        {
            for (int j = i + 1; j < Codes.Count; j++)
            {
                string a = Codes[i], b = Codes[j];
                if (Fill(a) == Fill(b))
                {
                    pairs.Add((a, b));
                }
            }
        }

        return pairs;
    }
}
