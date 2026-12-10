using System.Globalization;
using Xunit.Sdk;

namespace Switcher.Tests.Core;

public class HarnessTests
{
    // what tests\Golden\Harness\export.ps1 produces with PowerShell, built here by hand
    private static object Sample(int count) => new
    {
        text = "Đề án \"A\" <b> & 'c' \\ d",
        count,
        size = 5000000000L,
        ratio = 0.5,
        yes = true,
        nothing = (string?)null,
        one = new[] { "only" },
        none = Array.Empty<string>(),
        rows = new[] { new { name = "a", at = "2026-12-10T04:22:24Z" }, new { name = "b", at = "1970-01-01T00:00:00Z" } },
    };

    [Fact]
    public void HarnessRoundTrip()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("vi-VN");
        try
        {
            ParityAssert.Golden("Harness", "sample", Sample(3));

            var changed = Assert.Throws<FailException>(() => ParityAssert.Golden("Harness", "sample", Sample(4)));
            Assert.Contains("$.count", changed.Message);
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }
}
