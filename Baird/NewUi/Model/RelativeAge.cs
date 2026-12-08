using System;

namespace Baird.NewUi.Model
{
    /// <summary>How long ago something was posted, as a viewer says it ("1 week ago"): never an exact date, and worked out when shown.</summary>
    public static class RelativeAge
    {
        /// <summary>"Today" (under a day, or in the future), "Yesterday", "N days/weeks/months/years ago"; null with no date.</summary>
        public static string? Of(DateTimeOffset? published, DateTimeOffset now)
        {
            if (published is not { } p) return null;
            var days = (int)Math.Floor((now - p).TotalDays);
            return days switch
            {
                < 1 => "Today",
                1 => "Yesterday",
                < 7 => $"{days} days ago",
                < 30 => Ago(days / 7, "week"),
                < 365 => Ago(days / 30, "month"),
                _ => Ago(days / 365, "year"),
            };
        }

        private static string Ago(int n, string unit) => n == 1 ? $"1 {unit} ago" : $"{n} {unit}s ago";
    }
}
