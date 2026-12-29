using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NurseScheduler.ViewModels;
using Xunit;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace NurseScheduler.Tests;

/// <summary>
/// 시험이 같은 입력의 계산(<see cref="TestRosters.SolveOnce"/>)이 끝나기를 스레드 풀 스레드로 기다리는 동안에도
/// 알림과 타이머가 돌 스레드가 모자라지 않게 한다. 모자라면 스레드가 천천히 늘어 느린 PC에서 시험이 굶는다.
/// </summary>
internal static class TestThreadPool
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Prepare() => ThreadPool.SetMinThreads(Math.Max(64, Environment.ProcessorCount * 4), 64);
}

/// <summary>
/// 시험 본문, await 뒤의 코드, 솔버가 알리는 중간 결과를 앱의 화면 스레드처럼 한 스레드에서 차례로 실행하는 시험.
/// 뷰모델은 <c>Progress&lt;T&gt;</c>와 await로 화면 스레드에 일을 돌려보내므로, 시험도 같은 규칙에서 돌려야 시험 본문과 뒤처리가 겹치지 않는다.
/// 시험마다 스레드 하나와 <see cref="UiContext"/>를 따로 쓰므로 다른 시험과는 병렬로 돌 수 있다.
/// 시험 본문 안에서 <c>.Wait()</c>·<c>.Result</c>로 막으면 뒤처리가 돌 수 없으니 await를 쓴다.
/// </summary>
[XunitTestCaseDiscoverer("NurseScheduler.Tests.UiFactDiscoverer", "NurseScheduler.Tests")]
public sealed class UiFactAttribute : FactAttribute
{
}

/// <summary><see cref="UiFactAttribute"/>가 붙은 시험을 찾는다.</summary>
public sealed class UiFactDiscoverer(IMessageSink diagnosticMessageSink) : IXunitTestCaseDiscoverer
{
    public IEnumerable<IXunitTestCase> Discover(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo factAttribute)
    {
        if (testMethod.Method.GetParameters().Any())
        {
            return [new ExecutionErrorTestCase(diagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod, "[UiFact]에는 매개변수를 쓸 수 없습니다.")];
        }

        return [new UiTestCase(diagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod)];
    }
}

/// <summary>
/// <see cref="UiFactAttribute"/>처럼 한 스레드에서 실행하는 [Theory]. 자료 한 줄마다 전용 스레드와 <see cref="UiContext"/>를 쓴다.
/// </summary>
[XunitTestCaseDiscoverer("NurseScheduler.Tests.UiTheoryDiscoverer", "NurseScheduler.Tests")]
public sealed class UiTheoryAttribute : TheoryAttribute
{
}

/// <summary><see cref="UiTheoryAttribute"/>가 붙은 시험을 찾는다. 자료 한 줄이 시험 하나이다.</summary>
public sealed class UiTheoryDiscoverer(IMessageSink diagnosticMessageSink) : TheoryDiscoverer(diagnosticMessageSink)
{
    protected override IEnumerable<IXunitTestCase> CreateTestCasesForDataRow(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo theoryAttribute, object[] dataRow)
        => [new UiTestCase(DiagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod, dataRow)];

    protected override IEnumerable<IXunitTestCase> CreateTestCasesForTheory(ITestFrameworkDiscoveryOptions discoveryOptions, ITestMethod testMethod, IAttributeInfo theoryAttribute)
        => [new UiTheoryTestCase(DiagnosticMessageSink, discoveryOptions.MethodDisplayOrDefault(), discoveryOptions.MethodDisplayOptionsOrDefault(), testMethod)];
}

/// <summary>자료를 미리 펼칠 수 없는 [UiTheory]. 자료 줄들이 한 전용 스레드에서 차례로 실행된다.</summary>
public sealed class UiTheoryTestCase : XunitTheoryTestCase
{
    [Obsolete("역직렬화 전용입니다.", error: true)]
    public UiTheoryTestCase()
    {
    }

    public UiTheoryTestCase(IMessageSink diagnosticMessageSink, TestMethodDisplay defaultMethodDisplay, TestMethodDisplayOptions defaultMethodDisplayOptions, ITestMethod testMethod)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod)
    {
    }

    public override Task<RunSummary> RunAsync(IMessageSink diagnosticMessageSink, IMessageBus messageBus, object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
        => UiThread.RunAsync(this, messageBus, () => base.RunAsync(diagnosticMessageSink, messageBus, constructorArguments, aggregator, cancellationTokenSource));
}

/// <summary>전용 스레드를 만들어 <see cref="UiContext"/>를 걸고 시험을 실행한다.</summary>
internal static class UiThread
{
    public static Task<RunSummary> RunAsync(IXunitTestCase testCase, IMessageBus messageBus, Func<Task<RunSummary>> run)
    {
        var done = new TaskCompletionSource<RunSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new UiContext();

        // 멈춘 시험은 시험 이름을 달아 그 시험의 실패로 알린다. 예외로 던지면 실행 전체가 죽는다.
        void Fail(Exception ex)
        {
            var wrapped = new TimeoutException($"[{testCase.DisplayName}] {ex.Message}", ex);
            if (done.TrySetResult(new RunSummary { Total = 1, Failed = 1 }))
            {
                messageBus.QueueMessage(new TestFailed(new XunitTest(testCase, testCase.DisplayName), 0, null, wrapped));
            }
        }

        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var summary = context.Run(run());
                done.TrySetResult(summary);
            }
            catch (Exception ex)
            {
                Fail(ex);
            }
        })
        {
            IsBackground = true,
            Name = "UiFact",
        };
        thread.Start();

        // 시험이 화면 스레드를 .Wait()·.Result로 막으면 뒤처리가 돌 수 없어 영영 멈춘다. 멈춘 채 5분이 지나면 전체 실행을 붙잡지 않고 실패시킨다.
        var watchdog = new Timer(_ =>
        {
            var stuck = context.BusyFor;
            if (stuck > TestRosters.Stalled)
            {
                Fail(new TimeoutException($"화면 스레드가 {stuck.TotalMinutes:0}분 넘게 코드 하나에 막혀 있습니다. 시험 본문에서 .Wait()·.Result·.GetAwaiter().GetResult()로 막지 말고 await를 쓰세요."));
            }
        }, null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        return done.Task.ContinueWith(t => { watchdog.Dispose(); return t.GetAwaiter().GetResult(); }, TaskScheduler.Default);
    }
}

/// <summary>시험 하나를 전용 스레드의 <see cref="UiContext"/> 위에서 실행한다.</summary>
public sealed class UiTestCase : XunitTestCase
{
    [Obsolete("역직렬화 전용입니다.", error: true)]
    public UiTestCase()
    {
    }

    public UiTestCase(IMessageSink diagnosticMessageSink, TestMethodDisplay defaultMethodDisplay, TestMethodDisplayOptions defaultMethodDisplayOptions, ITestMethod testMethod, object[]? testMethodArguments = null)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod, testMethodArguments)
    {
    }

    public override Task<RunSummary> RunAsync(IMessageSink diagnosticMessageSink, IMessageBus messageBus, object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
        => UiThread.RunAsync(this, messageBus, () => base.RunAsync(diagnosticMessageSink, messageBus, constructorArguments, aggregator, cancellationTokenSource));
}

/// <summary>화면 스레드처럼 Post된 코드를 받은 차례대로, 한 스레드에서만 실행하는 동기화 문맥.</summary>
internal sealed class UiContext : SynchronizationContext
{
    private readonly BlockingCollection<Action> _queue = [];
    private long _busySince = Stopwatch.GetTimestamp(); // 0이면 쉬는 중. 시험 본문의 첫 부분도 이 스레드에서 도므로 처음에는 일하는 중이다.

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add(() => d(state));

    /// <summary>화면 스레드가 코드 하나에 막혀 있는 시간. 쉬는 중이면 0.</summary>
    public TimeSpan BusyFor
    {
        get
        {
            long since = Interlocked.Read(ref _busySince);
            return since == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(since);
        }
    }

    private Action Next(TimeSpan timeout)
    {
        Interlocked.Exchange(ref _busySince, 0);
        if (!_queue.TryTake(out var next, timeout))
        {
            throw new TimeoutException($"화면 스레드가 {timeout.TotalMinutes:0}분 동안 받을 코드가 없습니다. 어딘가 영영 기다리고 있습니다.");
        }

        Interlocked.Exchange(ref _busySince, Stopwatch.GetTimestamp());
        return next;
    }

    /// <summary>이 스레드에서 <paramref name="task"/>가 끝날 때까지 쌓이는 코드를 실행하고 결과를 돌려준다.</summary>
    public T Run<T>(Task<T> task)
    {
        task.ContinueWith(_ => _queue.Add(static () => { }), TaskScheduler.Default);
        while (!task.IsCompleted)
        {
            Next(TestRosters.Stalled)();
        }

        Interlocked.Exchange(ref _busySince, 0);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// 쌓이는 코드를 실행하며 <paramref name="task"/>가 끝나기를 기다린다. 5분 동안 아무 코드도 쌓이지 않으면 멈춘 것으로 보고 실패한다.
    /// <paramref name="host"/>를 주면 대답이 필요한 대화상자에 아무도 대답하지 않을 때 몇 초 안에 그 대화상자를 밝히며 실패한다.
    /// </summary>
    public void RunUntil(Task task, DialogHostViewModel? host = null)
    {
        var watch = new UnansweredDialogWatch();
        var overall = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            Assert.True(overall.Elapsed < TestRosters.Stalled, "흐름이 5분 안에 끝나지 않았습니다.");
            Interlocked.Exchange(ref _busySince, 0);
            if (_queue.TryTake(out var next, 20))
            {
                Interlocked.Exchange(ref _busySince, Stopwatch.GetTimestamp());
                next();
            }
            else
            {
                watch.Check(host);
            }
        }

        Interlocked.Exchange(ref _busySince, 0);
    }

    /// <summary>지금 쌓여 있는 코드를 모두 실행한다. 기다리지 않는다.</summary>
    public void RunPending()
    {
        while (_queue.TryTake(out var next))
        {
            next();
        }
    }
}
