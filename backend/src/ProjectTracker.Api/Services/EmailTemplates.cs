using System.Net;
using System.Text.RegularExpressions;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

public sealed record TaskLine(string Title, string Project, string Color, DateOnly? Due, TaskPriority Priority, string Url);
public sealed record DigestSection(string Heading, string Color, IReadOnlyList<TaskLine> Tasks, int More);

/// <summary>
/// Every email the app sends. Outlook on Windows draws email with Word: it ignores padding, width and rounded corners on
/// divs and anything flexible. So the layout is only tables, with colours and spacing on the cells; rounded corners are a
/// bonus elsewhere. The small drawings are table cells too, so they show even where pictures are blocked. Nothing is loaded
/// from the internet. Never put comments, messages, notes, leave reasons or task descriptions in an email.
/// </summary>
public static partial class EmailTemplates
{
    private const string Font = "font-family:'Segoe UI',Arial,Helvetica,sans-serif;";
    private const string Support = "support@projecttracker.in";
    public const string Lavender = "#CDBEFF", Mint = "#8DE5BE", Yellow = "#FFD54A", Coral = "#FF8A65", Pink = "#F7A8D0";
    public static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
    private static string First(string name) => name.Split(' ')[0];
    private static string Day(DateOnly d) => d.ToString("ddd d MMM");

    // ---------- Drawings: # is black, w is white ----------
    private static readonly Dictionary<string, string[]> Drawings = new()
    {
        ["lock"] = ["..####..", ".##..##.", "########", "###ww###", "###ww###", "########"],
        ["party"] = ["#...w....#", "..#....w..", "w....#...w", "...w....#.", ".#....w...", "...#.....w"],
        ["letter"] = ["##########", "#w######w#", "#ww####ww#", "#www##www#", "#wwwwwwww#", "##########"],
        ["list"] = ["##.wwwwwww", "##.wwwwwww", "..........", "##.wwwww..", "##.wwwww..", ".........."],
        ["board"] = ["www.###.ww", "www.###.ww", "....###.ww", "www.......", "www.###...", "www.###..."],
        ["calendar"] = ["###########", "###########", "ww.ww.ww.ww", "...........", "ww.##.ww.ww", "..........."],
        ["chart"] = [".........##", "...ww....##", "...ww.ww.##", "ww.ww.ww.##", "ww.ww.ww.##", "ww.ww.ww.##"],
        ["bubble"] = [".#######.", "#########", "##w#w#w##", "#########", ".#######.", "..##....."],
        ["people"] = ["..##...ww..", "..##...ww..", "...........", ".####.wwww.", "#####.wwwww", "#####.wwwww"],
        ["hours"] = ["########", ".#wwww#.", "..#ww#..", "..#ww#..", ".#wwww#.", "########"],
        ["sun"] = ["#..##..#", "..####..", ".######.", ".######.", "..####..", "#..##..#"],
        ["check"] = [".........#", "........##", "#......##.", "##....##..", ".##..##...", "..####...."],
        ["card"] = ["##########", "##########", "wwwwwwwwww", "##########", "#ww#######", "##########"],
        ["alert"] = ["..##..", "..##..", "..##..", "..##..", "......", "..##.."],
    };

    private static string Drawing(string name)
    {
        static string Cell(char c) => $"""<td width="8" height="8"{(c == '.' ? "" : c == '#' ? " bgcolor=\"#111111\"" : " bgcolor=\"#FFFFFF\"")} style="width:8px;height:8px;font-size:0;line-height:8px"></td>""";
        return "<!--art--><table role=\"presentation\" aria-hidden=\"true\" align=\"right\" cellpadding=\"0\" cellspacing=\"0\" border=\"0\">"
            + string.Concat(Drawings[name].Select(row => "<tr>" + string.Concat(row.Select(Cell)) + "</tr>")) + "</table><!--/art-->";
    }

    // ---------- Pieces ----------
    /// <summary>One row of the white card.</summary>
    public static string Row(string inner, string padding = "0 32px 20px 32px", string style = "", string css = "pt-text") =>
        $"""<tr><td class="pt-pad {css}" style="{Font}padding:{padding};font-size:15px;line-height:23px;color:#333333;{style}">{inner}</td></tr>""";

    public static string Paragraph(string text) => Row(E(text));
    private static string Small(string text) => Row(E(text), "0 32px 24px 32px", "font-size:13px;line-height:20px;color:#5C5C5C;", "pt-soft");
    public static string Heading(string text) => Row(E(text), "6px 32px 10px 32px", "font-size:17px;line-height:24px;font-weight:bold;color:#111111;", "pt-ink");

    /// <summary>A solid table button: the whole area is coloured in Outlook too.</summary>
    public static string Button(string text, string url) => Row(
        $"""<table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr><td class="pt-btn" bgcolor="#111111" align="center" style="background-color:#111111;border-radius:24px;padding:13px 26px;{Font}font-size:15px;line-height:20px;font-weight:bold"><a href="{E(url)}" style="color:#FFFFFF;text-decoration:none;{Font}font-size:15px;font-weight:bold"><span class="pt-btn-text" style="color:#FFFFFF">{E(text)}</span></a></td></tr></table>""", "4px 32px 28px 32px");

    private static string Box(string rows) => Row($"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#F4F4F1" class="pt-box" style="background-color:#F4F4F1;border-radius:14px"><tr><td colspan="2" height="8" style="font-size:0;line-height:8px">&nbsp;</td></tr>{rows}<tr><td colspan="2" height="8" style="font-size:0;line-height:8px">&nbsp;</td></tr></table>""");

    /// <summary>A tinted box with label and value lines.</summary>
    public static string Facts(params (string label, string value)[] facts)
    {
        var rows = string.Concat(facts.Where(f => !string.IsNullOrWhiteSpace(f.value)).Select(f =>
            $"""<tr><td class="pt-soft pt-label" width="108" valign="top" style="{Font}padding:7px 0 7px 18px;font-size:13px;line-height:20px;color:#5C5C5C">{E(f.label)}</td><td class="pt-ink" valign="top" style="{Font}padding:7px 18px 7px 8px;font-size:15px;line-height:20px;color:#111111;font-weight:bold">{E(f.value)}</td></tr>"""));
        return rows.Length == 0 ? "" : Box(rows);
    }

    /// <summary>Numbered things to do, each with one line under it.</summary>
    private static string Steps(params (string title, string text)[] steps) => Box(string.Concat(steps.Select((s, i) =>
        $"""<tr><td width="52" valign="top" style="padding:9px 0 9px 18px"><table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr><td class="pt-num-dot" width="26" height="26" align="center" valign="middle" bgcolor="#111111" style="background-color:#111111;border-radius:13px;{Font}font-size:13px;line-height:26px;font-weight:bold;color:#FFFFFF">{i + 1}</td></tr></table></td><td class="pt-ink" valign="top" style="{Font}padding:9px 18px 9px 8px;font-size:15px;line-height:21px;color:#111111;font-weight:bold">{E(s.title)}<br><span class="pt-soft" style="font-size:13px;line-height:19px;font-weight:normal;color:#5C5C5C">{E(s.text)}</span></td></tr>""")));

    /// <summary>Tasks as a list: a stripe in the project's colour, the title as a link, and the project, date and priority under it.</summary>
    private static string TaskList(IEnumerable<TaskLine> tasks) => Row($"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">{string.Concat(tasks.Select(t =>
        $"""<tr><td width="6" bgcolor="{Hex(t.Color)}" style="background-color:{Hex(t.Color)};font-size:0;line-height:1px;border-radius:3px">&nbsp;</td><td class="pt-ink" style="{Font}padding:3px 0 3px 14px;font-size:15px;line-height:21px;color:#111111;font-weight:bold"><a href="{E(t.Url)}" class="pt-ink" style="color:#111111;text-decoration:none">{E(t.Title)}</a><br><span class="pt-soft" style="font-size:13px;line-height:19px;font-weight:normal;color:#5C5C5C">{E(string.Join(" \u00B7 ", new[] { t.Project, t.Due is { } d ? "due " + Day(d) : "", t.Priority == TaskPriority.High ? "high priority" : "" }.Where(x => x.Length > 0)))}</span></td></tr><tr><td colspan="2" height="12" style="font-size:0;line-height:12px">&nbsp;</td></tr>"""))}</table>""", "0 32px 10px 32px");

    private static string Hex(string c) => Regex.IsMatch(c, "^#[0-9A-Fa-f]{6}$") ? c : Lavender;

    /// <param name="label">What kind of email this is, over the title.</param>
    /// <param name="preview">The line inboxes show after the subject.</param>
    /// <param name="why">Why this person got it.</param>
    public static string Shell(string label, string color, string art, string title, string preview, string body, string why) => $$"""
        <!DOCTYPE html>
        <html lang="en" xmlns="http://www.w3.org/1999/xhtml"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="color-scheme" content="light dark"><meta name="supported-color-schemes" content="light dark"><title>{{E(title)}}</title>
        <style>table,td{border-collapse:separate} a{color:inherit}
        @media (max-width:620px){.pt-card{width:100% !important}.pt-pad{padding-left:22px !important;padding-right:22px !important}.pt-title{font-size:23px !important;line-height:29px !important}.pt-num{font-size:19px !important}.pt-label{width:86px !important} }
        @media (prefers-color-scheme:dark){.pt-bg{background-color:#0E0E0D !important}.pt-card{background-color:#1D1D1B !important}.pt-text{color:#D8D8D4 !important}.pt-ink{color:#F4F4F1 !important}.pt-soft,.pt-soft a{color:#B4B4AE !important}.pt-box{background-color:#2B2B28 !important}.pt-line{background-color:#3A3A36 !important}.pt-cell{border-color:#3A3A36 !important}.pt-btn,.pt-num-dot{background-color:#FFFFFF !important;color:#111111 !important}.pt-btn-text{color:#111111 !important}.pt-bad{color:#FF9E80 !important} }</style></head>
        <body class="pt-bg" bgcolor="#ECECE8" style="margin:0;padding:0;background-color:#ECECE8">
        <div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:#ECECE8">{{E(preview)}}</div>
        <table role="presentation" class="pt-bg" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#ECECE8" style="background-color:#ECECE8"><tr><td align="center" style="padding:28px 12px">
        <table role="presentation" class="pt-card" width="600" cellpadding="0" cellspacing="0" border="0" bgcolor="#FFFFFF" style="width:600px;max-width:600px;background-color:#FFFFFF;border-radius:20px">
        <tr><td class="pt-pad" bgcolor="#111111" style="background-color:#111111;border-radius:20px 20px 0 0;padding:18px 32px">
        <table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr>
        <td width="30" height="30" align="center" valign="middle" bgcolor="#FFFFFF" style="width:30px;height:30px;background-color:#FFFFFF;border-radius:8px;font-family:'Segoe UI Symbol',Arial,sans-serif;font-size:16px;line-height:30px;font-weight:bold;color:#111111"><!--art-->&#10003;<!--/art--></td>
        <td valign="middle" style="{{Font}}padding-left:12px;font-size:16px;line-height:30px;font-weight:bold;color:#FFFFFF">Project Tracker</td>
        </tr></table></td></tr>
        <tr><td class="pt-pad" bgcolor="{{color}}" style="background-color:{{color}};padding:26px 32px 26px 32px"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"><tr>
        <td valign="top" style="{{Font}}font-size:13px;line-height:18px;font-weight:bold;color:#111111">{{E(label)}}</td><td width="96" align="right" valign="top">{{Drawing(art)}}</td></tr>
        <tr><td colspan="2" class="pt-title" style="{{Font}}padding-top:14px;font-size:27px;line-height:34px;font-weight:bold;color:#111111">{{E(title)}}</td></tr></table></td></tr>
        <tr><td height="26" style="font-size:0;line-height:26px">&nbsp;</td></tr>
        {{body}}
        <tr><td class="pt-pad" style="padding:0 32px"><table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"><tr><td class="pt-line" height="1" bgcolor="#E4E4E0" style="background-color:#E4E4E0;font-size:0;line-height:1px">&nbsp;</td></tr></table></td></tr>
        <tr><td class="pt-pad pt-soft" style="{{Font}}padding:16px 32px 26px 32px;font-size:12px;line-height:19px;color:#5C5C5C">{{E(why)}}<!--choices--> Need help? Write to <a href="mailto:{{Support}}" class="pt-soft" style="color:#5C5C5C">{{Support}}</a>.</td></tr>
        </table></td></tr></table></body></html>
        """;

    /// <summary>What each switch is called, in the app and at the foot of an email.</summary>
    public static string TopicName(EmailTopic t) => t switch
    {
        EmailTopic.Tasks => "tasks given to you", EmailTopic.Comments => "comments and mentions", EmailTopic.Projects => "projects",
        EmailTopic.Digest => "your daily list", EmailTopic.Weekly => "the weekly report", _ => "time and leave",
    };

    /// <summary>Adds the links for turning this kind of email off. The ones that are always sent don't have them.</summary>
    public static string WithChoices(string html, EmailTopic topic, string unsubscribe, string app) => html.Replace("<!--choices-->",
        $"""<br><a href="{E(unsubscribe)}" class="pt-soft" style="color:#5C5C5C">Stop emails about {E(TopicName(topic))}</a> &middot; <a href="{E(app)}/settings/emails" class="pt-soft" style="color:#5C5C5C">Choose your emails</a><br>""");

    // ---------- Getting in ----------
    private static string Code(string code) => Row($"""<table role="presentation" class="pt-box" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="#F4F4F1" style="background-color:#F4F4F1;border-radius:14px"><tr><td class="pt-ink" align="center" style="padding:20px 12px;font-family:Consolas,'Courier New',monospace;font-size:38px;line-height:46px;font-weight:bold;color:#111111;letter-spacing:8px">{E(code)}</td></tr></table>""");
    /// <summary>Whether this email carries a code, which decides how it is sent.</summary>
    public static bool HasCode(string html) => html.Contains("letter-spacing:8px\">", StringComparison.Ordinal);
    private const string CodeRules = "It works for 10 minutes and only once. We will never ask you for it by phone, chat or email.";

    // The code is only in the body (erased once sent), never the subject, which is kept with the outbox row.
    public static (string Subject, string Html) LoginCode(string code) => ("Your Project Tracker sign-in code", Shell("Sign in", Lavender, "lock", "Your sign-in code", "Use it within 10 minutes to sign in to Project Tracker.",
        Paragraph("Type this code on the sign-in page:") + Code(code) + Paragraph(CodeRules),
        "You got this because someone asked to sign in with this address. If it wasn't you, ignore this email: nobody can get in without the code."));

    public static (string Subject, string Html) SignUpCode(string code) => ("Your code to create your Project Tracker account", Shell("New account", Mint, "party", "Create your account", "One code, and your workspace is ready.",
        Paragraph("Good to have you here. Type this code to confirm your email address:") + Code(code) + Paragraph(CodeRules) +
        Heading("What happens next") + Steps(("Your workspace opens", "It is private to you until you invite someone."), ("You add a first project", "Or open a sample to look around."), ("You invite your team", $"Free for up to {PlanCatalog.FreeSeats} people. No card needed.")) +
        Small("Already use Project Tracker? This address has no account yet, so you may have signed up with another one."),
        "You got this because someone entered this address on Project Tracker. If it wasn't you, ignore this email: no account is made without the code."));

    public static (string Subject, string Html) JoinCode(string code, string space) => JoinCodeTo(code, Names.ForMail(space, "your team"));
    private static (string Subject, string Html) JoinCodeTo(string code, string workspace) => ("Your code to join your team", Shell("Join your team", Mint, "people", $"Join {workspace}", "Your team is waiting for you.",
        Paragraph($"You have been invited to {workspace}. Type this code to see the invitation:") + Code(code) + Paragraph(CodeRules) +
        Small("Next, add your name so your team knows who joined. There is no password to set."),
        "You got this because someone asked to join with this address. If it wasn't you, ignore this email: nobody can get in without the code."));

    public static (string Subject, string Html) Welcome(string name, string workspace, string app) => ($"{workspace} is ready on Project Tracker", Shell("Welcome", Mint, "party", $"Congratulations, {name}. {workspace} is ready", "Four small steps to get your team going.",
        Paragraph("Your account is made, your workspace is open and you are its owner. Most teams start like this, and it takes about ten minutes:") +
        Steps(("Create a project", "Give it a name, a lead and an end date."), ("Add a task", "Say who does it and by when."), ("Invite your team", "They get an email and join with a code."), ("Log some time", "Start a timer, or type the hours in later.")) +
        Button("Take the first step", app + "/welcome") +
        Small("Stuck, or want to talk it through? Reply to this email and we will help."),
        "You got this because you created a workspace on Project Tracker."));

    public static (string Subject, string Html) Joined(string name, string workspace, string? manager, IReadOnlyList<string> projects, int tasks, string app) => ($"Welcome to {workspace}, {name}", Shell("Welcome", Mint, "people", $"You're in, {name}. Welcome to {workspace}", "Who you work with, and what is waiting for you.",
        Paragraph("Your team can see you now. Here is where you fit in:") +
        Facts(("Your manager", manager ?? ""), (projects.Count == 1 ? "Your project" : "Your projects", projects.Count == 0 ? "None yet. Your team will add you." : string.Join(", ", projects.Take(4)) + (projects.Count > 4 ? $" and {projects.Count - 4} more" : "")),
            ("Your tasks", tasks == 0 ? "" : tasks == 1 ? "1 is waiting for you" : $"{tasks} are waiting for you")) +
        Button("See your work", app + "/welcome") +
        Small("Log your hours as you go, or once a day. Your week goes to your manager for approval at the end of it."),
        $"You got this because you joined {workspace} on Project Tracker."));

    // Goes to people who may never have heard of us or of the sender, so nothing the sender typed is in the subject, and names are checked again.
    public static (string Subject, string Html) Invitation(string inviter, string workspace, string role, string email, string url, bool reminder = false) =>
        InvitationFrom(Names.ForMail(inviter, "Someone"), Names.ForMail(workspace, "their team"), role, email, url, reminder);

    private static (string Subject, string Html) InvitationFrom(string inviter, string workspace, string role, string email, string url, bool reminder) => (
        reminder ? "Your invitation to Project Tracker is still open" : "You are invited to a team on Project Tracker",
        Shell("Invitation", Lavender, "letter", reminder ? $"{First(inviter)} is waiting for you in {workspace}" : $"Join {workspace}", reminder ? "It takes a minute, and there is no password to set." : $"{inviter} invited you to work together on Project Tracker.",
        Paragraph(reminder ? $"{inviter} invited you to {workspace} on Project Tracker a few days ago. The invitation still works." : $"{inviter} invited you to {workspace} on Project Tracker, where the team keeps its projects, tasks, hours and messages.") +
        Facts(("Workspace", workspace), ("Your role", role), ("Sign in with", email)) +
        Button("See the invitation", url) +
        Small("There is no password to set. We email you a code when you sign in."),
        $"You got this because {inviter} entered your email address. If you don't know them, you can ignore it.{(reminder ? " We won't remind you again." : "")}"));

    /// <summary>Once, to someone whose account came over from the earlier product and who hasn't signed in since.</summary>
    public static (string Subject, string Html) Moved(string app) => ("Your Project Tracker account has moved to the new version", Shell("New version", Mint, "party", "Your workspace is ready", "We have rebuilt Project Tracker, and your account came along.",
        Paragraph("Hello,") + Paragraph("You created an account on Project Tracker earlier. We have rebuilt it, and your workspace is ready in the new version.") +
        Paragraph("It now has tasks, timesheets, team chat, leave and a weekly report in one place. It's free for up to 5 people.") +
        Button("Open my workspace", app + "/sign-in") +
        Paragraph("Sign in with this email address. We'll send you a code, so there is no password to remember.") +
        Small("Don't need it any more? Reply \"delete\" and we'll remove your account and data."),
        "You got this because you have an account on Project Tracker. We won't send another reminder."));

    /// <summary>The same for someone in a team that uses the new version already.</summary>
    public static (string Subject, string Html) MovedTeam(string workspace, string email, string app) => MovedTeamTo(Names.ForMail(workspace, "your team"), email, app);
    private static (string Subject, string Html) MovedTeamTo(string workspace, string email, string app) => ("Your team is waiting for you on Project Tracker", Shell("Your team", Mint, "people", $"Your team is waiting for you in {workspace}", "It takes a minute, and there is no password to set.",
        Paragraph($"Your team at {workspace} now works in the new version of Project Tracker: projects, tasks, hours and messages in one place. Your place is ready, you only need to sign in.") +
        Facts(("Workspace", workspace), ("Sign in with", email)) + Button("Sign in", app + "/sign-in") +
        Small("There is no password to set. We email you a code when you sign in."),
        $"You got this because you are in {workspace} on Project Tracker. We won't remind you again."));

    public static (string Subject, string Html) MemberJoined(string name, string workspace, string app) => ($"{name} joined {workspace}", Shell("New in your team", Mint, "people", $"{name} joined {workspace}", "They accepted your invitation.",
        Paragraph($"{First(name)} accepted your invitation and can start now. A first task and a short hello help a new person settle in.") +
        Button("Give them a task", app + "/tasks/new") ,
        "You got this because you invited them."));

    // ---------- Work ----------
    public static (string Subject, string Html) TasksGiven(IReadOnlyList<TaskLine> tasks, IReadOnlyList<string> by, string app)
    {
        const string why = "You got this because a task was given to you.";
        var from = by.Where(b => b.Length > 0).ToList();
        if (tasks is [var t])
            return ($"New task: {t.Title}", Shell("New task for you", Lavender, "list", t.Title, $"{t.Project}{(t.Due is { } d ? $" \u00B7 due {Day(d)}" : "")}",
                Facts(("Project", t.Project), ("Due", t.Due is { } due ? Day(due) : "No date yet"), ("Priority", t.Priority.ToString()), ("From", string.Join(", ", from))) + Button("Open the task", t.Url), why));
        var projects = tasks.Select(x => x.Project).Distinct().ToList();
        var title = projects.Count == 1 ? $"{tasks.Count} new tasks in {projects[0]}" : $"{tasks.Count} new tasks for you";
        return (title, Shell("New tasks for you", Lavender, "list", title, string.Join(", ", tasks.Take(3).Select(x => x.Title)),
            (from.Count > 0 ? Paragraph($"From {string.Join(" and ", from.Take(3))}. Here is the list:") : "") +
            TaskList(tasks.Take(12)) + (tasks.Count > 12 ? Small($"And {tasks.Count - 12} more.") : "") + Button("See all your tasks", app + "/my-work"), why));
    }

    public static (string Subject, string Html) Comments(TaskLine task, IReadOnlyList<string> authors, int count, bool mention)
    {
        var who = authors.Count == 1 ? authors[0] : authors.Count == 2 ? $"{First(authors[0])} and {First(authors[1])}" : $"{First(authors[0])} and {authors.Count - 1} others";
        var did = mention ? "mentioned you on" : count == 1 ? "commented on" : $"left {count} comments on";
        return ($"{who} {did} {task.Title}", Shell(mention ? "You were mentioned" : count == 1 ? "New comment" : "New comments", Pink, "bubble", $"{who} {did} {task.Title}", task.Project,
            Paragraph("For privacy, the words stay in the app.") + Facts(("Project", task.Project), ("Due", task.Due is { } d ? Day(d) : "")) + Button(mention ? "Read and reply" : "Read it", task.Url),
            mention ? "You got this because someone wrote your name in a comment." : "You got this because the task is yours, or you created it."));
    }

    public static (string Subject, string Html) ProjectAdded(string project, string color, string goal, string lead, DateOnly? start, DateOnly? end, string by, bool leads, string url) => (
        leads ? $"You're leading {project}" : $"You're on the {project} project",
        Shell(leads ? "You're the lead" : "Your new project", Hex(color), "board", project, goal.Length > 0 ? goal : $"{by} added you.",
            Paragraph(leads ? $"{by} made you the lead of this project. You can plan it, give out tasks and change its dates." : $"{by} added you to this project. You'll hear from us when a task in it is yours.") +
            Facts(("Goal", goal), ("Lead", leads ? "You" : lead), ("Starts", start is { } s ? Day(s) : ""), ("Ends", end is { } e ? Day(e) : "")) + Button("Open the project", url),
            "You got this because you were added to a project."));

    /// <summary>One email in the morning, on work days, only when something is due.</summary>
    public static (string Subject, string Html) Digest(string name, DateOnly today, IReadOnlyList<DigestSection> sections, string app)
    {
        var all = sections.SelectMany(s => s.Tasks).ToList();
        var counts = string.Join(", ", sections.Select(s => $"{s.Tasks.Count + s.More} {char.ToLowerInvariant(s.Heading[0])}{s.Heading[1..]}"));
        var title = all is [var only] ? $"{sections[0].Heading}: {only.Title}" : $"Your day: {counts}";
        return (title, Shell(Day(today), sections[0].Heading == "Late" ? Coral : Yellow, "calendar", $"Good morning, {name}. {counts}", string.Join(", ", all.Take(3).Select(t => t.Title)),
            string.Concat(sections.Select(s => Heading(s.Heading) + TaskList(s.Tasks) + (s.More > 0 ? Small($"And {s.More} more.") : ""))) +
            Button("Plan my day", app + "/my-work") + Small("If a date no longer makes sense, move it. Your team would rather know."),
            "You got this because you have tasks due. It comes once, on work days, and only when there is something to say."));
    }

    // ---------- Time, leave and everything else that goes with an in-app notification ----------
    public static string Notification(string kind, string title, string body, string url)
    {
        var (label, color, art, factLabel, button) = kind switch
        {
            "approve-leave" => ("Leave request", Yellow, "sun", "Dates", "Review the request"),
            "leave-approved" => ("Leave approved", Mint, "sun", "Dates", "Open leave"),
            "leave-declined" => ("Leave declined", Coral, "sun", "Dates", "Open leave"),
            "approve-timesheet" => ("Timesheet to approve", Yellow, "hours", "Period", "Review the timesheet"),
            "timesheet-approved" => ("Timesheet approved", Mint, "check", "Week", "Open your timesheet"),
            "timesheet-returned" => ("Timesheet sent back", Coral, "hours", "What to do", "Fix and send again"),
            "timesheet-reminder" => ("Reminder", Yellow, "hours", "What to do", "Check my week"),
            "privacy" => ("Privacy request", Coral, "lock", "What to do", "Open settings"),
            _ => ("Update", Lavender, "bubble", "Details", "Open Project Tracker"),
        };
        var why = kind switch
        {
            "approve-leave" or "approve-timesheet" => "You got this because you approve time and leave for this person.",
            "leave-approved" or "leave-declined" => "You got this because you asked for time off.",
            "timesheet-approved" or "timesheet-returned" or "timesheet-reminder" => "You got this because you send a weekly timesheet.",
            "privacy" => "You got this because you own this workspace.",
            _ => "You got this because you are part of this workspace on Project Tracker.",
        };
        return Shell(label, color, art, title, body.Length > 0 ? body : "Open Project Tracker to see it.", Facts((factLabel, body)) + Button(button, url), why);
    }

    // ---------- Billing ----------
    /// <summary>Rupees the Indian way: 1,20,000.</summary>
    public static string Rupees(long paise)
    {
        var whole = (paise / 100).ToString();
        var head = whole.Length > 3 ? Regex.Replace(whole[..^3], @"(?<=\d)(?=(\d\d)+$)", ",") + "," : "";
        return $"\u20B9{head}{(whole.Length > 3 ? whole[^3..] : whole)}{(paise % 100 == 0 ? "" : $".{paise % 100:00}")}";
    }

    public static (string Subject, string Html) Paid(string workspace, string plan, int seats, string period, long paise, DateTimeOffset? through, string app) => ($"Payment received for {workspace}", Shell("Payment received", Mint, "card", $"{Rupees(paise)} received. Thank you", $"Your {plan} plan for {seats} people is active.",
        Facts(("Workspace", workspace), ("Plan", $"{plan}, billed {period}"), ("People", seats.ToString()), ("Amount", Rupees(paise)), ("Paid until", through is { } t ? t.ToOffset(TimeSpan.FromMinutes(330)).ToString("d MMM yyyy") : "")) +
        Button("See plan and payments", app + "/settings/billing"), "You got this because you own this workspace. Billing emails are always sent."));

    public static (string Subject, string Html) PaymentFailed(string workspace, string plan, bool stopped, DateTimeOffset? through, string app) => (
        stopped ? $"The {plan} plan for {workspace} has stopped renewing" : $"We couldn't take the payment for {workspace}",
        Shell("Payment problem", Coral, "alert", stopped ? "Your plan has stopped renewing" : "The payment didn't go through", stopped ? "Choose a plan again to keep it." : "Nothing is lost. The bank may need you to approve it.",
        Paragraph(stopped ? "The payment was tried several times without success, so the plan no longer renews. Your projects, tasks and hours are safe and stay where they are." : "Your bank didn't approve the renewal. It will be tried again over the next few days. Usually the cause is the balance, a limit, or a card that has expired.") +
        Facts(("Workspace", workspace), ("Plan", plan), ("Paid until", through is { } t ? t.ToOffset(TimeSpan.FromMinutes(330)).ToString("d MMM yyyy") : "")) +
        Button(stopped ? "Choose a plan" : "Check the payment", app + "/settings/billing"), "You got this because you own this workspace. Billing emails are always sent."));

    /// <summary>The same content without layout, for text-only readers. Mail filters also trust an email more when it has one.</summary>
    public static string PlainText(string html)
    {
        var t = Regex.Replace(html, "(?s)<head.*?</head>|<div style=\"display:none.*?</div>|<!--art-->.*?<!--/art-->|<!--.*?-->", "");
        t = Regex.Replace(t, "(?s)<a href=\"(?:mailto:)?([^\"]+)\"[^>]*>(.*?)</a>", m => { var text = Regex.Replace(m.Groups[2].Value, "<[^>]+>", ""); return text == m.Groups[1].Value ? text : $"{text}: {m.Groups[1].Value}"; });
        t = Regex.Replace(t, "\\s*\\n\\s*", " ");
        t = Regex.Replace(t, "</t[dh]>\\s*<t([dh])", "  <t$1");
        t = Regex.Replace(t, "</tr>|<br ?/?>", "\n");
        t = WebUtility.HtmlDecode(Regex.Replace(t, "<[^>]+>", "")).Replace('\u00A0', ' ');
        return Regex.Replace(string.Join("\n", t.Split('\n').Select(l => Regex.Replace(l, " {3,}", "  ").Trim())), "\n{3,}", "\n\n").Trim() + "\n";
    }
}
