using System.Security.Cryptography;
using System.Text;
using ProjectTracker.Api.Domain;
using ProjectTracker.Api.Security;
using ProjectTracker.Api.Services;

namespace ProjectTracker.Tests;

public class CryptoTests
{
    [Fact]
    public void Seal_then_open_round_trips()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var aad = Encoding.UTF8.GetBytes("workspace-a");
        var box = AesGcmBox.Seal(key, Encoding.UTF8.GetBytes("Salary talk on Friday"), aad);
        Assert.Equal("Salary talk on Friday", Encoding.UTF8.GetString(AesGcmBox.Open(key, box, aad)));
    }

    [Fact]
    public void Tampered_ciphertext_is_rejected()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var aad = Encoding.UTF8.GetBytes("workspace-a");
        var box = AesGcmBox.Seal(key, Encoding.UTF8.GetBytes("hello"), aad);
        box[^1] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => AesGcmBox.Open(key, box, aad));
    }

    [Fact]
    public void Ciphertext_moved_to_another_workspace_is_rejected()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var box = AesGcmBox.Seal(key, Encoding.UTF8.GetBytes("hello"), Encoding.UTF8.GetBytes("workspace-a"));
        Assert.ThrowsAny<CryptographicException>(() => AesGcmBox.Open(key, box, Encoding.UTF8.GetBytes("workspace-b")));
    }

    [Fact]
    public void Same_text_encrypts_differently_each_time()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var a = AesGcmBox.Seal(key, Encoding.UTF8.GetBytes("same"), []);
        var b = AesGcmBox.Seal(key, Encoding.UTF8.GetBytes("same"), []);
        Assert.NotEqual(a, b);
    }
}

public class CalendarTests
{
    [Theory]
    [InlineData("2026-12-01", "2026-11-30")] // Tuesday -> Monday
    [InlineData("2026-12-21", "2026-12-21")] // Monday stays
    [InlineData("2026-12-27", "2026-12-21")] // Sunday belongs to the week before
    public void Week_starts_on_Monday(string day, string monday) =>
        Assert.Equal(DateOnly.Parse(monday), WorkCalendar.WeekStart(DateOnly.Parse(day)));

    [Fact]
    public void Weekends_are_not_work_days_by_default()
    {
        var ws = new Workspace { Name = "x" };
        Assert.True(WorkCalendar.IsWorkDay(ws, new DateOnly(2026, 12, 18)));  // Friday
        Assert.False(WorkCalendar.IsWorkDay(ws, new DateOnly(2026, 12, 19))); // Saturday
    }

    [Theory]
    [InlineData(LeaveType.Leave, 1)]
    [InlineData(LeaveType.Sick, 1)]
    [InlineData(LeaveType.HalfDay, 0.5)]
    [InlineData(LeaveType.WorkFromHome, 0)]
    public void Leave_types_reduce_the_target_fairly(LeaveType type, double fraction) =>
        Assert.Equal((decimal)fraction, HoursCalculator.AwayFraction(type));
}

public class OrgChartTests
{
    private static (Member owner, Member lead, Member dev, List<Member> all) Team()
    {
        var owner = new Member { Role = MemberRole.Owner };
        var lead = new Member { Role = MemberRole.Lead, ReportsToMemberId = owner.Id };
        var dev = new Member { ReportsToMemberId = lead.Id };
        return (owner, lead, dev, [owner, lead, dev]);
    }

    [Fact]
    public void Below_finds_direct_and_indirect_reports()
    {
        var (owner, lead, dev, all) = Team();
        var below = OrgChart.Below(all, owner.Id);
        Assert.Equal(2, below.Count);
        Assert.Contains(lead.Id, below);
        Assert.Contains(dev.Id, below);
        Assert.Equal([dev.Id], OrgChart.Below(all, lead.Id));
        Assert.Empty(OrgChart.Below(all, dev.Id));
    }

    [Fact]
    public void Reporting_loops_are_refused()
    {
        var (owner, _, dev, all) = Team();
        Assert.True(OrgChart.WouldLoop(all, owner.Id, dev.Id)); // owner can't report to their own report
        Assert.True(OrgChart.WouldLoop(all, dev.Id, dev.Id));
        Assert.False(OrgChart.WouldLoop(all, dev.Id, owner.Id));
    }

    [Fact]
    public void Hours_privacy_follows_the_setting()
    {
        var (owner, lead, dev, all) = Team();
        var peer = new Member { ReportsToMemberId = owner.Id };
        all.Add(peer);
        var ws = new Workspace { Name = "x", HoursVisibility = HoursVisibility.ManagersSeeTeam };
        Assert.True(HoursPrivacy.CanSee(ws, lead, dev, all));   // manager sees their team
        Assert.False(HoursPrivacy.CanSee(ws, peer, dev, all));  // a peer does not
        Assert.True(HoursPrivacy.CanSee(ws, dev, dev, all));    // everyone sees their own
        ws.HoursVisibility = HoursVisibility.AdminsOnly;
        Assert.False(HoursPrivacy.CanSee(ws, lead, dev, all));
        Assert.True(HoursPrivacy.CanSee(ws, owner, dev, all));
    }
}

public class FestivalTests
{
    [Fact]
    public void Regional_festivals_are_limited_to_their_states()
    {
        Assert.Contains("KL", FestivalCatalog.Find("onam")!.StateCodes);
        Assert.Contains("TN", FestivalCatalog.Find("pongal")!.StateCodes);
        Assert.Empty(FestivalCatalog.Find("diwali")!.StateCodes); // nationwide
    }

    [Fact]
    public void Every_festival_has_a_greeting_and_colours()
    {
        Assert.All(FestivalCatalog.All, f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Name));
            Assert.StartsWith("#", f.Background);
        });
    }
}

public class CsvTests
{
    [Fact]
    public void Formulas_are_defused_in_exports()
    {
        Assert.Equal("\"'=HYPERLINK(1)\"", ProjectTracker.Api.Features.Csv.Cell("=HYPERLINK(1)"));
        Assert.Equal("\"say \"\"hi\"\"\"", ProjectTracker.Api.Features.Csv.Cell("say \"hi\""));
    }

    [Fact]
    public void Quoted_commas_and_new_lines_parse_correctly()
    {
        var rows = ProjectTracker.Api.Features.Csv.Parse("Title,Email\r\n\"Fix login, again\",a@b.in\n\"Two\nlines\",\n").ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal("Fix login, again", rows[1][0]);
        Assert.Equal("Two\nlines", rows[2][0]);
    }
}
