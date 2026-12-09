using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using GuardStudy.Core;
using GuardStudy.Vision;
using Microsoft.Win32;

namespace GuardStudy.Desktop
{
    internal sealed partial class DeskWindow : Window
    {
        private readonly string root, data, imports;
        private readonly StudyEngine live;
        private StudyEngine replay;
        private Vocabulary vocabulary;
        private readonly DispatcherTimer pulse = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(45) };
        private readonly DispatcherTimer replayClock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1900) };
        private readonly TabControl tabs = new TabControl();
        private readonly ComboBox windowPicker = new ComboBox();
        private readonly CheckBox customVision = new CheckBox { Content = "使用已保存的自定义校准", Foreground = Ui.TextColor, Margin = new Thickness(0, 0, 0, 10) };
        private readonly TextBlock liveStatus = Ui.Text("请选择游戏窗口。", 15, Ui.Accent);
        private readonly TextBlock liveDetail = Ui.Text("", 14, Ui.Muted);
        private readonly TextBlock replayStatus = Ui.Text("", 16, Ui.TextColor, true);
        private readonly TextBlock fixtureRound = Ui.Text("回合 —", 15);
        private readonly TextBlock fixtureLeak = Ui.Text("本人漏怪 —", 15, Ui.Accent, true);
        private readonly TextBlock fixtureState = Ui.Text("选择开始或单步。", 20);
        private readonly TextBlock debtLabel = Ui.Text("", 16, Ui.Accent, true);
        private readonly TextBlock packStatus = Ui.Text("", 14, Ui.Muted);
        private readonly TextBlock packWarnings = Ui.Text("", 13, Ui.Error);
        private readonly TextBlock lastWordDetails = Ui.Text("答题后，可在这里查看最近一题的完整释义。", 14, Ui.Muted);
        private readonly StackPanel packList = new StackPanel();
        private readonly TextBox journal = new TextBox();
        private readonly Queue<string> recent = new Queue<string>();
        private readonly Border fixture;
        private readonly CardWindow card;
        private readonly OverlayStability liveOverlay = new OverlayStability();
        private OverlayStability replayOverlay = new OverlayStability();
        private long replayFrameTime;
        private readonly TargetWindowEvents windowEvents;
        private readonly Button fixtureClick;
        private readonly Button stepButton, playButton, resetButton;
        private readonly string defaultReplay;
        private string replayPath, replayFolder, matchId, lastTrace;
        private IntPtr game;
        private GameWindow gameSelection;
        private VisionProfile profile;
        private VisionRecognizer recognizer;
        private StrongholdAutoVision autoRecognizer = new StrongholdAutoVision();
        private bool liveForeground, captureBusy, changingPacks, replayFocus = true, hotkeyRegistered, calibrationOpen;
        private bool startLatch, roundStartArmed, previousPhaseObserved, initialSetupAllowed;
        private int startFrames, settlementFrames, generation;
        private long lastCapture, lastObservation, lastWindowProbe;
        private int replayStep;
        private IReadOnlyList<ReplayStep> scenario;
        private Question feedbackQuestion;
        private string feedbackText;
        private DateTime feedbackUntil;
        private IntPtr mainHandle;
        private int backgroundClicks;

        [DllImport("user32.dll", SetLastError = true)] private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr window, int id);

        internal DeskWindow(string root, string data)
        {
            this.root = root;
            this.data = data;
            imports = Path.Combine(data, "imports");
            defaultReplay = Path.Combine(root, "replays", "acceptance.tsv");
            vocabulary = Vocabulary.Load(Path.Combine(root, "wordlists"), imports);
            live = new StudyEngine(Path.Combine(data, "live"), vocabulary);
            var matchPath = Path.Combine(data, "live-match.txt");
            matchId = File.Exists(matchPath) ? File.ReadAllText(matchPath).Trim() : Guid.NewGuid().ToString("N");
            initialSetupAllowed = !File.Exists(Path.Combine(data, "seen-live-match")) && !live.LastRecordedRound(matchId).HasValue;
            if (!File.Exists(matchPath)) File.WriteAllText(matchPath, matchId);
            ReloadProfile();

            Title = "卫戍补课 · 离线词库版 1.0";
            Width = 1050; Height = 800; MinWidth = 720; MinHeight = 630;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Ui.Background;
            Foreground = Ui.TextColor;
            FontFamily = Ui.Font;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            AutomationPropertiesForStatus();
            card = new CardWindow(Choose, Collapse);
            windowEvents = new TargetWindowEvents(() => Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(FollowSelectedWindow)));

            var outer = new DockPanel { Margin = new Thickness(26, 20, 26, 14) };
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = true };
            var statusPill = Ui.Surface(debtLabel, new Thickness(14, 8, 14, 8));
            statusPill.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(statusPill, Dock.Right);
            header.Children.Add(statusPill);
            var name = new StackPanel();
            Ui.Add(name, Ui.Text("卫戍补课", 31, Ui.TextColor, true), 3);
            Ui.Add(name, Ui.Text("自动作战词卡 · 本地学习记录", 14, Ui.Muted), 0);
            header.Children.Add(name);
            DockPanel.SetDock(header, Dock.Top);
            outer.Children.Add(header);

            tabs.Background = Ui.Background;
            tabs.BorderThickness = new Thickness(0, 1, 0, 0);
            tabs.BorderBrush = Ui.BorderColor;
            tabs.Padding = new Thickness(0);
            outer.Children.Add(tabs);
            Content = outer;

            AddTab("实时识别", BuildLive());
            var replayPanel = new StackPanel();
            var replayToolbar = new WrapPanel();
            playButton = Ui.Button("自动播放", TogglePlay, true);
            stepButton = Ui.Button("单步", () => AdvanceReplay());
            resetButton = Ui.Button("重置演示", () => Safe(() => LoadReplay(replayPath ?? defaultReplay)));
            replayToolbar.Children.Add(playButton);
            replayToolbar.Children.Add(stepButton);
            replayToolbar.Children.Add(resetButton);
            replayToolbar.Children.Add(Ui.Button("打开回放 TSV", OpenReplay));
            replayToolbar.Children.Add(Ui.Button("图像 / 录屏校准", OpenCalibration));
            replayToolbar.Children.Add(Ui.Button("恢复词卡", Resume));
            Ui.Add(replayPanel, replayToolbar, 2);
            Ui.Add(replayPanel, replayStatus, 8);
            Ui.Add(replayPanel, Ui.Text("模拟区域。回放使用独立练习数据。单步便于观察每次读数。", 13, Ui.Muted), 10);
            fixtureClick = Ui.Button("测试卡外操作", ClickFixture);
            fixture = BuildFixture();
            replayPanel.Children.Add(fixture);
            AddTab("回放演练", replayPanel);
            AddTab("词库与进度", BuildPacks());
            AddTab("诊断", BuildDiagnostics());

            tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, tabs)) TabChanged(); };
            SourceInitialized += (_, __) =>
            {
                mainHandle = new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(mainHandle).AddHook(WindowMessage);
                hotkeyRegistered = RegisterHotKey(mainHandle, 1, 0x4003, (uint)'W');
                if (!hotkeyRegistered) Trace("Ctrl+Alt+W 被占用，可通过控制台恢复词卡。");
            };
            Loaded += (_, __) => { RefreshWindows(); pulse.Start(); };
            Deactivated += (_, __) => { if (tabs.SelectedIndex == 1) card.Dismiss(); };
            Activated += (_, __) => UpdateCard();
            LocationChanged += (_, __) => UpdateCard();
            SizeChanged += (_, __) => UpdateCard();
            StateChanged += (_, __) => UpdateCard();
            Closed += (_, __) =>
            {
                pulse.Stop(); replayClock.Stop();
                windowEvents.Dispose();
                if (hotkeyRegistered) UnregisterHotKey(mainHandle, 1);
                card.Close();
                replay?.Dispose();
                live.Dispose();
            };
            pulse.Tick += Pulse;
            replayClock.Tick += (_, __) => { if (!AdvanceReplay()) StopReplay(); };
            UpdateHeader();
        }

        private void AutomationPropertiesForStatus()
        {
            System.Windows.Automation.AutomationProperties.SetName(debtLabel, "待背词数");
            System.Windows.Automation.AutomationProperties.SetName(windowPicker, "可以捕获的窗口");
            System.Windows.Automation.AutomationProperties.SetName(journal, "状态与计账日志");
        }

        private UIElement BuildLive()
        {
            var panel = new StackPanel();
            Ui.Add(panel, Ui.Text("连接游戏窗口", 21, Ui.TextColor, true));
            Ui.Add(panel, Ui.Text("自动连接唯一的「明日方舟」窗口。独立模拟、联合模拟和观战在确认作战后都可继续答题。", 15, Ui.Muted));
            windowPicker.Height = 38;
            windowPicker.SelectionChanged += (_, __) =>
            {
                var oldTarget = game;
                var selected = windowPicker.SelectedItem as GameWindow;
                gameSelection = selected;
                game = selected?.Handle ?? IntPtr.Zero;
                windowEvents.Watch(selected);
                generation++;
                startFrames = 0;
                startLatch = false;
                previousPhaseObserved = false;
                roundStartArmed = false;
                autoRecognizer = new StrongholdAutoVision();
                InvalidateLive();
                if (oldTarget != IntPtr.Zero && oldTarget != game) _ = Task.Run(() => WindowCapture.Close(oldTarget));
                liveStatus.Text = game == IntPtr.Zero ? "请选择游戏窗口。" : "已选 " + selected.Title + "。切回游戏开始观察。";
            };
            Ui.Add(panel, windowPicker, 10);
            var actions = new WrapPanel();
            actions.Children.Add(Ui.Button("刷新窗口", RefreshWindows, true));
            actions.Children.Add(Ui.Button("高级校准", OpenCalibration));
            actions.Children.Add(Ui.Button("恢复词卡", Resume));
            actions.Children.Add(Ui.Button("等待新一局", () =>
            {
                roundStartArmed = true;
                startLatch = false;
                startFrames = 0;
                Trace("已等待新一局。仍需检测首回合开局标志。");
            }));
            Ui.Add(panel, actions, 8);
            customVision.IsEnabled = profile?.IsUsable == true;
            customVision.Checked += (_, __) => InvalidateLive();
            customVision.Unchecked += (_, __) => InvalidateLive();
            panel.Children.Add(customVision);
            var state = new StackPanel();
            Ui.Add(state, liveStatus, 7);
            Ui.Add(state, liveDetail, 0);
            Ui.Add(panel, Ui.Surface(state, new Thickness(16)));
            Ui.Add(panel, Ui.Text("联合模拟按左栏本人的绿色标记识别。切看队友时可答已有题，队友读数不会进账。收起后可按 Ctrl+Alt+W 恢复。", 14, Ui.Muted));
            return panel;
        }

        private Border BuildFixture()
        {
            var tile = new DrawingGroup();
            tile.Children.Add(new GeometryDrawing(Ui.Ink("#27404A"), null, new RectangleGeometry(new Rect(0, 0, 42, 42))));
            tile.Children.Add(new GeometryDrawing(null, new Pen(Ui.Ink("#496671"), 1), Geometry.Parse("M 0 41.5 H 42 M 41.5 0 V 42")));
            var replayBackdrop = new DrawingBrush(tile)
            {
                Viewport = new Rect(0, 0, 42, 42), ViewportUnits = BrushMappingMode.Absolute, TileMode = TileMode.Tile
            };
            replayBackdrop.Freeze();
            var stack = new DockPanel { LastChildFill = true, Background = replayBackdrop };
            var bar = new DockPanel { Height = 46, Margin = new Thickness(0), Background = Ui.Ink("#101920"), LastChildFill = true };
            var label = Ui.Text("回放画面", 14, Ui.Muted);
            foreach (var text in new[] { label, fixtureRound, fixtureLeak })
            {
                text.VerticalAlignment = VerticalAlignment.Center;
                text.Margin = new Thickness(13, 0, 15, 0);
                DockPanel.SetDock(text, Dock.Left);
                bar.Children.Add(text);
            }
            DockPanel.SetDock(bar, Dock.Top);
            stack.Children.Add(bar);
            fixtureClick.HorizontalAlignment = HorizontalAlignment.Left;
            fixtureClick.Margin = new Thickness(16, 0, 8, 6);
            DockPanel.SetDock(fixtureClick, Dock.Bottom);
            stack.Children.Add(fixtureClick);
            fixtureState.Margin = new Thickness(16, 24, 16, 0);
            stack.Children.Add(fixtureState);
            return new Border { Child = stack, Height = 454, BorderBrush = Ui.BorderColor, BorderThickness = new Thickness(1), ClipToBounds = true };
        }

        private UIElement BuildPacks()
        {
            var container = new StackPanel();
            Ui.Add(container, Ui.Text("选择出题词库", 21, Ui.TextColor, true));
            Ui.Add(container, Ui.Text("可多选并自动去重。同一义项跨库共用进度；切换后，当前题答完再使用新范围。", 15, Ui.Muted));
            var actions = new WrapPanel();
            actions.Children.Add(Ui.Button("导入独立 CSV 词库", ImportVocabulary, true));
            actions.Children.Add(Ui.Button("刷新词库与进度", () => Safe(ReloadVocabulary)));
            Ui.Add(container, actions, 8);
            Ui.Add(container, packStatus, 8);
            Ui.Add(container, packWarnings, 6);
            Ui.Add(container, Ui.Surface(packList, new Thickness(16)));
            Ui.Add(container, Ui.Text("导入格式：id,en,zh,pos,context。文件名就是词库名，同名 CSV 再次导入会更新该库。建议至少包含四个含义明确的词条。", 13, Ui.Muted));
            Ui.Add(container, Ui.Text("最近一题 · 完整释义", 17, Ui.TextColor, true));
            Ui.Add(container, new ScrollViewer { Content = lastWordDetails, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            FillPacks();
            return container;
        }

        private UIElement BuildDiagnostics()
        {
            var panel = new StackPanel();
            Ui.Add(panel, Ui.Text("识别与计账日志", 21, Ui.TextColor, true));
            Ui.Add(panel, Ui.Text("显示状态变化、候选读数、已确认最高值及增量。游戏帧仅在内存处理。", 14, Ui.Muted));
            journal.Background = Ui.Panel;
            journal.Foreground = Ui.TextColor;
            journal.BorderBrush = Ui.BorderColor;
            journal.Padding = new Thickness(10);
            journal.IsReadOnly = true;
            journal.TextWrapping = TextWrapping.Wrap;
            journal.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            journal.Height = 420;
            Ui.Add(panel, journal);
            Ui.Add(panel, Ui.Text(Path.Combine(data, "diagnostics.log"), 12, Ui.Muted));
            return panel;
        }

        private void AddTab(string title, UIElement page)
        {
            var tab = new TabItem { Header = title, Padding = new Thickness(15, 8, 15, 8), FontSize = 15 };
            tab.Content = new ScrollViewer
            {
                Content = new Border { Child = page, Padding = new Thickness(6, 17, 12, 8) },
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            tabs.Items.Add(tab);
        }

        private void TabChanged()
        {
            if (fixture == null) return;
            if (tabs.SelectedIndex != 1) StopReplay();
            if (tabs.SelectedIndex == 1 && replay == null) Safe(() => LoadReplay(defaultReplay));
            if (tabs.SelectedIndex == 2) FillPacks();
            if (tabs.SelectedIndex == 3) journal.Text = string.Join(Environment.NewLine, recent);
            ClearFeedback();
            UpdateHeader();
            UpdateCard();
        }

        private void RefreshWindows()
        {
            var previous = game;
            var windows = GameWindows.Enumerate().Where(item => item.Handle != mainHandle && item.Handle != card.Handle).ToArray();
            var arknights = windows.Where(item => string.Equals(item.ProcessName, "Arknights", StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.Title, "明日方舟", StringComparison.Ordinal)).ToArray();
            windowPicker.ItemsSource = windows;
            windowPicker.SelectedItem = windows.FirstOrDefault(item => item.Handle == previous) ?? (arknights.Length == 1 ? arknights[0] : null);
            if (windows.Length == 0) liveStatus.Text = "当前桌面没有可选窗口。启动游戏后再刷新。";
        }

        private void ReloadProfile()
        {
            try { profile = VisionProfile.Load(data); recognizer = new VisionRecognizer(profile); }
            catch (Exception error) { profile = null; recognizer = null; liveDetail.Text = error.Message; }
            customVision.IsEnabled = profile?.IsUsable == true;
            if (!customVision.IsEnabled) customVision.IsChecked = false;
        }

        private void OpenCalibration()
        {
            StopReplay();
            card.Dismiss();
            var target = game;
            calibrationOpen = true;
            generation++;
            try
            {
                var calibration = new CalibrationWindow(data, () =>
                {
                    if (target == IntPtr.Zero) throw new InvalidOperationException("先在实时识别页选择游戏窗口，或打开你提供的画面。");
                    if (WindowCapture.TryCapture(target, out var image, out var reason)) return image;
                    throw new InvalidOperationException(reason);
                });
                calibration.Owner = this;
                calibration.ShowDialog();
                ReloadProfile();
                Trace(profile?.IsUsable == true ? "已加载可选校准配置。" : "自定义样本未齐，继续使用默认识别。");
            }
            catch (Exception error) { Report(error); }
            finally { calibrationOpen = false; InvalidateLive(); }
        }

        private async void Pulse(object sender, EventArgs e)
        {
            try
            {
                if (calibrationOpen) return;
                long tick = Stopwatch.GetTimestamp();
                if (tabs.SelectedIndex != 1 && !GameWindows.IsSameWindow(gameSelection) && (tick - lastWindowProbe) * 1000.0 / Stopwatch.Frequency >= 2000)
                {
                    lastWindowProbe = tick;
                    RefreshWindows();
                }
                bool focus = tabs.SelectedIndex != 1 && GameWindows.IsSameWindow(gameSelection) && GameWindows.IsForeground(game, card.Handle)
                    && GameWindows.TryGetClient(game, out _);
                if (!focus && liveForeground) InvalidateLive();
                if (tabs.SelectedIndex == 1 || !focus)
                {
                    if (game != IntPtr.Zero) liveDetail.Text = "切回已选窗口后自动观察，最小化时暂停。";
                    UpdateCard();
                    return;
                }
                liveForeground = true;
                if (live.IsConfirmedBattle && (tick - lastObservation) * 1000.0 / Stopwatch.Frequency > OverlayStability.ObservationTimeout)
                    ObserveLive(new FrameObservation(matchId, null, FramePhase.Unknown, null, true, false), "所选窗口的图像更新中断");
                UpdateCard();
                if (captureBusy || (Stopwatch.GetTimestamp() - lastCapture) * 1000.0 / Stopwatch.Frequency < 130) return;
                lastCapture = Stopwatch.GetTimestamp();
                captureBusy = true;
                int request = generation;
                var target = game;
                var custom = customVision.IsChecked == true ? recognizer : null;
                var detector = autoRecognizer;
                try
                {
                    var result = await Task.Run(() =>
                    {
                        if (!WindowCapture.TryCapture(target, out var frame, out var error))
                            return (Reading: (VisionReading)null, Error: error, CapturedAt: 0L);
                        long capturedAt = Stopwatch.GetTimestamp();
                        return (Reading: custom?.Read(frame) ?? detector.Read(frame), Error: (string)null, CapturedAt: capturedAt);
                    });
                    if (request != generation || game != target || !liveForeground || !GameWindows.IsForeground(game, card.Handle)) return;
                    if (result.Reading == null)
                    {
                        ObserveLive(new FrameObservation(matchId, null, FramePhase.Unknown, null, true, false), result.Error,
                            result.Error == WindowCapture.PendingFrameReason);
                        return;
                    }
                    if ((Stopwatch.GetTimestamp() - result.CapturedAt) * 1000.0 / Stopwatch.Frequency > OverlayStability.ObservationTimeout)
                    {
                        ObserveLive(new FrameObservation(matchId, null, FramePhase.Unknown, null, true, false), "收到过期图像，等待新帧");
                        return;
                    }
                    lastObservation = result.CapturedAt;
                    ReadLive(result.Reading);
                }
                finally { captureBusy = false; }
            }
            catch (Exception error)
            {
                InvalidateLive();
                liveDetail.Text = "待确认 · " + error.Message;
                Trace("识别中断 · " + error.Message);
            }
        }

        private void ReadLive(VisionReading reading)
        {
            var phase = reading.Phase == "Battle" ? FramePhase.AutoBattle : reading.Phase == "Rest" ? FramePhase.Rest
                : reading.Phase == "Setup" ? FramePhase.Setup : reading.Phase == "Results" ? FramePhase.Settlement : FramePhase.Unknown;
            settlementFrames = phase == FramePhase.Settlement ? Math.Min(3, settlementFrames + 1) : 0;
            if (reading.MatchSetup || (initialSetupAllowed && (phase == FramePhase.Setup || (phase == FramePhase.Rest && reading.Round == reading.FirstRound))) || settlementFrames >= 3)
                previousPhaseObserved = true;
            bool knownMatchOpening = reading.StartMarker && reading.Round.HasValue &&
                (customVision.IsChecked != true || reading.Round == 1);
            bool mayOpenMatch = roundStartArmed || previousPhaseObserved || initialSetupAllowed ||
                (knownMatchOpening && customVision.IsChecked != true && reading.Round < live.LastRecordedRound(matchId));
            if (knownMatchOpening)
            {
                startFrames++;
                if (startFrames >= 3 && !startLatch && mayOpenMatch)
                {
                    var next = Guid.NewGuid().ToString("N");
                    string path = Path.Combine(data, "live-match.txt");
                    File.WriteAllText(path + ".tmp", next);
                    File.Replace(path + ".tmp", path, null);
                    matchId = next;
                    startLatch = true;
                    roundStartArmed = false;
                    previousPhaseObserved = false;
                    initialSetupAllowed = false;
                    File.WriteAllText(Path.Combine(data, "seen-live-match"), "1");
                    Trace("确认新一局 · 首回合开局标志连续出现");
                }
                else if (!startLatch && mayOpenMatch)
                {
                    ObserveLive(new FrameObservation(matchId, null, FramePhase.Unknown, null, true, false), "等待确认首回合开局标志");
                    return;
                }
            }
            else
            {
                startFrames = 0;
                startLatch = false;
            }
            if (phase == FramePhase.AutoBattle && reading.Round == reading.FirstRound && (roundStartArmed || previousPhaseObserved) && !startLatch)
            {
                ObserveLive(new FrameObservation(matchId, null, FramePhase.Unknown, null, true, false), "新局首回合尚未确认，未沿用旧局读数");
                return;
            }
            ObserveLive(new FrameObservation(matchId, reading.Round, phase, reading.Leak, true, reading.SelfMarker,
                reading.RoundStart, reading.PracticeAllowed), reading.Reason);
        }

        private void ObserveLive(FrameObservation frame, string reason, bool waitingForFrame = false)
        {
            var result = live.Observe(frame);
            long observationTime = frame.Phase == FramePhase.AutoBattle ? lastObservation : Stopwatch.GetTimestamp();
            liveOverlay.Observe(frame, live.IsConfirmedBattle, Milliseconds(observationTime), waitingForFrame);
            if (initialSetupAllowed && live.LastRecordedRound(matchId).HasValue) initialSetupAllowed = false;
            liveStatus.Text = result.PendingConfirmation && frame.PracticeAllowed && frame.Phase == FramePhase.AutoBattle
                ? "作战 · 本人漏怪待确认" : result.PendingConfirmation ? "待确认" : Describe(result.Phase);
            liveDetail.Text = FrameLine(result) + Environment.NewLine + reason;
            Trace("游戏 · " + FrameLine(result) + " · " + reason);
            UpdateHeader();
            UpdateCard();
        }

        private void InvalidateLive()
        {
            bool wasForeground = liveForeground;
            liveForeground = false;
            liveOverlay.Suspend();
            generation++;
            startFrames = 0;
            settlementFrames = 0;
            if (tabs.SelectedIndex != 1) card.Dismiss();
            if (wasForeground)
            {
                // Replace the recognizer so a worker finishing an older frame cannot retain a stale opening marker.
                ResetDetectors();
                live.Observe(new FrameObservation(matchId, null, FramePhase.Unknown, null, false, false));
                liveStatus.Text = "暂停 · 游戏失焦、最小化或画面不可用";
                Trace("游戏 · 不在前台，待确认");
            }
        }

        private void ResetDetectors()
        {
            if (profile != null) recognizer = new VisionRecognizer(profile);
            autoRecognizer = new StrongholdAutoVision();
        }

        private void OpenReplay() => Safe(() =>
        {
            var picker = new OpenFileDialog { Filter = "观察值回放 (*.tsv)|*.tsv", InitialDirectory = Path.Combine(root, "replays") };
            if (picker.ShowDialog(this) == true) LoadReplay(picker.FileName);
        });

        private void LoadReplay(string path, string existingFolder = null)
        {
            StopReplay();
            var steps = ReplayStep.Load(path);
            if (steps.Count == 0) throw new InvalidDataException("回放没有可用记录。");
            replayPath = path;
            replayFolder = existingFolder ?? Path.Combine(data, "replay", Guid.NewGuid().ToString("N"));
            scenario = steps;
            replay?.Dispose();
            replay = new StudyEngine(replayFolder, vocabulary);
            replayOverlay = new OverlayStability();
            replayFrameTime = 0;
            if (existingFolder == null) replay.SetPacks(live.SelectedPacks);
            replayFocus = true;
            replayStep = 0;
            replayStatus.Text = "已加载 · " + Path.GetFileName(path);
            fixtureRound.Text = "回合 —";
            fixtureLeak.Text = "本人漏怪 —";
            fixtureState.Text = "选择开始或单步。";
            stepButton.IsEnabled = true;
            ClearFeedback();
            card.Dismiss();
            UpdateHeader();
        }

        private bool AdvanceReplay()
        {
            if (scenario == null || replayStep >= scenario.Count) return false;
            try
            {
                var step = scenario[replayStep++];
                replayFocus = step.Frame.Foreground;
                for (int i = 0; i < step.Frames; i++)
                {
                    var result = replay.Observe(step.Frame);
                    replayFrameTime += 130;
                    replayOverlay.Observe(step.Frame, replay.IsConfirmedBattle, replayFrameTime);
                    Trace("回放 · " + FrameLine(result));
                }
                var current = replay.LastFrame;
                replayStatus.Text = $"{replayStep}/{scenario.Count}   {step.Label}";
                fixtureRound.Text = "回合 " + (current.Round?.ToString() ?? "—");
                fixtureLeak.Text = "本人漏怪 " + (current.Reading?.ToString() ?? "—");
                fixtureState.Text = step.Label;
                stepButton.IsEnabled = replayStep < scenario.Count;
                UpdateHeader();
                UpdateCard();
                return true;
            }
            catch (Exception error) { Report(error); return false; }
        }

        private void TogglePlay()
        {
            if (replayClock.IsEnabled) { StopReplay(); return; }
            Safe(() =>
            {
                if (scenario == null || replayStep >= scenario.Count) LoadReplay(replayPath ?? defaultReplay);
                if (!AdvanceReplay()) return;
                replayClock.Start();
                playButton.Content = "暂停播放";
            });
        }

        private void StopReplay()
        {
            replayClock.Stop();
            if (playButton != null) playButton.Content = "自动播放";
        }

        private void ClickFixture()
        {
            backgroundClicks++;
            fixtureClick.Content = "卡外点击 " + backgroundClicks;
        }

        private void FillPacks()
        {
            changingPacks = true;
            try
            {
                packList.Children.Clear();
                string category = null;
                var progress = live.Progress;
                DateTime now = DateTime.UtcNow;
                foreach (var pack in vocabulary.Packs)
                {
                    if (category != pack.Category)
                    {
                        category = pack.Category;
                        packList.Children.Add(Ui.Text(category == "exam" ? "考试词库" : category == "research" ? "科研英语" : "自定义词库", 17, Ui.Accent, true));
                    }
                    var members = vocabulary.Senses.Where(sense => sense.PackIds.Contains(pack.Key)).ToArray();
                    int learned = members.Count(sense => progress.ContainsKey(sense.Id));
                    int due = members.Count(sense => progress.TryGetValue(sense.Id, out LearningProgress value) && value.DueUtc <= now);
                    var content = new StackPanel();
                    content.Children.Add(Ui.Text(pack.Title + (pack.IsSample ? " · 样例" : "") +
                        $"   {pack.LemmaCount:N0} 词形 / {pack.Count:N0} 学习条目", 15, Ui.TextColor, true));
                    content.Children.Add(Ui.Text($"未学 {pack.Count - learned:N0} · 已练习 {learned:N0} · 待复习 {due:N0}", 13, Ui.Muted));
                    var check = new CheckBox
                    {
                        Content = content,
                        Tag = pack.Key, Foreground = Ui.TextColor, FontSize = 15, Padding = new Thickness(6, 5, 5, 7),
                        IsChecked = live.SelectedPacks.Contains(pack.Key), MinHeight = 50,
                        ToolTip = pack.Description + "\n来源：" + pack.SourceSummary + "\n词库版本：" + pack.Version
                    };
                    check.Checked += (_, __) => ApplyPacks();
                    check.Unchecked += (_, __) => ApplyPacks();
                    packList.Children.Add(check);
                }
                UpdatePackSummary();
                packWarnings.Text = string.Join("\n", vocabulary.Warnings);
                packWarnings.Visibility = vocabulary.Warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            finally { changingPacks = false; }
        }

        private void ApplyPacks()
        {
            if (changingPacks) return;
            var selected = packList.Children.OfType<CheckBox>().Where(check => check.IsChecked == true).Select(check => (string)check.Tag).ToArray();
            if (selected.Length == 0)
            {
                FillPacks();
                packStatus.Text = "请至少保留一个词库。";
                return;
            }
            Safe(() =>
            {
                live.SetPacks(selected);
                replay?.SetPacks(selected);
                UpdatePackSummary();
            });
        }

        private void UpdatePackSummary()
        {
            var selected = new HashSet<string>(live.SelectedPacks, StringComparer.Ordinal);
            var members = vocabulary.Senses.Where(sense => sense.PackIds.Any(selected.Contains)).ToArray();
            var progress = live.Progress;
            int learned = members.Count(sense => progress.ContainsKey(sense.Id));
            int due = members.Count(sense => progress.TryGetValue(sense.Id, out LearningProgress value) && value.DueUtc <= DateTime.UtcNow);
            packStatus.Text = $"已选 {selected.Count} 库 · 去重后 {members.Length:N0} 学习条目 / " +
                $"{members.Select(sense => sense.NormalizedEnglish).Distinct().Count():N0} 词形\n" +
                $"未学 {members.Length - learned:N0} · 已练习 {learned:N0} · 待复习 {due:N0} · 全部历史记录 {progress.Count:N0}";
            string available = live.QuestionAvailabilityMessage;
            if (live.Debt > 0 && live.CurrentQuestion == null && !string.IsNullOrEmpty(available))
                packStatus.Text += "\n" + available;
        }

        private void ReloadVocabulary()
        {
            Vocabulary replacement = Vocabulary.Load(Path.Combine(root, "wordlists"), imports);
            live.ReplaceVocabulary(replacement);
            replay?.ReplaceVocabulary(replacement);
            vocabulary = replacement;
            FillPacks();
        }

        private void ImportVocabulary() => Safe(() =>
        {
            var picker = new OpenFileDialog { Filter = "词库 CSV (*.csv)|*.csv", InitialDirectory = Path.Combine(root, "wordlists") };
            if (picker.ShowDialog(this) != true) return;
            var result = Vocabulary.ImportCsvPack(picker.FileName, imports, Path.Combine(root, "wordlists"));
            ReloadVocabulary();
            packStatus.Text = (result.Updated ? "已更新「" : "已安装「") + result.Title + $"」：{result.Count:N0} 条。\n" +
                "在下方勾选这套词库即可加入学习。";
        });

        private StudyEngine Active => tabs.SelectedIndex == 1 ? replay : live;
        private OverlayStability ActiveOverlay => tabs.SelectedIndex == 1 ? replayOverlay : liveOverlay;
        private long OverlayTime => tabs.SelectedIndex == 1 ? replayFrameTime : Milliseconds(Stopwatch.GetTimestamp());
        private static long Milliseconds(long timestamp) => (long)(timestamp * 1000.0 / Stopwatch.Frequency);

        private void Choose(int option) => Safe(() =>
        {
            UpdateCard();
            if (!card.IsVisible || feedbackQuestion != null || Active == null || ActiveOverlay.GetReadiness(OverlayTime, true) != OverlayReadiness.Ready) return;
            var result = Active.Answer(option);
            if (result == null) return;
            feedbackQuestion = result.Question;
            feedbackText = result.Correct ? "答对了" : "正确答案：" + result.CorrectAnswer;
            WordSense answered = vocabulary.Senses.FirstOrDefault(sense => sense.Id == result.Question.SenseId ||
                (vocabulary.LegacyIdMap.TryGetValue(result.Question.SenseId, out string canonical) && sense.Id == canonical));
            lastWordDetails.Text = answered == null ? result.Question.Prompt + "\n正确答案：" + result.CorrectAnswer :
                answered.English + "  [" + answered.PartOfSpeech + "]\n" + answered.FullGloss;
            feedbackUntil = DateTime.UtcNow.AddMilliseconds(result.Correct ? 520 : 1550);
            UpdateHeader();
            UpdateCard();
        });

        private void ClearFeedback() { feedbackQuestion = null; feedbackText = null; }
        private void Collapse() => Safe(() => { Active?.Collapse(); ClearFeedback(); card.Dismiss(); });
        private void Resume() => Safe(() => { Active?.Resume(); UpdateCard(); });

        private void UpdateHeader()
        {
            var engine = Active;
            if (engine != null)
            {
                debtLabel.Text = (tabs.SelectedIndex == 1 ? "回放待背 " : "待背 ") + engine.Debt;
                debtLabel.ToolTip = engine.QuestionAvailabilityMessage;
                if (engine.Debt > 0 && engine.CurrentQuestion == null)
                    debtLabel.Text += " · 暂无可用题";
            }
        }

        private void FollowSelectedWindow()
        {
            if (!IsLoaded || tabs.SelectedIndex == 1 || calibrationOpen || gameSelection == null) return;
            try
            {
                if (!GameWindows.IsSameWindow(gameSelection) || !GameWindows.IsForeground(game, card.Handle))
                {
                    if (liveForeground) InvalidateLive();
                    else card.Dismiss();
                    return;
                }
                UpdateCard();
            }
            catch (Exception error)
            {
                card.Dismiss();
                liveDetail.Text = "待确认 · " + error.Message;
            }
        }

        private void UpdateCard()
        {
            if (card == null || calibrationOpen) return;
            if (feedbackQuestion != null && DateTime.UtcNow >= feedbackUntil) ClearFeedback();
            var engine = Active;
            var overlay = ActiveOverlay;
            var readiness = overlay.GetReadiness(OverlayTime, card.IsVisible);
            if (engine == null || engine.IsCollapsed || readiness == OverlayReadiness.Hidden ||
                (engine.CurrentQuestion == null && feedbackQuestion == null))
            {
                card.Dismiss();
                return;
            }
            ScreenArea bounds;
            double barBottom;
            if (tabs.SelectedIndex == 1)
            {
                if (!replayFocus || !IsActive || WindowState == WindowState.Minimized || fixture == null || !fixture.IsVisible || fixture.ActualHeight == 0)
                {
                    card.Dismiss();
                    return;
                }
                var position = fixture.PointToScreen(new Point(0, 0));
                var bottom = fixture.PointToScreen(new Point(fixture.ActualWidth, fixture.ActualHeight));
                bounds = new ScreenArea((int)position.X, (int)position.Y, (int)(bottom.X - position.X), (int)(bottom.Y - position.Y));
                barBottom = 46 / fixture.ActualHeight;
            }
            else
            {
                if (!liveForeground || !GameWindows.IsSameWindow(gameSelection) || !GameWindows.IsForeground(game, card.Handle) || !GameWindows.TryGetClient(game, out var client))
                {
                    card.Dismiss();
                    return;
                }
                bounds = new ScreenArea(client.Left, client.Top, client.Width, client.Height);
                barBottom = customVision.IsChecked == true ? profile?.TopBarBottom ?? 0.16 : StrongholdAutoVision.TopBarBottom;
            }
            var question = feedbackQuestion ?? engine.CurrentQuestion;
            if (question == null) { card.Dismiss(); return; }
            bool interactive = readiness == OverlayReadiness.Ready && engine.IsConfirmedBattle;
            var message = feedbackText ?? (interactive ? null : "正在确认作战画面");
            if (card.Present(question, engine.Debt, bounds, barBottom, message, interactive, feedbackQuestion != null,
                readiness == OverlayReadiness.Ready && overlay.ShouldAnimate) && readiness == OverlayReadiness.Ready)
                overlay.MarkPresented();
        }

        private IntPtr WindowMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message == 0x0312 && wParam.ToInt32() == 1)
            {
                handled = true;
                if ((tabs.SelectedIndex == 1 && IsActive) || liveForeground) Resume();
            }
            return IntPtr.Zero;
        }

        private static string Describe(FramePhase phase) => phase == FramePhase.AutoBattle ? "自动作战" : phase == FramePhase.Rest
            ? "休整" : phase == FramePhase.Setup ? "选阵容 / 准备" : phase == FramePhase.Settlement ? "结算" : "状态不明";

        private static string FrameLine(FrameResult result) => $"{Describe(result.Phase)} · 回合 {result.Round?.ToString() ?? "—"} · "
            + $"读数 {result.Reading?.ToString() ?? "—"} · 已确认 {result.ConfirmedHighest} · +{result.Added} · {result.Reason}";

        private void Trace(string message)
        {
            if (message == lastTrace) return;
            lastTrace = message;
            string line = DateTimeOffset.Now.ToString("MM-dd HH:mm:ss.fff") + "  " + message;
            recent.Enqueue(line);
            while (recent.Count > 160) recent.Dequeue();
            if (tabs.SelectedIndex == 3)
            {
                journal.Text = string.Join(Environment.NewLine, recent);
                journal.ScrollToEnd();
            }
            string path = Path.Combine(data, "diagnostics.log");
            if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                File.WriteAllLines(path, recent);
            else File.AppendAllText(path, line + Environment.NewLine);
        }

        private void Safe(Action action)
        {
            try { action(); }
            catch (Exception error) { Report(error); }
        }

        private void Report(Exception error)
        {
            card.Dismiss();
            try { Trace("异常 · " + error.Message); }
            catch (IOException) { }
            MessageBox.Show(this, error.Message, "卫戍补课", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
