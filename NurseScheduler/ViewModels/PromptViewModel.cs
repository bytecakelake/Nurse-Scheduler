using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 창 안에 띄우는 확인 대화상자 하나. 데이터를 지우기 전에 묻는 모든 곳이 같은 대화상자를 쓴다.
/// 취소가 기본 동작이고, 대답할 때까지 <see cref="AskAsync"/>가 기다린다.
/// </summary>
public partial class PromptViewModel : ObservableObject
{
    private TaskCompletionSource<bool>? _answer;

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>질문. 낱말이 중간에서 꺾이지 않도록 문장마다 줄을 나눠 적는다.</summary>
    [ObservableProperty]
    private string _message = string.Empty;

    [ObservableProperty]
    private string _acceptLabel = string.Empty;

    /// <summary>묻고 대답을 기다린다. 수락하면 true, 취소하면 false다. 이미 다른 질문이 떠 있으면 묻지 않고 false다.</summary>
    public async Task<bool> AskAsync(string title, string message, string acceptLabel)
    {
        if (IsOpen)
        {
            return false;
        }

        var answer = new TaskCompletionSource<bool>();
        _answer = answer;
        Title = title;
        Message = message;
        AcceptLabel = acceptLabel;
        IsOpen = true;
        try
        {
            return await answer.Task;
        }
        finally
        {
            IsOpen = false;
            _answer = null;
        }
    }

    [RelayCommand]
    private void Accept() => _answer?.TrySetResult(true);

    [RelayCommand]
    private void Cancel() => _answer?.TrySetResult(false);
}
