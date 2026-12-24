using System.Text;
using System.Text.RegularExpressions;
using ProjectTracker.Api.Features;

namespace ProjectTracker.Api.Services;

/// <summary>
/// Names of people, workspaces, teams and projects. They end up in email that comes from us, also to people who don't know us yet, so a
/// name can't carry a web address: mail apps turn anything that looks like one into a link.
/// </summary>
public static partial class Names
{
    /// <summary>Marks nobody sees, which can turn text around or make two names look the same.</summary>
    public static bool Hidden(char c, bool longText = false) =>
        c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\u2028' or '\u2029'
        || !longText && c is '\u200B' or '\u200E' or '\u200F' or '\u061C' or '\u2060' or '\uFEFF' or '\u00AD' or '\u180E' or '\u3164' or '\u115F' or '\u1160' or '\uFFA0';

    /// <summary>One line without hidden marks. The two joiners stay where Indian scripts need them, right after one of their letters.</summary>
    public static string Clean(string? name, int max)
    {
        var s = Validation.Clean(name, 10_000, multiline: false);
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (c is not ('\u200C' or '\u200D') || sb.Length > 0 && sb[^1] is >= '\u0900' and <= '\u0DFF') sb.Append(c);
        var t = Spaces().Replace(sb.ToString(), " ").Trim();
        if (t.Length <= max) return t;
        return t[..(char.IsHighSurrogate(t[max - 1]) ? max - 1 : max)].TrimEnd();
    }

    /// <summary>What is wrong with a name, or null. Looked at whole, before it is cut to length.</summary>
    public static string? Problem(string? name)
    {
        var s = Clean(name, 10_000);
        // Wide letters and other dots are read by mail apps as the plain ones.
        try { s = s.Normalize(NormalizationForm.FormKC); } catch (ArgumentException) { return "That name has a letter we can't read. Please type it again."; }
        s = s.Replace('\u3002', '.').Replace('\uFF61', '.').Replace("\u200C", "").Replace("\u200D", "");
        if (s.Contains('@')) return "A name can't have @ in it.";
        if (s.Contains("://") || Www().IsMatch(s) || Scheme().IsMatch(s) || Address().Matches(s).Any(IsAddress)) return "A name can't have a web address in it. Please leave out endings such as .com.";
        return null;
    }

    /// <summary>The answer to a request with a name that can't be used, or null. An empty name is for the caller to judge.</summary>
    public static IResult? Refuse(string? name, string field, string? now = null) =>
        now is not null && Clean(name, 10_000) == now ? null // unchanged, from before this rule
        : Problem(name) is { } why ? Refs.Invalid(field, why) : null;

    /// <summary>For email to someone who may not know the sender. A name from before this rule is replaced, and a long one is cut.</summary>
    public static string ForMail(string? name, string otherwise)
    {
        var s = Clean(name, 60);
        return s.Length == 0 || Problem(name) is not null ? otherwise : s;
    }

    private static bool IsAddress(Match m)
    {
        var labels = m.Groups[1].Value.ToLowerInvariant().Split('.');
        var last = labels[^1];
        var before = labels[..^1];
        if (!Country.Contains(last) && !Endings.Contains(last) && !last.StartsWith("xn--") && !(last[0] >= '\u0900' && IndianEndings.Contains(last))) return false;
        if (m.Groups[2].Value is "/" or ":") return true;
        // Things people really write: B.Tech, M.Com, Pvt.Ltd, ASP.NET, and K.Guru for a person with an initial.
        if (Known.Contains(string.Join('.', labels))) return false;
        if (last is "ltd" or "llc" or "inc" && before[^1] is "pvt" or "p" or "co" or "private" or "corp") return false;
        return !(last.Length > 3 && before.All(l => l.Length == 1));
    }

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"(?<![\p{L}\p{N}])www\d?\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Www();
    [GeneratedRegex(@"(?<![\p{L}\p{N}])(https?|ftp|mailto|javascript|data|tel|upi|whatsapp|tg):\S", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex Scheme();
    // Words with dots between them and no spaces, and the sign after them.
    [GeneratedRegex(@"(?<![\p{L}\p{M}\p{N}.-])([\p{L}\p{N}_-][\p{L}\p{M}\p{N}_-]*(?:\.[\p{L}\p{N}_-][\p{L}\p{M}\p{N}_-]*)+)(?=([/:])?)")] private static partial Regex Address();

    private static readonly HashSet<string> Known = ["b.tech", "m.tech", "b.com", "m.com", "b.sc", "m.sc", "b.ed", "m.ed", "asp.net", "vb.net", "ado.net", "ml.net", "socket.io", "co.op"];

    private static readonly HashSet<string> IndianEndings = ["भारत", "भारतम्", "भारोत", "ভারত", "ভাৰত", "ਭਾਰਤ", "ભારત", "ଭାରତ", "இந்தியா", "భారత్", "ಭಾರತ", "ഭാരതം", "संगठन", "कॉम", "नेट"];

    private static readonly HashSet<string> Country = [.. """
        ac ad ae af ag ai al am ao aq ar as at au aw ax az ba bb bd be bf bg bh bi bj bm bn bo br bs bt bw by bz ca cc cd cf cg ch ci ck cl cm cn co cr cu cv cw cx cy cz
        de dj dk dm do dz ec ee eg er es et eu fi fj fk fm fo fr ga gb gd ge gf gg gh gi gl gm gn gp gq gr gs gt gu gw gy hk hm hn hr ht hu id ie il im in io iq ir is it
        je jm jo jp ke kg kh ki km kn kp kr kw ky kz la lb lc li lk lr ls lt lu lv ly ma mc md me mg mh mk ml mm mn mo mp mq mr ms mt mu mv mw mx my mz na nc ne nf ng ni nl no np nr nu nz
        om pa pe pf pg ph pk pl pm pn pr ps pt pw py qa re ro rs ru rw sa sb sc sd se sg sh si sk sl sm sn so sr ss st su sv sx sy sz tc td tf tg th tj tk tl tm tn to tr tt tv tw tz
        ua ug uk us uy uz va vc ve vg vi vn vu wf ws ye yt za zm zw
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];

    // General endings that are open to everybody. Not the whole list of the world: most brand names in it can't be bought.
    private static readonly HashSet<string> Endings = [.. """
        com net org info biz name pro mobi asia tel xxx jobs travel coop aero museum post cat edu gov mil int arpa example test invalid localhost onion
        academy accountant accountants actor adult agency airforce apartments app archi army art associates attorney auction audio author auto autos baby band bank bar bargains baseball basketball beauty beer best bet
        bid bike bingo bio black blackfriday blog blue boats bond boo book boston bot boutique box broadway broker build builders business buy buzz bzh cab cafe call cam camera camp capital car cards care career careers
        cars casa case cash casino catering center ceo cfd channel charity chat cheap christmas church city claims cleaning click clinic clothing cloud club coach codes coffee college community company compare computer
        condos construction consulting contact contractors cooking cool country coupon coupons courses credit creditcard creditunion cricket cruises cyou dad dance data date dating day deal dealer deals degree delivery democrat dental
        dentist design dev diamonds diet digital direct directory discount diy docs doctor dog domains download earth eco education email energy engineer engineering enterprises equipment esq estate events exchange expert exposed express
        fail faith family fan fans farm fashion fast feedback film final finance financial fish fishing fit fitness flights florist flowers fly foo food football forex forsale forum foundation free fun fund furniture futbol fyi
        gallery game games garden gay gdn gift gifts gives giving glass global gmbh gold golf graphics gratis green gripe grocery group guide guitars guru hair haus health healthcare help hiphop hiv hockey holdings holiday homes horse hospital host hosting hot house how
        icu immo immobilien inc industries ing ink institute insurance insure international investments irish jetzt jewelry juegos kaufen kids kim kitchen kiwi land law lawyer lease legal lgbt life lighting limited limo link live living llc llp loan loans locker lol london lotto love ltd ltda luxe luxury
        maison makeup management map market marketing markets mba media medical meet melbourne meme memorial men menu miami moda moe mom money monster mortgage motorcycles mov movie music navy network new news ngo ninja now nyc observer one ong onl online ooo organic
        page paris partners parts party pay pet pharmacy phd phone photo photography photos physio pics pictures pid pink pizza place play plumbing plus poker porn press prime prof productions promo properties property protection pub qpon quest
        racing radio read realestate realtor realty recipes red rehab reise reisen rent rentals repair report republican rest restaurant review reviews rich rip rocks rodeo room rsvp rugby run
        sale salon save sbs scholarships school science secure security select services sex sexy shoes shop shopping show singles site ski skin smile soccer social software solar solutions soy spa space sport spot srl storage store stream studio study style sucks supplies supply support surf surgery systems
        talk tattoo tax taxi team tech technology tennis theater theatre tickets tienda tips tires today tokyo tools top tours town toys trade trading training tube university uno vacations vana vegas ventures vet viajes video villas vin vip vision vodka vote voting voto voyage
        wang watch watches weather webcam website wed wedding wiki win wine work works world wow wtf xin xyz yachts yoga you zip zone
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)];
}
