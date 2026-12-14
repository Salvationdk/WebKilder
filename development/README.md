# WebKilder 0.3.0 – development changes

Reference: [Jellyfin Xtream Library](https://github.com/firestaerter3/Jellyfin-Xtream-Library), especially its status/progress dashboard, sync history, and separate STRM library folders. The implementation is independently written; no upstream code was copied verbatim.

This branch contains a source upgrade against the recovered 0.2.0 Kildekode directory, not a release or a complete checkout. On a copy of the original source run `python development/apply.py /path/to/Kildekode`, then build using the .NET SDK and verify the Jellyfin API compatibility. The existing main-branch manifest and installable ZIP remain untouched.

Changes: structured status dashboard, ten-entry history, three validated absolute library paths, no automatic move or deletion on path change, no subtitle-language exclusion of films. Missing Danish subtitles can be supplemented by configured Jellyfin subtitle providers; a separate persistent subtitle queue is not yet implemented. Use authorized media sources only. JavaScript syntax checked on local source snapshot; .NET compilation and integration tests remain outstanding.

Next: complete source checkout, CI build, category selector, metadata IDs and NFO, retry queue, and independent Danish subtitle coverage.
