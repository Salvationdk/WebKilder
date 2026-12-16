using System.Collections.Generic;

namespace WebKilder;

internal record Entry(string Id, string Title, string Year, string Url, bool Show = false, string Genre = "", int Season = -1, int Episode = -1, bool Other = false)
{
	public string Imdb { get; set; } = "";

	public string ResolvedGenre { get; set; } = "";

	public List<string> Alternatives { get; set; } = new List<string>();

	public long Checked { get; set; }

	public int Miss { get; set; }
}
