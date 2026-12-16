# Python hybrid integration

Baseline: WebKilder Python package 7, Jellyfin server 12.4 as reported by Synology Package Center installation. Source must be committed before CI builds. Preserve existing production branch.

Acceptance: compile against the existing plugin SDK, test authenticated STRM playback with authorized local HLS fixture, verify Python runtime on NAS. The user reported HLS classification from a third-party adapter, not decoded playback. Provider-specific token extraction is not part of this integration; use documented authorized API contracts. Validate redirects and network egress before deployment.

Open: complete source import, CI build, Jellyfin playback, NAS runtime packaging. No release authorized.
