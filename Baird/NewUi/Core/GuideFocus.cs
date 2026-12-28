using System;
using System.Collections.Generic;
using System.Linq;
using Baird.NewUi.Model;

namespace Baird.NewUi.Core
{
    /// <summary>
    /// Where focus is in the guide: a channel row, the lit programme, and the cursor's time (the anchor): ◂ ▸ move it a quarter hour,
    /// ▴ ▾ keep it, and the lit programme is whatever is on at it.
    /// </summary>
    public sealed record GuidePos(int Ch, string ProgId, DateTimeOffset Anchor);

    /// <summary>Each channel's schedule (gap-free, see GuideData), the earliest time shown, and now.</summary>
    public sealed record GuideGrid(IReadOnlyList<IReadOnlyList<Programme>> Channels, DateTimeOffset WindowStart, DateTimeOffset Now);

    public enum GuideMove { Up, Down, Left, Right, PageUp, PageDown }

    /// <summary>Pure focus movement in the guide grid, ported from the prototype (js/focus.js: moveInGuide).</summary>
    public static class GuideFocus
    {
        /// <summary>The programme on at <paramref name="t"/>, else the nearest one (schedules are gap-free, so only at the ends).</summary>
        public static Programme At(IReadOnlyList<Programme> list, DateTimeOffset t) =>
            list.FirstOrDefault(p => p.IsOnAt(t)) ?? (t < list[0].Start ? list[0] : list[^1]);

        public static Programme Lit(GuideGrid grid, GuidePos pos) =>
            grid.Channels[pos.Ch].FirstOrDefault(p => p.Id == pos.ProgId) ?? At(grid.Channels[pos.Ch], pos.Anchor);

        public static GuidePos ToChannel(GuideGrid grid, int ch, DateTimeOffset anchor) => new(ch, At(grid.Channels[ch], anchor).Id, anchor);

        public static GuidePos ToTime(GuideGrid grid, GuidePos pos, DateTimeOffset t) => new(pos.Ch, At(grid.Channels[pos.Ch], t).Id, t);

        public static GuidePos Move(GuideGrid grid, GuidePos pos, GuideMove move, int pageSize = 6)
        {
            var list = grid.Channels[pos.Ch];
            if (move is GuideMove.Left or GuideMove.Right)
            {
                // The cursor is a time: ◂ ▸ move it to the previous or next quarter hour, whatever is on, so it moves the same
                // way every time; what's on at the cursor is lit. Never before the window or past the end of the schedule.
                var t = move == GuideMove.Right ? Floor(pos.Anchor, Step) + Step : Before(pos.Anchor, Step);
                if (t < grid.WindowStart) t = grid.WindowStart;
                if (t == pos.Anchor || list.Count == 0 || t >= list[^1].End) return pos;
                return ToTime(grid, pos, t);
            }
            var delta = move switch { GuideMove.Up => -1, GuideMove.Down => 1, GuideMove.PageUp => -pageSize, _ => pageSize };
            var ch = Math.Clamp(pos.Ch + delta, 0, grid.Channels.Count - 1);
            return ch == pos.Ch ? pos : ToChannel(grid, ch, pos.Anchor);
        }

        /// <summary>How far ◂ ▸ move the cursor.</summary>
        public static readonly TimeSpan Step = TimeSpan.FromMinutes(15);

        /// <summary>The start of the <paramref name="step"/> <paramref name="t"/> is in, on the clock (18:10 → 18:00 for a quarter hour).</summary>
        public static DateTimeOffset Floor(DateTimeOffset t, TimeSpan step)
        {
            var sinceHour = new TimeSpan(0, t.Minute, t.Second) + TimeSpan.FromTicks(t.Ticks % TimeSpan.TicksPerSecond);
            return t - TimeSpan.FromTicks(sinceHour.Ticks % step.Ticks);
        }

        /// <summary>The step boundary before <paramref name="t"/> (18:10 → 18:00, 18:00 → 17:45).</summary>
        public static DateTimeOffset Before(DateTimeOffset t, TimeSpan step) => Floor(t, step) == t ? t - step : Floor(t, step);
    }
}
