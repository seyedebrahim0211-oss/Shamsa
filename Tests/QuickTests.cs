using System.Net;
using Shamsa.Views;
using Shamsa.Services;
using Xunit;

namespace Shamsa.Tests;
public class QuickTests
{
    [Fact]
    public void PanelCanOpenWithoutAnAzan() => Assert.Equal("",QuickPanel.PrayerLine(null));

    [Theory]
    [InlineData("172.15.255.255",false)]
    [InlineData("172.16.0.1",true)]
    [InlineData("172.32.0.1",false)]
    [InlineData("10.20.30.40",true)]
    [InlineData("192.168.3.15",true)]
    [InlineData("8.8.8.8",false)]
    [InlineData("::1",false)]
    public void PrivateAddresses(string host,bool valid)=>Assert.Equal(valid,PhoneSession.Local(IPAddress.Parse(host)));

    [Fact]
    public void TimestampOrder()
    {
        var lines=QuickPanel.ParseLyrics("[00:20][00:01.50]A\n[03:61]B");
        Assert.Equal(2,lines.Length);
        Assert.Equal(1.5,lines[0].At);
        Assert.Equal("A",lines[1].Line);
    }

    [Fact]
    public void CalendarFoldsAndIgnoresInvalidDates()
    {
        var item=Assert.Single(QuickPanel.CalendarEntries("BEGIN:VEVENT\r\nDTSTART;VALUE=DATE:20261219\r\nSUMMARY:First\r\n  event\r\nEND:VEVENT\r\nBEGIN:VEVENT\r\nDTSTART:invalid\r\nSUMMARY:bad\r\nEND:VEVENT"));
        Assert.Equal("First event",item.Title);
        Assert.Equal(new DateTime(2026,12,19),item.At);
    }
}
