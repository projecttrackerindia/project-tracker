namespace ProjectTracker.Api.Services;

/// <param name="Check">Its date isn't the same every year: it follows the moon or a notice, and can still move.</param>
public sealed record ListedHoliday(string Name, DateOnly Date, bool Check, string? FestivalKey = null);

/// <summary>
/// Government holiday lists to pick from. Every date here was printed alike in two places on 23 December 2026 (named with each list).
/// States whose list wasn't out yet, or where the places disagreed, are missing on purpose: never fill one in from memory.
/// New lists come out from October on for the next year.
/// </summary>
public static class HolidayLists
{
    public sealed record List(string Code, string Name, int Year, string Source, ListedHoliday[] Days);

    /// <summary>Festivals with a look of their own that the whole country knows: Christmas every year, the others from the central list of that year.</summary>
    public static IEnumerable<ListedHoliday> Festivals(DateOnly from, DateOnly to) =>
        All.Where(l => l.Code == "IN").SelectMany(l => l.Days).Where(d => d.FestivalKey is not null and not "christmas")
            .Concat(Enumerable.Range(from.Year, to.Year - from.Year + 1).Select(y => new ListedHoliday("Christmas", new(y, 12, 25), false, "christmas")))
            .Where(d => d.Date >= from && d.Date <= to);

    private static ListedHoliday F(int m, int d, string name, string? theme = null) => new(name, new(2027, m, d), false, theme);
    private static ListedHoliday C(int m, int d, string name, string? theme = null) => new(name, new(2027, m, d), true, theme);

    public static readonly List[] All =
    [
        // staffnews.in and beincareer.com, both from the DoPT order for Delhi offices.
        new("IN", "Central government (Delhi)", 2027, "Department of Personnel and Training, list for 2027",
        [
            F(1, 26, "Republic Day"), C(3, 10, "Id-ul-Fitr", "eid"), C(3, 23, "Holi", "holi"), C(3, 26, "Good Friday"), C(4, 15, "Ram Navami"), C(4, 19, "Mahavir Jayanti"), C(5, 17, "Id-ul-Zuha (Bakrid)", "eid"),
            C(5, 20, "Buddha Purnima"), C(6, 16, "Muharram"), F(8, 15, "Independence Day"), C(8, 15, "Milad-un-Nabi"), C(8, 25, "Janmashtami"), F(10, 2, "Gandhi Jayanti"), C(10, 9, "Dussehra"),
            C(10, 29, "Diwali", "diwali"), C(11, 14, "Guru Nanak Jayanti"), F(12, 25, "Christmas", "christmas"),
        ]),
        // beincareer.com and officeholidays.com, from G.O.Rt.No.2231.
        new("AP", "Andhra Pradesh", 2027, "Andhra Pradesh general holidays 2027, G.O.Rt.No.2231",
        [
            C(1, 14, "Bhogi"), C(1, 15, "Makara Sankranti"), C(1, 16, "Kanuma"), F(1, 26, "Republic Day"), C(3, 6, "Maha Shivaratri"), C(3, 10, "Ramzan (Eid-ul-Fitr)", "eid"), C(3, 22, "Holi", "holi"), C(3, 26, "Good Friday"),
            F(4, 5, "Babu Jagjivan Ram Jayanti"), C(4, 7, "Ugadi", "ugadi"), F(4, 14, "Dr. B.R. Ambedkar Jayanti"), C(4, 15, "Sri Rama Navami"), C(5, 17, "Bakrid", "eid"), C(6, 16, "Muharram"), C(8, 13, "Varalakshmi Vratam"),
            F(8, 15, "Independence Day"), C(8, 15, "Milad-un-Nabi"), C(8, 24, "Sri Krishna Ashtami"), C(9, 4, "Vinayaka Chavithi", "ganesh"), F(10, 2, "Gandhi Jayanti"), C(10, 7, "Durgashtami"), C(10, 9, "Vijaya Dasami"),
            C(10, 29, "Deepavali", "diwali"), F(12, 25, "Christmas", "christmas"),
        ]),
        // sarkarijobs.com and officeholidays.com, from DPAR 12 HHL 2026.
        new("KA", "Karnataka", 2027, "Karnataka general holidays 2027, DPAR 12 HHL 2026",
        [
            C(1, 15, "Makara Sankranti"), F(1, 26, "Republic Day"), C(3, 6, "Maha Shivaratri"), C(3, 10, "Khutub-e-Ramzan", "eid"), C(3, 26, "Good Friday"), C(4, 7, "Ugadi", "ugadi"), F(4, 14, "Dr. B.R. Ambedkar Jayanti"),
            F(5, 1, "May Day"), C(5, 17, "Bakrid", "eid"), C(6, 16, "Last day of Muharram"), C(9, 4, "Varasiddhi Vinayaka Vrata", "ganesh"), C(9, 29, "Mahalaya Amavasya"), F(10, 2, "Gandhi Jayanti"),
            C(10, 15, "Maharshi Valmiki Jayanti"), C(10, 28, "Naraka Chaturdashi"), C(10, 30, "Deepavali", "diwali"), F(11, 1, "Kannada Rajyotsava"), C(11, 16, "Kanakadasa Jayanti"),
        ]),
        // sarkarijobs.com and officeholidays.com, from G.O.(P) No.22/2026/GAD.
        new("KL", "Kerala", 2027, "Kerala public holidays 2027, G.O.(P) No.22/2026/GAD",
        [
            C(1, 2, "Mannam Jayanthi"), F(1, 26, "Republic Day"), C(3, 6, "Maha Shivaratri"), C(3, 10, "Id-ul-Fitr", "eid"), C(3, 25, "Maundy Thursday"), C(3, 26, "Good Friday"), F(4, 14, "Dr. B.R. Ambedkar Jayanti"), C(4, 15, "Vishu"),
            F(5, 1, "May Day"), C(5, 17, "Bakrid", "eid"), C(6, 15, "Muharram"), C(8, 2, "Karkidaka Vavu"), F(8, 15, "Independence Day"), C(8, 24, "Sreekrishna Jayanthi"), C(8, 28, "Ayyankali Jayanthi"), C(9, 11, "First Onam", "onam"), C(9, 12, "Thiruvonam", "onam"),
            C(9, 13, "Third Onam", "onam"), C(9, 14, "Fourth Onam"), C(9, 15, "Sree Narayana Guru Jayanthi"), C(9, 22, "Sree Narayana Guru Samadhi"), F(10, 2, "Gandhi Jayanti"), C(10, 28, "Deepavali", "diwali"), F(12, 25, "Christmas", "christmas"),
        ]),
        // dtnext.in and goodreturns.in. The bank closing day (1 April) is for banks only and left out.
        new("TN", "Tamil Nadu", 2027, "Tamil Nadu public holidays 2027",
        [
            F(1, 1, "New Year's Day"), C(1, 15, "Pongal", "pongal"), C(1, 16, "Thiruvalluvar Day"), C(1, 17, "Uzhavar Thirunal"), C(1, 22, "Thaipoosam"), F(1, 26, "Republic Day"), C(3, 10, "Ramzan (Id-ul-Fitr)", "eid"), C(3, 26, "Good Friday"),
            C(4, 7, "Telugu New Year"), F(4, 14, "Tamil New Year and Dr. B.R. Ambedkar Jayanti"), C(4, 19, "Mahavir Jayanti"), F(5, 1, "May Day"), C(5, 17, "Bakrid", "eid"), C(6, 15, "Muharram"), F(8, 15, "Independence Day"), C(8, 15, "Milad-un-Nabi"),
            C(8, 25, "Krishna Jayanthi"), C(9, 4, "Vinayagar Chathurthi", "ganesh"), F(10, 2, "Gandhi Jayanti"), C(10, 8, "Ayudha Pooja"), C(10, 9, "Vijayadasami"), C(10, 28, "Deepavali", "diwali"), F(12, 25, "Christmas", "christmas"),
        ]),
        // telanganatoday.com and beincareer.com, from G.O.Rt.No.1743. The order names a weekday that doesn't fit the date for Sri Krishna Ashtami
        // and the day after Vijaya Dasami, so those two are left out. Holi, Muharram and Vijaya Dasami have the same slip but agree with the central list.
        new("TS", "Telangana", 2027, "Telangana general holidays 2027, G.O.Rt.No.1743",
        [
            C(1, 14, "Bhogi"), C(1, 15, "Sankranti"), F(1, 26, "Republic Day"), C(3, 6, "Maha Shivaratri"), C(3, 10, "Ramzan (Eid-ul-Fitr)", "eid"), C(3, 11, "Day after Ramzan"), C(3, 23, "Holi", "holi"), C(3, 26, "Good Friday"),
            F(4, 5, "Babu Jagjivan Ram Jayanti"), C(4, 7, "Ugadi", "ugadi"), F(4, 14, "Dr. B.R. Ambedkar Jayanti"), C(4, 15, "Sri Rama Navami"), C(5, 17, "Bakrid", "eid"), C(6, 16, "Muharram"), C(8, 2, "Bonalu"),
            F(8, 15, "Independence Day"), C(8, 15, "Milad-un-Nabi"), C(9, 4, "Vinayaka Chavithi", "ganesh"), F(10, 2, "Gandhi Jayanti"), C(10, 7, "Saddula Bathukamma"), C(10, 9, "Vijaya Dasami"),
            C(10, 29, "Deepavali", "diwali"), C(11, 14, "Kartika Purnima and Guru Nanak Jayanti"), F(12, 25, "Christmas", "christmas"), F(12, 26, "Day after Christmas"),
        ]),
    ];
}
