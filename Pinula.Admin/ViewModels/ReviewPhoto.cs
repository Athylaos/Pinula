using CommunityToolkit.Mvvm.ComponentModel;

using Avalonia.Media.Imaging;

namespace Pinula.Admin.ViewModels;

public partial class ReviewPhoto(int number, string path, Bitmap image) : ObservableObject
{
    public int Number => number;
    public string Path => path;
    public Bitmap Image => image;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}
