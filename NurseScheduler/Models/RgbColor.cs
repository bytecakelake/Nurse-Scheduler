using System;
using System.Linq;

namespace NurseScheduler.Models;

/// <summary>불투명 RGB 색. 화면과 엑셀이 같은 색 값과 글자색 판단을 쓰도록 Avalonia 형식과 분리해 둔다.</summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor White = new(0xFF, 0xFF, 0xFF);

    /// <summary>밝은 칸 위의 글자색. Styles/Tokens.axaml의 OnShiftBrush와 같은 값이다.</summary>
    public static readonly RgbColor DarkText = new(0x1B, 0x1C, 0x22);

    public string Hex => $"#{R:X2}{G:X2}{B:X2}";

    /// <summary>엑셀 파일에 쓰는 불투명 ARGB(예: FFFF9900).</summary>
    public string Argb => $"FF{R:X2}{G:X2}{B:X2}";

    /// <summary>이 색 위에는 흰 글자가 어두운 글자보다 대비가 높은가.</summary>
    public bool PrefersLightText => ContrastRatio(this, White) > ContrastRatio(this, DarkText);

    /// <summary><c>#RRGGBB</c> 또는 <c>RRGGBB</c>(대소문자 무관, 앞뒤 공백 허용)만 받는다.</summary>
    public static bool TryParse(string? text, out RgbColor color)
    {
        color = default;
        string digits = (text ?? string.Empty).Trim();
        if (digits.StartsWith('#'))
        {
            digits = digits[1..];
        }

        if (digits.Length != 6 || !digits.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        color = new RgbColor(
            Convert.ToByte(digits[..2], 16),
            Convert.ToByte(digits[2..4], 16),
            Convert.ToByte(digits[4..], 16));
        return true;
    }

    /// <summary>WCAG 대비 비율(1~21).</summary>
    public static double ContrastRatio(RgbColor a, RgbColor b)
    {
        double x = a.Luminance, y = b.Luminance;
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    private double Luminance => 0.2126 * Linear(R) + 0.7152 * Linear(G) + 0.0722 * Linear(B);

    private static double Linear(byte channel)
    {
        double value = channel / 255.0;
        return value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
    }
}
