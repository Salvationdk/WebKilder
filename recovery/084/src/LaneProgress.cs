namespace WebKilder;

internal record LaneProgress(string Provider, string Lane, int Pending, int Active, int Completed, int Failed, int Paused);
