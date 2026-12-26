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

    /// <summary>Outlook on Windows ignores spacing and colour on divs, so an email may use them only for the hidden preview line. Set EMAIL_PREVIEWS to a folder to save every email.</summary>
    [Fact]
    public void Emails_are_built_from_tables_and_escape_what_people_typed()
    {
        const string app = "https://app.projecttracker.in";
        var people = new List<PersonWeek> { new(Guid.NewGuid(), "Ananya Rao", 38.5m, 40, 6, 0, false, "Approved"), new(Guid.NewGuid(), "Karan <b>Mehta", 47, 40, 4, 2, true, "Submitted") };
        var report = new WeeklyReport(Guid.NewGuid(), "Acme & Sons", new DateOnly(2026, 12, 21), 85.5m, 80, 10, 7, 2, 3, people,
            [new("Offline cart sync", "Karan Mehta", new DateOnly(2026, 12, 29)), new("Payment retry rules for failed UPI payments", "Ananya Rao", new DateOnly(2026, 12, 31))], ["10 tasks were finished, 3 more than last week.", "2 are overdue."]);
        const string bad = "<script>alert(1)</script> Offline cart sync";
        var day = new DateOnly(2026, 12, 29);
        TaskLine Line(string title, string project = "Mobile app", string color = "#CDBEFF", int plus = 0, TaskPriority p = TaskPriority.Normal) => new(title, project, color, day.AddDays(plus), p, app + "/tasks/1");
        var mails = new Dictionary<string, (string Subject, string Html)>
        {
            ["01-sign-in-code"] = EmailTemplates.LoginCode("640042"),
            ["02-sign-up-code"] = EmailTemplates.SignUpCode("640042"),
            ["03-join-code"] = EmailTemplates.JoinCode("640042", "Acme & Sons"),
            ["04-welcome"] = EmailTemplates.Welcome("Prasanna", "Acme & Sons", app),
            ["05-joined"] = EmailTemplates.Joined("Meera", "Acme & Sons", "Ananya Rao", ["Website launch", "Mobile app"], 3, app),
            ["05b-moved"] = EmailTemplates.Moved(app), ["05c-moved-team"] = EmailTemplates.MovedTeam("Acme & Sons", "meera@acme.in", app),
            ["06-member-joined"] = EmailTemplates.MemberJoined("Meera Nair", "Acme & Sons", app),
            ["07-invitation"] = EmailTemplates.Invitation("Ananya Rao", "Acme & Sons", "Member", "karan@acme.in", app + "/sign-in?email=karan%40acme.in"),
            ["08-invitation-reminder"] = EmailTemplates.Invitation("Ananya Rao", "Acme & Sons", "Member", "karan@acme.in", app + "/sign-in?email=karan%40acme.in", reminder: true),
            ["09-project"] = EmailTemplates.ProjectAdded("Website launch", "#8DE5BE", "Sell online before Pongal", "Ananya Rao", day, day.AddDays(20), "Ananya Rao", false, app + "/board"),
            ["10-project-lead"] = EmailTemplates.ProjectAdded("Website launch", "#F7A8D0", "", "Karan Mehta", null, day, "Ananya Rao", true, app + "/board"),
            ["11-new-task"] = EmailTemplates.TasksGiven([Line(bad, p: TaskPriority.High)], ["Ananya Rao"], app),
            ["12-new-tasks"] = EmailTemplates.TasksGiven([Line("Build the contact form"), Line("Payment retry rules for failed UPI payments, with a clear message for the customer", "Website launch", "#FFD54A", 3, TaskPriority.High), Line("Test on phones", "Website launch", "#FFD54A", 9)], ["Ananya Rao", "Karan Mehta"], app),
            ["13-comment"] = EmailTemplates.Comments(Line("Build the contact form"), ["Karan Mehta", "Ananya Rao"], 3, false),
            ["14-mention"] = EmailTemplates.Comments(Line("Build the contact form"), ["Karan Mehta"], 1, true),
            ["15-daily-list"] = EmailTemplates.Digest("Meera", day, [new("Late", EmailTemplates.Coral, [Line("Write the homepage text", plus: -3)], 2), new("Due today", EmailTemplates.Yellow, [Line("Build the contact form", p: TaskPriority.High), Line("Call the printer", "Website launch", "#FFD54A")], 0), new("Due tomorrow", EmailTemplates.Lavender, [Line("Test on phones", plus: 1)], 0)], app),
            ["16-paid"] = EmailTemplates.Paid("Acme & Sons", "Team", 12, "yearly", 3382000, new DateTimeOffset(2027, 12, 23, 0, 0, 0, TimeSpan.Zero), app),
            ["17-payment-failed"] = EmailTemplates.PaymentFailed("Acme & Sons", "Team", false, new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero), app),
            ["18-plan-stopped"] = EmailTemplates.PaymentFailed("Acme & Sons", "Team", true, new DateTimeOffset(2026, 12, 27, 0, 0, 0, TimeSpan.Zero), app),
            ["19-leave-request"] = ("", EmailTemplates.Notification("approve-leave", "Karan Mehta asked for time off", "Mon 4 Jan \u2013 Wed 6 Jan", app + "/leave")),
            ["20-leave-approved"] = ("", EmailTemplates.Notification("leave-approved", "Your time off on 4 Jan is approved", "Mon 4 Jan", app + "/leave")),
            ["21-leave-declined"] = ("", EmailTemplates.Notification("leave-declined", "Your time off on 4 Jan was declined", "Mon 4 Jan. There is a note for you in the app.", app + "/leave")),
            ["22-timesheet-to-approve"] = ("", EmailTemplates.Notification("approve-timesheet", "Karan Mehta sent their timesheet", "Week of 21 Dec", app + "/time")),
            ["23-timesheet-approved"] = ("", EmailTemplates.Notification("timesheet-approved", "Your timesheet for 21 Dec is approved", "21 Dec to 27 Dec", app + "/my-work")),
            ["24-timesheet-returned"] = ("", EmailTemplates.Notification("timesheet-returned", "Your timesheet for 21 Dec was sent back", "Read the note in the app, fix your week and send it again.", app + "/my-work")),
            ["25-timesheet-reminder"] = ("", EmailTemplates.Notification("timesheet-reminder", "Your timesheet is due at 4:00 PM", "Check your week and send it.", app + "/my-work")),
            ["26-privacy"] = ("", EmailTemplates.Notification("privacy", "A team member asked to delete their data", "Please act on it within 30 days.", app + "/settings")),
            ["27-weekly-report"] = ("", WeeklyReportService.RenderHtml(report, app)),
        };
        // The ones a person can turn off carry the links for it, as when they are really sent.
        var all = mails.ToDictionary(m => m.Key, m => string.CompareOrdinal(m.Key, "09") >= 0 && !m.Key.Contains("pa") && !m.Key.Contains("plan") && !m.Key.Contains("privacy")
            ? EmailTemplates.WithChoices(m.Value.Html, EmailTopic.Tasks, app + "/unsubscribe?t=abc", app) : m.Value.Html);
        Assert.Equal(mails.Values.Count(m => m.Subject.Length > 0), mails.Values.Where(m => m.Subject.Length > 0).Select(m => m.Subject).Distinct().Count());
        Assert.All(mails.Values, m => Assert.DoesNotContain("640042", m.Subject));
        Assert.All(new[] { "01-sign-in-code", "02-sign-up-code", "03-join-code" }, k => { Assert.Contains("code", mails[k].Subject); Assert.Matches("letter-spacing:8px\">640042<", mails[k].Html); });
        Assert.Contains("create your Project Tracker account", mails["02-sign-up-code"].Subject);
        Assert.Contains("\u20B933,820", EmailTemplates.PlainText(all["16-paid"]));
        Assert.Equal("\u20B91,20,00,500.50", EmailTemplates.Rupees(1200050050));
        var folder = Environment.GetEnvironmentVariable("EMAIL_PREVIEWS");
        foreach (var (name, html) in all)
        {
            Assert.DoesNotContain("<script", html); Assert.DoesNotContain("<b>", html);
            Assert.DoesNotContain("linear-gradient", html); Assert.DoesNotContain("<img", html);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "<div")); // the preview line
            Assert.Contains("support@projecttracker.in", html);
            var text = EmailTemplates.PlainText(html);
            Assert.DoesNotContain("style=", text); Assert.DoesNotContain("&nbsp;", text);
            Assert.DoesNotContain("<!--", text);
            if (folder is not null) { File.WriteAllText(Path.Combine(folder, name + ".html"), html); File.WriteAllText(Path.Combine(folder, name + ".txt"), text); }
        }
        Assert.Contains("640042", EmailTemplates.PlainText(all["01-sign-in-code"]));
        Assert.Contains(app + "/tasks/1", EmailTemplates.PlainText(all["11-new-task"]));
    }
}

public class HeadlineTests
{
    [Theory]
    [InlineData(2, 3, 9, 1, null, 0, 160, 23, "2 tasks and 3 projects are late.", "/tasks?overdue=1")]
    [InlineData(1, 0, 9, 1, "Asha", 10, 160, 23, "1 task is late.", "/tasks?overdue=1")]
    [InlineData(0, 7, 30, 0, null, 0, 160, 23, "7 projects are past their finish dates.", "/projects?show=late")]
    [InlineData(0, 0, 9, 0, "Asha", 50, 160, 23, "Nothing is late, but Asha has too much.", null)]
    [InlineData(0, 0, 9, 3, null, 0, 160, 24, "No hours logged this week.", "/time")] // Thursday
    [InlineData(0, 0, 9, 3, null, 0, 160, 23, "3 tasks due this week.", "/tasks?dueThisWeek=1")] // Wednesday
    [InlineData(0, 0, 9, 0, null, 0, 0, 24, "Nothing is late or due this week.", null)] // everyone is away
    [InlineData(0, 0, 0, 0, null, 0, 160, 24, "Ready when you are.", null)]
    public void Home_says_the_most_important_true_thing(int tasks, int projects, int all, int due, string? busy, int logged, int expected, int day, string text, string? link)
    {
        var h = ProjectTracker.Api.Features.InsightEndpoints.Headline(tasks, projects, all, due, busy, logged, expected, new DateOnly(2026, 12, day));
        Assert.Equal(text, h.Text); Assert.Equal(link, h.Link);
    }
}
