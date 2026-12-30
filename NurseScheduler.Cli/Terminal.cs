using System.Text;

namespace NurseScheduler.Cli;

/// <summary>
/// 명령이 사람과 주고받는 자리. 결과는 <see cref="Out"/>, 오류·안내·진행·질문은 <see cref="Err"/>로 보내
/// 출력을 파일로 돌려도 질문이 가려지지 않는다. 시험은 글자 쓰기·읽기 객체와 가짜 중단 신호를 넣는다.
/// </summary>
internal class Terminal(TextWriter output, TextWriter error, TextReader input, bool interactive)
{
    private readonly object _gate = new();

    public TextWriter Out { get; } = output;

    public TextWriter Err { get; } = error;

    /// <summary>
    /// 사람이 질문에 답할 수 있는지. 입력을 파일이나 파이프로 받으면 false다.
    /// false이면 어떤 질문도 하지 않고 "아니오"로 본다(조용히 덮어쓰지 않는다).
    /// </summary>
    public bool IsInteractive { get; } = interactive;

    /// <summary>실제 콘솔에 붙은 터미널. 한글이 깨지지 않게 입출력을 UTF-8로 맞춘다.</summary>
    public static Terminal ForConsole()
    {
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try
        {
            Console.OutputEncoding = utf8;
            Console.InputEncoding = utf8;
        }
        catch (IOException)
        {
            // 콘솔이 없는 환경(예: 입출력을 모두 돌린 경우)에서는 기본 인코딩을 그대로 쓴다.
        }

        var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true };
        var error = new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true };
        var input = new StreamReader(Console.OpenStandardInput(), utf8);
        return new Terminal(output, error, input, !Console.IsInputRedirected);
    }

    /// <summary>한 줄을 안내로 보인다(오류 출력 쪽). 계산 스레드에서도 부를 수 있다.</summary>
    public void Notice(string line)
    {
        lock (_gate)
        {
            Err.WriteLine(line);
        }
    }

    public void Line(string line = "") => Out.WriteLine(line);

    /// <summary>
    /// 예/아니오를 묻는다. 기본값은 아니오이고, 대화할 수 없는 입력이거나 입력이 끝났으면 묻지 않고 false다.
    /// </summary>
    public bool Confirm(string question)
    {
        if (!IsInteractive)
        {
            return false;
        }

        lock (_gate)
        {
            Err.Write($"{question} [y/N] ");
            Err.Flush();
        }

        string? answer = input.ReadLine();
        return answer is not null && IsYes(answer);
    }

    /// <summary>y, yes, 예, 네만 승낙으로 읽는다. 그 밖의 모든 답과 빈 답은 거절이다.</summary>
    internal static bool IsYes(string answer) => answer.Trim().ToLowerInvariant() is "y" or "yes" or "예" or "네";

    /// <summary>
    /// Ctrl+C를 받는 동안 <paramref name="first"/>(처음 누름)와 <paramref name="second"/>(이어서 한 번 더 누름)를 부른다.
    /// 처음 누르면 프로그램을 끝내지 않고 하던 일을 멈추게만 하며, 반환값을 닫으면 원래 동작으로 돌아간다.
    /// </summary>
    public virtual IDisposable OnInterrupt(Action first, Action second)
    {
        int presses = 0;
        ConsoleCancelEventHandler handler = (_, e) =>
        {
            e.Cancel = true;
            if (Interlocked.Increment(ref presses) == 1)
            {
                first();
            }
            else
            {
                second();
            }
        };
        Console.CancelKeyPress += handler;
        return new Unsubscribe(handler);
    }

    private sealed class Unsubscribe(ConsoleCancelEventHandler handler) : IDisposable
    {
        public void Dispose() => Console.CancelKeyPress -= handler;
    }
}
