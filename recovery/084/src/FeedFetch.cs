using System.Collections.Generic;

namespace WebKilder;

internal record FeedFetch(List<Entry>? Items, string Error, bool Paused = false, bool RateLimited = false);
