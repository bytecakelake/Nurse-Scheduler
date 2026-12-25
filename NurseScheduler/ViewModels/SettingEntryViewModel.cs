using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace NurseScheduler.ViewModels;

/// <summary>
/// 설정 화면의 글자 입력칸 하나. 입력을 마쳤을 때(<see cref="Commit"/>) 반영하고, 입력하는 동안에는 검사하지 않는다.
/// 잘못된 입력은 이유를 입력칸에 보이고 저장하지 않으며 쓰고 있는 값은 그대로다. 다시 입력하기 시작하면 이유를 지운다.
/// </summary>
public partial class SettingEntryViewModel : ObservableObject
{
    private readonly Func<string> _current;
    private readonly Func<string, string?> _apply;
    private bool _refreshing;

    /// <param name="name">보조 기술에 읽어 주는 입력칸의 이름.</param>
    /// <param name="current">지금 쓰는 값을 입력칸에 보일 글자로 돌려준다.</param>
    /// <param name="apply">입력을 반영한다. 읽을 수 없거나 범위를 벗어난 입력이면 그 이유를, 반영했거나 저장하지 못했으면 null을 돌려준다.</param>
    public SettingEntryViewModel(string name, Func<string> current, Func<string, string?> apply)
    {
        Name = name;
        _current = current;
        _apply = apply;
        _text = current();
    }

    public string Name { get; }

    [ObservableProperty]
    private string _text;

    /// <summary>입력을 반영하지 않은 이유. 없으면 빈 문자열이다.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string _error = string.Empty;

    public bool HasError => Error.Length > 0;

    partial void OnTextChanged(string value)
    {
        if (!_refreshing)
        {
            Error = string.Empty;
        }
    }

    /// <summary>입력을 마쳤을 때(포커스를 잃거나 Enter) 반영한다. 반영하거나 저장하지 못했으면 입력칸을 지금 쓰는 값으로 되돌린다.</summary>
    public void Commit()
    {
        if (Error.Length == 0 && Text == _current())
        {
            return;
        }

        if (_apply(Text) is { } reason)
        {
            Error = reason;
            return;
        }

        Refresh();
    }

    /// <summary>입력칸과 이유를 지금 쓰는 값으로 되돌린다.</summary>
    public void Refresh()
    {
        _refreshing = true;
        Text = _current();
        Error = string.Empty;
        _refreshing = false;
    }
}
