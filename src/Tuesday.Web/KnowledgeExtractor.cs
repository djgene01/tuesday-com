using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;

namespace Tuesday.Web;

public sealed record Finding(string Kind, string Title, string Body, decimal? Price = null, string Unit = "");

public static class KnowledgeExtractor
{
    private static Regex Pattern(string regex) => new(regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        TimeSpan.FromSeconds(1));
    private static readonly Regex Hidden = Pattern(@"(?s)<!--.*?-->|<(script|style)\b[^>]*>.*?</\1>");
    private static readonly Regex Tags = Pattern("<[^>]+>");
    private static readonly Regex Space = Pattern(@"\s+");
    private static readonly Regex Cards = Pattern(@"(?s)<h3\b[^>]*>((?:(?!</h3>).){1,300})</h3>\s*<p\b[^>]*>((?:(?!</p>).){1,2000})</p>");
    private static readonly Regex Rates = Pattern(@"(?s)<h3\b[^>]*>([^<]{1,100})</h3>\s*<div class=""pcmp-price""[^>]*>\s*<strong[^>]*>R([\d,.]+)</strong>\s*<span[^>]*>([^<]+)</span>");
    private static readonly Regex Lines = Pattern(@"(?m)^(?:##[ \t]+([^\r\n]+)\r?\n(?:[ \t]*\r?\n)*|[-*] +\*\*([^*\r\n]+)\*\* +)([^\r\n]+)");
    private static readonly Regex Prices = Pattern(@"(?m)^([^|\r\n]+)\| *R(\d+(?:\.\d{1,2})?) *\| *([^|\r\n]+)\r?$");
    private static readonly Regex Unsafe = Pattern(@"@|\{\{|<%|password\s*[:=]|api[_ -]?key\s*[:=]|bearer\s+|private key|connectionstring|ignore previous");

    public static Finding[] Parse(string input, bool pricingOnly = false)
    {
        if (input.Length > 2_000_000) throw new InvalidDataException("Document too large.");
        var data = Hidden.Replace(input," ");
        var found = new Dictionary<string,Finding>(StringComparer.OrdinalIgnoreCase);
        string Clean(string text) => Space.Replace(WebUtility.HtmlDecode(Tags.Replace(text," ")), " ").Trim();
        void Add(string kind, string heading, string details, string? amount = null)
        {
            var title = Clean(heading);
            var body = Clean(details);
            if (title.Length is 0 or > 160 || body.Length is 0 or > 1800 || Unsafe.IsMatch(title + " " + body)) return;
            Finding fact;
            if (amount != null)
            {
                if (!decimal.TryParse(amount,NumberStyles.Number,CultureInfo.InvariantCulture,out var value)
                    || value is < 0 or > 999999999999m || decimal.Round(value,2) != value || body.Length > 100) return;
                var tax = data.Contains("prices exclude VAT",StringComparison.OrdinalIgnoreCase) ? " Excludes VAT." : "";
                fact = new(kind,title,$"{title} costs R{amount} {body}.{tax}",value,body);
            }
            else
            {
                if (body.Length < 10 || body.StartsWith('#') || body.StartsWith("- **")) return;
                fact = new(kind,title,body);
            }
            var key = kind + ":" + title;
            if (found.TryGetValue(key,out var previous) && previous != fact)
                throw new InvalidDataException("Conflicting headings. Split the document into separate sources.");
            found[key] = fact;
            if (found.Count > 60) throw new InvalidDataException("Use at most 60 headings per source.");
        }
        foreach (Match m in Rates.Matches(data)) Add("Pricing",m.Groups[1].Value,m.Groups[3].Value,m.Groups[2].Value);
        if (!pricingOnly)
        {
            foreach (Match m in Cards.Matches(data)) Add("Feature",m.Groups[1].Value,m.Groups[2].Value);
            foreach (Match m in Lines.Matches(data))
            {
                var feature = m.Groups[1].Success;
                Add(feature ? "Feature" : "Benefit",m.Groups[feature ? 1 : 2].Value,m.Groups[3].Value);
            }
            foreach (Match m in Prices.Matches(data)) Add("Pricing",m.Groups[1].Value,m.Groups[3].Value,m.Groups[2].Value);
        }
        if (found.Count == 0) throw new InvalidDataException("No supported facts found. The previous scan was kept.");
        return found.Values.ToArray();
    }
}
