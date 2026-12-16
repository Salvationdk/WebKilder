namespace WebKilder;

internal record FolderAudit(string Kind, string Path, bool Exists, bool? Writable, int? StrmFiles, string Error);
