namespace WebKilder;

internal record RetryEntry(string Id, string Title, int Attempts, long NextAttempt, string Reason);
