using System;
using System.Globalization;
using Avalonia.Data.Converters;
using NurseScheduler.Models;

namespace NurseScheduler.Views;

/// <summary>설정의 표 밀도를 격자의 칸 너비 규칙으로 바꾼다.</summary>
public sealed class TableDensityConverter : IValueConverter
{
    public static TableDensityConverter Instance { get; } = new();

    public static GridDensity ToGrid(TableDensity density) => density switch
    {
        TableDensity.Wide => GridDensity.Wide,
        TableDensity.Normal => GridDensity.Normal,
        TableDensity.Narrow => GridDensity.Narrow,
        _ => GridDensity.Auto,
    };

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is TableDensity density ? ToGrid(density) : GridDensity.Auto;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
