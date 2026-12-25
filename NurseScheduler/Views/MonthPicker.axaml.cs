using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;

namespace NurseScheduler.Views;

/// <summary>버튼 줄의 달 선택: 이전 달, 연월, 다음 달. 명령에는 달 수(-1 또는 1)를 넘긴다.</summary>
public partial class MonthPicker : UserControl
{
    public static readonly StyledProperty<int> YearProperty = AvaloniaProperty.Register<MonthPicker, int>(nameof(Year));
    public static readonly StyledProperty<int> MonthProperty = AvaloniaProperty.Register<MonthPicker, int>(nameof(Month));
    public static readonly StyledProperty<ICommand?> StepCommandProperty = AvaloniaProperty.Register<MonthPicker, ICommand?>(nameof(StepCommand));

    public MonthPicker()
    {
        InitializeComponent();
        PreviousButton.CommandParameter = -1;
        NextButton.CommandParameter = 1;
        ShowMonth();
    }

    public int Year
    {
        get => GetValue(YearProperty);
        set => SetValue(YearProperty, value);
    }

    public int Month
    {
        get => GetValue(MonthProperty);
        set => SetValue(MonthProperty, value);
    }

    public ICommand? StepCommand
    {
        get => GetValue(StepCommandProperty);
        set => SetValue(StepCommandProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == YearProperty || change.Property == MonthProperty)
        {
            ShowMonth();
        }
        else if (change.Property == StepCommandProperty)
        {
            PreviousButton.Command = StepCommand;
            NextButton.Command = StepCommand;
        }
    }

    private void ShowMonth() => MonthText.Text = $"{Year}년 {Month}월";
}
