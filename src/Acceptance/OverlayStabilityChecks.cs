using System;
using GuardStudy.Core;

namespace GuardStudy.Desktop
{
    internal static class OverlayStabilityChecks
    {
        internal static void Run(Action<string> pass)
        {
            var overlay = new OverlayStability();
            var ownBattle = new FrameObservation("演练", 1, FramePhase.AutoBattle, 2);
            var corrupt = new FrameObservation("演练", 1, FramePhase.AutoBattle, 19, CounterTrusted: false);
            var noFrame = new FrameObservation("演练", null, FramePhase.Unknown, null, CounterTrusted: false);
            var watching = new FrameObservation("演练", 1, FramePhase.AutoBattle, null, CounterTrusted: false, PracticeAllowed: true);

            overlay.Observe(ownBattle, false, 0);
            overlay.Observe(ownBattle, true, 130);
            overlay.Observe(corrupt, false, 270);
            overlay.Observe(ownBattle, false, 390);
            overlay.Observe(ownBattle, true, 520);
            overlay.Observe(ownBattle, true, 650);
            Expect(overlay.GetReadiness(680, false) == OverlayReadiness.Hidden, "开战短暂识别或不足 320 ms 不显示词卡");
            overlay.Observe(ownBattle, true, 790);
            Expect(overlay.GetReadiness(790, false) == OverlayReadiness.Ready && overlay.ShouldAnimate, "稳定的首个作战窗口滑入一次");
            overlay.MarkPresented();

            overlay.Observe(noFrame, false, 960, waitingForFrame: true);
            Expect(overlay.GetReadiness(960, true) == OverlayReadiness.Waiting, "无新图像帧时暂时保留已显示词卡但禁止答题");
            overlay.Observe(watching, false, 1110);
            overlay.Observe(watching, true, 1250);
            overlay.Observe(watching, true, 1440);
            Expect(overlay.GetReadiness(1440, true) == OverlayReadiness.Ready && !overlay.ShouldAnimate, "同回合观战恢复答题且不再播放动画");
            overlay.MarkPresented();

            Expect(overlay.GetReadiness(2400, true) == OverlayReadiness.Waiting, "长时间没有新帧时冻结题目交互");
            Expect(overlay.GetReadiness(2950, true) == OverlayReadiness.Hidden, "长时间没有新帧后隐藏");
            overlay.Observe(new FrameObservation("演练", 1, FramePhase.AutoBattle, null, Foreground: false), false, 2970);
            Expect(overlay.GetReadiness(2970, true) == OverlayReadiness.Hidden, "失焦直接隐藏");
            overlay.Observe(ownBattle, false, 2990);
            overlay.Observe(ownBattle, true, 3150);
            overlay.Observe(ownBattle, true, 3310);
            Expect(overlay.GetReadiness(3310, false) == OverlayReadiness.Ready && !overlay.ShouldAnimate, "重新稳定出现时同一回合不播放动画");
            overlay.MarkPresented();
            overlay.Observe(corrupt, false, 3330);
            Expect(overlay.GetReadiness(3330, true) == OverlayReadiness.Hidden, "收到实际不确定画面后直接隐藏");
            overlay.Observe(ownBattle, false, 3480);
            overlay.Observe(ownBattle, true, 3640);
            overlay.Observe(ownBattle, true, 3800);
            Expect(overlay.GetReadiness(3800, false) == OverlayReadiness.Hidden, "实际画面异常后延长恢复确认窗口");
            overlay.Observe(ownBattle, true, 4040);
            Expect(overlay.GetReadiness(4040, false) == OverlayReadiness.Ready && !overlay.ShouldAnimate, "重新持续稳定后同回合静默恢复");
            overlay.MarkPresented();
            overlay.Observe(new FrameObservation("演练", 1, FramePhase.Rest, null), false, 4090);
            Expect(overlay.GetReadiness(4090, true) == OverlayReadiness.Hidden, "确认休整时直接隐藏");

            var roundTwo = new FrameObservation("演练", 2, FramePhase.AutoBattle, 0);
            overlay.Observe(roundTwo, false, 4300);
            overlay.Observe(roundTwo, true, 4470);
            overlay.Observe(roundTwo, true, 4630);
            Expect(overlay.GetReadiness(4630, false) == OverlayReadiness.Ready && overlay.ShouldAnimate, "新回合稳定后允许一次滑入");
            pass("开场识别抖动、同回合切入观战、丢帧、失焦、休整及下一回合的词卡状态");
        }

        private static void Expect(bool actual, string description)
        {
            if (!actual) throw new InvalidOperationException(description);
        }
    }
}
