using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace NurseScheduler.Views;

/// <summary>목록 항목의 글자에서 앞의 "- " 표시를 뺀다. 표시는 항목 앞의 점이 대신하므로 줄이 바뀌어도 글자 아래로 들여 쓴다.</summary>
public sealed class BulletTextConverter : IValueConverter
{
    public static BulletTextConverter Instance { get; } = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string text && text.StartsWith("- ", StringComparison.Ordinal) ? text[2..] : value;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
