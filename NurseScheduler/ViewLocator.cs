using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using NurseScheduler.ViewModels;

namespace NurseScheduler;

/// <summary>
/// AOT-safe ViewLocator using compile-time registered factories.
/// </summary>
public class ViewLocator : IDataTemplate
{
    private static readonly Dictionary<Type, Func<Control>> Factories = new()
    {
        [typeof(MainViewModel)] = () => new Views.MainWindow(),
    };

    public Control? Build(object? param)
    {
        if (param is null)
            return null;

        if (Factories.TryGetValue(param.GetType(), out var factory))
        {
            return factory();
        }

        return new TextBlock { Text = "Not Found: " + param.GetType().FullName };
    }

    public bool Match(object? data)
    {
        return data is ViewModelBase;
    }
}
