using System;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 근무 코드별 색 설정. 바꾼 색만 SQLite에 저장하고, 바뀐 팔레트를 화면과 엑셀 내보내기가 함께 쓴다.
/// 데이터베이스는 UI 스레드에서만 읽고 쓴다.
/// </summary>
public partial class ShiftColorsViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;

    public ShiftColorsViewModel(DatabaseService databaseService)
    {
        _databaseService = databaseService;
        Palette = ShiftPalette.FromStored(databaseService.GetShiftColors());
        Rows = new ObservableCollection<ShiftColorRowViewModel>(
            ShiftPalette.Codes.Select(code => new ShiftColorRowViewModel(this, code)));
        Refresh();
    }

    public ObservableCollection<ShiftColorRowViewModel> Rows { get; }

    public ShiftPalette Palette { get; private set; }

    /// <summary>팔레트가 바뀐 뒤에 알린다. 근무표 화면은 이 알림으로 표시만 다시 그린다.</summary>
    public event Action? PaletteChanged;

    public ShiftSwatch[] Swatches { get; } = [.. ShiftPalette.Swatches.Select(hex => new ShiftSwatch(hex))];

    // 같은 색이어도 막지 않고 알리기만 한다.
    [ObservableProperty]
    private string _sameColorWarning = string.Empty;

    [ObservableProperty]
    private bool _hasSameColorWarning;

    [ObservableProperty]
    private bool _hasCustomColor;

    internal void SetColor(string code, RgbColor color)
    {
        _databaseService.SetShiftColor(code, color);
        Palette = Palette.With(code, color);
        Refresh();
    }

    internal void ResetColor(string code)
    {
        _databaseService.ResetShiftColor(code);
        Palette = Palette.Without(code);
        Refresh();
    }

    [RelayCommand]
    private void ResetAll()
    {
        _databaseService.ResetShiftColors();
        Palette = ShiftPalette.Default;
        Refresh();
    }

    private void Refresh()
    {
        foreach (var row in Rows)
        {
            row.Refresh(Palette);
        }

        var pairs = Palette.SameColorPairs();
        HasSameColorWarning = pairs.Count > 0;
        SameColorWarning = pairs.Count == 0
            ? string.Empty
            : $"{string.Join(", ", pairs.Select(p => $"{p.First}·{p.Second}"))}의 색이 같아 근무표에서 구분하기 어렵습니다. 그대로 쓸 수 있지만 다른 색을 권합니다.";
        HasCustomColor = Palette.HasCustom;
        PaletteChanged?.Invoke();
    }
}

/// <summary>색 견본 버튼 하나.</summary>
public sealed class ShiftSwatch
{
    public ShiftSwatch(string hex)
    {
        Hex = hex;
        RgbColor.TryParse(hex, out var color);
        Brush = new SolidColorBrush(Avalonia.Media.Color.FromRgb(color.R, color.G, color.B));
    }

    public string Hex { get; }

    public IBrush Brush { get; }
}

/// <summary>설정 화면의 한 줄: 근무 코드, 뜻, 미리보기 칸, 색 입력.</summary>
public partial class ShiftColorRowViewModel : ObservableObject
{
    private readonly ShiftColorsViewModel _owner;
    private bool _refreshing;

    public ShiftColorRowViewModel(ShiftColorsViewModel owner, string code)
    {
        _owner = owner;
        Code = code;
        Meaning = code switch
        {
            ShiftCodes.Day => "낮",
            ShiftCodes.Evening => "저녁",
            ShiftCodes.Night => "밤",
            ShiftCodes.Mid => "월·금 근무",
            ShiftCodes.Off => "휴무",
            _ => "희망 휴무",
        };
    }

    public string Code { get; }

    public ShiftSwatch[] Swatches => _owner.Swatches;

    public string Meaning { get; }

    // 미리보기 칸의 모양. 근무표 칸과 같은 스타일 클래스로 그린다.
    public bool IsBold => Code == ShiftCodes.Mid;

    [ObservableProperty]
    private IBrush _background = Brushes.Transparent;

    [ObservableProperty]
    private bool _usesLightText;

    [ObservableProperty]
    private bool _isCustom;

    [ObservableProperty]
    private string _hexInput = string.Empty;

    [ObservableProperty]
    private bool _hasHexError;

    partial void OnHexInputChanged(string value)
    {
        if (_refreshing)
        {
            return;
        }

        if (RgbColor.TryParse(value, out var color))
        {
            HasHexError = false;
            _owner.SetColor(Code, color);
        }
        else
        {
            HasHexError = true;
        }
    }

    [RelayCommand]
    private void ChooseSwatch(string hex)
    {
        if (RgbColor.TryParse(hex, out var color))
        {
            _owner.SetColor(Code, color);
        }
    }

    [RelayCommand]
    private void Reset() => _owner.ResetColor(Code);

    internal void Refresh(ShiftPalette palette)
    {
        _refreshing = true;
        var color = palette.Screen(Code);
        Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(color.R, color.G, color.B));
        UsesLightText = palette.ScreenPrefersLightText(Code);
        IsCustom = palette.IsCustom(Code);
        HexInput = color.Hex;
        HasHexError = false;
        _refreshing = false;
    }
}
