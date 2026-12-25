using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Media;
using NurseScheduler.Models;

namespace NurseScheduler.Views;

/// <summary>근무 코드 배경색을 앱 자원(스타일이 DynamicResource로 읽는 브러시)에 채운다. 색은 ShiftPalette가 정한다.</summary>
internal static class ShiftBrushes
{
    private static readonly (string Code, string Key)[] Keys =
    [
        (ShiftCodes.Day, "ShiftDayBrush"),
        (ShiftCodes.Evening, "ShiftEveningBrush"),
        (ShiftCodes.Night, "ShiftNightBrush"),
        (ShiftCodes.Mid, "ShiftMidBrush"),
        (ShiftCodes.Off, "ShiftOffBrush"),
        (ShiftCodes.WantedOff, "ShiftWantedOffBrush"),
    ];

    /// <summary>근무 코드의 배경 브러시를 가리키는 앱 자원 키.</summary>
    public static string Key(string code) => Array.Find(Keys, k => k.Code == code).Key ?? "ShiftOffBrush";

    /// <summary>팔레트의 코드별 배경 브러시(자원 이름, 브러시).</summary>
    public static IEnumerable<(string Key, SolidColorBrush Brush)> Create(ShiftPalette palette) =>
        Keys.Select(item =>
        {
            var color = palette.Fill(item.Code);
            return (item.Key, new SolidColorBrush(Color.FromRgb(color.R, color.G, color.B)));
        });

    public static void Apply(ShiftPalette palette)
    {
        var resources = Application.Current!.Resources;
        foreach (var (key, brush) in Create(palette))
        {
            resources[key] = brush;
        }
    }
}
