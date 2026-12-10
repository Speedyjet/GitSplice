using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using GitSplice.App.ViewModels;

namespace GitSplice.App.Views;

public partial class DiffView : UserControl
{
    public DiffView()
    {
        AvaloniaXamlLoader.Load(this);
        var list = this.FindControl<ListBox>("Lines")!;
        list.SelectionChanged += (_, _) =>
        {
            if (Main is { } vm)
                vm.SelectedDiffLines = list.SelectedItems?.OfType<DiffLineViewModel>().ToList() ?? new List<DiffLineViewModel>();
        };
        list.KeyDown += (_, e) =>
        {
            if (Main is not { } vm || DataContext is not DiffViewModel d) return;
            if (e.Key == Key.S && d.CanStage) { vm.StageLinesCommand.Execute(null); e.Handled = true; }
            else if (e.Key == Key.U && d.CanUnstage) { vm.UnstageLinesCommand.Execute(null); e.Handled = true; }
        };
    }

    private MainViewModel? Main => TopLevel.GetTopLevel(this)?.DataContext as MainViewModel;
}
