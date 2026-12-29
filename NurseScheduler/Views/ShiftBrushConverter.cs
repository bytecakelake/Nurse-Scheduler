using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace NurseScheduler.Views;

/// <summary>근무 코드를 그 코드의 배경 브러시로 바꾼다. 설정에서 바꾼 색이 앱 자원에 있으므로 미리 보기도 같은 색을 쓴다.</summary>
internal sealed class ShiftBrushConverter : IValueConverter
{
    public static readonly ShiftBrushConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string code && Application.Current is { } app && app.Resources.TryGetResource(ShiftBrushes.Key(code), app.ActualThemeVariant, out var brush)
            ? brush as IBrush
            : null;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
