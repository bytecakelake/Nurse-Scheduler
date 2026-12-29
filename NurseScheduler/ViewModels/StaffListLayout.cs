using System;

namespace NurseScheduler.ViewModels;

/// <summary>직원 목록의 줄 높이 계산. 화면과 상관없는 계산이라 따로 시험한다.</summary>
public static class StaffListLayout
{
    public const double HeaderHeight = 34;
    public const double MinRowHeight = 32;
    public const double MaxRowHeight = 64;

    /// <summary>
    /// 줄 높이. 목록에 나올 수 있는 모든 직원의 줄로 자리를 채우되 32~64 사이로 한다. 검색으로 줄이 줄어도 높이는 그대로이고,
    /// 줄이 많아 32로도 모자라면 스크롤한다.
    /// </summary>
    /// <param name="listHeight">머리글 줄을 포함한 목록의 높이.</param>
    /// <param name="shownCount">검색하기 전에 목록에 나올 수 있는 직원 수.</param>
    public static double RowHeight(double listHeight, int shownCount) =>
        Math.Clamp(Math.Floor((listHeight - HeaderHeight) / Math.Max(1, shownCount)), MinRowHeight, MaxRowHeight);
}
