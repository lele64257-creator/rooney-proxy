# Validation status

- macOS Rust/Slint application and UI compilation: passed with Slint 1.19.1.
- Rust tests (10 passing, including pinned Mihomo configuration acceptance across 16 Reality/HY2, rule/global, TUN and IPv6 fixture combinations): proxy restore ownership, strict traffic-pool replacement, rule/global configuration, Reality/HY2 field preservation, malformed rule rejection.
- Windows target type-check of the actual DPAPI/registry/job/instance/TUN-interface modules: passed, using x86_64-pc-windows-msvc.
- Isolated Python bridge tests: one-time exchange, PKCE mismatch, missing browser session, cross-site exchange, password-change invalidation, expiry, device secret, origin validation and authorization page secret exclusion.
- Patch preparation and repeat application against local portal source: passed without writing portal files.
- Full Windows build and native installer: GitHub Actions workflow `Native Windows client`.
- Actual Windows GUI, browser handoff against deployed sites, real subscription traffic, TUN, forced termination and upgrade: require test-device acceptance; not established by compilation.

No production site, panel, user quota, residential route or sales switch has been changed. Do not replace the 4.9.0 stable download automatically with this rewrite branch.
