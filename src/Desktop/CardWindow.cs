using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GuardStudy.Core;

namespace GuardStudy.Desktop
{
    internal readonly struct ScreenArea
    {
        internal readonly int X, Y, Width, Height;
        internal ScreenArea(int x, int y, int width, int height) { X = x; Y = y; Width = width; Height = height; }
    }

    internal sealed class CardWindow : Window
    {
        private const double PageWidth = 330;
        private const double PageHeight = 416;
        private const double PageAspect = PageWidth / PageHeight;
        private static readonly Brush PageFill = Ui.Ink("#BC11212D");
        private static readonly Brush OptionFill = Ui.Ink("#86152836");
        private static readonly Brush Outline = Ui.Ink("#AE92B3C3");
        private static readonly Brush SecondaryText = Ui.Ink("#DAE8EF");
        private static readonly Brush CounterText = Ui.Ink("#A8F0DC");
        private readonly TranslateTransform slide = new TranslateTransform();
        private readonly TextBlock counter = Ui.Text("", 13, CounterText, true);
        private readonly TextBlock direction = Ui.Text("", 13, SecondaryText);
        private readonly TextBlock prompt = Ui.Text("", 27, Ui.TextColor, true);
        private readonly TextBlock feedback = Ui.Text("", 14, Ui.Error, true);
        internal readonly Button[] Options = new Button[4];
        internal readonly Button CollapseButton;
        private ScreenArea lastBounds;
        private Question shown;
        private IntPtr handle;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong(IntPtr window, int index, int style);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] internal static extern uint GetDpiForWindow(IntPtr window);

        internal CardWindow(Action<int> choose, Action collapse)
        {
            Title = "卫戍补课 · 词卡";
            ShowActivated = false;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            FontFamily = Ui.Font;
            Width = PageWidth;
            Height = PageHeight;

            var body = new StackPanel();
            var page = new Border
            {
                Background = PageFill, BorderBrush = Outline, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(15, 12, 15, 9),
                Child = body, RenderTransform = slide
            };
            var head = new DockPanel { LastChildFill = true };
            CollapseButton = Ui.Button("收起", collapse);
            CollapseButton.Background = OptionFill;
            CollapseButton.BorderBrush = Outline;
            CollapseButton.Margin = new Thickness(4, 0, 0, 0);
            CollapseButton.MinHeight = 31;
            DockPanel.SetDock(CollapseButton, Dock.Right);
            head.Children.Add(CollapseButton);
            counter.VerticalAlignment = VerticalAlignment.Center;
            head.Children.Add(counter);
            Ui.Add(body, head, 8);
            Ui.Add(body, new Border { Height = 1, Background = Outline, Opacity = 0.55 }, 8);
            Ui.Add(body, direction, 3);
            prompt.MinHeight = 44;
            prompt.MaxHeight = 66;
            prompt.TextTrimming = TextTrimming.CharacterEllipsis;
            Ui.Add(body, prompt, 6);
            for (int i = 0; i < Options.Length; i++)
            {
                int index = i;
                var option = Ui.Button("", () => choose(index));
                option.Background = OptionFill;
                option.BorderBrush = Outline;
                option.Height = 49;
                option.Padding = new Thickness(10, 4, 10, 4);
                option.HorizontalContentAlignment = HorizontalAlignment.Left;
                Options[i] = option;
                Ui.Add(body, option, 5);
            }
            feedback.MaxHeight = 38;
            feedback.TextTrimming = TextTrimming.CharacterEllipsis;
            Ui.Add(body, feedback, 0);
            var artboard = new Grid { Width = PageWidth, Height = PageHeight, ClipToBounds = true, Children = { page } };
            var viewbox = new Viewbox { Stretch = Stretch.Uniform, Child = artboard };
            Content = new Grid { ClipToBounds = true, Children = { viewbox } };
            SourceInitialized += (_, __) =>
            {
                handle = new WindowInteropHelper(this).Handle;
                const int exStyle = -20, noActivate = 0x08000000, toolWindow = 0x80;
                SetWindowLong(handle, exStyle, GetWindowLong(handle, exStyle) | noActivate | toolWindow);
                HwndSource.FromHwnd(handle).AddHook(WindowMessage);
            };
        }

        private static IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != 0x0021) return IntPtr.Zero;
            handled = true;
            return new IntPtr(3); // MA_NOACTIVATE, keep delivering the mouse click.
        }

        internal IntPtr Handle => handle;
        internal bool IsSliding => slide.HasAnimatedProperties;
        internal int SlideStarts { get; private set; }
        internal ScreenArea Bounds => lastBounds;
        internal string Prompt => prompt.Text;

        internal static ScreenArea Locate(ScreenArea client, double barBottom)
        {
            if (client.Width <= 0 || client.Height <= 0) return default;
            int margin = Math.Max(4, (int)Math.Round(Math.Min(client.Width, client.Height) * 0.02));
            double top = Math.Max(0.16, Math.Min(1, barBottom));
            int y = (int)Math.Ceiling(client.Height * top) + margin;
            int maxHeight = Math.Min((int)(client.Height * 0.72), client.Height - y - margin);
            int width = Math.Min((int)(client.Width * 0.32), (int)(maxHeight * PageAspect));
            if (width < 150) return default;
            int height = (int)Math.Round(width / PageAspect);
            return new ScreenArea(client.X + client.Width - width - margin, client.Y + y, width, height);
        }

        internal bool Present(Question question, long debt, ScreenArea client, double barBottom, string result,
            bool interactive, bool answered, bool animate)
        {
            var bounds = Locate(client, barBottom);
            if (bounds.Width == 0) { Dismiss(); return false; }
            if (!ReferenceEquals(shown, question))
            {
                shown = question;
                prompt.Text = question.Prompt;
                int headingLength = question.Prompt.Split('\n')[0].Length;
                prompt.FontSize = headingLength > 28 ? 17 : headingLength > 18 ? 21 : 27;
                prompt.ToolTip = question.Prompt;
                direction.Text = question.Direction == QuestionDirection.ChineseToEnglish ? "中文 → 英文" : "英文 → 中文";
                for (int i = 0; i < Options.Length; i++)
                {
                    var label = Ui.Text(question.Options[i], question.Options[i].Length > 28 ? 13 : 15);
                    label.MaxHeight = 39;
                    label.TextTrimming = TextTrimming.CharacterEllipsis;
                    Options[i].Content = label;
                    Options[i].ToolTip = question.Options[i];
                    System.Windows.Automation.AutomationProperties.SetName(Options[i], question.Options[i]);
                }
            }
            counter.Text = "待背 " + debt;
            feedback.Text = result;
            feedback.ToolTip = result;
            foreach (var button in Options) button.IsEnabled = interactive && !answered;
            CollapseButton.IsEnabled = interactive;

            bool entering = !IsVisible;
            bool slideIn = entering && animate && SystemParameters.ClientAreaAnimation;
            if (entering)
            {
                new WindowInteropHelper(this).EnsureHandle();
                slide.BeginAnimation(TranslateTransform.XProperty, null);
                slide.X = slideIn ? PageWidth : 0;
                SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);
                Show();
            }
            if (entering || !bounds.Equals(lastBounds))
            {
                SetWindowPos(handle, new IntPtr(-1), bounds.X, bounds.Y, bounds.Width, bounds.Height, 0x0010);
                lastBounds = bounds;
            }
            if (slideIn)
            {
                SlideStarts++;
                var animation = new DoubleAnimation(PageWidth, 0, TimeSpan.FromMilliseconds(230))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                };
                slide.X = 0;
                slide.BeginAnimation(TranslateTransform.XProperty, animation);
            }
            return true;
        }

        internal void Dismiss()
        {
            if (!IsVisible) return;
            Hide();
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            slide.X = 0;
        }
    }
}
