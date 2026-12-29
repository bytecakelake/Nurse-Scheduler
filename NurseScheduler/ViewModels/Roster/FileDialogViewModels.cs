using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NurseScheduler.ViewModels;

/// <summary>미리 보기 칸 하나. 배경색은 화면이 근무 코드로 앱 자원에서 읽으므로 설정에서 바꾼 색을 따른다.</summary>
public sealed record PreviewCell(string Text, string Code, bool UsesLightText, bool IsBold);

public sealed record PreviewRow(string Name, IReadOnlyList<PreviewCell> Cells);

public enum ExportChoice
{
    Cancel,
    Export,
}

/// <summary>
/// 내보내기 대화상자. 앞쪽 직원 몇 줄을 미리 보이고 저장할 곳을 알린다. 파일은 내보내기를 눌러야 쓰며,
/// 같은 이름의 파일이 이미 있으면 흐름이 따로 덮어쓸지 묻는다(묻기 전에는 그 파일을 바꾸지 않는다).
/// </summary>
public sealed partial class ExportDialogViewModel : DialogContent<ExportChoice>
{
    /// <summary>미리 보는 직원 줄 수.</summary>
    public const int PreviewRows = 7;

    private readonly Func<string, Task<string?>>? _pickPath;

    public ExportDialogViewModel(int month, IReadOnlyList<PreviewRow> rows, IReadOnlyList<int> days, int hiddenRows, string path, Func<string, Task<string?>>? pickPath)
    {
        Title = $"{month}월 근무표를 파일로 내보내기";
        Rows = rows;
        Days = days;
        HiddenText = hiddenRows > 0 ? $"나머지 {hiddenRows}명과 개인별 합계도 함께 들어갑니다." : "개인별 합계도 함께 들어갑니다.";
        _path = path;
        _pickPath = pickPath;
        CanChangePath = pickPath is not null;
        var cancel = new DialogButton("취소", DialogButtonKind.Normal, () => Complete(ExportChoice.Cancel));
        var export = new DialogButton("내보내기", DialogButtonKind.Primary, () => Complete(ExportChoice.Export));
        Buttons.Add(cancel);
        Buttons.Add(export);
    }

    protected override ExportChoice CancelResult => ExportChoice.Cancel;

    public IReadOnlyList<PreviewRow> Rows { get; }

    public IReadOnlyList<int> Days { get; }

    public string HiddenText { get; }

    public bool CanChangePath { get; }

    /// <summary>저장할 파일의 전체 경로.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    private string _path;

    public override string? Description => $"저장할 곳 {Path}";

    [RelayCommand]
    private async Task ChangePathAsync()
    {
        if (_pickPath is not null && await _pickPath(Path) is { Length: > 0 } picked)
        {
            Path = picked;
        }
    }
}

public enum ImportChoice
{
    Cancel,
    Save,
    OtherFile,
}

/// <summary>
/// 불러오기 대화상자. 파일에서 읽은 것과 건너뛴 것을 저장하기 전에 보이고, 저장된 근무표가 있으면 바뀐다고 경고한다.
/// 파일은 이미 읽었지만 저장은 불러와서 저장을 눌러야 한다.
/// </summary>
public sealed class ImportDialogViewModel : DialogContent<ImportChoice>
{
    public ImportDialogViewModel(int month, string fileName, string readText, IReadOnlyList<string> notes, bool replaces, bool canPickOtherFile)
    {
        Title = $"{month}월 근무표를 파일에서 불러오기";
        FileName = fileName;
        ReadText = readText;
        Notes = notes;
        ReplaceText = replaces ? $"지금 있는 {month}월 근무표가 삭제되고 파일의 내용으로 바뀝니다." : string.Empty;
        Replaces = replaces;
        CanPickOtherFile = canPickOtherFile;
        var cancel = new DialogButton("취소", DialogButtonKind.Normal, () => Complete(ImportChoice.Cancel));
        Buttons.Add(cancel);
        Buttons.Add(new DialogButton("불러와서 저장", DialogButtonKind.Primary, () => Complete(ImportChoice.Save)));

        // 저장된 근무표가 파일 내용으로 바뀌는 불러오기는 열자마자 Enter를 눌러도 바꾸지 않는다. 없는 달이면 주요 버튼이 기본이다.
        if (replaces)
        {
            InitialFocus = cancel;
        }
    }

    protected override ImportChoice CancelResult => ImportChoice.Cancel;

    public string FileName { get; }

    /// <summary>읽은 내용의 한 줄 요약(예: 직원 10명의 근무를 읽었습니다).</summary>
    public string ReadText { get; }

    /// <summary>건너뛴 행, 휴무로 채운 직원, 바꿔 읽은 칸 같은 안내.</summary>
    public IReadOnlyList<string> Notes { get; }

    public bool HasNotes => Notes.Count > 0;

    public bool Replaces { get; }

    public string ReplaceText { get; }

    public bool CanPickOtherFile { get; }

    public void Save() => Complete(ImportChoice.Save);

    public ICommand PickOtherFileCommand => new RelayCommand(() => Complete(ImportChoice.OtherFile));

    public override string? Description => $"{ReadText} {string.Join(" ", Notes)} {ReplaceText}".Trim();
}
