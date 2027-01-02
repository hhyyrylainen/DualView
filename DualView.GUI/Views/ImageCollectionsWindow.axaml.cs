using Avalonia.Controls;

namespace DualView.GUI.Views;

public partial class ImageCollectionsWindow : Window
{
    public ImageCollectionsWindow()
    {
        InitializeComponent();

        CloseButton.Click += (_, _) => Close();
    }
}
