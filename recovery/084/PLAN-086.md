# 0.8.6 development plan
- Preserve 0.8.5 and existing libraries.
- Diagnose HTTP failures by stage, without logging credentials or URLs containing tokens.
- Stable media identities and persistent references for authorized provider integrations.
- Test expiry, restart, offline recovery and fallback with synthetic or authorized fixtures.
- Improve dashboard layout and index status.
- Require regression and isolated Jellyfin tests before release.

First change: include HTTP 422 in player-stage error handling. Root cause remains unverified.
