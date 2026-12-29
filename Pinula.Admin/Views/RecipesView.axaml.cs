using System.Linq;

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

using Pinula.Admin.ViewModels;

namespace Pinula.Admin.Views;

public partial class RecipesView : UserControl
{
    private TopLevel? _window;

    public RecipesView()
    {
        InitializeComponent();
        PromptEditor.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && PromptEditor.IsVisible)
                Dispatcher.UIThread.Post(() => PromptBox.Focus());
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this);
        if (_window is not null) _window.KeyDown += SelectPhoto;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null) _window.KeyDown -= SelectPhoto;
        base.OnDetachedFromVisualTree(e);
    }

    // hiding the flyout right away would cancel the button command
    private void CloseReset(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() => ResetButton.Flyout?.Hide());

    private void SelectPhoto(object? sender, KeyEventArgs e)
    {
        int number = e.PhysicalKey switch
        {
            >= PhysicalKey.Digit1 and <= PhysicalKey.Digit9 => e.PhysicalKey - PhysicalKey.Digit1 + 1,
            >= PhysicalKey.NumPad1 and <= PhysicalKey.NumPad9 => e.PhysicalKey - PhysicalKey.NumPad1 + 1,
            _ => 0
        };

        if (DataContext is RecipesViewModel viewModel
            && viewModel.Photos.FirstOrDefault(photo => photo.Number == number) is { } photo
            && viewModel.SelectPhotoCommand.CanExecute(photo))
            viewModel.SelectPhotoCommand.Execute(photo);
    }
}
