using System.Globalization;

namespace Tuesday.Web;

public static class LinkedInApi
{
    // LinkedIn releases are not calendar defaults. Check the published migration table
    // before changing these values, including months with no release.
    public const string Recommended = "202611";
    public const string Releases = "https://learn.microsoft.com/en-us/linkedin/marketing/integrations/migrations";
    public const string Advice = "Choose a released LinkedIn API month in YYYYMM format. Recommended month " + Recommended + ".";

    private static bool ValidMonth(string month) =>
        DateTime.TryParseExact(month, "yyyyMM", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    public static bool Usable(string month) => ValidMonth(month) && month != "202612" &&
        string.CompareOrdinal(month, "202601") >= 0 &&
        string.CompareOrdinal(month, DateTime.UtcNow.ToString("yyyyMM", CultureInfo.InvariantCulture)) <= 0;

    // Apply compatibility to previously stored settings only. Leave missing/invalid
    // credentials disabled and keep valid pinned versions unchanged.
    public static ConnectionValues ReadSettings(string provider, ConnectionValues settings)
    {
        if (provider is "LinkedIn" or "OAuth.LinkedIn" && ValidMonth(settings.Version) && !Usable(settings.Version))
            settings.Version = Recommended;
        return settings;
    }
}
