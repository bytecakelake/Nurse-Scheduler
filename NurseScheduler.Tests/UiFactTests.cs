using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NurseScheduler.Tests;

/// <summary><see cref="UiFactAttribute"/>가 약속하는 것: 시험 본문, await 뒤의 코드, <c>Progress&lt;T&gt;</c> 알림이 한 스레드에서 차례로 실행된다.</summary>
public class UiFactTests
{
    [UiFact]
    public async Task Continuations_RunOnTheThreadOfTheTestBody()
    {
        int thread = Environment.CurrentManagedThreadId;
        Assert.Equal("UiFact", Thread.CurrentThread.Name);

        await Task.Delay(5);
        Assert.Equal(thread, Environment.CurrentManagedThreadId);

        await Task.Run(() => { });
        Assert.Equal(thread, Environment.CurrentManagedThreadId);
    }

    [UiFact]
    public async Task ProgressReports_RunOnTheThreadOfTheTestBody_AndNeverInTheMiddleOfIt()
    {
        int thread = Environment.CurrentManagedThreadId;
        var seen = new List<int>();
        IProgress<int> progress = new Progress<int>(value =>
        {
            Assert.Equal(thread, Environment.CurrentManagedThreadId);
            seen.Add(value);
        });
        var reporting = Task.Run(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                progress.Report(i);
                Thread.Sleep(1);
            }
        });

        Thread.Sleep(30); // 다른 스레드가 알려도 본문이 끝나기 전에는 실행되지 않는다.
        int before = seen.Count;
        Thread.Sleep(30);
        Assert.Equal(before, seen.Count);

        await reporting;
        await TestRosters.SettleAsync();
        Assert.Equal(System.Linq.Enumerable.Range(0, 100), seen);
    }

    [UiFact]
    public async Task EachTestHasItsOwnThread()
    {
        var other = new TaskCompletionSource<int>();
        var thread = new Thread(() => other.SetResult(Environment.CurrentManagedThreadId));
        thread.Start();

        Assert.NotEqual(await other.Task, Environment.CurrentManagedThreadId);
    }
}
