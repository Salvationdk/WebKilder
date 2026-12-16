using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace WebKilder;

internal class State
{
	public Dictionary<string, Entry> Catalog { get; set; } = new Dictionary<string, Entry>();

	public ConcurrentDictionary<string, Playback> Play { get; set; } = new ConcurrentDictionary<string, Playback>();

	public Dictionary<string, string> Paths { get; set; } = new Dictionary<string, string>();

	public Dictionary<string, string> Locations { get; set; } = new Dictionary<string, string>();

	public Dictionary<string, string> PublishedKinds { get; set; } = new Dictionary<string, string>();

	public Dictionary<string, string> PublishedGroups { get; set; } = new Dictionary<string, string>();

	public HashSet<string> Unverified { get; set; } = new HashSet<string>();

	public Dictionary<string, MediaAttempt[]> MediaAttempts { get; set; } = new Dictionary<string, MediaAttempt[]>();

	public HashSet<string> Seen { get; set; } = new HashSet<string>();

	public int Section { get; set; }

	public int Page { get; set; } = 1;

	public bool CatalogComplete { get; set; }

	public int PagesInPass { get; set; }

	public Dictionary<string, long> HostPause { get; set; } = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

	public string Preferences { get; set; } = "";

	public string Provider { get; set; } = "";

	public string Summary { get; set; } = "Klar. Vælg en kilde og gem.";

	public Dictionary<string, long> Checks { get; set; } = new Dictionary<string, long>();

	public List<SyncReport> History { get; set; } = new List<SyncReport>();

	public Dictionary<string, FeedStatus> FeedStatuses { get; set; } = new Dictionary<string, FeedStatus>();

	public Dictionary<string, string> Owners { get; set; } = new Dictionary<string, string>();

	public Dictionary<string, RetryEntry> Retry { get; set; } = new Dictionary<string, RetryEntry>();

	public Dictionary<string, long> SubtitleRetryAt { get; set; } = new Dictionary<string, long>();

	public Dictionary<string, SubtitlePending> SubtitlePending { get; set; } = new Dictionary<string, SubtitlePending>();
}
