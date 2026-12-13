using System.Globalization;
using Kavanii.BackOffice.Api.Infrastructure;
using Kavanii.BackOffice.Api.Marketing;
using Kavanii.BackOffice.Api.Notices;

namespace Kavanii.BackOffice.Tests;

public class AuCultureTests
{
    [Fact]
    public void Tests_run_without_culture_data_like_the_server()
    {
        Assert.Throws<CultureNotFoundException>(() => CultureInfo.GetCultureInfo("en-AU"));
    }

    [Fact]
    public void Formats_dates_and_money_the_Australian_way()
    {
        var when = new DateTime(2026, 12, 13, 14, 30, 0);
        Assert.Equal("13 December 2026", AuCulture.Day(when));
        Assert.Equal("December 2026", AuCulture.Month(when));
        Assert.Equal("13 December 2026", NoticeText.Day(when));
        Assert.Equal("13/12/2026", when.ToString("d", AuCulture.Culture));
        Assert.Equal("Sunday 13 December at 2:30 pm", when.ToString("dddd d MMMM 'at' h:mm tt", AuCulture.Culture));
        Assert.Equal("$1,234.50", 1234.5m.ToString("C", AuCulture.Culture));
        Assert.Equal("-$5.00", (-5m).ToString("C", AuCulture.Culture));
        Assert.Equal("$1,235", 1234.6m.ToString("C0", AuCulture.Culture));
    }

    [Fact]
    public void Slugs_drop_accents_without_culture_data()
    {
        Assert.Equal("ca-deja-lodz-strasse-zurich", WebsitePublisher.Slug("Ça déjà Łódź Straße Zürich"));
    }
}
