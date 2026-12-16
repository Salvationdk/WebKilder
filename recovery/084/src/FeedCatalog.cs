using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WebKilder;

internal static class FeedCatalog
{
	internal static Feed[] ParseSources(string? text)
	{
		List<Feed> list = new List<Feed>();
		string[] array = (text ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		foreach (string obj in array)
		{
			string[] array2 = obj.Split('|', 3, StringSplitOptions.TrimEntries);
			bool flag = array2.Length != 3 || array2[0].Length == 0 || array2[0].Length > 100;
			if (!flag)
			{
				bool flag2;
				switch (array2[1])
				{
				case "html":
				case "m3u":
				case "json":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			if (flag)
			{
				throw new InvalidDataException("Brug navn | html, m3u eller json | HTTPS-adresse.");
			}
			Uri uri = Source.Check(array2[2]);
			string id = Source.Hash(array2[1] + "|" + uri.AbsoluteUri);
			if (list.Any((Feed x) => x.Id == id))
			{
				throw new InvalidDataException("Samme katalog er angivet flere gange.");
			}
			list.Add(new Feed(id, array2[0], array2[1], uri.AbsoluteUri));
			if (list.Count > 20)
			{
				throw new InvalidDataException("Maksimalt 20 kataloger i denne beta.");
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Tilføj mindst ét katalog.");
		}
		return list.ToArray();
	}

	internal static async Task<List<Entry>> Read(Feed feed, CancellationToken ct)
	{
		Uri root = Source.Check(feed.Url);
		Encoding uTF = Encoding.UTF8;
		string text = uTF.GetString(await Source.Get(feed.Url, ct, sample: false, 8000000, authorizedDirect: true)).TrimStart('\ufeff');
		string format = feed.Format;
		List<Entry> list;
		if (format == "html")
		{
			list = Source.Direct(root, text).Items;
		}
		else
		{
			list = ((!(format == "json")) ? ParseM3u(root, text) : DirectMedia.ParseJson(root, text));
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Ingen direkte medietitler fundet.");
		}
		return list.Select((Entry e) => e with
		{
			Id = "mp" + Source.Hash(feed.Id + "|" + e.Id).Substring(0, 24)
		}).ToList();
	}

	internal static List<Entry> ParseM3u(Uri root, string text)
	{
		if (!text.TrimStart().StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase) || text.Split('\n').Any((string l) => l.TrimStart().StartsWith("#EXT-X-", StringComparison.OrdinalIgnoreCase)))
		{
			throw new InvalidDataException("Forventet et M3U-titelkatalog, ikke en HLS-afspilningsliste.");
		}
		Dictionary<string, Entry> dictionary = new Dictionary<string, Entry>();
		string text2 = null;
		string genre = "";
		string[] array = text.Split('\n');
		for (int num = 0; num < array.Length; num++)
		{
			string text3 = array[num].Trim();
			if (text3.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
			{
				Match match = Regex.Match(text3, ",([^\\r\\n]+)$");
				text2 = (match.Success ? match.Groups[1].Value.Trim() : null);
				genre = Regex.Match(text3, "group-title=\"([^\"]*)\"", RegexOptions.IgnoreCase).Groups[1].Value;
			}
			else
			{
				if (text3.Length == 0 || text3.StartsWith('#'))
				{
					continue;
				}
				string text4 = text2;
				text2 = null;
				if (string.IsNullOrWhiteSpace(text4) || !DirectMedia.TryAddress(root, text3, out Uri uri))
				{
					continue;
				}
				Match match2 = Regex.Match(text4, "(?i)\\bS(\\d{1,3})E(\\d{1,4})\\b");
				string text5 = "mp" + Source.Hash(root.Host + "|" + text4.ToUpperInvariant()).Substring(0, 24);
				if (dictionary.TryGetValue(text5, out var value))
				{
					if (!value.Alternatives.Contains(uri.AbsoluteUri) && value.Url != uri.AbsoluteUri)
					{
						value.Alternatives.Add(uri.AbsoluteUri);
					}
				}
				else
				{
					dictionary[text5] = new Entry(text5, match2.Success ? text4.Substring(0, match2.Index).TrimEnd(new char[3] { ' ', '.', '-' }) : text4, "", uri.AbsoluteUri, match2.Success, genre, match2.Success ? int.Parse(match2.Groups[1].Value) : (-1), match2.Success ? int.Parse(match2.Groups[2].Value) : (-1));
				}
			}
		}
		return dictionary.Values.ToList();
	}
}
