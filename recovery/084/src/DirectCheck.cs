namespace WebKilder;

internal record DirectCheck(string? Url, string Error, bool Paused = false, bool RateLimited = false, MediaAttempt[]? Attempts = null);
