using System;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NurseScheduler.Models;
using NurseScheduler.Services;
using NurseScheduler.Services.Errors;
using NurseScheduler.Services.Logging;
using NurseScheduler.ViewModels.Errors;
using SQLite.Framework.Exceptions;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 근무 코드별 색 설정. 바꾼 색만 SQLite에 저장하고, 바뀐 팔레트를 화면과 엑셀 내보내기가 함께 쓴다.
/// 저장하지 못하면 팔레트를 바꾸지 않고 이유를 <see cref="ErrorMessage"/>에 둔다. 데이터베이스는 UI 스레드에서만 읽고 쓴다.
/// </summary>
public partial class ShiftColorsViewModel : ViewModelBase
{
    private readonly DatabaseService _databaseService;
    private readonly DiagnosticLog _log;

    public ShiftColorsViewModel(DatabaseService databaseService, DiagnosticLog? log = null)
    {
        _databaseService = databaseService;
        _log = log ?? DiagnosticLog.Off;
        _palette = ShiftPalette.FromStored(databaseService.GetShiftColors());
        Rows = new ObservableCollection<ShiftColorRowViewModel>(
            ShiftPalette.Codes.Select(code => new ShiftColorRowViewModel(this, code)));
        Refresh();
    }

    public ObservableCollection<ShiftColorRowViewModel> Rows { get; }

    /// <summary>지금 쓰는 근무 색. 설정 화면의 미리보기가 이 값을 따라 다시 그려진다.</summary>
    [ObservableProperty]
    private ShiftPalette _palette;

    /// <summary>팔레트가 바뀐 뒤에 알린다. 근무표 화면은 이 알림으로 표시만 다시 그린다.</summary>
    public event Action? PaletteChanged;

    // 같은 색이어도 막지 않고 알리기만 한다.
    [ObservableProperty]
    private string _sameColorWarning = string.Empty;

    [ObservableProperty]
    private bool _hasSameColorWarning;

    /// <summary>마지막으로 저장하지 못한 이유. 없으면 빈 문자열이다. 다음에 저장에 성공하거나 <see cref="ClearError"/>를 부르면 지운다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _errorMessage = string.Empty;

    public bool HasError => ErrorMessage.Length > 0;

    public void ClearError() => ErrorMessage = string.Empty;

    /// <summary>열려 있는 색 고르기를 모두 닫는다. 반영하지 않은 올바른 입력은 반영한다.</summary>
    public void CloseAll()
    {
        foreach (var row in Rows)
        {
            row.IsOpen = false;
        }
    }

    /// <returns>저장하고 바꿨으면 true.</returns>
    internal bool SetColor(string code, RgbColor color)
    {
        if (Palette.Fill(code) == color)
        {
            return true;
        }

        if (!Save(() => _databaseService.SetShiftColor(code, color)))
        {
            return false;
        }

        Palette = Palette.With(code, color);
        Refresh();
        return true;
    }

    [RelayCommand]
    private void ResetAll()
    {
        if (Save(_databaseService.ResetShiftColors))
        {
            Palette = ShiftPalette.Default;
            Refresh();
        }
    }

    // 저장소가 거부하면 팔레트를 그대로 두고 이유를 알린다.
    private bool Save(Action write)
    {
        try
        {
            write();
        }
        catch (SQLiteException e)
        {
            var error = SettingsErrors.SaveFailed(AppSettings.ShiftColorsName, e);
            _log.Error(error);
            ErrorMessage = ErrorTexts.Describe(error);
            return false;
        }

        ClearError();
        return true;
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
        PaletteChanged?.Invoke();
    }
}

/// <summary>색 견본 버튼 하나. 보조 기술에는 코드, 색 이름, 16진수와 현재 색인지를 읽어 준다.</summary>
public partial class ShiftSwatchOption : ObservableObject
{
    private readonly string _code;
    private readonly string _colorName;

    public ShiftSwatchOption(string code, string hex, string colorName)
    {
        _code = code;
        _colorName = colorName;
        Hex = hex;
        RgbColor.TryParse(hex, out var color);
        Color = color;
        Brush = new SolidColorBrush(Avalonia.Media.Color.FromRgb(color.R, color.G, color.B));
        MarkBrush = color.PrefersLightText ? Brushes.White : new SolidColorBrush(Avalonia.Media.Color.FromRgb(RgbColor.DarkText.R, RgbColor.DarkText.G, RgbColor.DarkText.B));
    }

    public string Hex { get; }

    public RgbColor Color { get; }

    public IBrush Brush { get; }

    /// <summary>선택 표시(체크)를 견본 위에서 읽을 수 있는 색.</summary>
    public IBrush MarkBrush { get; }

    public string ToolTipText => $"{_colorName} {Hex}";

    public string AutomationName => $"{_code} {_colorName} {Hex}{(IsSelected ? ", 현재 색" : string.Empty)}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AutomationName))]
    private bool _isSelected;
}

/// <summary>
/// 설정 화면의 색 하나: 근무 코드와 뜻, 지금 색의 칸, 누르면 열리는 색 고르기(견본과 <c>#RRGGBB</c> 입력).
/// 색을 고르면 곧바로 저장하고 닫는다. 잘못 입력한 값은 입력칸에 이유를 보이고 저장하지 않으며, 지금 색이 그대로 쓰인다.
/// </summary>
public partial class ShiftColorRowViewModel : ObservableObject
{
    private readonly ShiftColorsViewModel _owner;

    public ShiftColorRowViewModel(ShiftColorsViewModel owner, string code)
    {
        _owner = owner;
        Code = code;
        Swatches = [.. ShiftPalette.Swatches.Select(swatch => new ShiftSwatchOption(code, swatch.Hex, swatch.Name))];
        Meaning = ShiftCodes.Meaning(code);
        Hex = new SettingEntryViewModel($"{Meaning} 색 #RRGGBB", () => CurrentColor.Hex, Apply);
    }

    public string Code { get; }

    public string Meaning { get; }

    /// <summary>칸에 보이는 글자. 휴무는 근무표처럼 /로 보인다.</summary>
    public string Label => Code == ShiftCodes.Off ? "/" : Code;

    public string AutomationName => $"{Meaning} 색";

    public ShiftSwatchOption[] Swatches { get; }

    public SettingEntryViewModel Hex { get; }

    [ObservableProperty]
    private IBrush _background = Brushes.Transparent;

    /// <summary>색 고르기가 열려 있는지. 바깥을 눌러 닫으면 올바른 입력은 반영하고, 틀린 입력은 버려 지금 색을 남긴다.</summary>
    [ObservableProperty]
    private bool _isOpen;

    private RgbColor CurrentColor => _owner.Palette.Fill(Code);

    partial void OnIsOpenChanged(bool value)
    {
        if (!value)
        {
            Hex.Commit();
            Hex.Refresh();
        }
    }

    /// <summary>입력을 버리고 닫는다(Esc).</summary>
    public void Cancel()
    {
        Hex.Refresh();
        IsOpen = false;
    }

    // 읽을 수 없는 입력은 이유를 돌려주고, 저장하지 못했으면 입력칸을 지금 색으로 되돌리도록 null을 돌려준다.
    private string? Apply(string text)
    {
        if (!RgbColor.TryParse(text, out var color))
        {
            return $"'{text.Trim()}'은(는) 색으로 읽을 수 없습니다. #FF9900처럼 입력해 주세요.";
        }

        if (_owner.SetColor(Code, color))
        {
            IsOpen = false;
        }

        return null;
    }

    [RelayCommand]
    private void ChooseSwatch(string hex)
    {
        if (RgbColor.TryParse(hex, out var color) && _owner.SetColor(Code, color))
        {
            IsOpen = false;
        }
    }

    [RelayCommand]
    private void Toggle() => IsOpen = !IsOpen;

    internal void Refresh(ShiftPalette palette)
    {
        var color = palette.Fill(Code);
        Background = new SolidColorBrush(Avalonia.Media.Color.FromRgb(color.R, color.G, color.B));
        Hex.Refresh();
        foreach (var swatch in Swatches)
        {
            swatch.IsSelected = swatch.Color == color;
        }
    }
}
