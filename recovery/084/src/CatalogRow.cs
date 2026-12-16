namespace WebKilder;

internal record CatalogRow(string Title, string Source, string Category, string Type, bool Published, string Status, int MediaLinks = 0, int CheckedLinks = 0, string Formats = "");
