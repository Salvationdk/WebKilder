# WebKilder 0.4.0 – development

Built on the recovered 0.3 source. Design reference: Jellyfin Xtream Library (category filters, catalog counts, protection against mass removal). Independent implementation.

- Default all categories, optional explicit selection including empty selection; legacy filter migrates on save.
- Per-category counts for films, series and other catalog entries. Counts are catalog entries, not episodes or imported files.
- Large catalog drops (>20% absent after a full pass) retain old catalog entries; physical files are not deleted.
- Danish local subtitle inventory recognizes supported sidecar extensions and language suffixes. No verified local sidecar is not equivalent to no embedded Danish text. Inventory updates at startup and after synchronization.
- Button runs Jellyfin's native DownloadSubtitles scheduled task, which operates on all configured libraries. Configure the Danish language and a subtitle provider (e.g. Open Subtitles) in each relevant Jellyfin library. Jellyfin controls automatic scheduling and results; no guarantee that STRM items are supported by every subtitle provider. No separate persistent subtitle queue yet.
- Existing provider behavior is not expanded in this package. Use only media sources you are authorized to access.

## Validation
Node syntax check and project/UI consistency checks locally. The .NET SDK is not installed in the local environment, so C# compilation, console tests and Jellyfin integration must be validated by CI. Do not install the source ZIP as a plugin. The existing stable manifest and installation package remain unchanged.
