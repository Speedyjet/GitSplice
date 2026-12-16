using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.VisualTree;
using GitSplice.App.ViewModels;

namespace GitSplice.App.Views;

public partial class RebaseDialog : Window
{
    private const string DragFormat = "gitsplice-rebase-item";

    public RebaseDialog()
    {
        AvaloniaXamlLoader.Load(this);
        GitSplice.App.Services.UiScale.Attach(this);
        var list = this.FindControl<ListBox>("PlanList")!;

        list.KeyDown += (_, e) =>
        {
            if (Vm is not { } vm) return;
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Up) { vm.MoveUpCommand.Execute(null); e.Handled = true; return; }
            if (e.KeyModifiers == KeyModifiers.Alt && e.Key == Key.Down) { vm.MoveDownCommand.Execute(null); e.Handled = true; return; }
            if (e.KeyModifiers == KeyModifiers.None && e.Source is not TextBox && vm.HandleKey(e.Key.ToString())) e.Handled = true;
        };

        // Drag & drop reordering via the ⠿ handle.
        list.AddHandler(PointerPressedEvent, async (_, e) =>
        {
            if (e.Source is not TextBlock { Tag: "drag" } handle) return;
            if (handle.DataContext is not RebaseItemViewModel item) return;
            if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed) return;
            if (Vm != null) Vm.Selected = item;
#pragma warning disable CS0618 // DataObject is the 11.x API
            var data = new DataObject();
            data.Set(DragFormat, item);
            await DragDrop.DoDragDrop(e, data, DragDropEffects.Move);
#pragma warning restore CS0618
        }, RoutingStrategies.Tunnel);

        DragDrop.SetAllowDrop(list, true);
        list.AddHandler(DragDrop.DragOverEvent, (_, e) =>
        {
#pragma warning disable CS0618
            e.DragEffects = e.Data.Contains(DragFormat) ? DragDropEffects.Move : DragDropEffects.None;
#pragma warning restore CS0618
        });
        list.AddHandler(DragDrop.DropEvent, (_, e) =>
        {
#pragma warning disable CS0618
            if (Vm is not { } vm || e.Data.Get(DragFormat) is not RebaseItemViewModel item) return;
#pragma warning restore CS0618
            var target = (e.Source as Control)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as RebaseItemViewModel
                         ?? (e.Source as Control)?.DataContext as RebaseItemViewModel;
            if (target != null && target != item) vm.MoveItem(item, target);
        });
    }

    private RebaseDialogViewModel? Vm => DataContext as RebaseDialogViewModel;

    private void OnOk(object? sender, RoutedEventArgs e)
    {
        if (Vm?.IsValid == true) Close(true);
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(false);
}
