using System;
using System.Collections.Generic;
using NurseScheduler.Models;

namespace NurseScheduler.ViewModels;

/// <summary>희망 휴무 화면의 격자. 칸을 누르면 그 자리에서 희망 휴무를 신청하거나 취소한다.</summary>
public sealed class WantedOffGridSource : RosterGridSource
{
    // 같은 날 신청이 이만큼 겹치면 일별 인원 칸을 붉게 알린다.
    private const int CrowdedRequestCount = 4;

    private static readonly GridTotalHeader[] Headers = [new("합계", null)];

    private readonly WantedOffViewModel _wantedOff;

    public WantedOffGridSource(WantedOffViewModel wantedOff)
    {
        _wantedOff = wantedOff;
        Watch(wantedOff, nameof(WantedOffViewModel.WantedOffRows), nameof(WantedOffViewModel.SelectedYear), nameof(WantedOffViewModel.SelectedMonth));
        wantedOff.Colors.PaletteChanged += RaiseChanged;
    }

    public override int Year => _wantedOff.SelectedYear;
    public override int Month => _wantedOff.SelectedMonth;
    public override int RowCount => _wantedOff.WantedOffRows.Count;
    public override bool CanToggle => true;
    public override bool ShowZeros => false;

    public override GridRowLabel Row(int row)
    {
        var staff = _wantedOff.WantedOffRows[row].Staff;
        return new GridRowLabel(staff.TeamId, _wantedOff.WantedOffRows[row].TeamLabel, staff.Name, RoleTag(staff));
    }

    public override string Code(int row, int day) => IsOn(row, day) ? ShiftCodes.WantedOff : string.Empty;

    public override bool PrefersLightText(string code) => _wantedOff.Colors.Palette.PrefersLightText(code);

    public override string AccessibleName(int row, int day) =>
        $"{_wantedOff.WantedOffRows[row].Staff.Name} {day}일 희망 휴무 {(IsOn(row, day) ? "신청함" : "신청 안 함")}";

    public override IReadOnlyList<GridTotalHeader> TotalHeaders => Headers;

    public override int Total(int row, int index)
    {
        int count = 0;
        foreach (var cell in _wantedOff.WantedOffRows[row].Cells)
        {
            if (cell.IsWantedOff)
            {
                count++;
            }
        }

        return count;
    }

    public override string FooterLabel => "신청 인원";

    public override int Footer(int day)
    {
        int count = 0;
        for (int row = 0; row < RowCount; row++)
        {
            if (IsOn(row, day))
            {
                count++;
            }
        }

        return count;
    }

    public override bool FooterLow(int day) => Footer(day) >= CrowdedRequestCount;

    public override string? FooterTip(int day) => FooterLow(day) ? "신청이 많이 겹칩니다" : null;

    public override void Toggle(int row, int day)
    {
        var cells = _wantedOff.WantedOffRows[row].Cells;
        if (day >= 1 && day <= cells.Count)
        {
            cells[day - 1].ToggleCommand.Execute(null);
            RaiseChanged();
        }
    }

    private bool IsOn(int row, int day)
    {
        var cells = _wantedOff.WantedOffRows[row].Cells;
        return day >= 1 && day <= cells.Count && cells[day - 1].IsWantedOff;
    }
}
