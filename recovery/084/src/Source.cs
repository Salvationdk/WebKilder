using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WebKilder;

internal static class Source
{
	private static readonly HttpClient Guarded = new HttpClient(new SocketsHttpHandler
	{
		UseProxy = false,
		AllowAutoRedirect = false,
		PooledConnectionLifetime = TimeSpan.FromMinutes(3L),
		ConnectCallback = async (SocketsHttpConnectionContext c, CancellationToken ct) =>
		{
			IPAddress address = (await Dns.GetHostAddressesAsync(c.DnsEndPoint.Host, ct)).FirstOrDefault(Public) ?? throw new InvalidDataException("Ingen offentlig IPv4-adresse.");
			Socket sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
			try
			{
				await sock.ConnectAsync(address, 443, ct);
				return new NetworkStream(sock, ownsSocket: true);
			}
			catch
			{
				sock.Dispose();
				throw;
			}
		}
	});

	private static readonly HttpClient Known = new HttpClient(new SocketsHttpHandler
	{
		AllowAutoRedirect = false,
		PooledConnectionLifetime = TimeSpan.FromMinutes(5L)
	});

	private static readonly Regex FilmDetailPath = new Regex("^/flix/(film|series)=([0-9]+)(?:-[a-zA-Z0-9]+)?/?$");

	public static readonly string[] Sections = new string[8] { "", "type=movie", "type=tv", "cat=anime", "cat=korean", "cat=vivamax", "cat=trending", "cat=top" };

	private static (DateTime Expires, Uri[] Targets)? directoryCache;

	private static readonly SemaphoreSlim directoryLock = new SemaphoreSlim(1, 1);

	public static string Hash(string s)
	{
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
	}

	public static string Error(Exception e)
	{
		if (!(e is HttpRequestException ex))
		{
			if (!(e is OperationCanceledException))
			{
				if (e is InvalidDataException)
				{
					return e.Message;
				}
				return e.GetType().Name;
			}
			return "Afbrudt eller timeout";
		}
		HttpStatusCode? statusCode = ex.StatusCode;
		string text;
		if (statusCode.HasValue)
		{
			HttpStatusCode valueOrDefault = statusCode.GetValueOrDefault();
			int num = (int)valueOrDefault;
			text = num.ToString();
		}
		else
		{
			text = "forbindelsesfejl";
		}
		return "HTTP " + text + (statusCode == HttpStatusCode.UnprocessableEntity
            ? " · Serveren afviste forespørgslens indhold (422); årsag ikke verificeret."
            : statusCode == HttpStatusCode.Forbidden
            ? " · Adgang afvist."
            : statusCode == HttpStatusCode.Unauthorized
            ? " · Autorisation påkrævet."
            : "");
	}

	public static bool Flix(Uri u)
	{
		switch (u.Host)
		{
		case "daddylive.app":
		case "daddylive.day":
		case "daddylive.mov":
		case "daddylive.at":
		case "daddylive.li":
		case "warflix.cv":
		case "warflix.im":
			return true;
		default:
			return false;
		}
	}

	public static Uri Check(string raw)
	{
		if (!Uri.TryCreate(raw, UriKind.Absolute, out Uri result) || result.Scheme != "https" || !result.IsDefaultPort || result.UserInfo != "" || result.HostNameType != UriHostNameType.Dns || !result.Host.Contains('.') || result.IsLoopback)
		{
			throw new InvalidDataException("Brug en offentlig HTTPS-adresse.");
		}
		return result;
	}

	private static bool Public(IPAddress ip)
	{
		byte[] addressBytes = ip.GetAddressBytes();
		bool flag = addressBytes.Length == 4;
		if (flag)
		{
			byte b = addressBytes[0];
			bool flag2 = ((b == 0 || b == 10 || b == 127) ? true : false);
			flag = !flag2;
		}
		bool flag3 = flag && addressBytes[0] < 224 && (addressBytes[0] != 169 || addressBytes[1] != 254) && (addressBytes[0] != 172 || addressBytes[1] < 16 || addressBytes[1] > 31);
		if (flag3)
		{
			bool flag2 = addressBytes[0] == 192;
			if (flag2)
			{
				byte b = addressBytes[1];
				bool flag4 = ((b == 0 || b == 168) ? true : false);
				flag2 = flag4;
			}
			flag3 = !flag2;
		}
		bool flag5 = flag3 && (addressBytes[0] != 100 || addressBytes[1] < 64 || addressBytes[1] >= 128);
		if (flag5)
		{
			bool flag2 = addressBytes[0] == 198;
			if (flag2)
			{
				byte b = addressBytes[1];
				bool flag4 = (uint)(b - 18) <= 1u;
				flag2 = flag4;
			}
			flag5 = !flag2;
		}
		return flag5;
	}

	public static async Task<byte[]> Get(string url, CancellationToken ct, bool sample = false, int limit = 8000000, bool authorizedDirect = false)
	{
		Uri uri = Check(url);
		HttpClient httpClient = ((!authorizedDirect && (Flix(uri) || uri.Host.EndsWith(".interkh.com", StringComparison.Ordinal) || uri.Host == "api.insertunit.ws" || uri.Host.EndsWith(".strem.io", StringComparison.Ordinal))) ? Known : Guarded);
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeout.CancelAfter(TimeSpan.FromSeconds(22L));
		using HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Get, uri);
		HttpHeaderValueCollection<ProductInfoHeaderValue> userAgent = req.Headers.UserAgent;
		string input;
		if (authorizedDirect)
		{
			input = "WebKilder/0.8";
		}
		else
		{
			input = (Flix(uri) ? "WebKilder/0.2" : "VLC/3.0.24 LibVLC/3.0.24");
		}
		userAgent.ParseAdd(input);
		if (sample)
		{
			limit = 65536;
			req.Headers.Range = new RangeHeaderValue(0L, limit - 1);
		}
		using HttpResponseMessage res = await httpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
		res.EnsureSuccessStatusCode();
		using Stream stream = await res.Content.ReadAsStreamAsync(timeout.Token);
		using MemoryStream buf = new MemoryStream();
		byte[] part = new byte[32768];
		while (buf.Length < limit)
		{
			int num = await stream.ReadAsync(part.AsMemory(0, Math.Min(part.Length, limit - (int)buf.Length)), timeout.Token);
			if (num == 0)
			{
				break;
			}
			buf.Write(part, 0, num);
		}
		if (!sample && buf.Length == limit)
		{
			throw new InvalidDataException("For stor fil.");
		}
		return buf.ToArray();
	}

	internal static bool SameFlixTitle(Uri current, Uri target)
	{
		if (!Flix(current) || !Flix(target) || target.Scheme != "https" || !target.IsDefaultPort || target.UserInfo.Length != 0)
		{
			return false;
		}
		Match match = FilmDetailPath.Match(current.AbsolutePath);
		Match match2 = FilmDetailPath.Match(target.AbsolutePath);
		if (match.Success && match2.Success && match.Groups[1].Value == match2.Groups[1].Value)
		{
			return match.Groups[2].Value == match2.Groups[2].Value;
		}
		return false;
	}

	public static async Task<string> TitlePage(string address, CancellationToken ct)
	{
		Uri current = Check(address);
		using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
		timeout.CancelAfter(TimeSpan.FromSeconds(22L));
		for (int hop = 0; hop <= 3; hop++)
		{
			using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, current);
			request.Headers.UserAgent.ParseAdd("WebKilder/0.8");
			using HttpResponseMessage response = await Known.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
			int statusCode = (int)response.StatusCode;
			if (statusCode >= 300 && statusCode < 400)
			{
				Uri location = response.Headers.Location;
				if ((object)location == null || !Uri.TryCreate(current, location, out Uri result))
				{
					throw new InvalidDataException("Titelsiden omdirigerer uden gyldig adresse.");
				}
				if (!SameFlixTitle(current, result))
				{
					throw new InvalidDataException("Titelsiden omdirigerer væk fra filmen (" + result.Host + ").");
				}
				current = result;
				continue;
			}
			if (!response.IsSuccessStatusCode)
			{
				throw new InvalidDataException("Titelside " + current.Host + " · HTTP " + (int)response.StatusCode);
			}
			await response.Content.LoadIntoBufferAsync(8000000L, timeout.Token);
			return await response.Content.ReadAsStringAsync(timeout.Token);
		}
		throw new InvalidDataException("Titelsiden omdirigerer gentagne gange.");
	}

	public static async Task<string> Text(string url, CancellationToken ct)
	{
		Encoding uTF = Encoding.UTF8;
		return uTF.GetString(await Get(url, ct)).TrimStart('\ufeff');
	}

	public static async Task<PageData> Page(string source, int section, int number, CancellationToken ct)
	{
		Uri uri = Check(source.Trim());
		if (!Flix(uri))
		{
			Uri u = uri;
			return Direct(u, await Text(uri.AbsoluteUri, ct));
		}
		string text = Sections[section];
		string path = "/flix" + ((text == "") ? "" : ("/" + text)) + ((number == 1) ? "" : (((text == "") ? "/" : "&") + "page=" + number));
		if (uri.Host != "daddylive.at")
		{
			Uri u = uri;
			return Parse(u, await Text(new Uri(uri, path).AbsoluteUri, ct), number, section);
		}
		Uri[] array = await DirectoryMirrors(ct);
		List<string> errors = new List<string>();
		Uri[] array2 = array;
		foreach (Uri u in array2)
		{
			try
			{
				Uri root = u;
				return Parse(root, await Text(new Uri(u, path).AbsoluteUri, ct), number, section);
			}
			catch (Exception e) when (!ct.IsCancellationRequested)
			{
				errors.Add(u.Host + " " + Error(e));
			}
		}
		throw new InvalidDataException("DaddyLive-domænelisten: " + ((errors.Count == 0) ? "Ingen kataloghenvisninger kunne læses." : string.Join(" · ", errors)));
	}

	internal static string[] DirectoryLinks(string html)
	{
		return (from m in Regex.Matches(html, "<a\\s+([^>]{1,2048})>", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(2L))
			select Attr(m.Groups[1].Value, "href") into link
			where Regex.IsMatch(link, "^/\\?go=flix&n=[1-9]\\d?$")
			select link).Distinct().Take(8).ToArray();
	}

	private static async Task<Uri[]> DirectoryMirrors(CancellationToken ct)
	{
		await directoryLock.WaitAsync(ct);
		try
		{
			(DateTime, Uri[])? tuple = directoryCache;
			if (tuple.HasValue)
			{
				(DateTime, Uri[]) valueOrDefault = tuple.GetValueOrDefault();
				if (valueOrDefault.Item1 > DateTime.UtcNow)
				{
					return valueOrDefault.Item2;
				}
			}
			Uri index = new Uri("https://daddylive.at/");
			string[] array = DirectoryLinks(await Text(index.AbsoluteUri, ct));
			List<Uri> targets = new List<Uri>();
			string[] array2 = array;
			foreach (string relativeUri in array2)
			{
				try
				{
					using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
					timeout.CancelAfter(TimeSpan.FromSeconds(8L));
					using HttpResponseMessage httpResponseMessage = await Known.GetAsync(new Uri(index, relativeUri), HttpCompletionOption.ResponseHeadersRead, timeout.Token);
					int statusCode = (int)httpResponseMessage.StatusCode;
					if ((statusCode >= 300 && statusCode < 400) || 1 == 0)
					{
						Uri location = httpResponseMessage.Headers.Location;
						if ((object)location == null)
						{
							goto end_IL_0217;
						}
						Uri uri = Check(new Uri(index, location).AbsoluteUri);
						if (uri.Host != index.Host && Flix(uri) && uri.AbsolutePath.TrimEnd('/') == "/flix")
						{
							targets.Add(new Uri(uri.GetLeftPart(UriPartial.Authority)));
						}
						continue;
					}
					end_IL_0217:;
				}
				catch (Exception) when (!ct.IsCancellationRequested)
				{
				}
			}
			Uri[] array3 = targets.Distinct().ToArray();
			if (array3.Length != 0)
			{
				directoryCache = (DateTime.UtcNow.AddMinutes(10.0), array3);
			}
			return array3;
		}
		finally
		{
			directoryLock.Release();
		}
	}

	private static string Attr(string tag, string key)
	{
		return WebUtility.HtmlDecode(Regex.Match(tag, "(?:^|\\s)" + key + "\\s*=\\s*[\"']([^\"']*)[\"']", RegexOptions.IgnoreCase).Groups[1].Value);
	}

	public static PageData Parse(Uri root, string html, int n, int section)
	{
		Match match = Regex.Match(html, "Page\\s+(\\d+)\\s*/\\s*(\\d+)", RegexOptions.IgnoreCase);
		if (!match.Success || match.Groups[1].Value != n.ToString() || !int.TryParse(match.Groups[2].Value, out var result) || result < n || result > 1500)
		{
			throw new InvalidDataException("Katalogformat eller sidetal afviger.");
		}
		List<Entry> list = new List<Entry>();
		foreach (Match item in Regex.Matches(html, "<a\\s+([^>]{1,2048})>(.{0,4000}?)</a>", RegexOptions.Singleline, TimeSpan.FromSeconds(2L)))
		{
			string value = item.Groups[1].Value;
			string text = Attr(value, "href");
			Match match3 = Regex.Match(text, "^/flix/(film|series)=(\\d+)(-[a-zA-Z0-9]+)?$");
			if (match3.Success)
			{
				bool flag = match3.Groups[1].Value == "series";
				string text2 = Attr(value, "title");
				if (text2.Length != 0)
				{
					List<Entry> list2 = list;
					string id = (flag ? "s" : "") + match3.Groups[2].Value;
					string title = text2;
					string value2 = Regex.Match(item.Groups[2].Value, "(\\d{4})\\s*</span>").Groups[1].Value;
					string absoluteUri = new Uri(root, text).AbsoluteUri;
					bool show = flag;
					list2.Add(new Entry(id, title, value2, absoluteUri, show, section switch
					{
						3 => "Anime", 
						4 => "Koreansk", 
						5 => "Vivamax", 
						_ => "", 
					}));
				}
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Ingen filmkort. Tidligere katalog bevares.");
		}
		return new PageData(list, result);
	}

	public static PageData Direct(Uri u, string html)
	{
		Dictionary<string, Entry> dictionary = new Dictionary<string, Entry>();
		foreach (Match item in Regex.Matches(html, "<a\\s+([^>]{1,4096})>", RegexOptions.IgnoreCase))
		{
			string value = item.Groups[1].Value;
			if (!DirectMedia.TryAddress(u, Attr(value, "href"), out Uri uri))
			{
				continue;
			}
			string text = Attr(value, "data-title");
			if (text == "")
			{
				text = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(uri.Segments.Last())).Replace('_', ' ');
			}
			Match match = Regex.Match(text, "(?i)\\bS(\\d{1,3})E(\\d{1,4})\\b");
			string text2 = "mp" + Hash(u.Host + text.ToUpperInvariant()).Substring(0, 20);
			if (dictionary.TryGetValue(text2, out var value2))
			{
				if (value2.Url != uri.AbsoluteUri && !value2.Alternatives.Contains(uri.AbsoluteUri))
				{
					value2.Alternatives.Add(uri.AbsoluteUri);
				}
			}
			else
			{
				dictionary[text2] = new Entry(text2, match.Success ? text.Substring(0, match.Index).TrimEnd(new char[3] { ' ', '.', '-' }) : text, "", uri.AbsoluteUri, match.Success, Attr(value, "data-genre"), match.Success ? int.Parse(match.Groups[1].Value) : (-1), match.Success ? int.Parse(match.Groups[2].Value) : (-1), Attr(value, "data-type") == "andet");
			}
		}
		if (dictionary.Count == 0)
		{
			throw new InvalidDataException("Ingen direkte MP4- eller HLS-links på samme domæne.");
		}
		return new PageData(dictionary.Values.ToList(), 1);
	}
}
