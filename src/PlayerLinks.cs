using System.Net;
using System.Text.RegularExpressions;

namespace WebKilder;

internal record PlayerLink(int Number, string Host);

internal static partial class Source
{
    internal static IReadOnlyList<PlayerLink> ReadPlayerLinks(string html)
    {
        var links = new SortedDictionary<int, PlayerLink>();
        foreach (Match match in Regex.Matches(html, @"<button\b([^>]{1,8192})>(.{0,512}?)</button>", RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(2)))
        {
            var label = WebUtility.HtmlDecode(Regex.Replace(match.Groups[2].Value, "<[^>]*>", "")).Trim();
            var number = Regex.Match(label, @"^Link\s*-\s*(\d{1,3})$", RegexOptions.IgnoreCase);
            if (!number.Success || !int.TryParse(number.Groups[1].Value, out var index) || index < 1)
                continue;

            var address = Attr(match.Groups[1].Value, "data-src");
            if (!Uri.TryCreate(address, UriKind.Absolute, out var player) ||
                player.Scheme != Uri.UriSchemeHttps || player.UserInfo.Length != 0 ||
                !player.IsDefaultPort || player.HostNameType != UriHostNameType.Dns)
                continue;

            links.TryAdd(index, new PlayerLink(index, player.IdnHost));
        }

        return links.Values.ToArray();
    }
}
