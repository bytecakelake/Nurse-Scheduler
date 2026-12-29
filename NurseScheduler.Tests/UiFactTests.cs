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

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Thread> ThreadOfTest = new();

    private static async Task RecordThread(string name)
    {
        var thread = Thread.CurrentThread;
        await Task.Delay(50); // 두 시험이 겹쳐 실행되어도 서로 다른 스레드여야 한다.
        Assert.Same(thread, Thread.CurrentThread);
        ThreadOfTest[name] = thread; // 스레드 번호는 끝난 스레드의 것이 다시 쓰이므로 스레드 객체를 담는다.
        Assert.NotNull(SynchronizationContext.Current);
    }

    [UiFact]
    public Task EachTestHasItsOwnThread_First() => RecordThread(nameof(EachTestHasItsOwnThread_First));

    [UiFact]
    public Task EachTestHasItsOwnThread_Second() => RecordThread(nameof(EachTestHasItsOwnThread_Second));

    [UiFact]
    public async Task EachTestHasItsOwnThread_NotTheRunnerThread_AndNotReused()
    {
        var mine = Thread.CurrentThread;
        Assert.Equal("UiFact", mine.Name);
        var runner = await Task.Run(() => Thread.CurrentThread);
        Assert.NotSame(mine, runner);

        // 다른 두 시험이 이미 끝났으면 기록된 스레드가 서로, 그리고 이 시험과 달라야 한다(시험 하나에 스레드 하나).
        var seen = ThreadOfTest.Values.ToList();
        Assert.Equal(2, seen.Count); // 앞선 두 시험이 실제로 돌았어야 아래 확인이 뜻이 있다.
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
