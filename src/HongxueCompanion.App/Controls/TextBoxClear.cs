// Added for ASP Assistant Arknights on 2026-11-13; see NOTICE.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace HongxueCompanion.App.Controls;

public static class TextBoxClear
{
    public static RoutedUICommand ClearCommand { get; } = new("清空文字", "ClearText", typeof(TextBoxClear));

    public static readonly DependencyProperty IsSearchProperty = DependencyProperty.RegisterAttached(
        "IsSearch", typeof(bool), typeof(TextBoxClear), new PropertyMetadata(false));

    public static bool GetIsSearch(DependencyObject obj) => (bool)obj.GetValue(IsSearchProperty);
    public static void SetIsSearch(DependencyObject obj, bool value) => obj.SetValue(IsSearchProperty, value);

    internal static bool CanClearSearch(object source) =>
        source is TextBox { Text.Length: > 0, IsReadOnly: false } input && GetIsSearch(input);

    static TextBoxClear()
    {
        EventManager.RegisterClassHandler(typeof(TextBox), Keyboard.PreviewKeyDownEvent,
            new KeyEventHandler((sender, e) =>
            {
                if (e.Key != Key.Escape || !CanClearSearch(sender)) return;
                ClearCommand.Execute(null, (TextBox)sender);
                e.Handled = true;
            }));
        EventManager.RegisterClassHandler(typeof(TextBox), TextBoxBase.TextChangedEvent,
            new TextChangedEventHandler((_, _) => CommandManager.InvalidateRequerySuggested()));
        CommandManager.RegisterClassCommandBinding(typeof(TextBox), new CommandBinding(ClearCommand,
            (sender, e) =>
            {
                var input = (TextBox)sender;
                input.Clear();
                input.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                input.Focus();
                e.Handled = true;
            },
            (sender, e) =>
            {
                var input = (TextBox)sender;
                e.CanExecute = !input.IsReadOnly && input.IsEnabled && input.Text.Length > 0;
                e.Handled = true;
            }));
    }
}
