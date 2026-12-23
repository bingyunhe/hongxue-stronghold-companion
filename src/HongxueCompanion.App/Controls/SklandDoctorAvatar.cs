using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace HongxueCompanion.App.Controls;

public sealed class SklandDoctorAvatar : Grid
{
    private readonly Image photo = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock initial = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        FontWeight = FontWeights.Bold, Foreground = Brushes.White
    };

    public SklandDoctorAvatar()
    {
        ClipToBounds = true;
        Background = new LinearGradientBrush(Color.FromRgb(105, 66, 198), Color.FromRgb(32, 108, 174), 45);
        Children.Add(photo);
        Children.Add(initial);
    }

    public ImageSource? Source => photo.Source;

    public void Show(string name, ImageSource? image)
    {
        photo.Source = image;
        initial.FontSize = Width >= 44 ? 16 : 11;
        initial.Text = image == null ? StringInfo.GetNextTextElement(name) : "";
    }
}
