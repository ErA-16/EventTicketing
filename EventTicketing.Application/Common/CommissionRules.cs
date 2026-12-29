using System;

namespace EventTicketing.Application.Common
{
    public static class CommissionRules
    {
        public const decimal MinimumPercent = 10m;
        public const decimal MaximumPercent = 50m;

        public static bool IsValidPercent(decimal percent)
        {
            return percent >= MinimumPercent
                && percent <= MaximumPercent
                && Math.Round(percent, 2, MidpointRounding.AwayFromZero) == percent;
        }

        public static (decimal Commission, decimal OrganizerNet) Split(decimal price, decimal percent)
        {
            var commission = Math.Round(price * percent / 100m, 2, MidpointRounding.AwayFromZero);
            return (commission, price - commission);
        }
    }
}
