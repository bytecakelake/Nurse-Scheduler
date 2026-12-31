using System.Collections.Generic;
using System.Linq;
using NurseScheduler.Models;
using NurseScheduler.ViewModels;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary>
/// 대화상자를 열자마자 Enter를 눌렀을 때 무엇이 눌리는가. 저장된 근무표를 지우는 재생성과 불러오기는 취소여야 하고,
/// 지울 것이 없으면 주요 버튼이 기본이다. 호스트가 포커스를 줄 버튼은 <c>DialogHost.FocusInitialButton</c>의 규칙(InitialFocus, 없으면 주요 버튼, 없으면 첫 버튼)이며,
/// 진짜 Enter 키는 ui2-notes/keyharness가 창에서 확인한다.
/// </summary>
public class DialogKeyboardDefaultTests
{
    /// <summary>호스트가 처음 포커스를 줄 버튼.</summary>
    private static DialogButton FocusedFirst(DialogContent content) =>
        content.Buttons.FirstOrDefault(b => ReferenceEquals(b, content.InitialFocus) && b.IsEnabled)
        ?? content.Buttons.FirstOrDefault(b => b.IsPrimary && b.IsEnabled)
        ?? content.Buttons.First(b => b.IsEnabled);

    private static GenerateDialogViewModel Generate(bool replaces, bool blocked = false)
    {
        var night = new NightPick(1, "김하은", false);
        var group = new NightGroup("1팀", 1, [night]);
        IReadOnlyList<GenerationCheck> Evaluate(IReadOnlySet<uint> chosen, bool relax) =>
            blocked && chosen.Count == 0 ? [new GenerationCheck(GenerationCheckKind.Blocking, "추가 밤 근무자", "모자랍니다", null, null)] : [];
        return new GenerateDialogViewModel(5, replaces, Evaluate, "직원 1명", [group], FairnessEffort.Normal, (_, _) => { });
    }

    [Fact]
    public async System.Threading.Tasks.Task Regenerate_EnterOnTheOpeningFocus_Cancels_AndDoesNotStart()
    {
        var dialog = Generate(replaces: true);

        var first = FocusedFirst(dialog);

        Assert.Equal("취소", first.Text);
        Assert.Equal("삭제하고 재생성", dialog.Buttons[1].Text);
        Assert.True(dialog.Buttons[1].IsEnabled); // 시작할 수 있는데도 기본이 아니다.
        first.Invoke(); // Enter는 포커스가 있는 버튼의 명령을 실행한다.
        Assert.Equal(GenerateChoice.Cancel, await dialog.Result);
    }

    [Fact]
    public void Regenerate_DefaultStaysOnCancel_WhenTheNightPickChangesAndChecksRunAgain()
    {
        var dialog = Generate(replaces: true, blocked: true);
        Assert.False(dialog.Buttons[1].IsEnabled);

        var pick = dialog.NightGroups.SelectMany(g => g.Members).Single();
        pick.IsSelected = true; // 점검이 다시 돌아 시작이 풀린다.

        Assert.True(dialog.Buttons[1].IsEnabled);
        Assert.Equal("취소", FocusedFirst(dialog).Text);
    }

    [Fact]
    public void FirstGenerate_NothingIsDeleted_SoThePrimaryButtonIsTheDefault()
    {
        var dialog = Generate(replaces: false);

        Assert.Equal("생성 시작", FocusedFirst(dialog).Text);
    }

    [Fact]
    public void FirstGenerate_WhenBlocked_FocusFallsToCancel()
    {
        var dialog = Generate(replaces: false, blocked: true);

        Assert.Equal("취소", FocusedFirst(dialog).Text);
    }

    [Fact]
    public async System.Threading.Tasks.Task Import_ReplacingASavedRoster_EnterCancels()
    {
        var dialog = new ImportDialogViewModel(5, "a.xlsx", "직원 10명의 근무를 읽었습니다.", [], replaces: true, canPickOtherFile: false);

        var first = FocusedFirst(dialog);

        Assert.Equal("취소", first.Text);
        Assert.Equal("불러와서 저장", dialog.Buttons[1].Text);
        first.Invoke();
        Assert.Equal(ImportChoice.Cancel, await dialog.Result);
    }

    [Fact]
    public void Import_IntoAnEmptyMonth_NothingIsReplaced_SoSavingIsTheDefault()
    {
        var dialog = new ImportDialogViewModel(5, "a.xlsx", "직원 10명의 근무를 읽었습니다.", [], replaces: false, canPickOtherFile: false);

        Assert.Equal("불러와서 저장", FocusedFirst(dialog).Text);
    }

    [Fact]
    public void Prompt_DefaultsToCancel_AndTheCloseQuestionAfterASaveFailureDefaultsToGoingBack()
    {
        var prompt = new PromptViewModel();
        prompt.AcceptLabel = "삭제";
        Assert.Equal("취소", FocusedFirst(prompt).Text);

        var failed = new SaveFailedDialogViewModel("원인", true, () => { });
        Assert.Equal("다시 저장", FocusedFirst(failed).Text);
        failed.AskBeforeClosing();
        Assert.Equal("돌아가기", FocusedFirst(failed).Text); // 버리고 닫기는 기본이 아니다.
    }
}
