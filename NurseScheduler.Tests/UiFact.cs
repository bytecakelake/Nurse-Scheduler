using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

/// <summary>시험 하나를 전용 스레드의 <see cref="UiContext"/> 위에서 실행한다.</summary>
public sealed class UiTestCase : XunitTestCase
{
    [Obsolete("역직렬화 전용입니다.", error: true)]
    public UiTestCase()
    {
    }

    public UiTestCase(IMessageSink diagnosticMessageSink, TestMethodDisplay defaultMethodDisplay, TestMethodDisplayOptions defaultMethodDisplayOptions, ITestMethod testMethod)
        : base(diagnosticMessageSink, defaultMethodDisplay, defaultMethodDisplayOptions, testMethod)
    {
    }

    public override Task<RunSummary> RunAsync(IMessageSink diagnosticMessageSink, IMessageBus messageBus, object[] constructorArguments, ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
    {
        var done = new TaskCompletionSource<RunSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var context = new UiContext();
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                done.SetResult(context.Run(base.RunAsync(diagnosticMessageSink, messageBus, constructorArguments, aggregator, cancellationTokenSource)));
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "UiFact",
        };
        thread.Start();
        return done.Task;
    }
}

/// <summary>화면 스레드처럼 Post된 코드를 받은 차례대로, 한 스레드에서만 실행하는 동기화 문맥.</summary>
internal sealed class UiContext : SynchronizationContext
{
    private readonly BlockingCollection<Action> _queue = [];

    public override void Post(SendOrPostCallback d, object? state) => _queue.Add(() => d(state));

    /// <summary>이 스레드에서 <paramref name="task"/>가 끝날 때까지 쌓이는 코드를 실행하고 결과를 돌려준다.</summary>
    public T Run<T>(Task<T> task)
    {
        task.ContinueWith(_ => _queue.Add(static () => { }), TaskScheduler.Default);
        while (!task.IsCompleted)
        {
            _queue.Take()();
        }

        return task.GetAwaiter().GetResult();
    }

    /// <summary>쌓이는 코드를 실행하며 <paramref name="task"/>가 끝나기를 기다린다. 5분 동안 아무 코드도 쌓이지 않으면 멈춘 것으로 보고 실패한다.</summary>
    public void RunUntil(Task task)
    {
        while (!task.IsCompleted)
        {
            Assert.True(_queue.TryTake(out var next, TestRosters.Stalled));
            next!();
        }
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
