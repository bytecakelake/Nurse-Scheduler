using System.ComponentModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 창 안에 띄우는 확인 질문 하나. 데이터를 지우기 전에 묻는 곳이 같은 질문을 쓴다.
/// 취소가 기본 동작이고, 대답할 때까지 <see cref="AskAsync"/>가 기다린다. 대화상자 자리는 <see cref="DialogHostViewModel"/>이 정한다.
/// </summary>
public partial class PromptViewModel : DialogContent
{
    private readonly DialogHostViewModel _host;
    private readonly DialogButton _accept;
    private TaskCompletionSource<bool>? _answer;

    public PromptViewModel(DialogHostViewModel? host = null)
    {
        _host = host ?? new DialogHostViewModel();
        AcceptCommand = new RelayCommand(Accept);
        CancelCommand = new RelayCommand(Cancel);
        var cancel = new DialogButton("취소", DialogButtonKind.Normal, Cancel);
        _accept = new DialogButton(string.Empty, DialogButtonKind.Danger, Accept);
        Buttons.Add(cancel);
        Buttons.Add(_accept);
        InitialFocus = cancel;
    }

    public override bool IsWide => false;

    public bool IsOpen => ReferenceEquals(_host.Current, this);

    /// <summary>이 질문이 뜨는 대화상자 자리. 같은 자리에 다른 대화상자도 띄울 수 있게 한다.</summary>
    internal DialogHostViewModel Host => _host;

    /// <summary>질문. 낱말이 중간에서 꺾이지 않도록 문장마다 줄을 나눠 적는다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Description))]
    private string _message = string.Empty;

    [ObservableProperty]
    private string _acceptLabel = string.Empty;

    partial void OnAcceptLabelChanged(string value) => _accept.Text = value;

    public override string? Description => Message;

    /// <summary>묻고 대답을 기다린다. 수락하면 true, 취소하면 false다. 이미 다른 대화상자가 떠 있으면 묻지 않고 false다.</summary>
    public async Task<bool> AskAsync(string title, string message, string acceptLabel)
    {
        if (_host.IsOpen)
        {
            return false;
        }

        var answer = new TaskCompletionSource<bool>();
        _answer = answer;
        Title = title;
        Message = message;
        AcceptLabel = acceptLabel;
        _host.PropertyChanged += HostChanged;
        _host.Show(this);
        try
        {
            return await answer.Task;
        }
        finally
        {
            _host.Close(this);
            _host.PropertyChanged -= HostChanged;
            _answer = null;
        }
    }

    public IRelayCommand AcceptCommand { get; }

    public IRelayCommand CancelCommand { get; }

    // 호스트는 여럿이 함께 쓰므로 묻는 동안에만 구독한다. 질문 객체가 매번 새로 만들어져도 호스트가 완료된 질문을 붙들지 않는다.
    private void HostChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DialogHostViewModel.Current))
        {
            OnPropertyChanged(nameof(IsOpen));
        }
    }

    private void Accept() => _answer?.TrySetResult(true);

    public override void Cancel() => _answer?.TrySetResult(false);
}
