using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace GuardStudy.Vision
{
    internal sealed class PlayerSlotEvidence
    {
        internal PlayerSlotEvidence(int slot, string name = null, bool selfMarked = false, bool viewed = false,
            int? independentLeak = null, int? leakRound = null, bool cumulativeLeakConfirmed = false)
        {
            Slot = slot;
            Name = name;
            SelfMarked = selfMarked;
            Viewed = viewed;
            IndependentLeak = independentLeak;
            LeakRound = leakRound;
            CumulativeLeakConfirmed = cumulativeLeakConfirmed;
        }

        internal int Slot { get; }
        internal string Name { get; }
        // An explicit own-player badge. The active camera highlight is a separate signal.
        internal bool SelfMarked { get; }
        internal bool Viewed { get; }
        internal int? IndependentLeak { get; }
        internal int? LeakRound { get; }
        // Set only for the cumulative orange combat leak counter in this row, not remaining enemies or HP.
        internal bool CumulativeLeakConfirmed { get; }
    }

    internal sealed class MultiplayerReading
    {
        internal MultiplayerReading(bool canShow, int? ownLeak, int? ownSlot, bool viewingSelf, string reason)
        {
            CanShow = canShow;
            OwnLeak = ownLeak;
            OwnSlot = ownSlot;
            ViewingSelf = viewingSelf;
            Reason = reason;
        }

        internal bool CanShow { get; }
        internal bool CounterTrusted => OwnLeak.HasValue;
        internal int? OwnLeak { get; }
        internal int? OwnSlot { get; }
        internal bool ViewingSelf { get; }
        internal string Reason { get; }
    }

    internal static class MultiplayerOwnership
    {
        internal static MultiplayerReading Resolve(IReadOnlyList<PlayerSlotEvidence> players, string ownNickname,
            bool confirmedBattle, int? round, int? centerLeak, bool spectating = false)
        {
            bool canShow = confirmedBattle && round is > 0 and <= 999;
            if (!canShow) return Unknown(false, "多人 · 作战期或回合尚未确认");

            if (players == null || players.Count == 0 || players.Count > 4 || players.Any(player => player == null || player.Slot < 0) ||
                players.Select(player => player.Slot).Distinct().Count() != players.Count)
                return Unknown(true, "多人 · 玩家栏位未能区分，待背题仍可继续");

            string nickname = NormalizeNickname(ownNickname);
            var marked = players.Where(player => player.SelfMarked).ToArray();
            var named = nickname == null ? Array.Empty<PlayerSlotEvidence>() : players
                .Where(player => string.Equals(NormalizeNickname(player.Name), nickname, StringComparison.Ordinal)).ToArray();
            if (marked.Length > 1 || named.Length > 1)
                return Unknown(true, "多人 · 本人昵称或本人标记存在多处匹配");

            var own = marked.SingleOrDefault();
            if (own != null)
            {
                string markedName = NormalizeNickname(own.Name);
                if ((named.Length == 1 && named[0].Slot != own.Slot) || (nickname != null && markedName != null && markedName != nickname))
                    return Unknown(true, "多人 · 本人昵称与本人标记指向不同栏位");
            }
            else if (named.Length == 1 && players.All(player => NormalizeNickname(player.Name) != null))
            {
                own = named[0];
            }

            if (own == null) return Unknown(true, "多人 · 待确认本人栏位，只显示已有待背题");

            var viewed = players.Where(player => player.Viewed).ToArray();
            bool viewingSelf = !spectating && viewed.Length == 1 && viewed[0].Slot == own.Slot;
            int? independent = own.CumulativeLeakConfirmed && own.LeakRound == round && ValidLeak(own.IndependentLeak) ? own.IndependentLeak : null;
            int? center = viewingSelf && ValidLeak(centerLeak) ? centerLeak : null;
            if (center.HasValue && independent.HasValue && center != independent)
                return new MultiplayerReading(true, null, own.Slot, viewingSelf, "多人 · 本人栏与当前视角的冲线读数不一致");

            int? leak = independent ?? center;
            string reason = leak.HasValue ? (viewingSelf ? "多人 · 已确认本人累计冲线数" : "观战 · 按本人栏的累计冲线数计账") :
                viewingSelf ? "多人 · 本人累计冲线数待确认" : "观战 · 本人累计冲线数未显示，只继续已有待背题";
            return new MultiplayerReading(true, leak, own.Slot, viewingSelf, reason);
        }

        internal static string NormalizeNickname(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 96 || value.Any(char.IsControl)) return null;
            try { return value.Trim().Normalize(NormalizationForm.FormC); }
            catch (ArgumentException) { return null; }
        }

        private static bool ValidLeak(int? leak) => leak is >= 0 and <= 99;
        private static MultiplayerReading Unknown(bool canShow, string reason) => new MultiplayerReading(canShow, null, null, false, reason);
    }
}
