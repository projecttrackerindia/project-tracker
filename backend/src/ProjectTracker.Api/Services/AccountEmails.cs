namespace ProjectTracker.Api.Services;

/// <summary>Emails about someone's account and about closing a workspace. All of them are always sent.</summary>
public static partial class EmailTemplates
{
    private static string Long(DateOnly d) => d.ToString("d MMMM yyyy");

    public static (string Subject, string Html) ConfirmCode(string what, string code) => ($"Your code to {what}", Shell("Please confirm", Yellow, "lock", $"Your code to {what}", "Type it in Project Tracker to go on.",
        Paragraph("Type this code in the app to confirm that it is really you:") + Code(code) + Paragraph(CodeRules),
        "You got this because someone signed in as you asked for it. If it wasn't you, don't share the code: sign in and open Settings, Sign-in & devices, and sign out everywhere else."));

    public static (string Subject, string Html) NewAddressCode(string code) => ("Your code to use this email address", Shell("New address", Lavender, "letter", "Confirm your new address", "Then you sign in with this address.",
        Paragraph("Type this code in the app to use this address for Project Tracker:") + Code(code) + Paragraph(CodeRules),
        "You got this because someone entered this address as their new one. If it wasn't you, ignore this email: nothing changes without the code."));

    /// <summary>The address already has an account. Only its owner learns that, never the person who typed it.</summary>
    public static (string Subject, string Html) AddressInUse() => ("Someone wanted to use this email address", Shell("Already in use", Yellow, "letter", "This address already has an account", "Nothing has changed.",
        Paragraph("Someone wanted to move their Project Tracker account to this address, but it already belongs to an account or an invitation. Nothing has changed. If it was you and you want one account only, write to us and we will help."),
        "You got this because someone entered this address in Project Tracker."));

    public static (string Subject, string Html) AddressChanged(string to, string app) => ("Your sign-in address was changed", Shell("Account changed", Coral, "alert", "Your sign-in address was changed", "If this wasn't you, write to us now.",
        Facts(("New address", to)) + Paragraph("From now on, sign-in emails go to the new address, and this one no longer opens your account. You were signed out on every other device.") + Small("If you did not do this, write to support@projecttracker.in at once."),
        "You got this because this was the address of your account."));

    /// <param name="what">"on", "off" or "codes".</param>
    public static (string Subject, string Html) SecondStepChanged(string what, string app)
    {
        var (title, text) = what switch
        {
            "support" => ("Support removed your second step", "You asked us to, because you lost your phone. Your devices were signed out. Sign in with the code from your email and set up a new second step. If you didn't ask for this, write to support@projecttracker.in at once."),
            "on" => ("Your second step is on", "From now on, signing in also asks for a code from your authenticator app. Your other devices were signed out. Keep your recovery codes somewhere safe: they are the way in if you lose your phone."),
            "off" => ("Your second step is off", "Signing in needs only the code from your email again."),
            _ => ("You have new recovery codes", "The old recovery codes no longer work. Keep the new ones somewhere safe, away from your phone."),
        };
        return (what == "codes" ? "Your second step was changed" : title, Shell("Your account", Lavender, "lock", title, "Wasn't it you? Then act now.", Paragraph(text) +
            Paragraph("If this wasn't you, someone may be in your account. Sign out your other devices, change the password of your mailbox, and write to us.") + Button("Check my devices", app + "/settings/devices"),
            "You got this because the security of your account changed. We always send this one."));
    }

    public static (string Subject, string Html) SecondStepFailed(string app) => ("Someone couldn't finish signing in to your account", Shell("Your account", Coral, "lock", "Several wrong codes at the second step", "Your account was not opened.",
        Paragraph("Someone typed the right code from your email, and then several wrong codes for your authenticator app. Your account was not opened.") +
        Paragraph("If it was you, wait for the next code in the app, or use a recovery code. If it wasn't, someone can read your email: change the password of your mailbox now.") + Button("Check my devices", app + "/settings/devices"),
        "You got this because of what happened at your sign-in. We always send this one."));

    public static (string Subject, string Html) RecoveryCodeUsed(int left, string app) => ("Someone signed in to your account in another way", Shell("Your account", Yellow, "lock", "A recovery code was used", left == 1 ? "One is left." : $"{left} are left.",
        Paragraph($"Someone signed in to your account with one of your recovery codes. {(left == 1 ? "One is left." : $"{left} are left.")} If you have a new phone, set up the second step again.") +
        Paragraph("If this wasn't you, someone has your codes and can read your email: change the password of your mailbox, and write to us.") + Button("Open Sign-in & devices", app + "/settings/devices"),
        "You got this because of what happened at your sign-in. We always send this one."));

    public static (string Subject, string Html) NewDevice(string device, string when, string app) => ($"New sign-in: {device}", Shell("New sign-in", Yellow, "lock", "Someone signed in to your account", device,
        Facts(("Device", device), ("When", when)) + Paragraph("If this was you, there is nothing to do. If not, sign out that device now and tell your admin.") + Button("See your devices", app + "/settings/devices"),
        "You got this because your account was opened in a browser we haven't seen lately."));

    /// <summary>To the people who run the product, about their own way in.</summary>
    public static (string Subject, string Html) OwnerNotice(string title, string text, string url) => (title, Shell("Owner console", Yellow, "lock", title, text,
        Paragraph("If this was you, there is nothing to do. If not, sign out the other devices now and change the password of this mailbox.") + Button("Open the security page", url),
        "You got this because this address runs Project Tracker. We always send this one."));

    public static (string Subject, string Html) ErasureAsked(string name, string workspace, DateOnly answerBy, string app) => ($"{name} asked to be deleted from {workspace}", Shell("Privacy request", Coral, "lock", $"{name} wants their account deleted", $"Please answer by {Long(answerBy)}.",
        Facts(("Person", name), ("Workspace", workspace), ("Answer by", Long(answerBy))) + Paragraph("You see what would go and what stays before you approve. Hand their open tasks to someone else first, if you can.") + Button("Look at the request", app + "/settings/privacy"),
        "You got this because you own this workspace."));

    public static (string Subject, string Html) ErasureApproved(string workspace, DateOnly on, string app) => ("Your account will be deleted soon", Shell("Account deletion", Coral, "lock", $"Your details in {workspace} go on {Long(on)}", "You can still change your mind until then.",
        Paragraph($"{workspace} approved your request. On {Long(on)} we erase your name, email address, phone number and other personal details there. The work you did stays with the company under \"Former member\".") +
        Paragraph("If you are in more than one workspace, your account goes when the last of them has approved. We email you when everything is done.") + Button("Change my mind", app + "/settings/privacy"),
        "You got this because you asked us to delete your account."));

    public static (string Subject, string Html) Erased() => ("Your account is deleted", Shell("Account deletion", Mint, "check", "Your account is deleted", "This is the last email from us.",
        Paragraph("As you asked, we have deleted your Project Tracker account and erased your personal details. Work you did stays with the company it was for, without your name. Messages you wrote stay too, and people may have written your name in theirs.") +
        Paragraph("Encrypted backups made before today still hold the old data. They are deleted by themselves within 30 days, and so is our record of having sent this email.") + Small("You are welcome back any time: just sign up again."),
        "You got this because you asked us to delete your account."));

    public static (string Subject, string Html) WorkspaceClosed(string workspace, DateOnly on, string app, bool reminder = false) => (reminder ? $"{workspace} will be deleted on {Long(on)}" : $"{workspace} is closed",
        Shell(reminder ? "Last reminder" : "Workspace closed", Coral, "alert", reminder ? $"{workspace} will be deleted on {Long(on)}" : $"{workspace} is closed", $"You can open it again until {Long(on)}.",
        Paragraph($"Nobody can work in {workspace} now. On {Long(on)} we delete everything in it for good: projects, tasks, hours, messages and files. Until then an owner can sign in, download everything, or open it again.") +
        Facts(("Workspace", workspace), ("Deleted on", Long(on))) + Button("Download or open again", app + "/"),
        "You got this because you own this workspace."));

    public static (string Subject, string Html) WorkspaceDeleted(string workspace) => ($"{workspace} is deleted", Shell("Workspace deleted", Coral, "check", $"{workspace} is deleted", "It can't be brought back.",
        Paragraph($"The time to change your mind is over, so we deleted {workspace}: projects, tasks, hours, messages, files and the key that locked them. Amounts and dates of past payments stay in our books.") +
        Paragraph("Encrypted backups made before today are deleted by themselves within 30 days."),
        "You got this because you owned this workspace."));
}
