using System;
using System.IO;
using GuardStudy.Vision;

namespace GuardStudy.Desktop
{
    internal static class MultiplayerOwnershipChecks
    {
        internal static void Run(Action<string> pass)
        {
            const string me = "博士甲#1234", ally = "博士乙#2345";
            var ownViewed = new[] { new PlayerSlotEvidence(0, me, viewed: true), new PlayerSlotEvidence(1, ally) };
            var result = MultiplayerOwnership.Resolve(ownViewed, me, true, 3, 4);
            Check(result.CanShow && result.CounterTrusted && result.OwnLeak == 4 && result.ViewingSelf, "本人昵称和本人视角都明确时接收中央读数");

            var allyViewed = new[] { new PlayerSlotEvidence(0, me), new PlayerSlotEvidence(1, ally, viewed: true) };
            result = MultiplayerOwnership.Resolve(allyViewed, me, true, 3, 9, spectating: true);
            Check(result.CanShow && !result.CounterTrusted && !result.ViewingSelf && result.OwnLeak == null, "观战时中央队友漏怪不能入账，仍可答原有题");
            result = MultiplayerOwnership.Resolve(ownViewed, me, true, 3, 9, spectating: true);
            Check(result.CanShow && !result.CounterTrusted, "已确认观战时，单个视角高亮不能让中心读数入账");

            var independentlyExposed = new[]
            {
                new PlayerSlotEvidence(0, me, independentLeak: 2, leakRound: 3, cumulativeLeakConfirmed: true),
                new PlayerSlotEvidence(1, ally, viewed: true, independentLeak: 9, leakRound: 3, cumulativeLeakConfirmed: true)
            };
            result = MultiplayerOwnership.Resolve(independentlyExposed, me, true, 3, 9, spectating: true);
            Check(result.CanShow && result.OwnLeak == 2 && result.OwnSlot == 0 && !result.ViewingSelf, "观战时只接收本人栏已确认的同回合累计漏怪数");
            result = MultiplayerOwnership.Resolve(independentlyExposed, me, true, 4, 9, spectating: true);
            Check(result.CanShow && !result.CounterTrusted, "不能复用上一回合的本人读数");

            var onlyRemaining = new[]
            {
                new PlayerSlotEvidence(0, me, independentLeak: 2, leakRound: 3), new PlayerSlotEvidence(1, ally, viewed: true)
            };
            Check(!MultiplayerOwnership.Resolve(onlyRemaining, me, true, 3, 9).CounterTrusted, "未经确认的剩余敌人或生命值不能当漏怪读数");
            pass("多人和观战账本使用本人视角或独立本人累计冲线栏，拒绝队友读数、跨回合旧值和联防剩余敌人");

            var conflicting = new[] { new PlayerSlotEvidence(0, me, viewed: true), new PlayerSlotEvidence(1, ally, selfMarked: true) };
            Check(!MultiplayerOwnership.Resolve(conflicting, me, true, 3, 4).CounterTrusted, "本人昵称与本人标记矛盾时暂停计账");
            var ambiguous = new[] { new PlayerSlotEvidence(0, me, viewed: true), new PlayerSlotEvidence(1, me) };
            Check(!MultiplayerOwnership.Resolve(ambiguous, me, true, 3, 4).CounterTrusted, "可见重复昵称不入账");
            var unknownPlayer = new[] { new PlayerSlotEvidence(0, me, viewed: true), new PlayerSlotEvidence(1) };
            Check(!MultiplayerOwnership.Resolve(unknownPlayer, me, true, 3, 4).CounterTrusted, "OCR 未区分其他可见栏位时不能声称昵称唯一");
            var unknownSlot = new[] { new PlayerSlotEvidence(-1, me, selfMarked: true, viewed: true) };
            Check(!MultiplayerOwnership.Resolve(unknownSlot, me, true, 3, 4).CounterTrusted, "未分配栏位的本人证据没有作用范围");
            var nativeOwn = new[] { new PlayerSlotEvidence(0, selfMarked: true, viewed: true), new PlayerSlotEvidence(1) };
            Check(MultiplayerOwnership.Resolve(nativeOwn, null, true, 3, 0).OwnLeak == 0, "唯一的游戏本人标志可确认本人，空栏零值可以明确送入账本");
            Check(!MultiplayerOwnership.Resolve(new[] { new PlayerSlotEvidence(0, viewed: true) }, null, true, 3, 9).CounterTrusted,
                "单独可见的栏位和视角高亮都不能作为本人标志");
            Check(!MultiplayerOwnership.Resolve(ownViewed, "博士甲", true, 3, 4).CounterTrusted, "昵称必须完整匹配而非前缀" );
            Check(!MultiplayerOwnership.Resolve(ownViewed, me, false, 3, 4).CanShow, "休整期隐藏词卡");
            Check(!MultiplayerOwnership.Resolve(ownViewed, me, true, null, 4).CanShow, "无法确认回合时隐藏词卡");
            pass("多人归属拒绝重复昵称、近似昵称、OCR 不明和本人标志冲突；状态不明时保持隐藏");
        }

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidDataException(description);
        }
    }
}
