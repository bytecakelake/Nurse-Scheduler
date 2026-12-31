namespace NurseScheduler.Cli;

/// <summary>명령줄 인자를 읽은 결과. 잘못되었으면 <see cref="Error"/>에 한국어 설명이 있다.</summary>
internal sealed class CliArgs
{
    public string Command { get; init; } = string.Empty;

    public List<string> Positionals { get; } = [];

    public Dictionary<string, string> Values { get; } = [];

    public HashSet<string> Flags { get; } = [];

    public string? Error { get; private set; }

    /// <summary>명령마다 받는 값 옵션, 켜고 끄는 옵션, 위치 인자 개수(최소, 최대).</summary>
    private sealed record Spec(string[] ValueOptions, string[] FlagOptions, int MinPositionals, int MaxPositionals);

    private static readonly Dictionary<string, Spec> Specs = new()
    {
        ["generate"] = new(["--fairness", "--seed", "--exclude-night"], ["--replace", "--relax"], 1, 1),
        ["check"] = new([], [], 1, 1),
        ["export"] = new([], ["--replace"], 1, 2),
        ["import"] = new([], ["--replace"], 2, 2),
        ["staff"] = new([], [], 0, 1),
        ["version"] = new([], [], 0, 0),
        ["help"] = new([], [], 0, 1),
    };

    public static IReadOnlyCollection<string> Commands => Specs.Keys;

    public static CliArgs Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
        {
            return new CliArgs { Command = "help" };
        }

        string first = args[0];
        string command = first switch
        {
            "-h" or "--help" or "-?" or "/?" => "help",
            "-v" or "--version" => "version",
            _ => first,
        };

        if (!Specs.TryGetValue(command, out var spec))
        {
            return new CliArgs { Command = first, Error = $"알 수 없는 명령입니다: {first}" };
        }

        var parsed = new CliArgs { Command = command };

        // `명령 --help`는 그 명령의 도움말이다.
        if (args.Skip(1).Any(a => a is "-h" or "--help") && command != "help")
        {
            return new CliArgs { Command = "help", Positionals = { command } };
        }

        bool optionsEnded = false;
        for (int i = 1; i < args.Count; i++)
        {
            string arg = args[i];
            if (!optionsEnded && arg == "--")
            {
                optionsEnded = true;
                continue;
            }

            if (optionsEnded || !arg.StartsWith("--", StringComparison.Ordinal))
            {
                parsed.Positionals.Add(arg);
                continue;
            }

            string name = arg;
            string? value = null;
            int equals = arg.IndexOf('=');
            if (equals > 0)
            {
                name = arg[..equals];
                value = arg[(equals + 1)..];
            }

            if (spec.FlagOptions.Contains(name))
            {
                if (value is not null)
                {
                    return parsed.Fail($"{name} 옵션은 값을 받지 않습니다.");
                }

                parsed.Flags.Add(name);
            }
            else if (spec.ValueOptions.Contains(name))
            {
                if (value is null)
                {
                    if (i + 1 >= args.Count)
                    {
                        return parsed.Fail($"{name} 옵션에 값이 필요합니다.");
                    }

                    value = args[++i];
                }

                if (parsed.Values.ContainsKey(name))
                {
                    return parsed.Fail($"{name} 옵션을 두 번 쓸 수 없습니다.");
                }

                parsed.Values[name] = value;
            }
            else
            {
                return parsed.Fail($"{command} 명령에 없는 옵션입니다: {name}");
            }
        }

        if (parsed.Positionals.Count < spec.MinPositionals)
        {
            return parsed.Fail(Missing(command));
        }

        if (parsed.Positionals.Count > spec.MaxPositionals)
        {
            return parsed.Fail($"필요 없는 인자가 있습니다: {parsed.Positionals[spec.MaxPositionals]}");
        }

        return parsed;
    }

    private static string Missing(string command) => command switch
    {
        "import" => "연-월과 불러올 파일이 필요합니다. 예: nurse-scheduler import 2027-01 근무표.xlsx",
        _ => $"연-월이 필요합니다. 예: nurse-scheduler {command} 2027-01",
    };

    private CliArgs Fail(string message)
    {
        Error = message;
        return this;
    }

    /// <summary>"2027-01", "2027-1", "2027/01", "202701"을 연과 월로 읽는다.</summary>
    public static bool TryParseMonth(string text, out int year, out int month) =>
        TryParseMonthText(text, out year, out month) && IsInSupportedRange(year, month);

    private static bool TryParseMonthText(string text, out int year, out int month)
    {
        year = month = 0;
        string trimmed = text.Trim();
        string[] parts = trimmed.Split(['-', '/', '.'], StringSplitOptions.None);
        if (parts.Length == 1 && trimmed.Length == 6)
        {
            parts = [trimmed[..4], trimmed[4..]];
        }

        return parts.Length == 2
            && parts[0].Length == 4
            && parts[1].Length is 1 or 2
            && int.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out year)
            && int.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out month)
            && NurseScheduler.Models.StaffRoster.IsValidMonth(year, month);
    }

    /// <summary>앞 달과 다음 달을 날짜로 다룰 수 있는 달만 쓴다(0001-01과 9999-12는 이웃 달이 날짜 범위를 벗어난다).</summary>
    public static bool IsInSupportedRange(int year, int month) => (year, month) is not (1, 1) and not (9999, 12);

    /// <summary>읽을 수 없는 연-월에 보일 안내.</summary>
    public static string MonthError(string text) =>
        TryParseMonthText(text, out _, out _)
            ? $"지원하는 범위를 벗어난 연-월입니다: {text} (0001-02부터 9999-11까지 쓸 수 있습니다)"
            : $"연-월을 읽을 수 없습니다: {text} (예: 2027-01)";
}
