using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GuardStudy.Desktop
{
    internal static class Ui
    {
        internal static readonly Brush Background = Ink("#101920");
        internal static readonly Brush Panel = Ink("#1B2832");
        internal static readonly Brush TextColor = Ink("#EDF4F8");
        internal static readonly Brush Muted = Ink("#B9CAD5");
        internal static readonly Brush Accent = Ink("#8DD8C5");
        internal static readonly Brush BorderColor = Ink("#466173");
        internal static readonly Brush AccentText = Ink("#0E2525");
        internal static readonly Brush Error = Ink("#FFD0A6");
        internal static readonly FontFamily Font = new FontFamily("Segoe UI, Microsoft YaHei UI");

        internal static Brush Ink(string code)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(code);
            brush.Freeze();
            return brush;
        }

        internal static TextBlock Text(string text, double size = 14, Brush color = null, bool bold = false)
        {
            return new TextBlock
            {
                Text = text, FontSize = size, Foreground = color ?? TextColor,
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
                TextWrapping = TextWrapping.Wrap, LineStackingStrategy = LineStackingStrategy.MaxHeight
            };
        }

        internal static Button Button(string label, Action click, bool primary = false)
        {
            var button = new Button
            {
                Content = label, MinHeight = 38, Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 0, 8, 8), FontSize = 14,
                Background = primary ? Accent : Panel, Foreground = primary ? AccentText : TextColor,
                BorderBrush = BorderColor, BorderThickness = new Thickness(1),
                Cursor = System.Windows.Input.Cursors.Hand
            };
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            template.VisualTree = border;
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Control.BorderBrushProperty, Accent));
            hover.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(2)));
            template.Triggers.Add(hover);
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55));
            template.Triggers.Add(disabled);
            button.Template = template;
            button.Click += (_, __) => click();
            return button;
        }

        internal static Border Surface(UIElement content, Thickness padding)
        {
            return new Border
            {
                Child = content, Padding = padding, Background = Panel, BorderBrush = BorderColor,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7)
            };
        }

        internal static void Add(Panel parent, UIElement element, double after = 10)
        {
            if (element is FrameworkElement child) child.Margin = new Thickness(0, 0, 0, after);
            parent.Children.Add(element);
        }
    }
}
