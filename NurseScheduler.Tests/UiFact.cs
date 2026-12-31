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
        => UiThread.RunAsync(this, messageBus, bus => base.RunAsync(diagnosticMessageSink, bus, constructorArguments, aggregator, cancellationTokenSource));
}

/// <summary>
/// 전용 스레드를 만들어 <see cref="UiContext"/>를 걸고 시험을 실행한다.
/// 시험이 화면 스레드를 막아 감시 한도(<see cref="TestRosters.Stalled"/>)를 넘기면 그 시험을 정상 종료와 같은 메시지 흐름으로 실패시키고,
/// 같은 시험 모음의 다음 <c>[UiFact]</c>·<c>[UiTheory]</c> 시험은 멈춘 본문이 끝나기 전에는 실행하지 않고 실패시킨다. 본문은 멈춘 스레드에 그대로 남는다.
/// 일반 <c>[Fact]</c> 시험과 시험 클래스·모음의 정리(고정물 해제)는 붙잡지 않으므로, 멈춘 본문이 그 상태를 아직 쓰는 중일 수 있다.
/// </summary>
internal static class UiThread
{
    private static readonly StuckBodies Stuck = new();

    public static Task<RunSummary> RunAsync(IXunitTestCase testCase, IMessageBus messageBus, Func<IMessageBus, Task<RunSummary>> run)
    {
        var stalled = TestRosters.Stalled;
        var collection = testCase.TestMethod.TestClass.TestCollection.UniqueID;
        var bus = new ReportingBus(messageBus, testCase);

        // 앞선 시험의 본문이 아직 멈춘 채 돌고 있으면 그 본문과 겹쳐 실행하지 않는다. 같은 시험 모음은 상태를 공유할 수 있기 때문이다. 이 점검은 [UiFact]·[UiTheory]에만 걸린다.
        if (Stuck.TryGetStuck(collection, out var stuckName))
        {
            return Task.FromResult(bus.Fail(new InvalidOperationException($"앞선 시험이 아직 끝나지 않아 실행하지 않았습니다: {stuckName}"))!);
        }

        var done = new TaskCompletionSource<RunSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bodyDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = new UiContext(stalled);
        Timer? watchdog = null;

        // 이 시험의 실패를 정상 종료와 같은 메시지 흐름(시작한 시험의 실패와 끝남)으로 알린다. 시험 이름이 그대로 콘솔과 TRX에 남는다.
        // 멈춘 본문이 뒤늦게 끝나도 그 메시지는 버스가 막아 거짓 통과나 두 번째 기록이 생기지 않는다.
        void Fail(Exception ex)
        {
            var summary = bus.Fail(ex);
            if (summary is null)
            {
                return;
            }

            watchdog?.Dispose();
            if (!bodyDone.Task.IsCompleted)
            {
                Stuck.Register(collection, testCase.DisplayName, bodyDone.Task); // 다음 시험이 시작하기 전에 등록한다.
            }

            done.TrySetResult(summary);
        }

        Start(context, () => run(bus), summary =>
        {
            bodyDone.TrySetResult();
            if (bus.TrySeal()) // 감시자가 이미 실패로 알렸으면 뒤늦은 결과로 덮지 않는다.
            {
                done.TrySetResult(summary);
            }
        }, ex =>
        {
            bodyDone.TrySetResult();
            Fail(ex);
        });

        // 시험이 화면 스레드를 .Wait()·.Result로 막으면 뒤처리가 돌 수 없어 영영 멈춘다. 멈춘 채 감시 한도가 지나면 전체 실행을 붙잡지 않고 실패시킨다.
        var period = TimeSpan.FromTicks(Math.Clamp(stalled.Ticks / 4, TimeSpan.FromMilliseconds(50).Ticks, TimeSpan.FromSeconds(5).Ticks));
        watchdog = new Timer(_ =>
        {
            var stuck = context.BusyFor;
            if (stuck >= stalled)
            {
                Fail(new TimeoutException($"화면 스레드가 {stuck.TotalSeconds:0}초 넘게 코드 하나에 막혀 있습니다(한도 {stalled.TotalSeconds:0}초). 시험 본문에서 .Wait()·.Result·.GetAwaiter().GetResult()로 막지 말고 await를 쓰세요."));
            }
        }, null, period, period);
        return done.Task.ContinueWith(t => { watchdog.Dispose(); return t.GetAwaiter().GetResult(); }, TaskScheduler.Default);
    }

    /// <summary>감시 없이 전용 스레드에서 <paramref name="run"/>만 실행한다. 스레드와 <see cref="UiContext"/>의 동작을 보는 시험이 쓴다.</summary>
    internal static Task<RunSummary> RunIsolated(Func<Task<RunSummary>> run)
    {
        var done = new TaskCompletionSource<RunSummary>(TaskCreationOptions.RunContinuationsAsynchronously);
        Start(new UiContext(), run, summary => done.TrySetResult(summary), ex => done.TrySetException(ex));
        return done.Task;
    }

    /// <summary>전용 스레드를 시작해 <paramref name="context"/> 위에서 <paramref name="run"/>이 끝날 때까지 실행한다.</summary>
    private static void Start(UiContext context, Func<Task<RunSummary>> run, Action<RunSummary> completed, Action<Exception> failed)
    {
        var thread = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            RunSummary summary;
            try
            {
                summary = context.Run(run());
            }
            catch (Exception ex)
            {
                failed(ex);
                return;
            }

            completed(summary);
        })
        {
            IsBackground = true,
            Name = "UiFact",
        };
        thread.Start();
    }

    /// <summary>
    /// 감시 한도를 넘겨 멈춘 시험 본문을 시험 모음별로 기억한다. 본문이 끝나면 그 모음의 다음 시험을 다시 실행할 수 있다.
    /// </summary>
    internal sealed class StuckBodies
    {
        private readonly ConcurrentDictionary<Guid, (string Name, Task Body)> _stuck = new();

        public void Register(Guid collection, string testName, Task body) => _stuck[collection] = (testName, body);

        /// <summary>그 시험 모음에 아직 끝나지 않은 멈춘 본문이 있으면 그 시험 이름을 돌려준다.</summary>
        public bool TryGetStuck(Guid collection, out string testName)
        {
            testName = "";
            if (!_stuck.TryGetValue(collection, out var entry))
            {
                return false;
            }

            if (entry.Body.IsCompleted)
            {
                _stuck.TryRemove(collection, out _);
                return false;
            }

            testName = entry.Name;
            return true;
        }
    }

    /// <summary>
    /// 시험 실행이 보내는 메시지를 그대로 넘기며 시험 하나의 진행(시작한 시험, 결과 수)을 기억하는 메시지 버스.
    /// <see cref="Fail"/>·<see cref="TrySeal"/> 뒤에 도착하는 메시지는 버린다.
    /// </summary>
    private sealed class ReportingBus(IMessageBus inner, IXunitTestCase testCase) : IMessageBus
    {
        private readonly object _gate = new();
        private readonly Stopwatch _elapsed = Stopwatch.StartNew();
        private bool _closed;
        private bool _caseStarted;
        private ITest? _current;
        private bool _currentReported;
        private int _total;
        private int _failed;
        private int _skipped;

        public bool QueueMessage(IMessageSinkMessage message)
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return true;
                }

                switch (message)
                {
                    case ITestCaseStarting:
                        _caseStarted = true;
                        break;
                    case ITestStarting starting:
                        _current = starting.Test;
                        _currentReported = false;
                        break;
                    case ITestPassed:
                        _total++;
                        _currentReported = true;
                        break;
                    case ITestFailed:
                        _total++;
                        _failed++;
                        _currentReported = true;
                        break;
                    case ITestSkipped:
                        _total++;
                        _skipped++;
                        _currentReported = true;
                        break;
                    case ITestFinished:
                        _current = null;
                        break;
                }

                return inner.QueueMessage(message);
            }
        }

        /// <summary>시험 실행이 스스로 끝났을 때 뒤늦은 실패 보고를 막는다. 이미 닫혀 있으면 false.</summary>
        public bool TrySeal()
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return false;
                }

                _closed = true;
                return true;
            }
        }

        /// <summary>
        /// 시험 실행을 닫고 실패를 정상 종료와 같은 흐름으로 알린다: (아직이면 시작 메시지,) 그 시험의 실패, 끝남, 시험 사례 끝남.
        /// 이미 닫혀 있으면 아무것도 보내지 않고 null을 돌려준다.
        /// </summary>
        public RunSummary? Fail(Exception exception)
        {
            lock (_gate)
            {
                if (_closed)
                {
                    return null;
                }

                _closed = true;
                decimal seconds = (decimal)_elapsed.Elapsed.TotalSeconds;
                if (!_caseStarted)
                {
                    inner.QueueMessage(new TestCaseStarting(testCase));
                }

                // 실행 프레임워크가 시작해 둔 시험이 있으면 그 시험의 실패로, 없으면 시험 이름만으로 새로 시작한다.
                var test = _current;
                if (test is null)
                {
                    test = new XunitTest(testCase, testCase.DisplayName);
                    inner.QueueMessage(new TestStarting(test));
                }

                if (!_currentReported || _current is null)
                {
                    inner.QueueMessage(new TestFailed(test, seconds, null, exception));
                    _total++;
                    _failed++;
                }

                inner.QueueMessage(new TestFinished(test, seconds, null));
                inner.QueueMessage(new TestCaseFinished(testCase, seconds, _total, _failed, _skipped));
                return new RunSummary { Total = _total, Failed = _failed, Skipped = _skipped };
            }
        }

        public void Dispose()
        {
        }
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
        => UiThread.RunAsync(this, messageBus, bus => base.RunAsync(diagnosticMessageSink, bus, constructorArguments, aggregator, cancellationTokenSource));
}

/// <summary>화면 스레드처럼 Post된 코드를 받은 차례대로, 한 스레드에서만 실행하는 동기화 문맥.</summary>
internal sealed class UiContext(TimeSpan stalled) : SynchronizationContext
{
    private readonly BlockingCollection<Action> _queue = [];
    private long _busySince = Stopwatch.GetTimestamp(); // 0이면 쉬는 중. 시험 본문의 첫 부분도 이 스레드에서 도므로 처음에는 일하는 중이다.

    public UiContext() : this(TestRosters.Stalled)
    {
    }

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
            throw new TimeoutException($"화면 스레드가 {timeout.TotalSeconds:0}초 동안 받을 코드가 없습니다. 어딘가 영영 기다리고 있습니다.");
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
            Next(stalled)();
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
            Assert.True(overall.Elapsed < stalled, $"흐름이 {stalled.TotalSeconds:0}초 안에 끝나지 않았습니다.");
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
