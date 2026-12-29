using System;
using Avalonia.Input;

namespace NurseScheduler.Views;

/// <summary>하나를 고르는 묶음에서 키가 가리키는 칸을 계산한다. 끝에서 돌아가지 않는다.</summary>
internal static class SegmentKeys
{
    /// <summary>방향키와 Home, End가 가리키는 칸의 순서. 이 묶음이 쓰지 않는 키이면 null.</summary>
    public static int? Target(Key key, int current, int count)
    {
        if (count <= 0)
        {
            return null;
        }

        // 비활성 칸이 있으면 방향키가 그 칸에 닿지만, 현재 묶음에는 없습니다.
        int last = count - 1;
        return key switch
        {
            Key.Left or Key.Up => Math.Clamp(current - 1, 0, last),
            Key.Right or Key.Down => Math.Clamp(current + 1, 0, last),
            Key.Home => 0,
            Key.End => last,
            _ => null,
        };
    }
}
