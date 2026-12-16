using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace WebKilder;

internal static class DirectMedia
{
	internal static string Format(Uri uri)
	{
		string text = Path.GetExtension(uri.AbsolutePath).ToLowerInvariant();
		if (!(text == ".mp4"))
		{
			if (text == ".m3u8")
			{
				return "HLS";
			}
			return "Ukendt";
		}
		return "MP4";
	}

	internal static bool TryAddress(Uri origin, string raw, out Uri uri)
	{
		uri = null;
		if (!Uri.TryCreate(origin, raw, out Uri result) || result.Host != origin.Host || result.Scheme != "https" || !result.IsDefaultPort || result.UserInfo != "" || result.Fragment != "" || Format(result) == "Ukendt")
		{
			return false;
		}
		try
		{
			uri = Source.Check(result.AbsoluteUri);
			return true;
		}
		catch (InvalidDataException)
		{
			return false;
		}
	}

	internal static Uri[] Candidates(Entry e)
	{
		if (!e.Id.StartsWith("mp", StringComparison.Ordinal) || !Uri.TryCreate(e.Url, UriKind.Absolute, out Uri root))
		{
			return Array.Empty<Uri>();
		}
		return (from u in new string[1] { e.Url }.Concat(e.Alternatives).Distinct(StringComparer.Ordinal)
			select (!TryAddress(root, u, out Uri uri)) ? null : uri).OfType<Uri>().ToArray();
	}

	internal static MediaValidation InspectHls(string text)
	{
		string[] array = (from l in text.TrimStart('\ufeff').Split('\n')
			select l.Trim() into l
			where l.Length > 0
			select l).ToArray();
		if (array.Length == 0 || array[0] != "#EXTM3U")
		{
			return new MediaValidation(Valid: false, "Ugyldigt HLS-manifest.");
		}
		if (array.Any((string l) => l.StartsWith("#EXT-X-KEY:", StringComparison.OrdinalIgnoreCase) && !l.Contains("METHOD=NONE", StringComparison.OrdinalIgnoreCase)) || array.Any((string l) => l.StartsWith("#EXT-X-SESSION-KEY:", StringComparison.OrdinalIgnoreCase)))
		{
			return new MediaValidation(Valid: false, "Beskyttet HLS er ikke understøttet.");
		}
		if (array.Any((string l) => l.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase)))
		{
			return new MediaValidation(Valid: true, "HLS-mastermanifest; afspilning ikke testet.");
		}
		if (array.Any((string l) => l.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase)) && array.Contains("#EXT-X-ENDLIST") && array.Any((string l) => !l.StartsWith('#')))
		{
			return new MediaValidation(Valid: true, "Afsluttet HLS-medieplayliste; segmenter ikke testet.");
		}
		return new MediaValidation(Valid: false, "HLS uden afsluttet VOD-playliste eller medieindhold.");
	}

	internal static bool IsMp4Sample(byte[] bytes)
	{
		if (bytes.Length >= 12)
		{
			return ((ReadOnlySpan<byte>)bytes.AsSpan(4, 4)).SequenceEqual("ftyp"u8);
		}
		return false;
	}

	internal static async Task<MediaValidation> Validate(Uri uri, CancellationToken ct)
	{
		if (Format(uri) == "MP4")
		{
			return IsMp4Sample(await Source.Get(uri.AbsoluteUri, ct, sample: true, 8000000, authorizedDirect: true)) ? new MediaValidation(Valid: true, "MP4-header bekræftet; afspilning ikke testet.") : new MediaValidation(Valid: false, "MP4-header mangler.");
		}
		if (Format(uri) != "HLS")
		{
			return new MediaValidation(Valid: false, "Ukendt medieformat.");
		}
		Encoding uTF = Encoding.UTF8;
		return InspectHls(uTF.GetString(await Source.Get(uri.AbsoluteUri, ct, sample: false, 1000000, authorizedDirect: true)));
	}

	internal static List<Entry> ParseJson(Uri root, string text)
	{
		using JsonDocument jsonDocument = JsonDocument.Parse(text);
		if (jsonDocument.RootElement.ValueKind != JsonValueKind.Object || !jsonDocument.RootElement.TryGetProperty("items", out var value) || value.ValueKind != JsonValueKind.Array)
		{
			throw new InvalidDataException("JSON kræver et items-array.");
		}
		Dictionary<string, Entry> dictionary = new Dictionary<string, Entry>();
		foreach (JsonElement item2 in value.EnumerateArray())
		{
			JsonElement item = item2;
			if (item.ValueKind != JsonValueKind.Object)
			{
				continue;
			}
			string text2 = Str("title").Trim();
			string text3 = Str("id").Trim();
			string text4 = Str("type").ToLowerInvariant();
			int num = Num("season");
			int num2 = Num("episode");
			bool flag = text2.Length == 0 || text2.Length > 500 || text3.Length == 0 || text3.Length > 200;
			if (!flag)
			{
				bool flag2;
				switch (text4)
				{
				case "movie":
				case "episode":
				case "other":
					flag2 = true;
					break;
				default:
					flag2 = false;
					break;
				}
				flag = !flag2;
			}
			if (flag || (text4 == "episode" && (num < 0 || num2 < 0)) || !item.TryGetProperty("mediaUrls", out var value2) || value2.ValueKind != JsonValueKind.Array)
			{
				continue;
			}
			string[] array = (from v in (from v in value2.EnumerateArray()
					where v.ValueKind == JsonValueKind.String
					select v).Take(20)
				select (!TryAddress(root, v.GetString() ?? "", out Uri uri)) ? null : uri.AbsoluteUri).OfType<string>().Distinct().ToArray();
			if (array.Length == 0)
			{
				continue;
			}
			string text5 = "mp" + Source.Hash(root.Host + "|" + text4 + "|" + text3 + "|" + num + "|" + num2).Substring(0, 24);
			if (dictionary.TryGetValue(text5, out var value3))
			{
				string[] array2 = array;
				foreach (string text6 in array2)
				{
					if (value3.Url != text6 && !value3.Alternatives.Contains(text6))
					{
						value3.Alternatives.Add(text6);
					}
				}
			}
			else
			{
				string text7 = Str("year");
				if (text7.Length != 4 || !text7.All(char.IsDigit))
				{
					text7 = "";
				}
				dictionary[text5] = new Entry(text5, text2, text7, array[0], text4 == "episode", Str("genre"), (text4 == "episode") ? num : (-1), (text4 == "episode") ? num2 : (-1), text4 == "other")
				{
					Alternatives = array.Skip(1).ToList()
				};
			}
			int Num(string key)
			{
				if (!item.TryGetProperty(key, out var value4) || value4.ValueKind != JsonValueKind.Number || !value4.TryGetInt32(out var value5))
				{
					return -1;
				}
				return value5;
			}
			string Str(string key)
			{
				if (!item.TryGetProperty(key, out var value4) || value4.ValueKind != JsonValueKind.String)
				{
					return "";
				}
				return value4.GetString() ?? "";
			}
		}
		return dictionary.Values.ToList();
	}
}
