using System;

namespace NurseScheduler.Views;

/// <summary>
/// 격자를 마우스로 누를 때의 순서. 눌린 칸은 포커스를 받기 전에 정한다: 포커스를 받으며 스크롤이 움직이면 같은 자리의 칸이 달라지기 때문이다.
/// 화면 없이 순서를 시험할 수 있도록 동작을 인자로 받는다.
/// </summary>
internal static class GridPress
{
    /// <summary>눌린 칸을 정하고, 고르고, 포커스를 주고, 칸이면 동작을 한다. 칸을 눌렀으면 true(처리됨).</summary>
    public static bool Press(Func<GridRegion> resolve, Action<int, int> select, Action focus, Action activate)
    {
        var hit = resolve();
        if (hit.Kind == RegionKind.Cell)
        {
            select(hit.Row, hit.Day);
        }

        focus();
        if (hit.Kind != RegionKind.Cell)
        {
            return false;
        }

        activate();
        return true;
    }
}
