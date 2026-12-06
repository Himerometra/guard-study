using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using Path = System.IO.Path;

namespace GuardStudy.Vision
{
    public sealed class CalibrationWindow : Window
    {
        private sealed class RoleChoice
        {
            public CalibrationRole Role { get; }
            public string Name { get; }
            public string Help { get; }
            public RoleChoice(CalibrationRole role, string name, string help) { Role = role; Name = name; Help = help; }
            public override string ToString() => Name;
        }

        private static readonly RoleChoice[] Roles =
        {
            new RoleChoice(CalibrationRole.TopBar, "顶部 Bar 边界", "框住完整顶栏。浮窗会避开此框底缘。"),
            new RoleChoice(CalibrationRole.Battle, "自动作战", "在自动作战中框出稳定且该阶段独有的标志，避开倒计时和动态背景。"),
            new RoleChoice(CalibrationRole.Rest, "休整", "框出休整阶段稳定的标志。若与作战同时匹配，先隐藏卡片。"),
            new RoleChoice(CalibrationRole.Setup, "选阵容 / 准备", "框出阵容、准备阶段的标志，多个样式可以分别添加。"),
            new RoleChoice(CalibrationRole.Results, "回合结束 / 结算", "添加回合结束、联防、结算等画面的标志。"),
            new RoleChoice(CalibrationRole.Self, "本人顶栏标记", "在本人漏怪数字旁圈唯一身份标记，例如自己的名称。选框不能盖住数字或包含大家都有的图标。"),
            new RoleChoice(CalibrationRole.OtherPlayer, "队友 / 观战标记", "可选。添加切到他人视角时出现的标志。它匹配时暂停计账并隐藏卡片。"),
            new RoleChoice(CalibrationRole.MatchStart, "整局开局标记", "框住仅在本局首次开始出现的标志。普通回合开场、重连和通用倒计时不能用在这里。"),
            new RoleChoice(CalibrationRole.RoundStart, "每个回合开场标记", "框出新回合开场的稳定标志，选样画面须同时有可读回合数字。"),
            new RoleChoice(CalibrationRole.Round, "回合数字", "框住回合号的数字区域。输入画面看到的数字并添加，至少提供回合 1 和另一个回合。"),
            new RoleChoice(CalibrationRole.Leak, "本人漏怪数字", "只框本人当回合累计漏怪数字，排除生命值、队友数字和固定符号。至少提供 0 和一个非零样本。")
        };

        private readonly string data;
        private readonly Func<BitmapSource> capture;
        private VisionProfile profile;
        private VisionRecognizer previewRecognizer;
        private readonly Image image = new Image { Stretch = Stretch.Uniform };
        private readonly Grid surface = new Grid { Background = new SolidColorBrush(Color.FromRgb(12, 19, 29)) };
        private readonly Canvas markings = new Canvas { IsHitTestVisible = false };
        private readonly ComboBox role = new ComboBox { ItemsSource = Roles, SelectedIndex = 0, MinHeight = 34, Margin = new Thickness(0, 4, 0, 12) };
        private readonly ComboBox ink = new ComboBox { ItemsSource = new[] { "浅色数字", "深色数字", "红色数字" }, SelectedIndex = 0, MinHeight = 32, MinWidth = 108 };
        private readonly TextBox shownValue = new TextBox { MinWidth = 80, MinHeight = 32, Margin = new Thickness(0, 0, 8, 0), ToolTip = "当前画面看到的数字" };
        private readonly TextBlock help = Paragraph();
        private readonly TextBlock progress = Paragraph();
        private readonly TextBlock diagnostics = Paragraph();
        private readonly TextBlock indexLabel = Paragraph();
        private readonly DispatcherTimer player = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(230) };
        private readonly Button togglePlay = ActionButton("播放");
        private string[] imageFiles = Array.Empty<string>();
        private int imageIndex;
        private VideoReplay video;
        private TimeSpan videoPosition;
        private Point? dragStart;
        private NormalizedRegion region;
        private bool busy;

        public CalibrationWindow(string portableDataDir, Func<BitmapSource> capture)
        {
            data = portableDataDir;
            this.capture = capture;
            profile = VisionProfile.Load(data);
            previewRecognizer = new VisionRecognizer(profile);
            Title = "卫戍补课 · 画面校准与识别回放";
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Width = 1130; Height = 730; MinWidth = 840; MinHeight = 570;
            Background = new SolidColorBrush(Color.FromRgb(244, 247, 251));
            Foreground = new SolidColorBrush(Color.FromRgb(20, 36, 55));
            FontFamily = new FontFamily("Microsoft YaHei UI");
            FontSize = 14;

            var root = new DockPanel { Margin = new Thickness(18) };
            var header = new StackPanel();
            header.Children.Add(new TextBlock { Text = "画面校准", FontSize = 24, FontWeight = FontWeights.SemiBold });
            header.Children.Add(new TextBlock { Text = "读取所选窗口或加载已有素材，再拖框标记。回放只显示识别结果。",
                Margin = new Thickness(0, 6, 0, 10), TextWrapping = TextWrapping.Wrap });
            var controls = new WrapPanel();
            var captureButton = ActionButton("读取窗口");
            captureButton.IsEnabled = capture != null;
            captureButton.Click += async (_, __) => await CaptureAsync(captureButton);
            var open = ActionButton("打开图片 / 视频");
            open.Click += (_, __) => OpenMedia();
            var previous = ActionButton("上一帧");
            previous.Click += (_, __) => { Pause(); Step(-1); };
            var next = ActionButton("下一帧");
            next.Click += (_, __) => { Pause(); Step(1); };
            togglePlay.Click += (_, __) =>
            {
                if (player.IsEnabled) Pause();
                else if (video != null || imageFiles.Length > 1) { player.Start(); togglePlay.Content = "暂停"; }
            };
            controls.Children.Add(captureButton);
            controls.Children.Add(open);
            controls.Children.Add(previous);
            controls.Children.Add(next);
            controls.Children.Add(togglePlay);
            controls.Children.Add(indexLabel);
            player.Tick += (_, __) => { if (!Step(1)) Pause(); };
            header.Children.Add(controls);
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            var footer = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var save = ActionButton("保存校准");
            save.Click += (_, __) =>
            {
                try { profile.Save(data); DialogResult = true; }
                catch (Exception error) { diagnostics.Text = "保存失败。 " + error.Message; }
            };
            DockPanel.SetDock(save, Dock.Right); footer.Children.Add(save);
            diagnostics.Margin = new Thickness(0, 5, 12, 0);
            footer.Children.Add(diagnostics);
            DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);

            var panel = new StackPanel { Width = 276, Margin = new Thickness(15, 0, 3, 0) };
            panel.Children.Add(new TextBlock { Text = "标记类型", FontWeight = FontWeights.SemiBold });
            panel.Children.Add(role);
            panel.Children.Add(help);
            var number = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            number.Children.Add(shownValue); number.Children.Add(ink);
            panel.Children.Add(number);
            var add = ActionButton("添加此样本");
            var remove = ActionButton("清除该项");
            add.Click += (_, __) => AddSample();
            remove.Click += (_, __) =>
            {
                profile.Clear(Selected.Role);
                region = null;
                Refresh();
            };
            var sampleButtons = new WrapPanel { Margin = new Thickness(0, 11, 0, 8) };
            sampleButtons.Children.Add(add);
            sampleButtons.Children.Add(remove);
            panel.Children.Add(sampleButtons);
            panel.Children.Add(progress);
            var reset = ActionButton("清空校准");
            reset.Click += (_, __) =>
            {
                if (MessageBox.Show(this, "清空当前编辑中的全部校准？已保存数据会在你点保存后更新。",
                    Title, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                profile = new VisionProfile();
                previewRecognizer = new VisionRecognizer(profile);
                region = null;
                Refresh();
            };
            panel.Children.Add(reset);
            var settings = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            DockPanel.SetDock(settings, Dock.Right);
            root.Children.Add(settings);
            role.SelectionChanged += (_, __) =>
            {
                region = Number?.Region ?? (Selected.Role == CalibrationRole.TopBar ? profile.TopBar :
                    profile.Markers.LastOrDefault(m => m.Role == Selected.Role)?.Region);
                if (Number != null) ink.SelectedIndex = (int)Number.Ink;
                Refresh();
            };

            surface.Children.Add(image); surface.Children.Add(markings);
            surface.MouseLeftButtonDown += (_, args) =>
            {
                var position = args.GetPosition(surface);
                if (!PictureRect().Contains(position)) return;
                Pause();
                dragStart = position;
                surface.CaptureMouse();
                args.Handled = true;
            };
            surface.MouseMove += (_, args) =>
            {
                if (dragStart == null) return;
                SelectRegion(args.GetPosition(surface));
            };
            surface.MouseLeftButtonUp += (_, args) =>
            {
                if (dragStart == null) return;
                SelectRegion(args.GetPosition(surface));
                dragStart = null;
                surface.ReleaseMouseCapture();
            };
            surface.LostMouseCapture += (_, __) => dragStart = null;
            surface.SizeChanged += (_, __) => Draw();
            root.Children.Add(surface);
            Content = root;
            Closed += (_, __) => { Pause(); video?.Dispose(); };
            Refresh();
        }

        private RoleChoice Selected => (RoleChoice)role.SelectedItem ?? Roles[0];
        private NumberRegion Number => Selected.Role == CalibrationRole.Round ? profile.Round :
            Selected.Role == CalibrationRole.Leak ? profile.Leak : null;
        private bool IsNumber => Selected.Role == CalibrationRole.Round || Selected.Role == CalibrationRole.Leak;

        private static TextBlock Paragraph() => new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 21, VerticalAlignment = VerticalAlignment.Center };
        private static Button ActionButton(string title) => new Button { Content = title, MinHeight = 34,
            MinWidth = 75, Padding = new Thickness(11, 4, 11, 4), Margin = new Thickness(0, 0, 8, 5) };

        private void Pause() { player.Stop(); togglePlay.Content = "播放"; }

        private async Task CaptureAsync(Button button)
        {
            if (busy) return;
            busy = true; button.IsEnabled = false;
            Pause();
            try
            {
                diagnostics.Text = "正在等待所选窗口的画面。可切回游戏让它刷新，再回到这里选框。";
                BitmapSource frame = null;
                string failure = null;
                for (int attempt = 0; attempt < 50 && frame == null && IsVisible; attempt++)
                {
                    try { frame = await Task.Run(capture); }
                    catch (InvalidOperationException error) { failure = error.Message; }
                    if (frame == null) await Task.Delay(100);
                }
                if (!IsVisible) return;
                if (frame == null) diagnostics.Text = "未取到窗口画面。检查窗口仍打开且未最小化，或加载截图。 " + failure;
                else
                {
                    imageFiles = Array.Empty<string>();
                    video?.Dispose(); video = null;
                    Present(frame, "窗口实时取帧");
                }
            }
            catch (Exception error) { diagnostics.Text = "取帧失败。 " + error.Message; }
            finally { busy = false; button.IsEnabled = true; }
        }

        private void OpenMedia()
        {
            if (busy) return;
            Pause();
            var picker = new OpenFileDialog
            {
                Filter = "图片 / 短录屏|*.png;*.jpeg;*.jpg;*.bmp;*.mp4;*.m4v;*.wmv|图片|*.png;*.jpeg;*.jpg;*.bmp|短录屏|*.mp4;*.m4v;*.wmv",
                Multiselect = true, InitialDirectory = Path.GetDirectoryName(data),
                CheckFileExists = true, Title = "选择截图序列或一段客户区录屏"
            };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                previewRecognizer = new VisionRecognizer(profile);
                string[] files = picker.FileNames;
                if (files.Any(VideoReplay.IsVideo))
                {
                    if (files.Length != 1) throw new InvalidDataException("一次请选择一段录屏，或一组图片。");
                    var nextVideo = VideoReplay.Open(files[0]);
                    video?.Dispose(); video = nextVideo;
                    videoPosition = TimeSpan.Zero;
                    imageFiles = Array.Empty<string>();
                    ReadVideoFrame();
                }
                else
                {
                    video?.Dispose(); video = null;
                    imageFiles = ReplayImages.Order(files);
                    imageIndex = 0;
                    ReadImageFrame();
                }
            }
            catch (Exception error) { diagnostics.Text = "打开素材失败。 " + error.Message; }
        }

        private bool Step(int direction)
        {
            if (busy) return false;
            try
            {
                if (direction < 0) previewRecognizer.Reset();
                if (video != null)
                {
                    var next = videoPosition + TimeSpan.FromMilliseconds(200 * direction);
                    if (next < TimeSpan.Zero || next >= video.Duration) return false;
                    videoPosition = next;
                    return ReadVideoFrame();
                }
                int candidate = imageIndex + direction;
                if (candidate < 0 || candidate >= imageFiles.Length) return false;
                imageIndex = candidate;
                ReadImageFrame();
                return true;
            }
            catch (Exception error) { diagnostics.Text = "读取下一帧失败。 " + error.Message; return false; }
        }

        private void ReadImageFrame() => Present(ReplayImages.Load(imageFiles[imageIndex]),
            $"图片 {imageIndex + 1}/{imageFiles.Length}  {Path.GetFileName(imageFiles[imageIndex])}");

        private bool ReadVideoFrame()
        {
            var frame = video.Read(videoPosition);
            if (frame == null) return false;
            Present(frame, $"录屏 {videoPosition.TotalSeconds:F1}/{video.Duration.TotalSeconds:F1} 秒");
            return true;
        }

        private void Present(BitmapSource frame, string label)
        {
            image.Source = frame;
            indexLabel.Text = label;
            Draw();
            Inspect();
        }

        private void SelectRegion(Point point)
        {
            Rect picture = PictureRect();
            Point start = dragStart.Value;
            double x = Math.Max(picture.Left, Math.Min(picture.Right, point.X));
            double y = Math.Max(picture.Top, Math.Min(picture.Bottom, point.Y));
            region = new NormalizedRegion
            {
                X = (Math.Min(x, start.X) - picture.Left) / picture.Width,
                Y = (Math.Min(y, start.Y) - picture.Top) / picture.Height,
                Width = Math.Abs(x - start.X) / picture.Width,
                Height = Math.Abs(y - start.Y) / picture.Height
            };
            Draw();
        }

        private Rect PictureRect()
        {
            if (!(image.Source is BitmapSource frame) || surface.ActualWidth <= 0 || surface.ActualHeight <= 0)
                return Rect.Empty;
            double width = frame.Width, height = frame.Height;
            double scale = Math.Min(surface.ActualWidth / width, surface.ActualHeight / height);
            return new Rect((surface.ActualWidth - width * scale) / 2, (surface.ActualHeight - height * scale) / 2,
                width * scale, height * scale);
        }

        private void Draw()
        {
            markings.Children.Clear();
            Rect picture = PictureRect();
            if (picture.IsEmpty) return;
            void Outline(NormalizedRegion box, Brush tone, double thickness)
            {
                if (box?.IsValid != true) return;
                var outline = new Rectangle { Width = box.Width * picture.Width, Height = box.Height * picture.Height,
                    Stroke = tone, StrokeThickness = thickness };
                Canvas.SetLeft(outline, picture.Left + box.X * picture.Width);
                Canvas.SetTop(outline, picture.Top + box.Y * picture.Height);
                markings.Children.Add(outline);
            }
            Outline(profile.TopBar, Brushes.DeepSkyBlue, 1);
            Outline(profile.Round?.Region, Brushes.Orange, 1);
            Outline(profile.Leak?.Region, Brushes.HotPink, 1);
            Outline(region, Brushes.Aquamarine, 2);
        }

        private void AddSample()
        {
            Pause();
            try
            {
                int value = 0;
                if (IsNumber && !int.TryParse(shownValue.Text, NumberStyles.None, CultureInfo.InvariantCulture, out value))
                    throw new InvalidOperationException("请输入画面中实际看到的数字。");
                var selectedRegion = Number?.Region ?? region;
                if (IsNumber && Number != null && region != null && !ReferenceEquals(Number.Region, region))
                    throw new InvalidOperationException("相同数字区的样本使用首次设定的选框。切换标记再切回可复用，或清除该项重新框选。");
                profile.AddSample(Selected.Role, image.Source as BitmapSource, selectedRegion, value, (InkColor)ink.SelectedIndex);
                previewRecognizer = new VisionRecognizer(profile);
                if (IsNumber) shownValue.Clear();
                Refresh();
            }
            catch (Exception error) { diagnostics.Text = error.Message; }
        }

        private void Refresh()
        {
            help.Text = Selected.Help;
            shownValue.Visibility = ink.Visibility = IsNumber ? Visibility.Visible : Visibility.Collapsed;
            ink.IsEnabled = Number == null;
            string samples = string.Join("  ", Roles.Select(choice =>
            {
                int count = choice.Role == CalibrationRole.TopBar ? (profile.TopBar == null ? 0 : 1) :
                    choice.Role == CalibrationRole.Leak ? (profile.Leak?.Samples.Count ?? 0) :
                    choice.Role == CalibrationRole.Round ? (profile.Round?.Samples.Count ?? 0) :
                    profile.Markers.Count(marker => marker.Role == choice.Role);
                return choice.Name + " " + count;
            }));
            progress.Text = (profile.IsUsable ? "基础校准条件已满足" : "还需补充校准样本或调整本人位置") + "\n\n" + samples;
            Draw();
            Inspect();
        }

        private void Inspect()
        {
            var frame = image.Source as BitmapSource;
            if (frame == null)
            { diagnostics.Text = profile.LoadIssue ?? "请选择一段本地录屏、客户区截图，或读取所选窗口。"; return; }
            var result = profile.IsUsable ? previewRecognizer.Read(frame) : new StrongholdAutoVision().Read(frame);
            string phase = result.Phase == "Battle" ? "作战" : result.Phase == "Rest" ? "休整" :
                result.Phase == "Setup" ? "准备" : result.Phase == "Results" ? "结束" : "待确认";
            diagnostics.Text = $"{phase}  ·  回合 {result.Round?.ToString() ?? "—"}  ·  本人漏怪 {result.Leak?.ToString() ?? "—"}  ·  {result.Reason}";
        }
    }

    public static class ReplayImages
    {
        public static string[] Order(string[] files)
        {
            var groups = System.Text.RegularExpressions.RegexOptions.CultureInvariant;
            return files.OrderBy(path => System.Text.RegularExpressions.Regex.Replace(Path.GetFileName(path), "[0-9]+",
                match => match.Value.PadLeft(18, '0'), groups), StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static BitmapSource Load(string path)
        {
            using (var stream = File.OpenRead(path))
            {
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                return frame;
            }
        }
    }
}
