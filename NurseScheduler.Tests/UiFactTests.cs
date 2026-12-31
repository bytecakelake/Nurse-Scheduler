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
    public async Task EachTestHasItsOwnThread_NotTheRunnerThread_AndNotReused()
    {
        var mine = Thread.CurrentThread;
        Assert.Equal("UiFact", mine.Name);
        var runner = await Task.Run(() => Thread.CurrentThread);
        Assert.NotSame(mine, runner);

        // 이 시험이 두 실행을 직접 시작하고 기다린다. 다른 시험의 실행 순서에 기대지 않는다.
        var seen = new List<Thread>();
        for (int i = 0; i < 2; i++)
        {
            Thread? recorded = null;
            Thread? continued = null;
            SynchronizationContext? synchronizationContext = null;
            await UiThread.RunAsync(null!, null!, async () =>
            {
                recorded = Thread.CurrentThread;
                await Task.Delay(10);
                continued = Thread.CurrentThread;
                synchronizationContext = SynchronizationContext.Current;
                return new Xunit.Sdk.RunSummary { Total = 1 };
            });
            Assert.Same(recorded, continued);
            Assert.NotNull(synchronizationContext);
            seen.Add(recorded!); // 스레드 번호는 재사용되므로 객체를 비교한다.
        }
        Assert.Equal(2, seen.Count);
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.DoesNotContain(mine, seen);
        Assert.All(seen, t => Assert.Equal("UiFact", t.Name));
    }

    public static TheoryData<int> Cases => new() { 1, 2, 3, 4 };

    private static readonly System.Collections.Concurrent.ConcurrentBag<(int Case, int Thread)> TheoryThreads = [];

    [UiTheory]
    [MemberData(nameof(Cases))]
    public async Task Theory_EachCaseRunsOnTheUiThread_AcrossAwaits(int value)
    {
        int thread = Environment.CurrentManagedThreadId;
        Assert.Equal("UiFact", Thread.CurrentThread.Name);

        await Task.Delay(5 * value);
        Assert.Equal(thread, Environment.CurrentManagedThreadId);
        await Task.Run(() => { });
        Assert.Equal(thread, Environment.CurrentManagedThreadId);

        var done = new TaskCompletionSource();
        ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(10); done.SetResult(); });
        await done.Task;
        Assert.Equal(thread, Environment.CurrentManagedThreadId);

        TheoryThreads.Add((value, thread));
        Assert.Equal(1, TheoryThreads.Count(t => t.Case == value));
    }

    [UiFact]
    public void ABlockedUiThread_IsReported_SoARunCannotHangForever()
    {
        // 화면 스레드를 막는 코드는 BusyFor로 드러난다. UiThread의 감시자가 5분(Stalled) 넘게 막힌 시험을 실패시킨다.
        var context = new UiContext();
        using var blocked = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var done = new TaskCompletionSource<int>();
        var thread = new Thread(() =>
        {
            context.Post(_ => { started.Set(); blocked.Wait(); }, null);
            context.Run(done.Task);
        }) { IsBackground = true };
        thread.Start();

        Assert.True(started.Wait(TestRosters.Stalled));
        Thread.Sleep(150);
        Assert.True(context.BusyFor >= TimeSpan.FromMilliseconds(100), context.BusyFor.ToString());
        blocked.Set();
        done.SetResult(1);
        Assert.True(thread.Join(TestRosters.Stalled));
        Assert.Equal(TimeSpan.Zero, context.BusyFor);
    }
}
