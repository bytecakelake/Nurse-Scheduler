namespace NurseScheduler.ViewModels;

/// <summary>달 이동 버튼의 계산. 12월에서 한 달 뒤는 다음 해 1월이고, 고를 수 있는 해를 벗어나면 그 자리에 머문다.</summary>
internal static class MonthStep
{
    public static (int Year, int Month) Apply(int year, int month, int delta, int minYear, int maxYear)
    {
        int index = year * 12 + (month - 1) + delta;
        int nextYear = index / 12;
        int nextMonth = index % 12 + 1;
        return nextYear < minYear || nextYear > maxYear ? (year, month) : (nextYear, nextMonth);
    }
}
