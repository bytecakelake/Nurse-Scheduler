using System;
using System.Globalization;
using Avalonia.Data.Converters;
using NurseScheduler.Models;

namespace NurseScheduler.Views;

/// <summary>역할과 팀을 열거형 이름(Leader, Team1)이 아니라 화면에 쓰는 한국어 이름으로 보인다.</summary>
public sealed class NurseNameConverter : IValueConverter
{
    public static NurseNameConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        NurseRole role => NurseNames.Role(role),
        NurseTeam team => NurseNames.Team(team),
        _ => value?.ToString(),
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
