using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using GitSplice.App.ViewModels;

namespace GitSplice.App.Views;

public partial class ConflictWindow : Window
{
    public ConflictWindow()
    {
        AvaloniaXamlLoader.Load(this);
        GitSplice.App.Services.UiScale.Attach(this);
        DataContextChanged += (_, _) =>
        {
            if (DataContext is ConflictViewModel vm)
            {
                vm.Window = this;
                vm.CloseRequested += () => Close();
            }
        };
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();
}
