using EventTicketing.Application.Common;

namespace EventTicketing.Tests.Unit
{
    public sealed class CommissionRulesTests
    {
        [Theory]
        [InlineData("10", true)]
        [InlineData("50", true)]
        [InlineData("10.01", true)]
        [InlineData("49.99", true)]
        [InlineData("25.55", true)]
        [InlineData("0", false)]
        [InlineData("9.99", false)]
        [InlineData("50.01", false)]
        [InlineData("-10", false)]
        [InlineData("10.001", false)]
        [InlineData("12.345", false)]
        [InlineData("100", false)]
        public void IsValidPercent_EnforcesRangeAndPrecision(string percent, bool expected)
        {
            Assert.Equal(expected, CommissionRules.IsValidPercent(decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture)));
        }

        [Fact]
        public void Split_DefaultTenPercent_RoundsHalfAwayFromZeroAndConservesPrice()
        {
            var (commission, organizerNet) = CommissionRules.Split(100m, 10m);

            Assert.Equal(10m, commission);
            Assert.Equal(90m, organizerNet);
        }

        [Theory]
        [InlineData("333.35", "10", "33.34", "300.01")]
        [InlineData("0.01", "10", "0.00", "0.01")]
        [InlineData("0.01", "50", "0.01", "0.00")]
        [InlineData("0.03", "50", "0.02", "0.01")]
        [InlineData("100", "50", "50.00", "50.00")]
        [InlineData("123.45", "17.25", "21.30", "102.15")]
        public void Split_ComputesRoundedCommissionAndRemainder(string price, string percent, string expectedCommission, string expectedNet)
        {
            var (commission, organizerNet) = CommissionRules.Split(
                decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture),
                decimal.Parse(percent, System.Globalization.CultureInfo.InvariantCulture));

            Assert.Equal(decimal.Parse(expectedCommission, System.Globalization.CultureInfo.InvariantCulture), commission);
            Assert.Equal(decimal.Parse(expectedNet, System.Globalization.CultureInfo.InvariantCulture), organizerNet);
            Assert.Equal(decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture), commission + organizerNet);
            Assert.True(commission >= 0m);
            Assert.True(organizerNet >= 0m);
        }
    }
}
