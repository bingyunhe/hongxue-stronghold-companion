using System.Globalization;
using System.Windows.Controls;
using System.Windows.Data;

namespace HongxueCompanion.App.Views;

public partial class BossHealthView : UserControl
{
    public BossHealthView() => InitializeComponent();
}

public sealed class BossHealthColumnsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        Math.Clamp((int)((double)value / 74), 1, 4);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
