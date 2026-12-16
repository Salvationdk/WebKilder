using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Library;

namespace WebKilder;

internal class Engine
{
	private SubtitleOverview subtitleOverview = new SubtitleOverview(0, 0, 0);

	private DateTimeOffset started;

	private double percent;

	private volatile DashboardSnapshot? dashboard;

	private readonly string root;

	private readonly string db;

	private readonly State state;
	private readonly HlsSelection selection;

	private readonly object gate = new object();

	private CancellationTokenSource? active;

	private volatile string message;

	private readonly Dictionary<string, string[]> genres;

	private int added;

	private int changed;

	private int removed;

	private int links;

	private int failed;

	private int created;

	private string last = "";

	private volatile FolderAudit[] libraryAudit = Array.Empty<FolderAudit>();

	private ILibraryManager? publicationLibrary;

	private int queuedFileChanges;

	private long lastPublicationScan;

	private const string TestId = "mp-webkilder-playback-test";

	private const string TestTitle = "WebKilder test - Lokal video";

	internal static readonly Lazy<byte[]> TestMedia=new(()=>{
        using var stream=typeof(Engine).Assembly.GetManifestResourceStream("WebKilder.test-media.b64")??throw new InvalidDataException("Testmediet mangler.");
        using var reader=new StreamReader(stream);
        var bytes=Convert.FromBase64String(reader.ReadToEnd());
        if(bytes.Length<12||!bytes.AsSpan(4,4).SequenceEqual("ftyp"u8))throw new InvalidDataException("Testmediet er ugyldigt.");
        return bytes;
    });

	private readonly object evidenceGate = new object();

	private readonly ConcurrentDictionary<string, PlaybackStartMark> starts = new ConcurrentDictionary<string, PlaybackStartMark>();

	private Dictionary<string, PlaybackEvidence> evidence = new Dictionary<string, PlaybackEvidence>(StringComparer.Ordinal);

	private volatile PublishedMedia[] publishedInventory = Array.Empty<PublishedMedia>();

	private volatile string testDetail = "Opret testfil for at kontrollere NAS, Jellyfin-indeksering og afspilning.";

	private readonly ConcurrentDictionary<string, Route> routes = new ConcurrentDictionary<string, Route>();

	private readonly ConcurrentQueue<string> queue = new ConcurrentQueue<string>();

	private RunMode currentMode;

	private int activeCatalogWorkers;

	private int activeImportWorkers;

	private int catalogCapacity = 1;

	private int importCapacity = 1;

	private volatile LaneProgress[] laneStatus = Array.Empty<LaneProgress>();

	private static StringComparison PathComparison
	{
		get
		{
			if (!OperatingSystem.IsWindows())
			{
				return StringComparison.Ordinal;
			}
			return StringComparison.OrdinalIgnoreCase;
		}
	}

	private static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();

	private string EvidencePath => Path.Combine(Path.GetDirectoryName(db), "playback-evidence.json");

	private CategoryCount[] CategoryCounts()
	{
		return (from g in state.Catalog.Values.GroupBy(CategoryOf, StringComparer.OrdinalIgnoreCase)
			select new CategoryCount(g.Key, g.Count((Entry e) => !e.Show && !e.Other), g.Count((Entry e) => e.Show), g.Count((Entry e) => !e.Show && e.Other))).OrderBy((CategoryCount x) => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
	}

	private string CategoryOf(Entry e)
	{
		if (!string.IsNullOrWhiteSpace(e.ResolvedGenre))
		{
			return Category(e.ResolvedGenre);
		}
		if (!string.IsNullOrWhiteSpace(e.Genre))
		{
			return Category(e.Genre);
		}
		if (!genres.TryGetValue(e.Id, out string[] value) || value.Length == 0)
		{
			return "Øvrige";
		}
		return Category(value[0]);
	}

	private void RefreshSubtitleOverview()
	{
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		Dictionary<string, SubtitlePending> dictionary = new Dictionary<string, SubtitlePending>();
		foreach (var (key, path) in state.Paths)
		{
			try
			{
				string valueOrDefault = state.Locations.GetValueOrDefault(key, Path.Combine(root, path));
				if (!File.Exists(valueOrDefault))
				{
					num3++;
					continue;
				}
				string stem = Path.GetFileNameWithoutExtension(valueOrDefault);
				if (Directory.EnumerateFiles(Path.GetDirectoryName(valueOrDefault)).Any((string f) =>
				{
					if (Path.GetFileName(f).StartsWith(stem + ".", PathComparison))
					{
						string fileName = Path.GetFileName(f);
						int num4 = stem.Length + 1;
						return IsDanishSidecar(fileName.Substring(num4, fileName.Length - num4));
					}
					return false;
				}))
				{
					num++;
					continue;
				}
				num2++;
				dictionary[key] = (state.SubtitlePending.TryGetValue(key, out SubtitlePending value) ? value with
				{
					Title = stem,
					LastChecked = Now
				} : new SubtitlePending(stem, Now, Now));
			}
			catch (IOException)
			{
				num3++;
			}
			catch (UnauthorizedAccessException)
			{
				num3++;
			}
		}
		state.SubtitlePending = dictionary;
		subtitleOverview = new SubtitleOverview(num, num2, num3);
	}

	internal static bool IsDanishSidecar(string path)
	{
		string extension = Path.GetExtension(path);
		if (!new ReadOnlySpan<string>(new string[5] { ".srt", ".vtt", ".ass", ".ssa", ".sub" }).Contains(extension, StringComparer.OrdinalIgnoreCase))
		{
			return false;
		}
		string[] array = Path.GetFileNameWithoutExtension(path).Split('.');
		int num = array.Length - 1;
		while (num > 0 && new ReadOnlySpan<string>(new string[5] { "forced", "foreign", "sdh", "hi", "default" }).Contains(array[num], StringComparer.OrdinalIgnoreCase))
		{
			num--;
		}
		if (num == 0)
		{
			return new ReadOnlySpan<string>(new string[4] { "da", "dan", "da-dk", "danish" }).Contains(array[num], StringComparer.OrdinalIgnoreCase);
		}
		return false;
	}

	private void UpdateDashboard()
	{
		UpdatePublishedInventory();
		CatalogRow[] array = CatalogRows();
		PendingTitle[] array2 = (from x in array
			where !x.Published
			select new PendingTitle(x.Title, x.Source, x.Category)).ToArray();
		dashboard = new DashboardSnapshot(active != null, percent, state.Catalog.Values.Count((Entry x) => !x.Show && !x.Other), state.Catalog.Values.Count((Entry x) => x.Show), state.Catalog.Values.Count((Entry x) => !x.Show && x.Other), state.Paths.Count, added, removed, created, changed, failed, message, state.History.ToArray(), CategoryCounts(), subtitleOverview, state.FeedStatuses.Values.OrderBy((FeedStatus x) => x.Name).ToArray(), (from x in state.Retry.Values
			orderby x.NextAttempt, x.Id
			select x).ToArray(), (from x in state.SubtitlePending.Values
			orderby x.FirstSeen, x.Title
			select x).ToArray(), state.SubtitlePending.Count, state.Retry.Count, array2, array2.Length, CountTypes(state.Catalog.Values), array, ModeLabel(currentMode), SectionLabel(state.Section), state.Page, state.PagesInPass, state.CatalogComplete, state.Catalog.Values.Count(IsDirectCatalogEntry), array.Count((CatalogRow x) => x.Status == "Afventer direkte medieadresse"), MediaOverview());
	}

	public object GetDashboard(Settings cfg)
	{
		DashboardSnapshot dashboardSnapshot = dashboard;
		DashboardSnapshot snapshot = dashboardSnapshot with
		{
			RetryQueue = dashboardSnapshot.RetryQueue.Take(25).ToArray(),
			PendingSubtitles = dashboardSnapshot.PendingSubtitles.Take(25).ToArray(),
			Unpublished = dashboardSnapshot.Unpublished.Take(25).ToArray(),
			Catalog = dashboardSnapshot.Catalog.Take(25).ToArray()
		};
		var workers = new
		{
			catalogActive = Volatile.Read(in activeCatalogWorkers),
			importActive = Volatile.Read(in activeImportWorkers),
			catalogMax = Volatile.Read(in catalogCapacity),
			importMax = Volatile.Read(in importCapacity),
			autoScale = cfg.AutoScaleWorkers,
			globalCap = GlobalLimit(cfg),
			perHost = HostLimit(cfg),
			lanes = laneStatus
		};
		string version = typeof(Plugin).Assembly.GetName().Version?.ToString();
		FolderAudit[] audit = libraryAudit;
		PlaybackOverview playbackOverview = GetPlaybackOverview(cfg);
		try
		{
			return new
			{
				snapshot = snapshot,
				workers = workers,
				version = version,
				audit = audit,
				playback = playbackOverview,
				folders = LibraryFolders(cfg),
				folderError = ""
			};
		}
		catch (InvalidDataException ex)
		{
			return new
			{
				snapshot = snapshot,
				workers = workers,
				version = version,
				audit = audit,
				playback = playbackOverview,
				folders = new Dictionary<string, string>(),
				folderError = ex.Message
			};
		}
	}

	internal object GetIssues(string kind, int page, string? type = null, string? query = null)
	{
		DashboardSnapshot dashboardSnapshot = dashboard;
		return kind switch
		{
			"catalog" => IssuePage(FilterCatalog(dashboardSnapshot.Catalog, type, query), page), 
			"pending" => IssuePage(dashboardSnapshot.Unpublished, page), 
			"subtitles" => IssuePage(dashboardSnapshot.PendingSubtitles, page), 
			"retry" => IssuePage(dashboardSnapshot.RetryQueue, page), 
			_ => throw new InvalidDataException("Ukendt oversigt."), 
		};
	}

	internal static object IssuePage<T>(T[] items, int page)
	{
		int num = Math.Max(1, (items.Length + 25 - 1) / 25);
		page = Math.Clamp(page, 1, num);
		return new
		{
			items = items.Skip((page - 1) * 25).Take(25).ToArray(),
			page = page,
			pages = num,
			total = items.Length
		};
	}

	private Dictionary<string, string> LibraryFolders(Settings cfg)
	{
		Dictionary<string, string> dictionary = new Dictionary<string, string>(StringComparer.Ordinal)
		{
			["Film"] = Folder(cfg.MoviesPath, "Film"),
			["Serier"] = Folder(cfg.ShowsPath, "Serier"),
			["Andet"] = Folder(cfg.OtherPath, "Andet")
		};
		string[] array = dictionary.Values.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			for (int j = i + 1; j < array.Length; j++)
			{
				if (string.Equals(array[i], array[j], PathComparison) || Inside(array[i], array[j]) || Inside(array[j], array[i]))
				{
					throw new InvalidDataException("Biblioteksmapper må ikke være ens eller overlappe.");
				}
			}
		}
		return dictionary;
	}

	private static bool Inside(string path, string parent)
	{
		return path.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, PathComparison);
	}

	private string Folder(string? configured, string name)
	{
		if (string.IsNullOrWhiteSpace(configured))
		{
			return Path.GetFullPath(Path.Combine(root, name));
		}
		try
		{
			if (!Path.IsPathFullyQualified(configured.Trim()))
			{
				throw new InvalidDataException("Brug en absolut sti som Jellyfin kan skrive til.");
			}
			string text = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured.Trim()));
			if (string.Equals(text, Path.GetPathRoot(text), PathComparison))
			{
				throw new InvalidDataException("En diskrod kan ikke bruges som bibliotek.");
			}
			return text;
		}
		catch (ArgumentException)
		{
			throw new InvalidDataException("Ugyldig bibliotekssti.");
		}
	}

	private string ResolvePath(Settings cfg, string relative)
	{
		string[] array = relative.Split(new char[2]
		{
			Path.DirectorySeparatorChar,
			Path.AltDirectorySeparatorChar
		}, 2);
		Dictionary<string, string> dictionary = LibraryFolders(cfg);
		if (array.Length != 2 || !dictionary.TryGetValue(array[0], out var value) || Path.IsPathRooted(array[1]))
		{
			throw new InvalidDataException("Ugyldig bibliotekssti.");
		}
		string fullPath = Path.GetFullPath(Path.Combine(value, array[1]));
		if (!Inside(fullPath, value) || !fullPath.EndsWith(".strm", StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidDataException("Ugyldig STRM-sti.");
		}
		return fullPath;
	}

	private MediaSummary MediaOverview()
	{
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		int num5 = 0;
		foreach (Entry value in state.Catalog.Values)
		{
			Uri[] array = DirectMedia.Candidates(value);
			if (array.Any((Uri u) => DirectMedia.Format(u) == "MP4"))
			{
				num++;
			}
			if (array.Any((Uri u) => DirectMedia.Format(u) == "HLS"))
			{
				num2++;
			}
			num3 += array.Length;
			HashSet<string> hashes = array.Select((Uri u) => Source.Hash(u.AbsoluteUri)).ToHashSet();
			foreach (MediaAttempt item in from a in state.MediaAttempts.GetValueOrDefault(value.Id, Array.Empty<MediaAttempt>())
				where hashes.Contains(a.Id)
				select a)
			{
				if (item.State == "Kontrolleret format")
				{
					num4++;
				}
				else
				{
					num5++;
				}
			}
		}
		return new MediaSummary(num, num2, num3, num4, num5);
	}

	public Engine(string data)
	{
		selection = new HlsSelection(Path.Combine(data, "players.json"));
		root = Path.Combine(data, "Bibliotek");
		db = Path.Combine(data, "webkilder-v2.json");
		state = (File.Exists(db) ? (JsonSerializer.Deserialize<State>(File.ReadAllText(db)) ?? new State()) : new State());
		using Stream utf8Json = typeof(Engine).Assembly.GetManifestResourceStream("WebKilder.kategorier.json");
		genres = JsonSerializer.Deserialize<Dictionary<string, string[]>>(utf8Json);
		message = state.Summary;
		LoadPlaybackEvidence();
		RefreshSubtitleOverview();
		UpdateDashboard();
	}

	public void Stop()
	{
		lock (gate)
		{
			active?.Cancel();
		}
	}

	public string Status()
	{
		DashboardSnapshot dashboardSnapshot = dashboard;
		return message + ((dashboardSnapshot == null) ? "" : $"\nKatalogtyper: {dashboardSnapshot.Types.Films} film · {dashboardSnapshot.Types.Series} serieposter · {dashboardSnapshot.Types.Episodes} afsnit · {dashboardSnapshot.Types.Other} andet · Live TV ikke understøttet") + "\nBiblioteksrod\n" + root;
	}

	private static void Write(string file, string text)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(file));
		File.WriteAllText(file + ".tmp", text);
		File.Move(file + ".tmp", file, overwrite: true);
	}

	private void Save()
	{
		Write(db, JsonSerializer.Serialize(state));
	}

	private static string Safe(string name)
	{
		string text = Regex.Replace(name, "[\\x00-\\x1f<>:\"/\\\\|?*]", " ").Trim(new char[2] { ' ', '.' });
		if (text.Length != 0)
		{
			return text.Substring(0, Math.Min(95, text.Length)).TrimEnd(new char[2] { ' ', '.' });
		}
		return "Ukendt";
	}

	private static string Category(string genre)
	{
		return genre.Trim().ToLowerInvariant() switch
		{
			"comedy" => "Komedie", 
			"crime" => "Krimi", 
			"adventure" => "Eventyr", 
			"family" => "Familie", 
			"horror" => "Gyser", 
			"science fiction" => "Sci-fi", 
			"romance" => "Romantik", 
			"documentary" => "Dokumentar", 
			"" => "Øvrige", 
			_ => genre.Trim(), 
		};
	}

	private async Task Catalog(Settings cfg, CancellationToken ct, bool full = false)
	{
		Uri uri = Source.Check(cfg.Source.Trim());
		bool flix = Source.Flix(uri);
		string text = (flix ? "flix" : Source.Hash(uri.AbsoluteUri));
		if (text != state.Provider)
		{
			ResetCursor(state);
			state.Provider = text;
			state.Catalog.Clear();
			state.Checks.Clear();
			state.Retry.Clear();
			state.Owners.Clear();
			state.FeedStatuses.Clear();
		}
		string text2 = Source.Hash(JsonSerializer.Serialize(new
		{
			cfg.Filter, cfg.CategoryMode, cfg.SelectedCategories, cfg.External, cfg.LocalUrl, cfg.MoviesPath, cfg.ShowsPath, cfg.OtherPath, cfg.Movies, cfg.Shows,
			cfg.Other, cfg.ByGenre
		}));
		if (state.Preferences != text2)
		{
			foreach (Entry value2 in state.Catalog.Values)
			{
				value2.Checked = 0L;
			}
			state.Checks.Clear();
			state.Preferences = text2;
		}
		List<string> mirrors = new string[1] { cfg.Source }.Concat(from b in (cfg.Backups ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
			where flix && Source.Flix(Source.Check(b))
			select b).Distinct().Take(5)
			.ToList();
		if (state.Section == 0 && state.Page == 1 && state.Seen.Count == 0)
		{
			state.CatalogComplete = false;
			state.PagesInPass = 0;
		}
		for (int i = 0; i < (full ? 12000 : 24); i++)
		{
			ct.ThrowIfCancellationRequested();
			int section = state.Section;
			int number = state.Page;
			message = $"Henter katalog · {SectionLabel(section)} · side {number} · {state.Catalog.Count} titler";
			UpdateDashboard();
			PageData result = null;
			foreach (string item in mirrors)
			{
				Interlocked.Increment(ref activeCatalogWorkers);
				try
				{
					result = await Source.Page(item, section, number, ct);
				}
				catch (Exception e) when (!ct.IsCancellationRequested)
				{
					last = Source.Error(e);
					continue;
				}
				finally
				{
					Interlocked.Decrement(ref activeCatalogWorkers);
				}
				break;
			}
			if (result == null)
			{
				failed++;
				break;
			}
			foreach (Entry item2 in result.Items)
			{
				state.Seen.Add(item2.Id);
				if (state.Catalog.TryGetValue(item2.Id, out Entry value))
				{
					item2.Checked = value.Checked;
					item2.Imdb = value.Imdb;
					item2.ResolvedGenre = value.ResolvedGenre;
					item2.Miss = value.Miss;
					if (value.Url != item2.Url)
					{
						links++;
						item2.Checked = 0L;
					}
					if (item2.Genre == "")
					{
						state.Catalog[item2.Id] = item2 with
						{
							Genre = value.Genre
						};
					}
					else
					{
						state.Catalog[item2.Id] = item2;
					}
				}
				else
				{
					state.Catalog[item2.Id] = item2;
					added++;
				}
			}
			if (ShouldPublishDuringCatalog(cfg, currentMode))
			{
				PublishCatalogEntries(cfg, result.Items.Select((Entry x) => state.Catalog[x.Id]), ct);
			}
			state.PagesInPass++;
			if (number < result.Total)
			{
				state.Page++;
			}
			else
			{
				state.Page = 1;
				if (!flix || ++state.Section == Source.Sections.Length)
				{
					if ((double)state.Catalog.Values.Count((Entry x) => !state.Seen.Contains(x.Id)) > (double)state.Catalog.Count * 0.2)
					{
						last = "Sikkerhed: kataloget er reduceret med mere end 20 %; gamle poster bevares.";
						foreach (Entry value3 in state.Catalog.Values)
						{
							value3.Miss = 0;
						}
					}
					else
					{
						KeyValuePair<string, Entry>[] array = state.Catalog.ToArray();
						for (int num = 0; num < array.Length; num++)
						{
							KeyValuePair<string, Entry> keyValuePair = array[num];
							if (state.Seen.Contains(keyValuePair.Key))
							{
								keyValuePair.Value.Miss = 0;
							}
							else if (++keyValuePair.Value.Miss >= 2)
							{
								state.Catalog.Remove(keyValuePair.Key);
								removed++;
							}
						}
					}
					state.Seen.Clear();
					state.Section = 0;
					state.CatalogComplete = true;
					Save();
					QueuePublicationScan(cfg);
					break;
				}
			}
			Save();
			QueuePublicationScan(cfg);
			UpdateDashboard();
			if (!full && i == 0 && state.Catalog.Count <= 20)
			{
				break;
			}
			await Task.Delay(1000, ct);
		}
	}

	internal static bool Matches(string group, Settings cfg)
	{
		string categoryMode = cfg.CategoryMode;
		if (!(categoryMode == "All"))
		{
			if (categoryMode == "Selected")
			{
				return (cfg.SelectedCategories ?? Array.Empty<string>()).Contains(group, StringComparer.OrdinalIgnoreCase);
			}
			return string.IsNullOrWhiteSpace(cfg.Filter) || cfg.Filter.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(group, StringComparer.OrdinalIgnoreCase);
		}
		return true;
	}

	internal void Publish(Settings cfg, Entry e, string group, int season, int ep, string url, string sub)
	{
		string text = e.Id + ((season >= 0) ? $"-{season}-{ep}" : "");
		if (!state.Paths.TryGetValue(text, out string value))
		{
			string path;
			if (e.Show)
			{
				path = "Serier";
			}
			else
			{
				path = (e.Other ? "Andet" : "Film");
			}
			if (cfg.ByGenre)
			{
				path = Path.Combine(path, Safe(group));
			}
			string text2 = Safe(e.Title) + ((e.Year == "") ? "" : (" (" + e.Year + ")")) + (e.Id.StartsWith("mp") ? "" : (" [tmdbid-" + e.Id.TrimStart('s') + "]"));
			value = ((season < 0) ? Path.Combine(path, text2, text2 + ".strm") : Path.Combine(path, text2, $"Season {season:00}", $"{text2} S{season:00}E{ep:00}.strm"));
			if (File.Exists(ResolvePath(cfg, value)) && File.ReadAllText(ResolvePath(cfg, value)).Trim() != url)
			{
				throw new InvalidDataException("Stien bruges allerede.");
			}
		}
		string text3 = ResolvePath(cfg, value);
		if (!string.Equals(state.Locations.GetValueOrDefault(text, Path.GetFullPath(Path.Combine(root, value))), text3, PathComparison) && File.Exists(text3) && File.ReadAllText(text3).Trim() != url)
		{
			throw new InvalidDataException("Den nye bibliotekssti indeholder allerede en anden fil.");
		}
		if (!File.Exists(text3))
		{
			Write(text3, url + "\n");
			created++;
		}
		else if (File.ReadAllText(text3).Trim() != url)
		{
			Write(text3, url + "\n");
			changed++;
		}
		state.Paths[text] = value;
		state.Locations[text] = text3;
		Dictionary<string, string> publishedKinds = state.PublishedKinds;
		string key = text;
		string value2;
		if (e.Other)
		{
			value2 = "Andet";
		}
		else
		{
			value2 = (e.Show ? "Afsnit" : "Film");
		}
		publishedKinds[key] = value2;
		state.PublishedGroups[text] = e.Title + "|" + e.Year;
		if (cfg.WriteNfo && e.Id.StartsWith("mp"))
		{
			TryWriteNfo(text3, e, season, ep);
		}
		if (sub != "" && !File.Exists(Path.ChangeExtension(text3, "da.vtt")))
		{
			Write(Path.ChangeExtension(text3, "da.vtt"), sub);
			changed++;
		}
	}

	private async Task Import(Entry e, Settings cfg, string prefix, CancellationToken ct)
	{
		string group = CategoryOf(e);
		if (e.Id.StartsWith("mp"))
		{
			if (!Matches(group, cfg))
			{
				return;
			}
			foreach (string item in new string[1] { e.Url }.Concat(e.Alternatives))
			{
				try
				{
					if (!DirectMedia.TryAddress(Source.Check(e.Url), item, out Uri direct) || !(await DirectMedia.Validate(direct, ct)).Valid)
					{
						continue;
					}
					string playbackUrl=direct.AbsoluteUri;
                    if(cfg.PythonEnabled){
                        var mediaId=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(e.Id+"|"+e.Season+"|"+e.Episode))).Substring(0,32).ToLowerInvariant();
                        var worker=Path.Combine(Path.GetDirectoryName(typeof(Plugin).Assembly.Location)!,"python","worker.py");
                        var bridge=new PythonBridge(cfg.PythonExecutable,worker,Path.Combine(Plugin.Current.Root,"python-registry.db"),cfg.PythonHosts);
                        var registered=await bridge.RegisterAsync(mediaId,"direct",direct.AbsoluteUri,ct);
                        if(!registered.GetProperty("ok").GetBoolean()) continue;
                        var resolved=await bridge.ResolveAsync(mediaId,ct);
                        if(!resolved.GetProperty("ok").GetBoolean()) continue;
                        playbackUrl=cfg.LocalUrl.TrimEnd('/')+"/WebKilder/Python/Play/"+mediaId;
                    }
                    Publish(cfg, e, group, e.Season, e.Episode, playbackUrl, "");
					state.Unverified.Remove(e.Id);
					return;
				}
				catch (HttpRequestException)
				{
				}
			}
			throw new InvalidDataException("Ingen gyldig direkte medieadresse.");
		}
		if (e.Imdb == "" || (group == "Øvrige" && !genres.ContainsKey(e.Id)))
		{
			string input = await Source.TitlePage(e.Url, ct);
			e.Imdb = Regex.Match(input, "data-id=\"" + e.Id.TrimStart('s') + "\"[^>]*data-imdb=\"(tt\\d+)\"").Groups[1].Value;
			if (group == "Øvrige")
			{
				group = Category(Regex.Match(input, "<td>Genre</td>\\s*<td>([^<,]+)").Groups[1].Value);
			}
		}
		e.ResolvedGenre = group;
		if (!Matches(group, cfg))
		{
			return;
		}
		List<Track> source;
		try
		{
			source = await Player(e.Imdb, e.Show, ct);
		}
		catch (HttpRequestException ex2)
		{
			throw new InvalidDataException("Afspiller · " + Source.Error(ex2), ex2);
		}
		int batch = 0;
		foreach (IGrouping<(int, int), Track> item2 in from track in source
			group track by (Season: track.Season, Ep: track.Ep))
		{
			string id = e.Id + "-" + item2.Key.Item1 + "-" + item2.Key.Item2;
			if (state.Checks.GetValueOrDefault(id) > Now)
			{
				continue;
			}
			if (batch++ >= 5)
			{
				e.Checked = Now - 604000;
				break;
			}
			try
			{
					var chosen = await selection.SelectAsync(Source.Hash(id) + ".m3u8", item2, Verify, ct);
					Track t = chosen.Track;
					string s = chosen.Playlist;
					string sub = "";
					bool embedded = Lines(s).Any(DanishLine);
					if (!embedded)
					{
						try
						{
							sub = await Subtitles(e.Imdb, t, cfg.External, ct);
						}
						catch when (!ct.IsCancellationRequested)
						{
						}
					}
					if (!e.Show && (embedded || cfg.External))
					{
						state.SubtitleRetryAt[e.Id] = Now + (embedded ? 604800 : 86400);
					}
					string text = Source.Hash(id) + ".m3u8";
					state.Play[text] = new Playback(e.Imdb, t.Season, t.Ep, prefix);
					Publish(cfg, e, group, t.Season, t.Ep, prefix + text, sub);
					state.Checks[id] = Now + 604800;
			}
			catch (Exception e2) when (!ct.IsCancellationRequested)
			{
				last = Source.Error(e2);
				failed++;
				state.Checks[id] = Now + 3600;
				e.Checked = Now - 601200;
			}
			if (e.Show)
			{
				await Task.Delay(1000, ct);
			}
		}
	}

	private async Task RetryFilmSubtitles(Settings cfg, CancellationToken ct)
	{
		int searched = 0;
		foreach (var (id, relative) in state.Paths)
		{
			if (searched >= 5)
			{
				break;
			}
			if (!state.Catalog.TryGetValue(id, out Entry value) || value.Show || value.Other || !Regex.IsMatch(value.Imdb, "^tt\\d+$") || state.SubtitleRetryAt.GetValueOrDefault(id) > Now)
			{
				continue;
			}
			string path = ResolvePath(cfg, relative);
			string subtitle = Path.ChangeExtension(path, "da.vtt");
			if (!File.Exists(path) || File.Exists(subtitle))
			{
				continue;
			}
			ct.ThrowIfCancellationRequested();
			message = "Søger efter danske undertekster · " + value.Title;
			searched++;
			try
			{
				string text3 = await Subtitles(value.Imdb, new Track(-1, -1, "", -1, ""), external: true, ct);
				if (text3.Length > 0 && !File.Exists(subtitle))
				{
					Write(subtitle, text3);
					changed++;
				}
				state.SubtitleRetryAt[id] = Now + 86400;
			}
			catch when (!ct.IsCancellationRequested)
			{
				state.SubtitleRetryAt[id] = Now + 3600;
			}
		}
	}

	public async Task Run(Settings cfg, ILibraryManager? library, IProgress<double>? progress, CancellationToken token, RunMode mode = RunMode.Normal)
	{
		bool flag = !cfg.Enabled;
		if (flag)
		{
			RunMode runMode = mode;
			bool flag2 = (((uint)(runMode - 5) <= 1u || (uint)(runMode - 8) <= 1u) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			message = "Import er slået fra.";
			return;
		}
		lock (gate)
		{
			if (active != null)
			{
				return;
			}
			active = CancellationTokenSource.CreateLinkedTokenSource(token);
		}
		CancellationToken ct = active.Token;
		added = (changed = (removed = (links = (failed = (created = 0)))));
		last = "";
		currentMode = mode;
		laneStatus = Array.Empty<LaneProgress>();
		catalogCapacity = 1;
		importCapacity = 1;
		publicationLibrary = library;
		queuedFileChanges = 0;
		lastPublicationScan = 0L;
		started = DateTimeOffset.UtcNow;
		percent = 0.0;
		UpdateDashboard();
		try
		{
			if (mode == RunMode.ResetCatalog)
			{
				Save();
				File.Copy(db, db + ".catalog-backup-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"), overwrite: false);
				ResetCursor(state);
				state.Catalog.Clear();
				state.Owners.Clear();
				state.FeedStatuses.Clear();
				state.Retry.Clear();
				state.Checks.Clear();
				state.MediaAttempts.Clear();
				last = "Katalog nulstillet. Biblioteksfiler og afspilningsregistreringer bevaret.";
				return;
			}
			if (mode == RunMode.SubtitleInventory)
			{
				last = "Undertekstoversigt opdateret.";
				return;
			}
			if (mode == RunMode.LibraryAudit)
			{
				AuditLibraries(cfg, writeTest: true);
				last = "Biblioteksmapper kontrolleret.";
				return;
			}
			if (mode == RunMode.PlaybackTest)
			{
				await CreatePlaybackTest(cfg, library, ct);
				return;
			}
			if (mode == RunMode.PublishCatalog)
			{
				if (state.Provider != ConfiguredProvider(cfg))
				{
					last = "Synkronisér de gemte kataloger først.";
					return;
				}
				HashSet<string> allowedFeeds = (cfg.UseMultipleSources ? (from x in FeedCatalog.ParseSources(cfg.CatalogSources)
					select x.Id).ToHashSet() : null);
				PublishCatalogEntries(cfg, state.Catalog.Values.Where((Entry entry) => allowedFeeds == null || (state.Owners.TryGetValue(entry.Id, out string value) && allowedFeeds.Contains(value))), ct);
				return;
			}
			RunMode runMode = mode;
			flag = (uint)(runMode - 1) <= 1u;
			bool catalogOnly = flag;
			bool flag3 = (mode == RunMode.Normal) | catalogOnly;
			if (mode == RunMode.FullCatalog)
			{
				ResetCursor(state);
			}
			if (flag3 && cfg.UseMultipleSources)
			{
				Feed[] feeds = FeedCatalog.ParseSources(cfg.CatalogSources);
				if (state.Provider != "multi-v1")
				{
					state.Provider = "multi-v1";
					state.Catalog.Clear();
					state.Owners.Clear();
					state.Retry.Clear();
					state.Checks.Clear();
					ResetCursor(state);
				}
				await SyncFeeds(cfg, feeds, ct);
				state.CatalogComplete = state.FeedStatuses.Count == feeds.Length && state.FeedStatuses.Values.All((FeedStatus x) => x.State == "OK");
			}
			else if (flag3)
			{
				await Catalog(cfg, ct, mode == RunMode.FullCatalog);
			}
			Save();
			UpdateDashboard();
			if (catalogOnly)
			{
				if (last == "")
				{
					last = (state.CatalogComplete ? "Kataloggennemgang afsluttet." : "Katalog gemt. Fortsæt fra næste side.") + (cfg.PublishDuringCatalog ? $" · {created} nye STRM-filer." : " · Kun katalog. Ingen STRM-publicering.");
				}
				return;
			}
			if (state.Provider != ConfiguredProvider(cfg))
			{
				last = "Kør katalogsynkronisering for de gemte kilder først.";
				return;
			}
			if (!Uri.TryCreate(cfg.LocalUrl, UriKind.Absolute, out Uri result) || result.Scheme != "http" || result.Host != "127.0.0.1" || result.UserInfo != "" || result.Query != "" || result.Fragment != "")
			{
				throw new InvalidDataException("Angiv Jellyfins lokale HTTP-adresse med 127.0.0.1.");
			}
			string prefix = result.AbsoluteUri.TrimEnd('/') + "/WebKilder/Play/";
			foreach (string value2 in LibraryFolders(cfg).Values)
			{
				Directory.CreateDirectory(value2);
			}
			HashSet<string> allowed = (cfg.UseMultipleSources ? (from x in FeedCatalog.ParseSources(cfg.CatalogSources)
				select x.Id).ToHashSet() : null);
			HashSet<string> published = state.Paths.Keys.Select((string k) => k.Split('-', 2)[0]).ToHashSet(StringComparer.Ordinal);
			Entry[] items = (from entry in state.Catalog.Values.Where((Entry entry) =>
				{
					bool flag4 = (entry.Show ? cfg.Shows : (entry.Other ? cfg.Other : cfg.Movies));
					string value;
					return flag4 && (!cfg.UseMultipleSources || (state.Owners.TryGetValue(entry.Id, out value) && allowed.Contains(value) && Matches(CategoryOf(entry), cfg))) && Eligible(mode, entry.Checked, state.Retry.GetValueOrDefault(entry.Id), published.Contains(entry.Id) && !state.Unverified.Contains(entry.Id), Now);
				})
				orderby (!state.Retry.TryGetValue(entry.Id, out RetryEntry value)) ? entry.Checked : value.NextAttempt, entry.Id
				select entry).ToArray();
			bool directOnly = cfg.UseMultipleSources || (items.Length != 0 && items.All(IsDirectCatalogEntry));
			items = ((!directOnly) ? items.Take(25).ToArray() : SelectFairBatch(items.Where(IsDirectCatalogEntry).ToArray(), cfg, (Entry entry) => state.Owners.GetValueOrDefault(entry.Id, "Enkeltkilde")));
			if (cfg.External && cfg.Movies && mode == RunMode.Normal)
			{
				await RetryFilmSubtitles(cfg, ct);
			}
			if (items.Length == 0)
			{
				last = "Ingen titler klar til denne handling.";
				return;
			}
			if (directOnly)
			{
				await ImportDirectWorkers(items, cfg, progress, ct);
				return;
			}
			int i = 0;
			Entry[] array = items;
			foreach (Entry e in array)
			{
				ct.ThrowIfCancellationRequested();
				Engine engine = this;
				DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(45, 6);
				defaultInterpolatedStringHandler.AppendLiteral("Tester ");
				int num2 = i + 1;
				i = num2;
				defaultInterpolatedStringHandler.AppendFormatted(num2);
				defaultInterpolatedStringHandler.AppendLiteral("/");
				defaultInterpolatedStringHandler.AppendFormatted(items.Length);
				defaultInterpolatedStringHandler.AppendLiteral(" · ");
				defaultInterpolatedStringHandler.AppendFormatted(e.Title);
				defaultInterpolatedStringHandler.AppendLiteral("\n");
				defaultInterpolatedStringHandler.AppendFormatted(state.Catalog.Count);
				defaultInterpolatedStringHandler.AppendLiteral(" i kataloget · ");
				defaultInterpolatedStringHandler.AppendFormatted(created);
				defaultInterpolatedStringHandler.AppendLiteral(" nye filer · ");
				defaultInterpolatedStringHandler.AppendFormatted(failed);
				defaultInterpolatedStringHandler.AppendLiteral(" fejl");
				engine.message = defaultInterpolatedStringHandler.ToStringAndClear();
				percent = 100.0 * (double)i / (double)(items.Length + 1);
				progress?.Report(percent);
				UpdateDashboard();
				e.Checked = Now;
				Interlocked.Increment(ref activeImportWorkers);
				try
				{
					int priorFailed = failed;
					await Import(e, cfg, prefix, ct);
					if (failed > priorFailed)
					{
						RememberFailure(e, last);
					}
					else
					{
						state.Retry.Remove(e.Id);
					}
				}
				catch (OperationCanceledException) when (ct.IsCancellationRequested)
				{
					e.Checked = 0L;
					throw;
				}
				catch (Exception e2) when (!ct.IsCancellationRequested)
				{
					last = Source.Error(e2);
					failed++;
					e.Checked = Now - 601200;
					RememberFailure(e, last);
				}
				finally
				{
					Interlocked.Decrement(ref activeImportWorkers);
				}
				if (i % 5 == 0)
				{
					Save();
				}
				await Task.Delay(1500, ct);
			}
			percent = 100.0;
			progress?.Report(100.0);
		}
		catch (OperationCanceledException) when (ct.IsCancellationRequested)
		{
			last = "Stoppet efter ønske.";
		}
		catch (Exception e3)
		{
			last = Source.Error(e3);
			failed++;
		}
		finally
		{
			try
			{
				Engine engine2 = this;
				string text = (state.Summary = $"{DateTime.Now:g} · {ModeLabel(mode)} · {(ct.IsCancellationRequested ? "Stoppet" : ((failed > 0) ? "Afsluttet med fejl" : "Afsluttet"))}\nKatalog {state.Catalog.Count} · tilføjet {added} · fjernet {removed} · nye links {links}\nBibliotek {state.Paths.Count} · nye filer {created} · opdateret {changed} · fejl {failed}\n{last}");
				engine2.message = text;
				state.History.Insert(0, new SyncReport(started, DateTimeOffset.UtcNow, ct.IsCancellationRequested, added, removed, created, changed, failed));
				if (state.History.Count > 10)
				{
					state.History.RemoveRange(10, state.History.Count - 10);
				}
				RefreshSubtitleOverview();
				if (mode != RunMode.LibraryAudit)
				{
					AuditLibraries(cfg, writeTest: false);
				}
				Save();
				QueuePublicationScan(cfg, final: true);
			}
			catch (Exception e4)
			{
				message = message + "\n" + Source.Error(e4);
			}
			lock (gate)
			{
				active.Dispose();
				active = null;
				publicationLibrary = null;
				ClearActiveLanes();
				UpdateDashboard();
			}
		}
	}

	private async Task SyncFeeds(Settings cfg, Feed[] feeds, CancellationToken ct)
	{
		string text = Source.Hash(JsonSerializer.Serialize(new { cfg.CategoryMode, cfg.SelectedCategories, cfg.Movies, cfg.Shows, cfg.Other, cfg.ByGenre, cfg.MoviesPath, cfg.ShowsPath, cfg.OtherPath, cfg.WriteNfo }));
		if (state.Preferences != text)
		{
			foreach (Entry value in state.Catalog.Values)
			{
				value.Checked = 0L;
			}
			state.Retry.Clear();
			state.Preferences = text;
		}
		HashSet<string> enabled = feeds.Select((Feed f) => f.Id).ToHashSet();
		string[] array = (from kv in state.Owners
			where !enabled.Contains(kv.Value)
			select kv.Key).ToArray();
		foreach (string key in array)
		{
			state.Catalog.Remove(key);
			state.Owners.Remove(key);
			state.Retry.Remove(key);
		}
		array = state.FeedStatuses.Keys.Where((string id) => !enabled.Contains(id)).ToArray();
		foreach (string key2 in array)
		{
			state.FeedStatuses.Remove(key2);
		}
		await FetchFeedsWithWorkers(feeds, cfg, ct);
	}

	internal static long RetryDelay(int attempts)
	{
		return Math.Min(86400L, 3600 * (1L << Math.Clamp(attempts - 1, 0, 5)));
	}

	private void RememberFailure(Entry e, string reason)
	{
		int attempts = Math.Min(1000, (!state.Retry.TryGetValue(e.Id, out RetryEntry value)) ? 1 : (value.Attempts + 1));
		state.Retry[e.Id] = new RetryEntry(e.Id, e.Title, attempts, Now + RetryDelay(attempts), reason);
	}

	public bool RequestRetry(Settings cfg, ILibraryManager? library)
	{
		return RequestRun(cfg, library, RunMode.RetryFailed);
	}

	private PendingTitle[] UnpublishedTitles()
	{
		HashSet<string> published = state.Paths.Keys.Select((string k) => k.Split('-', 2)[0]).ToHashSet(StringComparer.Ordinal);
		return (from e in state.Catalog.Values
			where !published.Contains(e.Id)
			orderby e.Title, e.Id
			select new PendingTitle(e.Title, (state.Owners.TryGetValue(e.Id, out string value) && state.FeedStatuses.TryGetValue(value, out FeedStatus value2)) ? value2.Name : "Tidligere katalog", CategoryOf(e))).ToArray();
	}

	internal static XElement BuildNfo(Entry e)
	{
		return new XElement(e.Show ? "tvshow" : "movie", new XElement("title", e.Title), Regex.IsMatch(e.Year, "^\\d{4}$") ? new XElement("year", e.Year) : null);
	}

	private void TryWriteNfo(string dest, Entry e, int season, int ep)
	{
		if (e.Other)
		{
			return;
		}
		try
		{
			string path = ((season >= 0) ? Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(dest)), "tvshow.nfo") : Path.ChangeExtension(dest, "nfo"));
			if (File.Exists(path))
			{
				return;
			}
			using FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
			BuildNfo(e).Save((Stream)stream);
			changed++;
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	internal static bool ShouldPublishDuringCatalog(Settings cfg, RunMode mode)
	{
		bool flag = cfg.PublishDuringCatalog;
		if (flag)
		{
			bool flag2 = (uint)mode <= 2u;
			flag = flag2;
		}
		return flag;
	}

	private void QueuePublicationScan(Settings cfg, bool final = false)
	{
		int num = created + changed;
		if (!cfg.Scan || publicationLibrary == null || num <= queuedFileChanges || (!final && lastPublicationScan != 0L && Now - lastPublicationScan < 120))
		{
			return;
		}
		try
		{
			publicationLibrary.QueueLibraryScan();
			queuedFileChanges = num;
			lastPublicationScan = Now;
		}
		catch (Exception e)
		{
			last = "Biblioteksscanning kunne ikke startes: " + Source.Error(e);
		}
	}

	internal static bool IsDirectCatalogEntry(Entry e)
	{
		if (e.Id.StartsWith("mp", StringComparison.Ordinal) && (!e.Show || (e.Season >= 0 && e.Episode >= 0)) && Uri.TryCreate(e.Url, UriKind.Absolute, out Uri result) && result.Scheme == "https" && result.IsDefaultPort && result.UserInfo == "")
		{
			return DirectMedia.Format(result) != "Ukendt";
		}
		return false;
	}

	internal void PublishCatalogEntries(Settings cfg, IEnumerable<Entry> entries, CancellationToken ct)
	{
		int num = created;
		foreach (Entry entry in entries)
		{
			ct.ThrowIfCancellationRequested();
			if (!IsDirectCatalogEntry(entry) || !(entry.Show ? cfg.Shows : (entry.Other ? cfg.Other : cfg.Movies)) || !Matches(CategoryOf(entry), cfg))
			{
				continue;
			}
			string key = entry.Id + ((entry.Season >= 0) ? $"-{entry.Season}-{entry.Episode}" : "");
			try
			{
				if (!state.Paths.TryGetValue(key, out string value) || !File.Exists(ResolvePath(cfg, value)))
				{
					Publish(cfg, entry, CategoryOf(entry), entry.Season, entry.Episode, Source.Check(entry.Url).AbsoluteUri, "");
					state.Unverified.Add(entry.Id);
					entry.Checked = 0L;
					message = "Katalog → bibliotek · " + entry.Title + " · " + created + " nye STRM-filer";
					if (created - num >= 100)
					{
						Save();
						QueuePublicationScan(cfg);
						UpdateDashboard();
						num = created;
					}
				}
			}
			catch (Exception e) when (!ct.IsCancellationRequested)
			{
				last = Source.Error(e);
				failed++;
				RememberFailure(entry, last);
			}
		}
	}

	private void AuditLibraries(Settings cfg, bool writeTest)
	{
		List<FolderAudit> list = new List<FolderAudit>();
		Dictionary<string, string> dictionary;
		try
		{
			dictionary = LibraryFolders(cfg);
		}
		catch (Exception e)
		{
			libraryAudit = new FolderAudit[1]
			{
				new FolderAudit("Mapper", "", Exists: false, null, null, Source.Error(e))
			};
			return;
		}
		foreach (var (kind, text3) in dictionary)
		{
			bool? writable = null;
			int? strmFiles = null;
			string error = "";
			try
			{
				if (writeTest)
				{
					Directory.CreateDirectory(text3);
					string path = Path.Combine(text3, ".webkilder-write-" + Guid.NewGuid().ToString("N") + ".tmp");
					try
					{
						using (FileStream fileStream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
						{
							fileStream.WriteByte(1);
						}
						writable = true;
					}
					finally
					{
						if (File.Exists(path))
						{
							File.Delete(path);
						}
					}
				}
				strmFiles = (Directory.Exists(text3) ? Directory.EnumerateFiles(text3, "*.strm", new EnumerationOptions
				{
					RecurseSubdirectories = true,
					AttributesToSkip = FileAttributes.ReparsePoint,
					IgnoreInaccessible = false
				}).Count() : 0);
			}
			catch (Exception e2)
			{
				if (writeTest && writable != true)
				{
					writable = false;
				}
				error = Source.Error(e2);
			}
			list.Add(new FolderAudit(kind, text3, Directory.Exists(text3), writable, strmFiles, error));
		}
		libraryAudit = list.ToArray();
	}

	private void LoadPlaybackEvidence()
	{
		try
		{
			if (File.Exists(EvidencePath))
			{
				evidence = JsonSerializer.Deserialize<Dictionary<string, PlaybackEvidence>>(File.ReadAllText(EvidencePath)) ?? new Dictionary<string, PlaybackEvidence>();
			}
		}
		catch
		{
			evidence = new Dictionary<string, PlaybackEvidence>();
		}
	}

	private void UpdatePublishedInventory()
	{
		publishedInventory = state.Paths.Select((KeyValuePair<string, string> kv) =>
		{
			string[] source = kv.Value.Split(new char[2]
			{
				Path.DirectorySeparatorChar,
				Path.AltDirectorySeparatorChar
			}, StringSplitOptions.RemoveEmptyEntries);
			IReadOnlyDictionary<string, string> publishedKinds = state.PublishedKinds;
			string key = kv.Key;
			string text = source.FirstOrDefault();
			string defaultValue = ((text == "Film") ? "Film" : ((!(text == "Serier")) ? "Andet" : "Afsnit"));
			string valueOrDefault = publishedKinds.GetValueOrDefault(key, defaultValue);
			string valueOrDefault2 = state.PublishedGroups.GetValueOrDefault(kv.Key, kv.Key.Split('-', 2)[0]);
			return new PublishedMedia(kv.Key, kv.Value, valueOrDefault, valueOrDefault2);
		}).ToArray();
	}

	private static string? Fingerprint(string path)
	{
		try
		{
			FileInfo fileInfo = new FileInfo(path);
			if (!fileInfo.Exists || fileInfo.Length > 65536)
			{
				return null;
			}
			return Source.Hash(File.ReadAllText(path).Trim());
		}
		catch
		{
			return null;
		}
	}

	private PublishedMedia? FindPublished(string path)
	{
		Settings configuration = ((BasePlugin<Settings>)(object)Plugin.Current).Configuration;
		PublishedMedia[] array = publishedInventory;
		foreach (PublishedMedia publishedMedia in array)
		{
			try
			{
				if (string.Equals(ResolvePath(configuration, publishedMedia.Relative), path, PathComparison))
				{
					return publishedMedia;
				}
			}
			catch
			{
			}
		}
		return null;
	}

	internal void ObserveStart(string? session, string? path, long position)
	{
		if (string.IsNullOrEmpty(session) || string.IsNullOrEmpty(path) || !path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase) || FindPublished(path) == null)
		{
			return;
		}
		string text = Fingerprint(path);
		if (text == null)
		{
			return;
		}
		if (starts.Count >= 1000)
		{
			KeyValuePair<string, PlaybackStartMark>[] array = starts.Where((KeyValuePair<string, PlaybackStartMark> kv) => Now - kv.Value.At > 86400).ToArray();
			foreach (KeyValuePair<string, PlaybackStartMark> keyValuePair in array)
			{
				starts.TryRemove(keyValuePair.Key, out PlaybackStartMark _);
			}
		}
		if (starts.Count < 1000)
		{
			starts[session] = new PlaybackStartMark(path, text, position, Now);
		}
	}

	internal static bool EnoughProgress(long initial, long current, long seconds)
	{
		if (seconds >= 10)
		{
			return current - initial >= TimeSpan.FromSeconds(10L).Ticks;
		}
		return false;
	}

	internal void ObserveProgress(string? session, string? path, long position)
	{
		if (string.IsNullOrEmpty(session) || string.IsNullOrEmpty(path) || !starts.TryGetValue(session, out PlaybackStartMark value) || !string.Equals(value.Path, path, PathComparison) || !EnoughProgress(value.Position, position, Now - value.At) || Fingerprint(path) != value.Fingerprint)
		{
			return;
		}
		PublishedMedia publishedMedia = FindPublished(path);
		if (!(publishedMedia == null))
		{
			lock (evidenceGate)
			{
				evidence[publishedMedia.Id] = new PlaybackEvidence(value.Fingerprint, Now);
				Write(EvidencePath, JsonSerializer.Serialize(evidence));
			}
			starts.TryRemove(session, out PlaybackStartMark _);
		}
	}

	internal void ForgetStart(string? session)
	{
		if (!string.IsNullOrEmpty(session))
		{
			starts.TryRemove(session, out PlaybackStartMark _);
		}
	}

    internal static IEnumerable<PublishedMedia[]> GroupPublishedByPath(IEnumerable<PublishedMedia> inventory,Func<string,string> resolve){
        var comparer=OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
        var groups=new Dictionary<string,List<PublishedMedia>>(comparer);
        foreach(var item in inventory){
            string? path;
            try{path=resolve(item.Relative);}catch{path=null;}
            if(path==null){yield return new[]{item};continue;}
            if(!groups.TryGetValue(path,out var group))groups[path]=group=new();
            group.Add(item);
        }
        foreach(var group in groups.Values)yield return group.OrderBy(m=>m.Id,StringComparer.Ordinal).ToArray();
    }
    internal PlaybackOverview GetPlaybackOverview(Settings cfg){
        Dictionary<string,PlaybackEvidence> marks;lock(evidenceGate)marks=new(evidence);
        int films=0,episodes=0,importedFilms=0,importedEpisodes=0,missing=0,unconfirmed=0,testStage=0;
        var series=new HashSet<string>();var importedSeries=new HashSet<string>();
        foreach(var aliases in GroupPublishedByPath(publishedInventory,r=>ResolvePath(cfg,r))){
            var m=aliases[0];
            string? hash=null;try{hash=Fingerprint(ResolvePath(cfg,m.Relative));}catch{}
            bool verified=hash!=null&&aliases.Any(a=>marks.TryGetValue(a.Id,out var mark)&&mark.Fingerprint==hash);
            if(aliases.Any(a=>a.Id==TestId)){testStage=verified?2:hash!=null?1:0;continue;}
            if(hash==null){missing++;continue;}
            if(m.Kind=="Film"){importedFilms++;if(verified)films++;}
            if(m.Kind=="Afsnit"){importedEpisodes++;importedSeries.Add(m.Group);if(verified){episodes++;series.Add(m.Group);}}
            if(!verified)unconfirmed++;
        }
        return new(films,series.Count,episodes,importedFilms,importedSeries.Count,importedEpisodes,missing,unconfirmed,testStage,testStage==2?"Jellyfin har rapporteret mindst 10 sekunders afspilningsfremdrift.":testStage==1?"Testfil findes. Åbn testfilmen fra indekset i Jellyfin og afspil i mindst 20 sekunder.":testDetail);
    }


    Task CreatePlaybackTest(Settings cfg,ILibraryManager? library,CancellationToken ct){
        ct.ThrowIfCancellationRequested();
        // This fixture never uses a remote media provider or an additional service.
        // Keep the existing test ID, so upgrading does not register duplicate test films.
        testDetail="Kontrollerer indbygget testmedie …";
        try{
            _=TestMedia.Value;
            if(!Uri.TryCreate(cfg.LocalUrl,UriKind.Absolute,out var local)||local.Scheme!="http"||local.Host!="127.0.0.1"||local.UserInfo!=""||local.Query!=""||local.Fragment!="")
                throw new InvalidDataException("Angiv Jellyfins lokale HTTP-adresse med 127.0.0.1.");
            var url=local.AbsoluteUri.TrimEnd('/')+"/WebKilder/TestMedia.mp4";
            var entry=new Entry(TestId,TestTitle,"",url);
            Publish(cfg,entry,"Test",-1,-1,url,"");
            Save();UpdatePublishedInventory();
            library?.QueueLibraryScan();
            testDetail="Indbygget testfilm skrevet. Find den i Jellyfin efter scanning.";
            last=testDetail;
        }catch(Exception ex) when(!ct.IsCancellationRequested){
            testDetail="Testfilen kunne ikke oprettes: "+Source.Error(ex);last=testDetail;failed++;
        }
        return Task.CompletedTask;
    }

	private static string Media(string url)
	{
		if (!Source.Check(url).Host.EndsWith(".interkh.com", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Ukendt mediedomæne.");
		}
		return url;
	}

	private static JsonElement Field(string raw, string field)
	{
		Match match = Regex.Match(raw, "\\b" + field + "\\s*:\\s*(?=[\\[{])");
		if (!match.Success)
		{
			return default;
		}
		Encoding uTF = Encoding.UTF8;
		int num = match.Index + match.Length;
		Utf8JsonReader reader = new Utf8JsonReader(uTF.GetBytes(raw.Substring(num, raw.Length - num)));
		using JsonDocument jsonDocument = JsonDocument.ParseValue(ref reader);
		return jsonDocument.RootElement.Clone();
	}

	private static int Original(JsonElement audio)
	{
		if (audio.ValueKind == JsonValueKind.Object && audio.TryGetProperty("names", out var value))
		{
			int num = 0;
			foreach (JsonElement item in value.EnumerateArray())
			{
				if (Regex.IsMatch(item.ToString(), "original|оригинал|оригінал", RegexOptions.IgnoreCase))
				{
					return num;
				}
				num++;
			}
		}
		return -1;
	}

	private static string Danish(JsonElement cc)
	{
		if (cc.ValueKind == JsonValueKind.Array)
		{
			foreach (JsonElement item in cc.EnumerateArray())
			{
				if (item.TryGetProperty("name", out var value) && Regex.IsMatch(value.ToString(), "^(da|dk|dan|danish|dansk|дат\\w*|данськ\\w*)\\b", RegexOptions.IgnoreCase) && item.TryGetProperty("url", out var value2))
				{
					return value2.ToString();
				}
			}
		}
		return "";
	}

	internal static List<Track> ParsePlayer(string raw, bool series)
	{
		List<Track> list = new List<Track>();
		if (series)
		{
			JsonElement jsonElement = Field(raw, "seasons");
			if (jsonElement.ValueKind == JsonValueKind.Array)
			{
				foreach (JsonElement item in jsonElement.EnumerateArray())
				{
					if ((item.TryGetProperty("blocked", out var value) && value.ValueKind == JsonValueKind.True) || !int.TryParse(item.GetProperty("season").ToString(), out var result) || !item.TryGetProperty("episodes", out var value2))
					{
						continue;
					}
					foreach (JsonElement item2 in value2.EnumerateArray())
					{
						if (item2.TryGetProperty("hls", out var value3) && int.TryParse(item2.GetProperty("episode").ToString(), out var result2))
						{
							item2.TryGetProperty("audio", out var value4);
							item2.TryGetProperty("cc", out var value5);
							if (value3.ToString().StartsWith("https://", StringComparison.Ordinal))
							{
								list.Add(new Track(result, result2, value3.ToString(), Original(value4), Danish(value5)));
							}
						}
					}
				}
			}
		}
		else
		{
			foreach (Match item3 in Regex.Matches(raw, "https://[\\w.-]+\\.interkh\\.com/[^\"'\\s]+?/master\\.m3u8(?:\\?[\\w=&.%-]+)?"))
			{
				list.Add(new Track(-1, -1, item3.Value, Original(Field(raw, "audio")), Danish(Field(raw, "cc"))));
			}
		}
		if (list.Count == 0)
		{
			throw new InvalidDataException("Ingen genkendelige videolinks.");
		}
		return list.DistinctBy((Track x) => x.Url).ToList();
	}

	private static async Task<List<Track>> Player(string imdb, bool series, CancellationToken ct)
	{
		if (!Regex.IsMatch(imdb, "^tt\\d+$"))
		{
			throw new InvalidDataException("IMDb-id mangler.");
		}
		return ParsePlayer(await Source.Text("https://api.insertunit.ws/embed/imdb/" + imdb, ct), series);
	}

	private static string Resolve(string url, string link)
	{
		return Media(new Uri(new Uri(url), link.Trim()).AbsoluteUri);
	}

	private static string[] Lines(string s)
	{
		return s.Replace("\r", "").Split('\n');
	}

	private static IEnumerable<string> Links(string s)
	{
		return from x in Lines(s)
			where x.Length > 0 && x[0] != '#'
			select x;
	}

	private static bool Video(byte[] b)
	{
		if (b.Length < 752)
		{
			return false;
		}
		for (int i = 0; i + 188 <= b.Length; i += 188)
		{
			if (b[i] != 71)
			{
				return false;
			}
			if ((b[i + 1] & 0x40) == 0 || (b[i + 3] & 0x10) == 0 || (b[i + 3] & 0xC0) != 0)
			{
				continue;
			}
			int num = (((b[i + 3] & 0x20) == 0) ? 4 : (5 + b[i + 4]));
			if (num < 184 && b[i + num] == 0 && b[i + num + 1] == 0 && b[i + num + 2] == 1)
			{
				byte b2 = b[i + num + 3];
				if (b2 >= 224 && b2 < 240)
				{
					return true;
				}
			}
		}
		return false;
	}

	internal static async Task<string> Verify(Track t, CancellationToken ct)
	{
		string master = await Source.Text(Media(t.Url), ct);
		if (!master.StartsWith("#EXTM3U"))
		{
			throw new InvalidDataException("Ugyldig HLS.");
		}
		bool isMediaPlaylist = master.Contains("#EXTINF:");
		IEnumerable<string> enumerable;
		if (!isMediaPlaylist)
		{
			enumerable = Links(master).Distinct().Take(8);
		}
		else
		{
			IEnumerable<string> enumerable2 = new string[1] { t.Url };
			enumerable = enumerable2;
		}
		IEnumerable<string> enumerable3 = enumerable;
		foreach (string link in enumerable3)
		{
			try
			{
				string url = Resolve(t.Url, link);
				string text = ((!isMediaPlaylist) ? (await Source.Text(url, ct)) : master);
				string text2 = text;
				if (!text2.StartsWith("#EXTM3U") || !text2.Contains("#EXTINF:") || Regex.IsMatch(text2, "#EXT-X-KEY:METHOD=(?!NONE(?:,|\\s|$))") || !Video(await Source.Get(Resolve(url, Links(text2).First()), ct, sample: true)))
				{
					continue;
				}
				return isMediaPlaylist ? master : KeepVariant(master, link);
			}
			catch when (!ct.IsCancellationRequested)
			{
			}
		}
		throw new InvalidDataException("Ingen bekræftet TS-video.");
	}

	internal static string KeepVariant(string master, string selected)
	{
		string[] array = Lines(master);
		List<string> list = new List<string>();
		bool flag = false;
		for (int i = 0; i < array.Length; i++)
		{
			string text = array[i];
			if (text.StartsWith("#EXT-X-I-FRAME-STREAM-INF:"))
			{
				continue;
			}
			if (text.StartsWith("#EXT-X-STREAM-INF:") && i + 1 < array.Length)
			{
				string text2 = array[++i];
				if (!flag && text2 == selected)
				{
					list.Add(text);
					list.Add(text2);
					flag = true;
				}
			}
			else if (string.IsNullOrWhiteSpace(text) || text.StartsWith('#'))
			{
				list.Add(text);
			}
		}
		if (!flag)
		{
			throw new InvalidDataException("Den testede variant findes ikke i masterlisten.");
		}
		return string.Join('\n', list);
	}

	private static bool DanishLine(string l)
	{
		if (l.StartsWith("#EXT-X-MEDIA:TYPE=SUBTITLES"))
		{
			return Regex.IsMatch(l, "LANGUAGE=\"(da|dan|da-DK)\"", RegexOptions.IgnoreCase);
		}
		return false;
	}

	private static async Task<string> Subtitles(string imdb, Track t, bool external, CancellationToken ct)
	{
		if (t.Subtitle != "")
		{
			try
			{
				string text = await Download(Media(t.Subtitle));
				if (text != "")
				{
					return text;
				}
			}
			catch when (!ct.IsCancellationRequested)
			{
			}
		}
		if (!external)
		{
			return "";
		}
		string text2 = ((t.Season < 0) ? ("movie/" + imdb) : $"series/{imdb}:{t.Season}:{t.Ep}");
		using (JsonDocument json = JsonDocument.Parse(await Source.Text("https://opensubtitles-v3.strem.io/subtitles/" + text2 + ".json", ct)))
		{
			int tries = 0;
			foreach (JsonElement item in json.RootElement.GetProperty("subtitles").EnumerateArray())
			{
				string text3 = item.GetProperty("lang").ToString();
				bool flag = ((text3 == "da" || text3 == "dan") ? true : false);
				if (!flag || (t.Season >= 0 && (!item.TryGetProperty("season", out var value) || value.ToString() != t.Season.ToString() || !item.TryGetProperty("episode", out var value2) || value2.ToString() != t.Ep.ToString())))
				{
					continue;
				}
				string text4 = item.GetProperty("url").ToString();
				if (!Regex.IsMatch(text4, "^https://subs\\d*\\.strem\\.io/en/download/subencoding-stremio-utf8/src-api/file/\\d+$"))
				{
					continue;
				}
				int num = tries + 1;
				tries = num;
				if (num > 3)
				{
					break;
				}
				try
				{
					string text5 = await Download(text4);
					if (text5 != "")
					{
						return text5;
					}
				}
				catch when (!ct.IsCancellationRequested)
				{
				}
			}
			return "";
		}
		async Task<string> Download(string u)
		{
			Encoding uTF = Encoding.UTF8;
			string text6 = uTF.GetString(await Source.Get(u, ct, sample: false, 3000000)).TrimStart('\ufeff').Replace("\r", "");
			if (!Regex.IsMatch(text6, "\\d\\d:\\d\\d:\\d\\d[.,]\\d{3}\\s+-->"))
			{
				return "";
			}
			return text6.StartsWith("WEBVTT") ? text6 : ("WEBVTT\n\n" + Regex.Replace(text6, "(\\d\\d:\\d\\d:\\d\\d),(\\d{3})", "$1.$2"));
		}
	}

	private string Register(string url, string prefix)
	{
		string text = Source.Hash(prefix + url) + (new Uri(url).AbsolutePath.EndsWith(".m3u8") ? ".m3u8" : ".ts");
		if (routes.TryAdd(text, new Route(url, prefix)))
		{
			queue.Enqueue(text);
		}
		string result;
		while (routes.Count > 90000 && queue.TryDequeue(out result))
		{
			routes.TryRemove(result, out Route _);
		}
		return prefix + text;
	}

	internal string Rewrite(string raw, string url, string prefix, int original = -1)
	{
		if (!raw.StartsWith("#EXTM3U"))
		{
			throw new InvalidDataException("Ugyldig videoliste.");
		}
		string[] array = Lines(raw);
		Dictionary<string, List<string>> dictionary = (from l in array
			where l.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO")
			group l by Regex.Match(l, "GROUP-ID=\"[^\"]+\"").Value).ToDictionary((IGrouping<string, string> g) => g.Key, (IGrouping<string, string> g) => g.ToList());
		bool flag = array.Any(DanishLine);
		for (int num = 0; num < array.Length; num++)
		{
			string text = array[num];
			bool? flag2 = null;
			if (text.StartsWith("#EXT-X-MEDIA:TYPE=AUDIO") && original >= 0)
			{
				List<string> list = dictionary[Regex.Match(text, "GROUP-ID=\"[^\"]+\"").Value];
				if (list.Count > original)
				{
					flag2 = list.IndexOf(text) == original;
				}
			}
			if (flag && text.StartsWith("#EXT-X-MEDIA:TYPE=SUBTITLES"))
			{
				flag2 = DanishLine(text);
			}
			if (flag2.HasValue)
			{
				text = Regex.Replace(text, ",DEFAULT=(YES|NO)", "") + (flag2.Value ? ",DEFAULT=YES" : ",DEFAULT=NO");
			}
			if (text.StartsWith('#'))
			{
				text = Regex.Replace(text, "URI=\"([^\"]+)\"", (Match m) => "URI=\"" + Register(Resolve(url, m.Groups[1].Value), prefix) + "\"");
			}
			else if (text.Trim().Length > 0)
			{
				text = Register(Resolve(url, text), prefix);
			}
			array[num] = text;
		}
		return string.Join('\n', array);
	}

	public async Task<(byte[], string)> Stream(string key, CancellationToken ct)
	{
		if (routes.TryGetValue(key, out Route r))
		{
			if (key.EndsWith(".ts"))
			{
				return (await Source.Get(r.Url, ct, sample: false, 32000000), "video/mp2t");
			}
			Encoding uTF = Encoding.UTF8;
			return (uTF.GetBytes(Rewrite(await Source.Text(r.Url, ct), r.Url, r.Prefix)), "application/vnd.apple.mpegurl");
		}
		if (!state.Play.TryGetValue(key, out Playback p))
		{
			throw new InvalidDataException();
		}
		var fresh = await Player(p.Imdb, p.Season >= 0, ct);
		var chosen = await selection.SelectAsync(key, fresh.Where(x => x.Season == p.Season && x.Ep == p.Ep), Verify, ct);
		return (Encoding.UTF8.GetBytes(Rewrite(chosen.Playlist, chosen.Track.Url, p.Prefix, chosen.Track.Original)), "application/vnd.apple.mpegurl");
	}

	internal static int WorkerLimit(int requested)
	{
		return Math.Clamp(requested, 1, 16);
	}

	internal static string SectionLabel(int section)
	{
		return section switch
		{
			0 => "Hovedkatalog", 
			1 => "Film", 
			2 => "Serier", 
			3 => "Anime", 
			4 => "Koreansk", 
			5 => "Vivamax", 
			6 => "Populært", 
			7 => "Topliste", 
			_ => "Katalog", 
		};
	}

	internal static string ModeLabel(RunMode mode)
	{
		return mode switch
		{
			RunMode.FullCatalog => "Fuld kataloggennemgang", 
			RunMode.ContinueCatalog => "Fortsæt katalog", 
			RunMode.ImportMissing => "Importér manglende", 
			RunMode.RetryFailed => "Genforsøg", 
			RunMode.ResetCatalog => "Nulstil katalog", 
			RunMode.SubtitleInventory => "Undertekstoversigt", 
			RunMode.PublishCatalog => "Skriv katalog til bibliotek", 
			RunMode.LibraryAudit => "Kontrollér biblioteksmapper", 
			RunMode.PlaybackTest => "Test Jellyfin-afspilningskæden", 
			_ => "Automatisk synkronisering", 
		};
	}

	internal static void ResetCursor(State s)
	{
		s.Section = 0;
		s.Page = 1;
		s.Seen.Clear();
		s.PagesInPass = 0;
		s.CatalogComplete = false;
	}

	private static string ConfiguredProvider(Settings cfg)
	{
		if (cfg.UseMultipleSources)
		{
			return "multi-v1";
		}
		Uri uri = Source.Check(cfg.Source.Trim());
		if (!Source.Flix(uri))
		{
			return Source.Hash(uri.AbsoluteUri);
		}
		return "flix";
	}

	internal static bool Eligible(RunMode mode, long checkedAt, RetryEntry? retry, bool published, long now)
	{
		if (mode == RunMode.RetryFailed)
		{
			if (retry != null)
			{
				return retry.NextAttempt <= now;
			}
			return false;
		}
		if ((mode == RunMode.ImportMissing) & published)
		{
			return false;
		}
		if (retry != null)
		{
			return retry.NextAttempt <= now;
		}
		return checkedAt < now - 604800;
	}

	internal static string KindOf(Entry e)
	{
		if (!e.Other)
		{
			if (!e.Show)
			{
				return "Film";
			}
			if (e.Season < 0)
			{
				return "Serie";
			}
			return "Afsnit";
		}
		return "Andet";
	}

	internal static CatalogTypes CountTypes(IEnumerable<Entry> entries)
	{
		int num = 0;
		int num2 = 0;
		int num3 = 0;
		int num4 = 0;
		foreach (Entry entry in entries)
		{
			switch (KindOf(entry))
			{
			case "Film":
				num++;
				break;
			case "Serie":
				num2++;
				break;
			case "Afsnit":
				num3++;
				break;
			default:
				num4++;
				break;
			}
		}
		return new CatalogTypes(num, num2, num3, num4);
	}

	private CatalogRow[] CatalogRows()
	{
		HashSet<string> published = state.Paths.Keys.Select((string k) => k.Split('-', 2)[0]).ToHashSet(StringComparer.Ordinal);
		return (from e in state.Catalog.Values
			orderby e.Title, e.Id
			select e).Select((Entry e) =>
		{
			bool flag = published.Contains(e.Id);
			string title = e.Title;
			string text = ((e.Season >= 0) ? $" S{e.Season:00}E{e.Episode:00}" : ((e.Year.Length > 0) ? (" (" + e.Year + ")") : ""));
			string title2 = title + text;
			string source = ((state.Owners.TryGetValue(e.Id, out string value) && state.FeedStatuses.TryGetValue(value, out FeedStatus value2)) ? value2.Name : "Enkeltkilde");
			string status = (state.Retry.TryGetValue(e.Id, out RetryEntry value3) ? ("Fejl: " + value3.Reason) : ((!flag) ? (e.Id.StartsWith("mp") ? "Afventer STRM" : "Afventer direkte medieadresse") : (state.Unverified.Contains(e.Id) ? "STRM skrevet – ikke afspilningstestet" : "Publiceret")));
			Uri[] urls = DirectMedia.Candidates(e);
			return new CatalogRow(CheckedLinks: state.MediaAttempts.GetValueOrDefault(e.Id, Array.Empty<MediaAttempt>()).Count((MediaAttempt a) => a.State == "Kontrolleret format" && urls.Any((Uri u) => Source.Hash(u.AbsoluteUri) == a.Id)), Title: title2, Source: source, Category: CategoryOf(e), Type: KindOf(e), Published: flag, Status: status, MediaLinks: urls.Length, Formats: string.Join(" / ", urls.Select(DirectMedia.Format).Distinct()));
		}).ToArray();
	}

	internal static CatalogRow[] FilterCatalog(CatalogRow[] rows, string? type, string? query)
	{
		string term = (query ?? "").Trim();
		if (term.Length > 200)
		{
			term = term.Substring(0, 200);
		}
		return rows.Where((CatalogRow r) => (string.IsNullOrWhiteSpace(type) || string.Equals(type, r.Type, StringComparison.OrdinalIgnoreCase)) && (term.Length == 0 || r.Title.Contains(term, StringComparison.OrdinalIgnoreCase) || r.Source.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray();
	}

	public bool RequestRun(Settings cfg, ILibraryManager? library, RunMode mode)
	{
		lock (gate)
		{
			if (active != null)
			{
				return false;
			}
			Run(cfg, library, null, CancellationToken.None, mode);
			return true;
		}
	}

	internal static bool IsRateLimit(string error)
	{
		return error == "HTTP 429";
	}

	private async Task FetchFeedsWithWorkers(Feed[] feeds, Settings cfg, CancellationToken ct)
	{
		object mergeGate = new object();
		Dictionary<string, long> cooldowns = state.HostPause.ToDictionary((KeyValuePair<string, long> x) => x.Key, (KeyValuePair<string, long> x) => x.Value, StringComparer.OrdinalIgnoreCase);
		catalogCapacity = CatalogConcurrency(cfg, feeds);
		message = "Henter " + feeds.Length + " kataloger · maks. " + catalogCapacity + " workers";
		UpdateDashboard();
		await Parallel.ForEachAsync(feeds.GroupBy((Feed x) => Source.Check(x.Url).Host, StringComparer.OrdinalIgnoreCase), new ParallelOptions
		{
			MaxDegreeOfParallelism = catalogCapacity,
			CancellationToken = ct
		}, async (IGrouping<string, Feed> group, CancellationToken token) =>
		{
			bool blocked = cooldowns.GetValueOrDefault(group.Key) > Now;
			foreach (Feed feed in group)
			{
				token.ThrowIfCancellationRequested();
				FeedFetch feedFetch;
				if (blocked)
				{
					feedFetch = new FeedFetch(null, "Kilde på pause", Paused: true);
				}
				else
				{
					Interlocked.Increment(ref activeCatalogWorkers);
					try
					{
						feedFetch = new FeedFetch(await FeedCatalog.Read(feed, token), "");
					}
					catch (Exception e) when (!token.IsCancellationRequested)
					{
						string error = Source.Error(e);
						blocked = IsRateLimit(error);
						feedFetch = new FeedFetch(null, error, Paused: false, blocked);
					}
					finally
					{
						Interlocked.Decrement(ref activeCatalogWorkers);
					}
				}
				lock (mergeGate)
				{
					if (feedFetch.RateLimited)
					{
						state.HostPause[Source.Check(feed.Url).Host] = Now + 1800;
					}
					List<Entry> items = feedFetch.Items;
					if (items != null)
					{
						foreach (Entry item in items)
						{
							if (state.Catalog.TryGetValue(item.Id, out Entry value))
							{
								item.Checked = ((value.Url == item.Url) ? value.Checked : 0);
								if (value.Url != item.Url)
								{
									state.Retry.Remove(item.Id);
								}
							}
							else
							{
								added++;
							}
							state.Catalog[item.Id] = item;
							state.Owners[item.Id] = feed.Id;
						}
						state.FeedStatuses[feed.Id] = new FeedStatus(feed.Id, feed.Name, feed.Format, items.Count, Now, "OK");
						if (ShouldPublishDuringCatalog(cfg, currentMode))
						{
							PublishCatalogEntries(cfg, items, token);
						}
					}
					else
					{
						if (!feedFetch.Paused)
						{
							failed++;
						}
						last = feedFetch.Error;
						state.FeedStatuses[feed.Id] = new FeedStatus(feed.Id, feed.Name, feed.Format, state.Owners.Values.Count((string x) => x == feed.Id), Now, feedFetch.Error);
					}
					Save();
					QueuePublicationScan(cfg);
					UpdateDashboard();
				}
			}
		});
	}

	private static async Task<DirectCheck> VerifyDirect(Entry entry, CancellationToken ct)
	{
		List<MediaAttempt> attempts = new List<MediaAttempt>();
		string text = "Ingen gyldig direkte medieadresse.";
		Uri origin = Source.Check(entry.Url);
		foreach (string item in new string[1] { entry.Url }.Concat(entry.Alternatives).Distinct(StringComparer.Ordinal).Take(20))
		{
			if (!DirectMedia.TryAddress(origin, item, out Uri uri))
			{
				continue;
			}
			string format = DirectMedia.Format(uri);
			try
			{
				MediaValidation mediaValidation = await DirectMedia.Validate(uri, ct);
				attempts.Add(new MediaAttempt(Source.Hash(uri.AbsoluteUri), format, mediaValidation.Valid ? "Kontrolleret format" : "Afvist", mediaValidation.Detail, Now));
				if (mediaValidation.Valid)
				{
					return new DirectCheck(uri.AbsoluteUri, "", Paused: false, RateLimited: false, attempts.ToArray());
				}
				text = mediaValidation.Detail;
			}
			catch (Exception e) when (!ct.IsCancellationRequested)
			{
				text = Source.Error(e);
				attempts.Add(new MediaAttempt(Source.Hash(uri.AbsoluteUri), format, "Fejl", text, Now));
				bool flag = IsRateLimit(text);
				if (!flag)
				{
					bool flag2 = ((text == "HTTP 401" || text == "HTTP 403") ? true : false);
					flag = flag2;
				}
				if (flag)
				{
					return new DirectCheck(null, text, Paused: false, IsRateLimit(text), attempts.ToArray());
				}
			}
			uri = null;
		}
		return new DirectCheck(null, text, Paused: false, RateLimited: false, attempts.ToArray());
	}

	private async Task ImportDirectWorkers(Entry[] items, Settings cfg, IProgress<double>? progress, CancellationToken ct)
	{
		ImportJob[] jobs = items.Select((Entry entry2) => new ImportJob(entry2, state.Owners.GetValueOrDefault(entry2.Id, "Enkeltkilde"), Source.Check(entry2.Url).Host, LaneOf(entry2))).ToArray();
		List<ImportJob> remaining = jobs.ToList();
		Dictionary<(string, string), int> done = new Dictionary<(string, string), int>();
		Dictionary<(string, string), int> errors = new Dictionary<(string, string), int>();
		HashSet<string> blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (string item3 in jobs.Select((ImportJob j) => j.Host).Distinct(StringComparer.OrdinalIgnoreCase))
		{
			if (state.HostPause.GetValueOrDefault(item3) > Now)
			{
				blocked.Add(item3);
			}
		}
		int processed = 0;
		importCapacity = ImportConcurrency(cfg, jobs);
		while (remaining.Count > 0)
		{
			ct.ThrowIfCancellationRequested();
			ImportJob[] array = PlanWave(remaining, cfg, blocked, importCapacity);
			if (array.Length == 0)
			{
				last = "Resterende titler afventer kildepause.";
				break;
			}
			SetLaneStatus(jobs, remaining, array, done, errors, blocked);
			message = $"Validerer film og serier · {processed}/{jobs.Length} · {array.Length} workers";
			UpdateDashboard();
			(ImportJob, DirectCheck)[] array2 = await Task.WhenAll(array.Select(async (ImportJob job) =>
			{
				Interlocked.Increment(ref activeImportWorkers);
				try
				{
					return (Job: job, Result: await VerifyDirect(job.Entry, ct));
				}
				finally
				{
					Interlocked.Decrement(ref activeImportWorkers);
				}
			}));
			for (int num = 0; num < array2.Length; num++)
			{
				(ImportJob, DirectCheck) tuple = array2[num];
				ImportJob item = tuple.Item1;
				DirectCheck item2 = tuple.Item2;
				Entry entry = item.Entry;
				(string, string) key = (item.Provider, item.Lane);
				remaining.Remove(item);
				entry.Checked = Now;
				if (item2.Attempts != null)
				{
					state.MediaAttempts[entry.Id] = item2.Attempts;
				}
				if (item2.RateLimited)
				{
					blocked.Add(item.Host);
					state.HostPause[item.Host] = Now + 1800;
				}
				try
				{
					if (item2.Url == null)
					{
						throw new InvalidDataException(item2.Error);
					}
					Publish(cfg, entry, CategoryOf(entry), entry.Season, entry.Episode, item2.Url, "");
					state.Retry.Remove(entry.Id);
					state.Unverified.Remove(entry.Id);
					done[key] = done.GetValueOrDefault(key) + 1;
				}
				catch (Exception e) when (!ct.IsCancellationRequested)
				{
					last = Source.Error(e);
					failed++;
					RememberFailure(entry, last);
					errors[key] = errors.GetValueOrDefault(key) + 1;
				}
				processed++;
			}
			percent = 100.0 * (double)processed / (double)jobs.Length;
			progress?.Report(percent);
			Save();
			QueuePublicationScan(cfg);
			SetLaneStatus(jobs, remaining, Array.Empty<ImportJob>(), done, errors, blocked);
			UpdateDashboard();
		}
		SetLaneStatus(jobs, remaining, Array.Empty<ImportJob>(), done, errors, blocked);
	}

	internal static int GlobalLimit(Settings cfg)
	{
		return Math.Clamp(cfg.GlobalWorkerCap, 1, 32);
	}

	internal static int HostLimit(Settings cfg)
	{
		return Math.Clamp(cfg.WorkersPerHost, 1, 4);
	}

	internal static int BatchLimit(Settings cfg)
	{
		return Math.Clamp(cfg.BatchPerProvider, 10, 250);
	}

	internal static string LaneOf(Entry e)
	{
		if (!e.Other)
		{
			if (!e.Show)
			{
				return "Film";
			}
			return "Serier";
		}
		return "Andet";
	}

	internal static int LaneLimit(Settings cfg, string lane)
	{
		int value;
		if (lane == "Film")
		{
			value = cfg.FilmWorkersPerProvider;
		}
		else
		{
			value = ((!(lane == "Serier")) ? cfg.OtherWorkersPerProvider : cfg.SeriesWorkersPerProvider);
		}
		return Math.Clamp(value, 1, 8);
	}

	internal static int CatalogConcurrency(Settings cfg, IEnumerable<Feed> feeds)
	{
		int val = feeds.Select((Feed f) => Source.Check(f.Url).Host).Distinct(StringComparer.OrdinalIgnoreCase).Count();
		return Math.Max(1, Math.Min(val, Math.Min(GlobalLimit(cfg), cfg.AutoScaleWorkers ? 32 : WorkerLimit(cfg.CatalogWorkers))));
	}

	internal static int ImportConcurrency(Settings cfg, IEnumerable<ImportJob> input)
	{
		ImportJob[] source = input.ToArray();
		int val = (from j in source
			group j by (Provider: j.Provider, Lane: j.Lane)).Sum((IGrouping<(string Provider, string Lane), ImportJob> g) => Math.Min(g.Count(), LaneLimit(cfg, g.Key.Lane)));
		int val2 = source.GroupBy((ImportJob j) => j.Host, StringComparer.OrdinalIgnoreCase).Sum((IGrouping<string, ImportJob> g) => Math.Min(g.Count(), HostLimit(cfg)));
		return Math.Max(1, Math.Min(Math.Min(val, val2), Math.Min(GlobalLimit(cfg), cfg.AutoScaleWorkers ? 32 : WorkerLimit(cfg.ImportWorkers))));
	}

	internal static Entry[] SelectFairBatch(Entry[] sorted, Settings cfg, Func<Entry, string> provider)
	{
		(string, Queue<Entry>)[] array = (from e in sorted
			group e by (Provider: provider(e), Lane: LaneOf(e)) into g
			select (Provider: g.Key.Provider, Queue: new Queue<Entry>(g))).ToArray();
		Dictionary<string, int> dictionary = new Dictionary<string, int>();
		List<Entry> list = new List<Entry>();
		bool flag = true;
		while (flag && list.Count < 1000)
		{
			flag = false;
			(string, Queue<Entry>)[] array2 = array;
			for (int num = 0; num < array2.Length; num++)
			{
				(string, Queue<Entry>) tuple = array2[num];
				if (tuple.Item2.Count != 0 && dictionary.GetValueOrDefault(tuple.Item1) < BatchLimit(cfg))
				{
					list.Add(tuple.Item2.Dequeue());
					dictionary[tuple.Item1] = dictionary.GetValueOrDefault(tuple.Item1) + 1;
					flag = true;
					if (list.Count >= 1000)
					{
						break;
					}
				}
			}
		}
		return list.ToArray();
	}

	internal static ImportJob[] PlanWave(IEnumerable<ImportJob> remaining, Settings cfg, ISet<string> blocked, int capacity)
	{
		List<ImportJob> list = new List<ImportJob>();
		Dictionary<(string, string), int> dictionary = new Dictionary<(string, string), int>();
		Dictionary<string, int> dictionary2 = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		foreach (ImportJob item in remaining)
		{
			if (blocked.Contains(item.Host))
			{
				continue;
			}
			(string, string) key = (item.Provider, item.Lane);
			if (dictionary.GetValueOrDefault(key) < LaneLimit(cfg, item.Lane) && dictionary2.GetValueOrDefault(item.Host) < HostLimit(cfg))
			{
				list.Add(item);
				dictionary[key] = dictionary.GetValueOrDefault(key) + 1;
				dictionary2[item.Host] = dictionary2.GetValueOrDefault(item.Host) + 1;
				if (list.Count >= Math.Clamp(capacity, 1, GlobalLimit(cfg)))
				{
					break;
				}
			}
		}
		return list.ToArray();
	}

	private void SetLaneStatus(ImportJob[] all, List<ImportJob> remaining, ImportJob[] activeJobs, Dictionary<(string, string), int> done, Dictionary<(string, string), int> errors, HashSet<string> blocked)
	{
		Dictionary<(string Provider, string Lane), int> waiting = (from j in remaining
			group j by (Provider: j.Provider, Lane: j.Lane)).ToDictionary((IGrouping<(string Provider, string Lane), ImportJob> g) => g.Key, (IGrouping<(string Provider, string Lane), ImportJob> g) => g.Count((ImportJob j) => !blocked.Contains(j.Host)));
		Dictionary<(string Provider, string Lane), int> paused = (from j in remaining
			where blocked.Contains(j.Host)
			group j by (Provider: j.Provider, Lane: j.Lane)).ToDictionary((IGrouping<(string Provider, string Lane), ImportJob> g) => g.Key, (IGrouping<(string Provider, string Lane), ImportJob> g) => g.Count());
		Dictionary<(string Provider, string Lane), int> running = (from j in activeJobs
			group j by (Provider: j.Provider, Lane: j.Lane)).ToDictionary((IGrouping<(string Provider, string Lane), ImportJob> g) => g.Key, (IGrouping<(string Provider, string Lane), ImportJob> g) => g.Count());
		laneStatus = (from x in all.Select((ImportJob j) => (Provider: j.Provider, Lane: j.Lane)).Distinct().Select(((string Provider, string Lane) k) =>
			{
				string provider;
				if (!state.FeedStatuses.TryGetValue(k.Provider, out FeedStatus value))
				{
					(provider, _) = k;
				}
				else
				{
					provider = value.Name;
				}
				return new LaneProgress(provider, k.Lane, Math.Max(0, waiting.GetValueOrDefault(k) - running.GetValueOrDefault(k)), running.GetValueOrDefault(k), done.GetValueOrDefault(k), errors.GetValueOrDefault(k), paused.GetValueOrDefault(k));
			})
			orderby x.Provider, x.Lane
			select x).ToArray();
	}

	private void ClearActiveLanes()
	{
		laneStatus = laneStatus.Select((LaneProgress x) => x with
		{
			Pending = x.Pending + x.Active,
			Active = 0
		}).ToArray();
	}
}
