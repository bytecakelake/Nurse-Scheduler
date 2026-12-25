using Avalonia.Controls;

namespace NurseScheduler.Views;

public partial class PromptDialog : UserControl
{
    public PromptDialog()
    {
        InitializeComponent();
    }

    /// <summary>대화상자가 뜨면 포커스를 받는 기본 동작(취소) 버튼.</summary>
    public Button CancelAction => CancelButton;
}
