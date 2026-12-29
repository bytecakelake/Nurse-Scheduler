using System.Linq;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>창 안의 대화상자 자리와 알림 하나의 동작을 확인한다.</summary>
public class DialogToastTests
{
    [Fact]
    public async System.Threading.Tasks.Task Host_ShowsOneContentAtATime_WidthFollowsTheContent_AndEscapeCancelsOnlyWhenAllowed()
    {
        var host = new DialogHostViewModel();
        var prompt = new PromptViewModel(host);
        Assert.False(host.IsOpen);

        var answer = prompt.AskAsync("제목", "내용", "삭제");
        Assert.True(host.IsOpen);
        Assert.Equal(DialogHostViewModel.NarrowWidth, host.Width);
        Assert.Equal("취소", prompt.Buttons[0].Text);
        Assert.Same(prompt.Buttons[0], prompt.InitialFocus); // 기본은 취소
        Assert.False(await new PromptViewModel(host).AskAsync("둘째", "이미 떠 있음", "예")); // 한 번에 하나만

        host.EscapeCommand.Execute(null);
        Assert.False(await answer);
        Assert.False(host.IsOpen);

        var running = new RunningDialogViewModel(_ => { });
        host.Show(running);
        host.EscapeCommand.Execute(null);
        Assert.Same(running, host.Current); // 계산하는 동안에는 Esc로 닫히지 않는다.

        host.Show(new ImportDialogViewModel(5, "a.xlsx", "읽음", [], false, false));
        Assert.Equal(DialogHostViewModel.WideWidth, host.Width);
    }

    [Fact]
    public void Close_IgnoresContentThatWasAlreadyReplaced()
    {
        var host = new DialogHostViewModel();
        var first = new NoticeDialogViewModel("가", "나");
        var second = new NoticeDialogViewModel("다", "라");
        host.Show(first);
        host.Show(second);

        host.Close(first);

        Assert.Same(second, host.Current);
    }

    [Fact]
    public void Toast_LastsFiveSecondsAndTenWithActions_IsReplacedByTheNext_AndCanBeClosed()
    {
        var toast = new ToastViewModel();
        var invoked = 0;

        toast.Show("저장했습니다");
        Assert.True(toast.IsOpen);
        Assert.Equal(5, toast.Seconds);
        int version = toast.Version;

        toast.Show("내보냈습니다", ("파일 열기", () => invoked++), ("폴더 열기", () => invoked += 10));
        Assert.Equal(10, toast.Seconds);
        Assert.Equal(["파일 열기", "폴더 열기"], toast.Actions.Select(a => a.Text));
        Assert.True(toast.Version > version);

        toast.Actions[0].Command.Execute(null);
        Assert.Equal(1, invoked);
        Assert.False(toast.IsOpen); // 동작을 누르면 알림도 닫힌다.

        toast.Show("다시");
        toast.DismissCommand.Execute(null);
        Assert.False(toast.IsOpen);
        Assert.Equal(5, toast.Seconds);
    }

    [Fact]
    public void RunningDialog_SaveNowNeedsARoster_AndBestSpreadOnlyImproves()
    {
        var choices = new System.Collections.Generic.List<RunningChoice>();
        var running = new RunningDialogViewModel(choices.Add);
        Assert.False(running.Buttons[1].IsEnabled);
        Assert.Equal("규칙을 지키는 첫 근무표를 찾는 중", running.Phase);

        running.Found(4);
        running.Found(6);
        Assert.True(running.Buttons[1].IsEnabled);
        Assert.Equal(4, running.BestSpread);
        Assert.Equal("더 공정한 근무표를 찾는 중", running.Phase);
        running.Found(2);
        Assert.Equal(2, running.BestSpread);

        running.Buttons[1].Invoke();
        running.Buttons[0].Invoke();
        Assert.Equal([RunningChoice.SaveNow, RunningChoice.Discard], choices);
    }
}
