using System;

namespace WebKilder;

internal record SyncReport(DateTimeOffset Started, DateTimeOffset Finished, bool Cancelled, int Added, int Removed, int Created, int Changed, int Failed);
