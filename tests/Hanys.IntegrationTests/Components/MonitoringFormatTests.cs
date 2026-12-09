using System.Globalization;
using Hanys.Web.Components.Monitoring;

namespace Hanys.IntegrationTests.Components;

public sealed class MonitoringFormatTests
{
    [Theory]
    [InlineData(1.234, "1.2%")]
    [InlineData(42.6, "43%")]
    [InlineData(null, "—")]
    public void Percent(double? value, string expected) => Assert.Equal(expected, MonitoringFormat.Percent(value));

    [Theory]
    [InlineData(800L, "800 B")]
    [InlineData(1536L, "1.5 KiB")]
    [InlineData(16728838144L, "15.6 GiB")]
    [InlineData(1081101176832L, "1007 GiB")]
    public void Bytes(long bytes, string expected) => Assert.Equal(expected, MonitoringFormat.Bytes(bytes));

    [Theory]
    [InlineData(45L, "45s")]
    [InlineData(725L, "12m 5s")]
    [InlineData(15120L, "4h 12m")]
    [InlineData(273600L, "3d 4h")]
    public void Duration(long seconds, string expected) => Assert.Equal(expected, MonitoringFormat.Duration(seconds));

    [Theory]
    [InlineData(2, "just now")]
    [InlineData(12, "12 s ago")]
    [InlineData(200, "3 min ago")]
    [InlineData(7300, "2 h ago")]
    public void Age(int seconds, string expected) => Assert.Equal(expected, MonitoringFormat.Age(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void Formatting_does_not_depend_on_the_server_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("nl-NL"); // Uses a decimal comma.

            Assert.Equal("1.5%", MonitoringFormat.Percent(1.5));
            Assert.Equal("15.6 GiB", MonitoringFormat.Bytes(16728838144L));
            Assert.Equal("12.5%", MonitoringFormat.Width(12.5));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
