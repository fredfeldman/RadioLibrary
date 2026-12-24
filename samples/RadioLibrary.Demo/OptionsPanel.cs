using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace RadioLibrary.Demo;

/// <summary>An editor for every option of a display, found by its category.</summary>
public sealed class OptionsPanel : ScrollViewer
{
    public OptionsPanel(Control display)
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var stack = new StackPanel { Margin = new Thickness(8) };
        var options = display.GetType().GetProperties()
            .Select(p => (Property: p, Category: p.GetCustomAttribute<CategoryAttribute>()?.Category))
            .Where(p => p.Category is not null and not "Marks" || p.Property.PropertyType == typeof(bool) && p.Category is not null)
            .Where(p => p.Property.DeclaringType!.Assembly == typeof(RfDisplay).Assembly);
        foreach (var group in options.GroupBy(p => p.Category!).OrderBy(g => g.Key))
        {
            var rows = new StackPanel();
            foreach (var (property, _) in group)
            {
                if (Editor(display, property) is not { } editor) continue;
                var row = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
                editor.Width = 120;
                DockPanel.SetDock(editor, Dock.Right);
                row.Children.Add(editor);
                row.Children.Add(new TextBlock { Text = property.Name, VerticalAlignment = VerticalAlignment.Center });
                rows.Children.Add(row);
            }
            if (rows.Children.Count > 0) stack.Children.Add(new Expander { Header = group.Key, Content = rows, IsExpanded = true, Foreground = Brushes.Black });
        }
        Content = stack;
    }

    private static FrameworkElement? Editor(Control display, PropertyInfo property)
    {
        var type = property.PropertyType;
        FrameworkElement editor;
        DependencyProperty target;
        if (type == typeof(bool)) (editor, target) = (new CheckBox(), System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty);
        else if (type.IsEnum) (editor, target) = (new ComboBox { ItemsSource = Enum.GetValues(type) }, System.Windows.Controls.Primitives.Selector.SelectedItemProperty);
        else if (type == typeof(RfPalette)) (editor, target) = (new ComboBox { ItemsSource = RfPalette.All }, System.Windows.Controls.Primitives.Selector.SelectedItemProperty);
        else if (type == typeof(double) || type == typeof(int) || type == typeof(string) || type == typeof(Brush) || type == typeof(Color) || type == typeof(Thickness))
            (editor, target) = (new TextBox(), TextBox.TextProperty);
        else return null;
        editor.SetBinding(target, new Binding(property.Name)
        {
            Source = display, Mode = BindingMode.TwoWay, ConverterCulture = CultureInfo.InvariantCulture,
            UpdateSourceTrigger = editor is TextBox ? UpdateSourceTrigger.LostFocus : UpdateSourceTrigger.PropertyChanged,
            ValidatesOnExceptions = true,
        });
        if (editor is TextBox box)
            box.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) box.GetBindingExpression(TextBox.TextProperty)!.UpdateSource(); };
        return editor;
    }
}
