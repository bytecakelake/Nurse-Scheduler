using Avalonia.Controls;
using Avalonia.Input;

namespace NurseScheduler.Views;

public partial class StaffPage : UserControl
{
    public StaffPage()
    {
        InitializeComponent();
    }

    /// <summary>대화상자가 닫힌 뒤 눌렀던 버튼이 없어졌을 때(직원 삭제) 포커스를 이름 입력칸으로 돌려준다.</summary>
    public bool FocusNameBox(NavigationMethod method) => StaffNameBox.Focus(method);
}
