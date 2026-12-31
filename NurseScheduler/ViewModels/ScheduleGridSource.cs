using System;
using System.Collections.Generic;
using NurseScheduler.Models;

namespace NurseScheduler.ViewModels;

/// <summary>근무표 화면의 격자. 읽기 전용이고 합계는 근무 코드별 횟수, 일별 인원은 그날 일하는 사람 수다.</summary>
public sealed class ScheduleGridSource : RosterGridSource
{
    private static readonly GridTotalHeader[] Headers =
    [
        new("D", ShiftCodes.Day),
        new("E", ShiftCodes.Evening),
        new("N", ShiftCodes.Night),
        new("M", ShiftCodes.Mid),
        new("휴무", ShiftCodes.Off),
    ];

    private readonly RosterViewModel _roster;

    public ScheduleGridSource(RosterViewModel roster)
    {
        _roster = roster;
        Watch(roster, nameof(RosterViewModel.RosterRows), nameof(RosterViewModel.ShownYear), nameof(RosterViewModel.ShownMonth),
            nameof(RosterViewModel.ValidationWarnings));
        roster.Colors.PaletteChanged += RaiseChanged;
    }

    public override int Year => _roster.ShownYear;
    public override int Month => _roster.ShownMonth;
    public override int RowCount => _roster.RosterRows.Count;

    public override GridRowLabel Row(int row)
    {
        var staff = _roster.RosterRows[row].Staff;
        return new GridRowLabel(staff.TeamId, _roster.RosterRows[row].TeamLabel, staff.Name, RoleTag(staff));
    }

    public override string Code(int row, int day) => Cell(row, day)?.ShiftCode ?? string.Empty;

    public override bool HasWarning(int row, int day) => Cell(row, day)?.HasWarning ?? false;

    public override bool PrefersLightText(string code) => _roster.Colors.Palette.PrefersLightText(code);

    public override string AccessibleName(int row, int day) => Cell(row, day)?.AccessibleName ?? string.Empty;

    public override IReadOnlyList<GridTotalHeader> TotalHeaders => Headers;

    public override int Total(int row, int index)
    {
        var r = _roster.RosterRows[row];
        return index switch
        {
            0 => r.DCount,
            1 => r.ECount,
            2 => r.NCount,
            3 => r.MCount,
            _ => r.OffCount,
        };
    }

    public override string FooterLabel => "일별 인원";

    public override int Footer(int day)
    {
        int count = 0;
        for (int row = 0; row < RowCount; row++)
        {
            if (ShiftCodes.IsWorking(Code(row, day)))
            {
                count++;
            }
        }

        return count;
    }

    // 하루에 일하는 사람은 팀 수 × 3명이고, 월요일과 금요일에는 M 근무자 1명이 더 있다(docs/requirements.md).
    public override bool FooterLow(int day) => RowCount > 0 && Footer(day) < Required(day);

    public override string? FooterTip(int day)
    {
        int d = 0, e = 0, n = 0, m = 0;
        for (int row = 0; row < RowCount; row++)
        {
            switch (Code(row, day))
            {
                case ShiftCodes.Day: d++; break;
                case ShiftCodes.Evening: e++; break;
                case ShiftCodes.Night: n++; break;
                case ShiftCodes.Mid: m++; break;
            }
        }

        string counts = $"낮 {d} · 저녁 {e} · 밤 {n} · M {m} · 휴무 {RowCount - d - e - n - m}";
        return FooterLow(day) ? $"{Required(day)}명이 필요합니다. {counts}" : counts;
    }

    private int Required(int day)
    {
        var weekday = new DateTime(Year, Month, day).DayOfWeek;
        return _roster.ShownTeamCount * 3 + (weekday is DayOfWeek.Monday or DayOfWeek.Friday && !_roster.ShownRelaxation.MidRemoved ? 1 : 0);
    }

    private RosterCellViewModel? Cell(int row, int day)
    {
        var cells = _roster.RosterRows[row].Cells;
        return day >= 1 && day <= cells.Count ? cells[day - 1] : null;
    }
}
