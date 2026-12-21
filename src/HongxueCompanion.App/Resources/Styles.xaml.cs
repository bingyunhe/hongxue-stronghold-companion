using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace HongxueCompanion.App.Resources;

public partial class Styles : ResourceDictionary
{
    // Native templates override the button styles. Initially collapsed controls load before their template is applied.
    private void OnExpanderLoaded(object sender, RoutedEventArgs e)
    {
        var expander = (Expander)sender;
        expander.ApplyTemplate();
        if (expander.Template.FindName("HeaderSite", expander) is ToggleButton header)
            header.FocusVisualStyle = null;
    }

    private void OnSliderLoaded(object sender, RoutedEventArgs e)
    {
        var slider = (Slider)sender;
        slider.ApplyTemplate();
        if (slider.Template.FindName("PART_Track", slider) is not Track track) return;
        if (track.DecreaseRepeatButton is { } decrease) decrease.FocusVisualStyle = null;
        if (track.IncreaseRepeatButton is { } increase) increase.FocusVisualStyle = null;
    }
}
