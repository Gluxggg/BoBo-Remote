<p align="center">
  <img src="assets/bobo-logo.png" alt="BoBo Remote logo" width="152" />
</p>

<h1 align="center">BoBo Remote</h1>

<p align="center">
  <strong>Open-source, zero-account, P2P-first four-platform remote desktop &amp; encrypted file transfer</strong><br />
  <sub>Windows · Android · macOS · iOS / iPadOS · BoBo6.2 Protocol + 2.8K/4K@240Hz HW H.265 + GPU CAS Sharpening + AES-128-GCM UDP · MIT License</sub>
</p>

<p align="center">
  <a href="README.md"><img src="https://img.shields.io/badge/%E8%AF%AD%E8%A8%80-%E7%AE%80%E4%BD%93%E4%B8%AD%E6%96%87-dc2626" alt="简体中文"></a>
  <a href="README.en.md"><img src="https://img.shields.io/badge/Language-English-2563eb" alt="English"></a>
</p>

<p align="center">
  <a href="https://github.com/Gluxggg/BoBo-Remote/actions/workflows/ci.yml"><img src="https://github.com/Gluxggg/BoBo-Remote/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/Gluxggg/BoBo-Remote/releases/latest"><img src="https://img.shields.io/github/v/release/Gluxggg/BoBo-Remote?label=release&color=337aff" alt="Release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="MIT License"></a>
  <img src="https://img.shields.io/badge/platforms-Windows%20%7C%20Android%20%7C%20macOS%20%7C%20iOS-0ea5e9" alt="Platforms">
  <a href="protocol/BOBO6-SPEC.md"><img src="https://img.shields.io/badge/protocol-BoBo6.2%20%C2%B7%20TLS%201.2%20%2B%20AES--GCM-2e4ecb" alt="BoBo6.2 Protocol"></a>
</p>

---

**BoBo Remote** is a ground-up, MIT-licensed, four-platform native remote desktop and encrypted file-transfer suite. Built on a single deterministic wire specification — [**BoBo6.2**](protocol/BOBO6-SPEC.md) — across **C++17 + pure Go + C# WinForms (Windows)**, **Kotlin + Jetpack Compose (Android)**, and **Swift / SwiftUI (macOS & iOS / iPadOS)**, it requires **no BoBo vendor accounts** and **bundles zero external third-party remote desktop engine binaries**.

### At a Glance (`v7.8.1`)

- **End-to-End POP Trustworthiness, Full-Keyboard Accessible Control Center & Unified Zero-Idle Overlays (`v7.8.1`)**:
  - **Bidirectional Session Clipboard Sync (Temp-Assist Default OFF) & Authoritative Privacy / Remote-Mute Acks**: [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs), [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs), and [NativeStreamForm.cs](src/NativeStreamForm.cs) add `SET_CLIPBOARD_SYNC / CLIPBOARD_SYNC_STATE` and `MUTE_HOST_STATE` plus `requestId` + diagnostic `reason` on `PRIVACY_STATE`. Temporary assist sessions default clipboard auto-sync OFF, pausing halts BOTH host and controller transmission, and Privacy / Remote Mute / Clipboard switches show explicit pending state before confirming or rolling back with exact remote diagnostics.
  - **6-Stage Truthful File Transfer Lifecycle, Auto-Dismissing Host Approval Dialog & Per-File Retry**: [BoBoProtocol.cs](src/Backend/BoBoProtocol.cs), [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs), [MainForm.cs](src/MainForm.cs), and [NativeStreamForm.cs](src/NativeStreamForm.cs) surface distinct `WaitingApproval → Sending (≤99%) → Verifying → Saved / Stopping → Cancelled (explicitly stating whether saved to disk)` stages, replace blocking `MessageBox` with a cancellable countdown approval dialog that closes immediately if the sender aborts, and retain per-file batch results with 1-click **Retry Failed**.
  - **Full-Keyboard & UIA Control Center, Drag-Away Safe Clicks & Unified Zero-Idle Overlays**: [StreamControlCenter.cs](src/StreamControlCenter.cs) adds full keyboard navigation (`Tab / Arrows / Home / End / Enter / Space / Esc`), UIA screen-reader accessibility, `MouseDown`-arm / `MouseUp`-commit (preventing accidental "Exit Remote" triggers), automatic viewport focus restoration, and per-monitor `GetDpiForWindow / GetDpiForMonitor` sizing; [NativeStreamForm.cs](src/NativeStreamForm.cs) coordinates non-overlapping HUD/Banner/FileCard/Toast slots, wraps long errors across multiple lines without ellipsis clipping, and halts 16ms timers during static holds, verified by `V7.8.1` end-to-end self-tests in [SelfTest.cs](src/Backend/SelfTest.cs).

- **60fps 3D Volumetric Articulated Cow-Cat Animation Engine & `guanmo-ai/ui-moments` Frontend Craft Overhaul (`v7.8.0`)**:
  - **True 60fps Blender-Style 3D Volumetric Skeletal Cow-Cat Rig**: New [CowCat3DAnimator.cs](src/CowCat3DAnimator.cs) replaces flat icon translation with studio 3-point shaded 3D clay/plush volumes, AO-darkened far limbs, analytical 2-bone IK legs, flexing Bezier spine, 6-segment traveling-wave tail, dual-catchlight glossy blinking eyes, and ear-tip secondary bounce.
  - **5-Phase 3D Cat-Tower Climbing Choreography & 4-Beat Feline Gallop**: [MainForm.Devices.cs](src/MainForm.Devices.cs) renders a 3D cylindrical sisal post, beveled plush perches, and a pendulum pom-pom toy where the cow-cat naturally crouches, springs onto Perch 1, climbs hand-over-hand up the sisal post, leaps to the top lookout, and sits calmly tracking the pulsing Breath Orb; [NativeStreamForm.cs](src/NativeStreamForm.cs) runs a 60fps 4-beat gallop with push-off dust puffs and dynamic contact shadows.
  - **Studio Frontend & Layout Polish (`guanmo-ai/ui-moments`)**: [RemoteTheme.cs](src/RemoteTheme.cs) introduces compact `UiMomentsSpring` Ink-Drop switches with active core bloom, top-lit elevated `Card` surfaces, and pill-backed `SlidingTabStrip` tabs; [MainForm.Pages.cs](src/MainForm.Pages.cs), [MainForm.cs](src/MainForm.cs), and [OnboardingTour.cs](src/OnboardingTour.cs) refine inspector code pills, compact toggle rhythm, non-truncating Assist IP chips, and theme-adaptive onboarding spotlights, verified by `V7.8.0` multi-pose pixel-diff & dual-theme render self-tests in [SelfTest.cs](src/Backend/SelfTest.cs).

- **PC-to-PC Zero-Click Adaptive Audio Drift Control, 8000Hz Gaming Mouse Native Coalescing, Frosted File Transfer Card & Full Preference Persistence (`v7.7.9`)**:
  - **Zero-Click WASAPI Fade-In Ramp & Smooth 3.1% Drift Drain**: [wasapi_loopback.h](native/bobo-core/src/wasapi_loopback.h) and [wasapi_loopback.cpp](native/bobo-core/src/wasapi_loopback.cpp) apply a `3ms` linear fade-in ramp after init, device hot-switch, underrun, or burst drop to eliminate clicks/pops, and smoothly time-compress stereo PCM by `~3.1%` via linear interpolation whenever WAN jitter pushes render padding above `28ms` so lip-sync quietly drains back under `20ms`.
  - **1000–8000Hz Gaming Mouse Native Raw-Input Coalescing + Exact Click Ordering Barrier & 4× Fresher GPU Snapshots**: [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) coalesces locked-mode high-polling-rate raw mouse deltas in C++ (`1ms` cap, cutting managed boundary crossings 8×) with an immediate ordering flush before every click, wheel, or key event; [d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) refreshes cached GPU frames up to 4× faster (`45ms / 500ms`) for crisp resizing, sharpness toggling, and screenshots.
  - **In-Stream Frosted-Glass Live File Transfer Card, Cross-Session Preference Persistence & Quick Hotkeys**: [NativeStreamForm.cs](src/NativeStreamForm.cs), [MainForm.cs](src/MainForm.cs), [MainForm.Pages.cs](src/MainForm.Pages.cs), and [StreamControlCenter.cs](src/StreamControlCenter.cs) add a bottom-right `WS_EX_LAYERED` frosted progress card (live filename, EWMA `MB/s` speed, progress bar, ETA, and 1-click Cancel), persist RCAS sharpness, auto-clipboard sync, and stream volume across sessions, and add `Ctrl+Alt+S` (instant lossless screenshot) and `Ctrl+Alt+Shift+R` (live RCAS sharpness cycle), verified by `31/31` native and `V7.7.9` self-tests.

- **PC-to-PC Bidirectional Auto-Clipboard (Text + Screenshots), Audio Device Hot-Switch, Live RCAS Sharpness Preview, Full-Viewport File Drop & Ultra-Fast High-Hz NACK (`v7.7.8`)**:
  - **Bidirectional Auto-Clipboard Sync (Text + PNG Screenshots with Anti-Echo Guard)**: [BoBoProtocol.cs](src/Backend/BoBoProtocol.cs), [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs), [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs), [MainForm.cs](src/MainForm.cs), and [NativeStreamForm.cs](src/NativeStreamForm.cs) synchronize `Ctrl+C / Ctrl+V` text and image screenshots seamlessly in both directions via `AddClipboardFormatListener`, `GetClipboardSequenceNumber` zero-overhead change detection, and a SHA-256 1.5s loop guard.
  - **Live Audio Output Hot-Switch (`<30ms`) & Direct Video-Viewport File Drag-and-Drop**: [wasapi_loopback.cpp](native/bobo-core/src/wasapi_loopback.cpp) registers `IMMNotificationClient` so plugging in headphones or changing the Windows default playback device hot-switches mid-stream with zero reconnect; [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) and [NativeStreamForm.cs](src/NativeStreamForm.cs) forward `WM_DROPFILES` from anywhere on the native video viewport directly into encrypted file transfer and align initial frame clear color to `#121211`.
  - **5-Level Live RCAS Sharpness, Top-Bar Telemetry Pill & 120–240Hz Fast NACK**: [d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) repaints cached GPU frames immediately when adjusting sharpness on static desktops; [StreamControlCenter.cs](src/StreamControlCenter.cs) and [NativeStreamForm.cs](src/NativeStreamForm.cs) add 5-level RCAS sharpness controls, auto-clipboard toggle, clickable live telemetry pill (toggles HUD), and 1-click fullscreen button; [BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs) tightens high-Hz NACK trigger/retry latency to `~3.5–10ms`, verified by native (`30/30`) and `V7.7.8` self-tests in [SelfTest.cs](src/Backend/SelfTest.cs).

- **PC-to-PC Zero-Flash Resize Repaint, Instant Static Text Settle, 192kbps Low-Latency Audio & Unified Frosted Overlays (`v7.7.7`)**:
  - **Exact Dual-Side Lanczos-2 Kernel Math & Zero-Flash Window Resize / Scale-Mode Repaint**: [d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) and [screen_capture.cpp](native/bobo-core/src/screen_capture.cpp) fix Lanczos-2 tap distance normalization and MPEG-2 Type-0 horizontal cosited chroma alignment during 4K/2.5K→1080p downscaling, and immediately repaint the cached GPU frame on `ResizeSwapChain` / `SetScaleMode` so static desktops resize with zero black flashes.
  - **60Hz+ VFR Bitrate Compensation & Crisp-Settle Instant QP Refinement**: [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) extends sparse VFR per-frame budget compensation down to 60Hz and immediately lifts nominal CBR budget (up to `1.65x` under backlog guard) right on 35/105/220ms settle passes so post-scroll text snaps to local-monitor crispness.
  - **192kbps Studio AAC-LC Audio, ~35ms Pro Audio WASAPI Pipeline & 667Hz LAN Mouse**: [wasapi_loopback.cpp](native/bobo-core/src/wasapi_loopback.cpp) upgrades AAC-LC to `192 kbps`, tightens capture/render buffers to `20ms / 40ms`, and attaches MMCSS `Pro Audio`; [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) lifts clean-LAN keyframe burst headroom to `128–256 KB`; [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) boosts LAN mouse forwarding to `1.5ms` (~667Hz).
  - **Unified Anti-Aliased Frosted-Glass Stream Overlays**: [NativeStreamForm.cs](src/NativeStreamForm.cs) rebuilds `StreamHintToast` and `NativeHudOverlay` as 32-bit `WS_EX_LAYERED` frosted glass pills/cards with DPI-adaptive sizing, status orbs, and live theme sync, verified by new `V7.7.7` native (`29/29`) and app self-tests in [SelfTest.cs](src/Backend/SelfTest.cs).

- **PC-to-PC Visual Quality / High-Hz Pipeline Overhaul & Weak-Network Banner Redesign (`v7.7.6`)**:
  - **Anti-False-Positive Degradation Advisory & Native Frosted Pill UI**: [NativeStreamForm.cs](src/NativeStreamForm.cs) tightens weak-network detection to 6s sustained severe degradation with an 8s post-connect/reconfigure grace window and 180s dismiss cooldown—eliminating false alerts on ABR-capped Original streams, steady 135–180ms cross-region RTT, and transient Wi-Fi jitter—and rebuilds the top-right banner as a custom `WS_EX_LAYERED` frosted glass capsule matching `RemoteTheme`.
  - **Dual-Side Direct GPU HLSL Scaling/RCAS & Zero-Copy GPU Cursor Compositing**: Client [d3d11_renderer.cpp](native/bobo-stream-player/src/d3d11_renderer.cpp) runs a custom HLSL NV12→BGRA pipeline (exact 1:1 luma + Type-0 4×4 anti-ringing Catmull-Rom chroma, 16-tap Catmull-Rom upscale, 4×4 Lanczos-2 downscale, and noise-suppressed FidelityFX RCAS); host [screen_capture.cpp](native/bobo-core/src/screen_capture.cpp) adds HLSL BT.709 6-tap/Lanczos-2 conversion with 100% zero-copy GPU cursor compositing.
  - **High-Hz VFR Bitrate Compensation, Event-Driven Async Decode & Crisp 1080p HD Tier**: [mf_encoder.cpp](native/bobo-core/src/mf_encoder.cpp) tags BT.709 VUI colorimetry, enables Spatial AQ, and lowers MinQP/MaxQP across all tiers; [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) compensates sparse 90–240Hz VFR desktop bitrate starvation and binds capture/encode/decode threads to MMCSS `Games` (EcoQoS off); [mf_decoder.cpp](native/bobo-stream-player/src/mf_decoder.cpp) replaces async polling with `IMFAsyncCallback`; [StreamControlCenter.cs](src/StreamControlCenter.cs) keeps Standard HD at native `1920×1200` (10M+); [BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs) converges clean WAN ABR in 4.5s while keeping 20M bottleneck RTT `<38ms`; [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) raises clean LAN burst threshold to 256 KB and cursor shape polling to 12ms.

- **Windows UI Motion Upgrade, Transparent Cow-Cat Animations & Tailscale Direct-vs-Verify Presence (`v7.7.5`)**:
  - **Redesigned Cross-Net Card, Removed Raw English `please wait` / `login` Text & Cat-Tree Climbing Login Animation**: [main.go](native/bobo-tsnet/main.go) and [BoBoEmbeddedTailnet.cs](src/Backend/BoBoEmbeddedTailnet.cs) filter benign Tailscale lifecycle health text (`please wait`, `logged out`, etc.) while mapping real faults to Chinese; [MainForm.Devices.cs](src/MainForm.Devices.cs) compacts the online Tailscale card into a single horizontal bar (Breath Orb + status badge + clickable IP chip) and adds a 3-tier cat-tree climbing cow-cat animation with a 3-step progress track during login.
  - **Box-Free Standing Cow-Cat Header, Frosted-Glass Host Capsule & Running Cow-Cat Connect Stage**: [RemoteTheme.cs](src/RemoteTheme.cs) introduces flood-fill cutout extraction (`GetBrandCatCutoutBitmap` / `DrawBrandCatCutout`); [MainForm.Pages.cs](src/MainForm.Pages.cs) places the cutout cat directly beside the title and upgrades `LocalHostNavPill` to a multi-layer frosted-glass capsule with procedural grain and animated copy check; [NativeStreamForm.cs](src/NativeStreamForm.cs) animates the cow cat galloping across the Bezier link with paw prints and arrival ripple.
  - **Fixed Tailscale Peer `Direct Connect` (Green) vs `Awaiting Verification` (Yellow) Split**: [Tailscale.cs](src/Backend/Tailscale.cs), [MainForm.Devices.cs](src/MainForm.Devices.cs), and [MainForm.Connection.cs](src/MainForm.Connection.cs) raise discovery probing to 24 peers with 5s timeout, DERP wake retry, and `NodeId` re-dedup, distinguishing mutually paired hosts (`直接连接`, green) from unverified first-time online hosts (`等待验证`, yellow) and stopped peers (`未运行 BoBo`, gray), with instant promotion upon pairing.
  - **Adapted MIT Micro-Interactions from [guanmo-ai/ui-moments](https://github.com/guanmo-ai/ui-moments) (Attributed in Source & [THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt))**: Integrates `UiMomentsSpring`, `Breath Orb`, `Copy Button`, `Step Track`, `Code Shake`, and `Ripple Pad`, backed by new `V7.7.5` checks in [SelfTest.cs](src/Backend/SelfTest.cs).

- **Four-Platform Security Audit Hardening & Build/License Fixes (`v7.7.4`)**:
  - **[P1-1] Strong Caller Identity & Revocable Operation Grants for Windows Lock-Screen Service**: [BoBoSystemService.cs](src/Backend/BoBoSystemService.cs) replaces filename-only checks with canonical final NTFS path + SHA-256 verification against the ACL-protected service binary (`Program Files\BoBoRemote\Service\service-auth.cfg`), plus per-connection challenge-response HMAC auth (`OpGetChallenge` / `OpAuthenticate`) and immediate grant revocation/rotation (`RevokeAuthorization` / `OpRevokeAuth`).
  - **[P1-2] Unified Per-Peer Revocation Across All Four Platforms**: Windows ([BoBoHostServer.cs](src/Backend/BoBoHostServer.cs), [MainForm.cs](src/MainForm.cs)), Android ([BoBoHostServer.kt](android/app/src/main/java/com/bobo/remote/network/BoBoHostServer.kt), [MainActivity.kt](android/app/src/main/java/com/bobo/remote/ui/MainActivity.kt)), macOS ([BoBoRemoteMacApp.swift](apple/BoBoRemoteMac/Sources/BoBoRemoteMac/BoBoRemoteMacApp.swift)), and iOS ([BoBoRemoteiOSApp.swift](apple/BoBoRemoteiOS/Sources/App/BoBoRemoteiOSApp.swift), [BoBoHostServer.swift](apple/BoBoAppleCore/Sources/BoBoAppleCore/BoBoHostServer.swift)) now expose targeted `DisconnectPeer` / `disconnectPeer` and live persistent-trust re-checks so revoking a peer immediately terminates its active stream, input, and file transfers without disconnecting unrelated peers.
  - **[P1-3] Independent Target Fingerprint Verification Before First Pairing**: Windows share invites now include the full 64-hex `证书指纹`; all four platforms parse full fingerprints from labeled invites and `bobo://...?fp=` URIs and verify TLS identity before sending `PAIR_REQUEST` (blocking impostors with 0 online PIN attempts); manual IP first pairing displays the peer fingerprint check code alongside the host PIN card and requires explicit confirmation before sending the PIN proof.
  - **[P1-4] Pre-Auth Concurrency Caps, Total Auth Deadlines & Deferred Resource Allocation**: Windows [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) enforces global/per-IP pre-auth caps (`MaxConcurrentPreAuthConnections=8`, `MaxPreAuthConnectionsPerIp=3`), a non-resettable `20s` total pre-auth deadline, and defers `BoBoSecureDesktopBridge` allocation until authenticated; Android and Apple host servers add matching pre-auth concurrency caps and total auth deadlines.
  - **Additional Audit & Compliance Polish**: Retries failed Win32 calls in [PrivacyCurtainForm.cs](src/PrivacyCurtainForm.cs) `MenuEffectSuppressionGuard.Restore()`, fixes rooted `-OutputDirectory` handling in [ci/build.ps1](ci/build.ps1), isolates file-transfer self-tests from the user Downloads folder in [SelfTest.cs](src/Backend/SelfTest.cs), bundles Tailscale's full BSD-3-Clause license ([THIRD-PARTY-LICENSES.txt](THIRD-PARTY-LICENSES.txt)) in [build.ps1](build.ps1), adds 15-byte UDP `recvKbps` feedback on Android/Apple plus Apple `AVSampleBufferDisplayLayer` failure checks on reconnect, and adds cross-platform security regression tests across Windows, Android, and Apple.

- **Fixed `ObjectDisposedException: StyledChoicePopup` Crash on Dropdown Item Click & Polish (`v7.7.3`)**:
  - **Deferred Popup Disposal Past Active WinForms Mouse Message Frames**: Updates `StyledChoiceBox.ClosePopup` in [RemoteTheme.cs](src/RemoteTheme.cs) to stop animations and hide immediately (`StopAnimationsAndHide`) while deferring `Close`/`Dispose` via `BeginInvoke` so `Control.WmMouseUp` never accesses a disposed `StyledChoicePopup`; attaches owner-form dismiss hooks after `Show`, intercepts orphaned `WM_LBUTTONUP`, sets `AutoScaleMode.None` and pre-show entrance state to eliminate first-frame flicker, and keeps hover-pill/scrollbar synchronized while wheel-scrolling.
  - **Real Win32 Mouse-Click Self-Test**: [SelfTest.cs](src/Backend/SelfTest.cs) now dispatches real `WM_LBUTTONDOWN` / `WM_MOUSEMOVE` / `WM_LBUTTONUP` messages to live `StyledChoiceBox` and `StyledChoicePopup` handles to verify zero `ObjectDisposedException` and clean deferred disposal.

- **Redesigned All Dropdown Selectors with Custom Animated Popups, Exclusive Selection Checkmark & Slim Pill Scrollbar (`v7.7.2`)**:
  - **Replaced Native Win32 `ComboLBox` Across All 13 Dropdowns**: Rebuilt `StyledChoiceBox` in [RemoteTheme.cs](src/RemoteTheme.cs) with a custom non-activating rounded `StyledChoicePopup` featuring true-row-height layout, full-text width measurement (zero ellipsis truncation), full display of 2–10 items with zero scrollbar, smart upward flip near screen bottom, and a sleek 4 px floating capsule scrollbar (expanding to 5.5 px on hover/drag) only when overflowing.
  - **Eliminated Hover Checkmark Residue & Added 120 Hz Micro-Interactions**: Strictly decouples `committedIndex` from `hoveredIndex` so the checkmark `✓` and bold weight render exclusively on the committed item; adds 135 ms fade-and-slide entrance, 115 ms `EaseOutQuint` gliding hover highlight pill, smooth wheel scrolling, tactile press feedback, keyboard navigation, and clean wheel routing in [MainForm.cs](src/MainForm.cs).

- **Zero-Flash Desktop Right-Click "Refresh" Under Privacy Curtain (`v7.7.1`)**:
  - **Transient In-Memory Suppression of Win32 Selection-Fade (`SysFader`) with Guaranteed Restore**: On Windows, `SPI_GETSELECTIONFADE` / `SPI_GETMENUFADE` / `SPI_GETMENUANIMATION` spawns a standalone `WS_EX_TOPMOST` `SysFader` window displaying just the clicked "Refresh" menu row above the privacy curtain; [PrivacyCurtainForm.cs](src/PrivacyCurtainForm.cs) adds `MenuEffectSuppressionGuard` to transiently suppress these flags in memory (`fWinIni = 0`, never touching the registry) while a live curtain is active and idempotently restore original user settings on deactivate, dispose, emergency escape, and `ProcessExit`.
  - **Expanded Context-Menu/Popup Class Guard, Non-Blocking Same-Band Demotion & Pre-Injection Burst Wakeup**: [PrivacyCurtainForm.cs](src/PrivacyCurtainForm.cs) covers `SysFader`, `SysShadow`, `ComboLBox`, `DropDown`, `MenuSite`, `PopupWindowSiteBridge`, and `DesktopWindowContentBridge`, force-raises on `EVENT_SYSTEM_MENUSTART..MENUPOPUPEND`, and asynchronously demotes stubborn same-band windows behind the curtain (`SWP_ASYNCWINDOWPOS | SWP_NOREDRAW`); [BoBoCoreInterop.cs](src/Backend/BoBoCoreInterop.cs) and [BoBoSystemService.cs](src/Backend/BoBoSystemService.cs) now fire `RemoteInputHook` / `RemoteTextInputHook` before native input injection so the `1 ms` guard thread is armed before Explorer receives clicks.

- **All Devices Refresh Immediately Shows Just-Connected & Ephemeral Hosts (`v7.6.30`)**:
  - **Active Stream & Session-Only Host Visibility Without Weakening Ephemeral Isolation**: Adds `ListSessionPeers()` in [BoBoIdentity.cs](src/Backend/BoBoIdentity.cs) while keeping `ListAuthorizedPeers()` strictly persistent-only (temporary peers never write to `authorized-peers.dpapi`); [MainForm.Devices.cs](src/MainForm.Devices.cs) merges the active connected stream (`Online · 当前远控中`), in-memory session-only peers, and non-trusted in-process recent display entries (requiring a fresh PIN after disconnect) with `NodeId` deduplication.
  - **Auto-Unhide & Auto-Refresh on Connect/Disconnect**: Adds `DeviceCatalogStore.Unhide()` in [Settings.cs](src/Backend/Settings.cs) and triggers `RefreshNetworkDevices()` on `StreamConnected` and `SessionEnded` in [MainForm.cs](src/MainForm.cs) so newly connected hosts always appear in All Devices immediately.

- **Zero-Flash Privacy Curtain & Reliable Auto-Privacy, ABR 2–3 Mbps Lockup Fix, Super Display Follow-Host/Follow-Client Refactor & Monochrome Connect UI (`v7.6.29`)**:
  - **Eliminated 1-Frame Privacy Curtain Flashes on Desktop Refresh (F5) & IME Typing**: Adds offscreen `32bppPArgb` frame caching with minute-level badge updates, `WM_ERASEBKGND` suppression, `SWP_HIDEWINDOW` stripping, `SWP_NOREDRAW` Z-order re-assertion, synchronous `Update()` before display-change window swap, `1 ms` burst cadence, and full Win10/11 modern IME (`Windows.UI.Core.CoreWindow`, `Xaml_WindowedPopupClass`, `MSCTFIME UI`, `CiceroUIWndFrame`, `TextInputHost`) + Explorer refresh (`Progman`, `WorkerW`, `SysListView32`, `F5`) coverage in [PrivacyCurtainForm.cs](src/PrivacyCurtainForm.cs).
  - **Reliable Dual-Side Auto-Privacy Entry**: [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs) now evaluates both client `requestPrivacy` and host `AutoOnRemote` synchronously before `STREAM_STARTED`; [MainForm.cs](src/MainForm.cs) and [PrivacyWallpaper.cs](src/Backend/PrivacyWallpaper.cs) add live OS lock-state reconciliation (`ReconcileLiveSessionLockState`), stop treating transient activation failures as manual user dismissal, and add a 450 ms idempotent client fallback retry in [NativeStreamForm.cs](src/NativeStreamForm.cs).
  - **Fixed 2–3 Mbps Bitrate Lockup & False Bandwidth-Limited Warning**: [BoBoStreamClient.cs](src/Backend/BoBoStreamClient.cs) samples lightweight `AUTH_RESULT` RTT so cold monitor enumeration on `HELLO` no longer triggers 3.2 Mbps slow-start; [BoBoUdpTransport.cs](src/Backend/BoBoUdpTransport.cs) stops flagging healthy warm-up as `IsBandwidthLimited`, prevents 10 ms normal Wi-Fi jitter from freezing `bottleneckCeilingKbps` recovery, and eases low-bitrate static-screen `appLimited` clearing; HUD clarifies healthy idle streams with `(静止省流)`.
  - **Refactored Super Display with Explicit Follow-Host vs Follow-Client Controls**: Upgrades `BoBoHost_ApplySuperDisplayEx` in [bobo_core.cpp](native/bobo-core/src/bobo_core.cpp) with near-aspect (`<=2.5%`) and close-aspect (`<=14%`) tolerance matching; removes `PreserveTierResolution` blocking in [BoBoHostServer.cs](src/Backend/BoBoHostServer.cs); exposes persistent **Follow Host / Follow Client (Super Display)** controls across Settings ([MainForm.Pages.cs](src/MainForm.Pages.cs)), spotlight controls, and classic menus ([StreamControlCenter.cs](src/StreamControlCenter.cs)) with stable physical-monitor targeting and automatic host restore on disconnect.
  - **Monochrome Black-and-White Minimalist Connect Overlay & Orb**: Redesigned `ConnectingOverlayCard` and floating orb rim highlights in [NativeStreamForm.cs](src/NativeStreamForm.cs) and [StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) to match BoBo Remote's pure white / warm-gray / charcoal minimalist aesthetic.

- **Optical Bezier Link Overlay, Reeded-Glass & Magnetic-Dot Privacy Wallpapers, and Dual-Fresnel Floating Orb (`v7.6.28`)**:
  - **Elastic Cubic Bezier Node Flow + Magnetic Micro-Dot Stage in Stream Connect/Reconnect Overlay**: Upgrades `ConnectingOverlayCard` in [NativeStreamForm.cs](src/NativeStreamForm.cs) with an obsidian optical stage connecting minimalist `LOCAL` → `REMOTE` glass nodes via a horizontal-tangent-locked cubic Bezier spline and streaming sky-blue signal pulses (amber on reconnect/fallback, dashed red on error) over a responsive `17×5` Gaussian-repelled micro-dot field; animation timers stop immediately on first presented frame for zero streaming overhead.
  - **New Built-In "Reeded Glass" & "Magnetic Field" Privacy Wallpaper Presets**: Adds `PresetReededGlass (4)` (cobalt radial core sliced through periodic `cos(phase*2π)` vertical glass ribs with ridge specular highlights) and `PresetMagneticField (5)` (`17×9 = 153` minimalist luminous micro-dots) in [PrivacyWallpaper.cs](src/Backend/PrivacyWallpaper.cs) while preserving `0..3` config compatibility; updates [MainForm.Display.cs](src/MainForm.Display.cs) to a `2×3` preset grid with a one-shot 520ms reeded-glass sweep preview and pointer-reactive magnetic preview (static zero-timer full-screen curtain).
  - **Dual-Direction Fresnel Floating Orb Optics & Self-Test Coverage**: Enhances [StreamToolbarOverlay.cs](src/StreamToolbarOverlay.cs) with vertical glass lighting and `135°` dual-direction Fresnel inner rim highlights while keeping zero-lag dragging intact; adds 5 optical math, persistence, and offscreen GDI+ render checks in [SelfTest.cs](src/Backend/SelfTest.cs).

- **Full-Platform Ephemeral Host Isolation, In-Flight File Revocation, Active-Path UDP Silence Separation & Multi-Endpoint Mobile Invites (`v7.6.27` · [Architecture Investigation Record](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md))**:
  - **[P0] Immediate Abort of In-Flight Cross-Connection File Transfers on Temporary Session End**: Binds a per-grant `Revoked` flag and `CancellationTokenSource` (`GrantCts`) to every `EphemeralPeerGrant` and links it into `FILE_OFFER` writes and `FILE_PULL_REQ` reads; ending a temporary desktop session (client `DISCONNECT`, host disconnect/takeover, or revoke) immediately terminates ongoing file transfers on separate TLS connections and deletes partial `.part` files.
  - **[P1] Session-Only Pairing & File Gate Across All Four Host Platforms**: Extends default "Session-Only" (non-persisted) vs "Remember Device" pairing and temporary file transfer toggles to Android (`BoBoHostServer.kt`) and Apple (`BoBoHostServer.swift`, macOS, iOS) hosts.
  - **[P1] Separate Active vs Backup UDP Silence Timers & Cross-Round-Safe Apple Reconnect Gate**: Backup `ProbeOnly` `HelloAck` replies now record per-candidate timestamps without refreshing the active video path's 4.8s silence fallback timer; adds `@MainActor BoBoReconnectAttemptGate` so an early-finishing reconnect round's 10s timer is immediately canceled and can never time out a subsequent round on iOS/macOS.
  - **[P1/P2] Multi-Endpoint Share-Invite Failover on Android/iOS/macOS & 40s Sender Confirmation Wait**: Android, iOS, and macOS now parse primary + all backup endpoints (including comma/space lists and `bobo://` URIs) and probe them sequentially; Windows, Android, and Apple file senders now wait 40s for `FILE_ACCEPT` / `FILE_LIST_RESP`, exceeding the host's 30s temporary file confirmation prompt.

- **Least-Privilege Temporary Pairing, Honest Device Readiness States, Quality-Based UDP Path Switching, Mobile/macOS Auto-Reconnect & File-Send UI (`v7.6.26` · [Architecture Investigation Record](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md))**:
  - **[P0] Explicit "Session-Only" vs "Remember Device" Pairing & Temporary File Permission Gate**: Windows host pairing now defaults to in-memory **Session-Only** trust (never written to `authorized-peers.dpapi`, immediately revoked on normal disconnect with a 60s drop-reconnect grace window) and defaults fresh installs to remote file read/write OFF; temporary sessions block file access unless explicitly opted in or approved via a separate host confirmation dialog, with pre-auth guards added to `FILE_LIST_REQ`/`FILE_PULL_REQ` and in-memory session peer trust mirrored on Android & Apple.
  - **[P1] Honest Device Readiness States, Side-Specific Failure Guidance & One-Paste Invite**: `DevicePresenceState` distinguishes `可远控` (Remote-Ready), `设备在线，远控未就绪` (Host Not Ready), `待验证` (Unverified), and `离线` (Offline); online Tailscale peers are asynchronously probed instead of shown green unconditionally, connection failures tell the user exactly which side needs action, and pasting the host's copied share invite extracts primary/backup addresses + 4-digit PIN in one step across Windows, Android, iOS, and macOS.
  - **[P1] Quality-Aware Bidirectional UDP Path Selection & Sustained-Jitter Fallback**: Adds `BoBoUdpPathQualitySelector` plus `BO74` non-disruptive `ProbeOnly` and `ExplicitSwitch` flags so congested IPv6 no longer hijacks smooth System Tailscale on a single packet; compares sustained RTT, jitter, probe loss, and actual rendered/dropped video frames, and proactively switches paths or falls back to TCP+TLS on chronic jitter/loss/frame-stall even while packets still trickle in.
  - **[P1/P2] Android / iOS / macOS Auto-Reconnect, Mobile/macOS File-Send UI & Go `1.27.4+` Build Docs**: Brings Windows' backoff auto-reconnect (preserving quality/monitor/input state, verifying real frame presentation, and aborting immediately on `SESSION_ENDED` host disconnect/revocation/takeover) to Android, iOS, and macOS; exposes "Send File" directly inside Android/iOS/macOS stream controls; updates Go build prerequisite to `Go 1.27.4+`.

- **Repeated-Spike Median Filter, System Tailscale UDP Receive Fix, `160-Frame` RTX Cache & True TCP Accounting (`v7.6.25` · [Architecture Investigation Record](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md))**:
  - **3-Sample RTT Median Filter (`Median3`) Stops Repeated `480 ms` Spikes From Dragging Bitrate to `2.7M`**: `BoBoAdaptiveBitrateController` in [BoBoUdpTransport.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoUdpTransport.cs) filters single-sample RTT spikes via `Median3(rttWin0, rttWin1, rttWin2)` before updating `smoothedRttMs`, caps single-tick jitter deltas at `120 ms`, and gates `Overuse` ceiling latching on `deliveryGap`; prevents periodic `480 ms` spikes every 3s across 54s with `2.5%` loss from dragging `45 Mbps / 144 Hz` down to `2.73 Mbps / 30 Hz`.
  - **Fixed System Tailscale UDP Packet Drop Regression**: [BoBoNatTraversal.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoNatTraversal.cs) adds `KindTailscale` (Rank `30`), separating System Tailscale `100.64/10` peers from loopback-bridged `KindTsNet` (`Rank 10`); [BoBoStreamClient.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoStreamClient.cs) (`IsPacketFromActiveUdpPath`) restricts loopback source checks exclusively to `KindTsNet` loopback bridges so System Tailscale UDP video flows cleanly.
  - **`160-Frame / 24 MiB` Retransmit Cache + True TCP Write Accounting & High-RTT Static Screen Banner Fix**: Expands `BoBoUdpRetransmitCache` to **`160 frames / 24 MiB`** (`667 ms` at `240 fps`, matching the `550 ms` host NACK window); updates `WeakNetworkAdvisoryEvaluator` (`appQuiet`) so idle static desktops above `110 ms` RTT never falsely show `"链路带宽约 2.0M"`; moves TCP `tcpSentMediaBytesTotal` increment in [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) (`OnFrameWritten`) from enqueue time to actual `WriteFrameAsync` completion.

- **Fixed Proxy Hijacking Built-In `BoBoTsNet` DERP, Eliminated False `2M` Static-Screen Cap & Tolerated `2.5%` Loss / `30–500 ms` Spikes (`v7.6.24` · [Architecture Investigation Record](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md))**:
  - **Split-Horizon Proxy Routing for Embedded `BoBoTsNet` & Clash TUN/Fake-IP Isolation**: Sets `TS_DISABLE_FEATURE=useproxy` when spawning `BoBoTsNet` in [BoBoEmbeddedTailnet.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoEmbeddedTailnet.cs) and registers `boboSmartProxyFromEnv` in [main.go](file:///e:/各类文件/DSH%20工作文件夹/双端远程/native/bobo-tsnet/main.go) so **only Tailscale control-plane/login domains can use an HTTP proxy while all DERP relays, direct IPs, and `.ts.net` peers always connect direct** (eliminating `127.0.0.1:7890` Clash/FlClash routing to overseas DERP nodes like `DERP(nue) 2.126s` while System Tailscale achieved `27 ms` P2P); filters Clash/Mihomo/FlClash/Sing-box/aTrust TUN adapters plus RFC 2544 `198.18.0.0/15` Fake-IPs and ranks `100.64/10` as `KindTsNet` so direct IPv6/STUN wins cleanly.
  - **App-Limited Send-Rate Guard Eliminates False `2.0 Mbps (带宽受限)` Latches**: Samples `200 ms` actual wire send throughput in [BoBoHostServer.cs](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/Backend/BoBoHostServer.cs) (`GetRecentSendKbps` + TCP `TELEMETRY`) and passes `actualSendKbps` into `BoBoAdaptiveBitrateController.OnTelemetry`; idle static screens (~2 Mbps actual output) no longer trigger `receiverBacklogged` or pin `bottleneckCeilingKbps` at `2M`, automatically clearing stale ceilings once queues drain and stopping [WeakNetworkAdvisoryEvaluator](file:///e:/各类文件/DSH%20工作文件夹/双端远程/src/NativeStreamForm.cs) from falsely showing `"链路带宽约 2.0M"`.
  - **`30–500 ms` Single-Spike Immunity, `2.5%` Wireless Loss Resilience & Host `550 ms` NACK Alignment**: Requires sustained high RTT or severe packet loss before triggering `severeCollapse` (`×0.55`), shifts random `~2.5%` wireless loss from `Overuse` (`>= 5.5%` threshold) to FEC + NACK (raising host NACK breaker to `550 ms / 22%` to match the client), and unlocks fast `+22%` ramp-back above `12M` once drained (`loss < 3.5%`, `rttJitter < 65–85 ms`).

- **Cross-ISP Weak-Network Recovery, UU-Style Quality Banner & Host Background Access Control (`v7.6.23` · [Architecture Investigation Record](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md))**:
  - **Pre-Encode `FrameDropper` Gate (Stops Infinite 1-FPS Blurry IDR Spirals)**: Modeled after WebRTC `FrameDropper` and CrossDesk/MiniRTC, `BoBoHost_SetTransportBacklogMs` (forwarded through protected `SYSTEM` pipe `OpSetTransportBacklogMs=23`) feeds live UDP Pacer and TCP outbound backlog into `RunCaptureWorkerLoop`; when backlog reaches `>= 55 ms`, capture skips cleanly **before** encoding while `deferredMotionPending` flushes a crisp settle frame once queues drain, paired with bitrate-aware Pacer keyframe tolerances (`450–1200 ms`) so slow WAN links no longer drop already-encoded frames and break H.264 reference chains.
  - **Resolution-Aware Low-Bitrate VBV Floor & Clarity-First FPS Stepping**: `MfH264Encoder::ApplyRateControlBufferAndQp` enforces a `128–192 KB` minimum VBV floor below `8 Mbps` (preventing sub-IDR `32 KB` VBV starvation), while `BoBoAdaptiveBitrateController.ComputeClarityFpsCap` gracefully steps FPS under true bandwidth bottlenecks (`14M→full / 7.5M→90Hz / 4M→60Hz / <4M→30Hz`) before destroying frame sharpness.
  - **Cross-ISP FEC/NACK, Non-Blocking `BoBoTsNet` DERP Queue & Top-Right `WeakNetworkBanner`**: Clean `65–119 ms` WAN paths stay on `G=5` FEC (+13% video budget), `BoBoUdpRetransmitCache` grows to `64 frames / 16 MiB` (`maxAhead=48`, `nackGraceMs=520 ms`, NACK RTT ceiling `450–550 ms`), `BoBoTsNet` host UDP adds a `192`-slot bounded queue with `200 ms` write deadlines (`128` slots on client bridge), aggressive `260 ms` forced IDR resets give way to a `650 ms` legacy fallback guard, and a non-activating top-right `WeakNetworkBanner` offers 1-click auto downgrade (`1080p60` or `720p30`).
  - **No Unintended Remote Connections When Host Client Window Is Closed**: Stops `MainForm.OnFormClosing` from hijacking `×` into a hidden tray on `privacyConfig.AutoOnRemote`, and adds **`allowBackgroundIncoming`** (default `false`) synced to `BoBoHostServer.BackgroundIncomingBlocked` (`HOST_CLIENT_CLOSED`) so unattended background incoming connections require explicit opt-in.

- **Zero-Bufferbloat Receiver-Backed GCC, Strict CBR Encoder & Tier-Adaptive CAS (`v7.6.22` · [Architecture Investigation Record](docs/STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md))**:
  - **Eliminated Tailscale/IPv6 False-LAN Flooding**: Excluded Tailscale ULA IPv6 (`fd7a:115c:a1e0::/48`) from `BoBoProtocol.IsPrivateLanIp`; removed false `<=22 ms` IPv6 / `rank>=50` gigabit-LAN promotions, restricted unpaced `cleanLanFastBurst` to physical L2 LAN (`rank >= 60`), and added `400/1000 ms` non-LAN warmup caps + `16 KB` Pacer bursts so WAN/IPv6/Tailscale uplinks never flood shallow ISP/router queues on startup or tier switches.
  - **Receiver-Throughput Feedback Loop + Early Delay-Gradient Protection**: Shortened client `ClientMeasuredRecvKbps` sampling to `200 ms` and extended UDP `Feedback` to `15 bytes` (plus TCP `TELEMETRY` `recvKbps`); both `Auto` and manual tiers (`HD`/`Ultra-HD`/`Original`) now respect measured bottleneck capacity whenever `queueDelay >= 16 ms` alongside tightened `1.04–1.12` pacer drain margins, keeping RTT flat near baseline instead of oscillating between `420ms+` spikes and `600 kbps` macroblock collapse (plus client-side runaway-RTT protection against older hosts).
  - **Zero-Reopen Strict `CBR` + Decoupled `MinQP`/`MaxQP` + Tier-Linked `GPU CAS`**: Switched `MfH264Encoder` back to strict low-latency `CBR` with tight `<= 1–1.5 MiB` VBV buffers, decoupled sharp static clarity (`MinQP 3/11/20/22` by tier intent) from bottleneck motion bounds (`MaxQP 34..45`), eliminated `1.2s` MFT close/reopen IDR storms during live ABR scaling, and added `BoBoClient_SetSharpness` (`0` HD / `32` Ultra-HD / `58` Original, auto-zeroed under `< 3.5 Mbps`).

- **Real Quality-Tier Clarity Ladder (`HD → Ultra-HD → Original`), `30–240 Hz` Refresh Switching & Service Pipe Closure (`v7.6.21`)**:
  - **Eliminated Identical-Looking Quality Tiers**: Added `PreserveTierResolution` and true `NativeDesktopWidth/Height` preservation in `SessionDisplay` (preventing fullscreen Super Display from overwriting the client's native baseline or clamping `Ultra-HD`/`Original` streams, and restoring physical native resolution on tier switches); enforced a deterministic `ResolveQualityTierSize` ladder (`1920×1080 → 2880×1616 → 3840×2160` on 4K hosts; `1280×720 → 1920×1080` + peak native QP/VBR on 1080p hosts), enabled `HEVC` on `Ultra-HD`/`Auto` alongside `PeakConstrainedVBR` (`MinQP=6` at `>=15 Mbps`, `MinQP=2` at `>=36 Mbps`), enabled `Per-Monitor V2` physical-pixel handles on `NativeStreamForm` & `SmoothWindowDragger` to eliminate DWM bitmap blur on high-DPI displays, and sent atomic `RECONFIGURE` with applied-settings toast confirmation.
  - **Delivered Reliable `30–240 Hz` Switching & Zero-Rollback Capture Pacing**: Fixed `DesktopHelperClient.ReadLoop()` dropping `OpRefreshHzReply (109)` and `OpDisplayScaleReply (110)` (eliminating 800–1500 ms timeouts), made `RestoreSuperDisplay`/`RestoreDisplayScale` synchronous on `>=7.6.21`, returned updated `VideoCodec` on `OpReconfigure`, and added `ShouldBypassHelperForLocalDesktop` so outdated `BoBoRemoteService` binaries never hijack unlocked desktops; enabled native-resolution monitor Hz promotion (`>=90 Hz`) across windowed, `Original`, and aspect-mismatched connections (`BoBoHost_ApplySuperDisplayEx`); prevented premature `BoBoHost_ReconfigureEx` modeset rollbacks (`1650 ms` deadline + `35 ms` initial acquire wait), added pre-VBlank `leadUs` DXGI pacing to eliminate 144Hz->72/48fps quantization when `curFps < captureRefreshHz`, scaled MFT rate budgets by hardware FPS caps, and recognized IPv6 link-local/ULA + mild-`Hold` `180/240 Hz` ABR operation.

- **Win10 Zero-Stickiness Window Dragging & True Ultra-HD / Original Clarity + 240 Hz Pipeline (`v7.6.20`)**:
  - **Eliminated Persistent Window Drag Lag on Windows 10**: Ensures `MainForm` always sets `DWMNCRP_ENABLED` on Windows 10 (instead of gating it on Win11-only attribute `33`); tightens `SmoothWindowDragger` pacing to `2.0–4.0 ms`, replaces per-drag `CreateDC` with zero-overhead `EnumDisplaySettingsW`, uses high-priority `PostMessage` (`BeginInvoke`) tail flushes + `SWP_NOCOPYBITS` (avoiding `15.6 ms` Win10 `WM_TIMER` starvation and `win32k` copy-bits checks), intercepts windowed `NativeStreamForm` `HTCAPTION` drags, and skips mid-drag `Screen.FromControl` & hidden-HUD work.
  - **Unlocked True Tier Separation Across `HD` / `Ultra-HD` / `Original` & Real `180–240 Hz` Delivery**: Fixed lingering `144 Hz -> 60 FPS` clamps in `MfH264Encoder::Open` and `BoBoHost_ReconfigureEx`; forces hardware encoder reopen whenever target bitrate ramps `>= 1.35×` or quality presets change cleanly ending NVENC/AMF MFTs getting stuck at `3.5–6 Mbps` slow-start; prevents windowed `SessionDisplay` from downscaling `Ultra-HD` (`2880×1800`) and `Original` streams to small `720p` windows; unlocks async MF `HEVC` hardware decoder MFTs (`MF_TRANSFORM_ASYNC_UNLOCK` + `IMFMediaEventGenerator`); differentiates tiers with multi-ref (`2–3`) low-latency P-frames, `PeakConstrainedVBR` (`42–160 Mbps`, `MinQP=2`) on Original, `3`-pass Crisp-Settle (`45/135/280 ms`), and `55 ms` LAN TLS RTT recognition.

- **Tremor-Proof Atomic Double-Click & `2.8K/4K @ 240 Hz` + GPU CAS Sharpening (`v7.6.19`)**:
  - **Permanently Eliminated Remote Double-Click Failures on Desktop Icons, Folders & Web Links**: Both `ClientViewportWndProc` and `BoBoHost_InjectInput` enter `Per-Monitor v2` physical coordinates with exact `65536` pixel-center mapping (`((px - vOrigin) * 65536 + 32768) / vSpan`); the viewport adds `180 ms` hold-drag suppression and click-2 pixel snapping, UDP bundles `[AbsMove + MouseDown]` atomically into a single datagram without stale redundant-move overwrite, and the host adds anti-drag anchoring plus `<12 ms / <8 ms` burst de-coalescing spacing across mouse buttons and primary touch.
  - **`2.8K / 4K @ 240 Hz` Smart Auto Negotiation, `CABAC` + Crisp-Settle & GPU Contrast-Adaptive Sharpening**: Default **Auto** mode dynamically queries physical monitor resolution/refresh rate (`EnumDisplaySettingsW`) and direct/relay health instead of hardcoding `1080p @ 60 fps · 10 Mbps`; unlocks `15–240 Hz` capture/encode/ABR/UI, fixes DXGI VBlank `capWaitMs` truncation and Wi-Fi 2-frame burst `skipPresent` drops, widens clean LAN P-frame bursts (`<=56 KiB`), lowers encoder `MinQP` (`8–16`) with explicit H.264 `CABAC` and `+70 ms / +200 ms` post-motion Crisp-Settle refinement frames, disables GPU driver movie denoise (`AutoProcessingMode(FALSE)`), and adds a client GPU **CAS** pixel-shader pass (`d3dcompiler_47.dll` with automatic direct-`VideoProcessorBlt` fallback) for razor-sharp ClearType text and high-refresh fluidity.

- **Campus Cross-VLAN / CGNAT Direct Routing, NVIDIA NVENC Anti-Overshoot & `2000ms` Congestion Collapse Breaker (`v7.6.18`)**:
  - **Campus Cross-VLAN & Physical CGNAT Direct Path Promotion (No Forced DERP Detour)**: `TryResolveDirectLanHostAsync` (`BuildOrderedDirectProbeTargets`) now probes cross-VLAN campus L3 private IPv4 (`10.x` ↔ `10.y`, `172.16–31.x`) and physical-NIC `100.64.0.0/10` CGNAT addresses rather than rejecting every non-`/24` peer onto remote relays; `BoBoProtocol.GetLocalLanIpv4Addresses` & `BoBoNatTraversal` filter virtual/tunnel NICs (`IsVirtualOrTunnelNic`) while `BoBoEmbeddedTailnet.IsKnownTailnetVirtualIp` accurately distinguishes real Tailnet peers from campus physical CGNAT endpoints.
  - **NVIDIA NVENC `MaxQP` Unclamping & Live Overshoot Reopen**: Relaxed tight `CODECAPI_AVEncVideoMaxQP` clamps in `MfH264Encoder::ApplyRateControlBufferAndQp` so NVENC MFT CBR honors target bitrates during complex motion instead of blowing past budgets, tightened low/mid-bitrate VBV headroom (`256–768 KiB`) to tame IDR bursts, and added a `1.2 s` sliding actual-bitrate monitor in `RunEncodeLoop` that cleanly reopens the encoder on `>= 45%` steep cuts or persistent `> 1.85×` overshoot (handling NVENC Async MFTs that ignore mid-stream `ICodecAPI` updates).
  - **Eliminated IDR Storms, NACK Amplification & `/udp-bridge` Bufferbloat**: Bounded `HostUdpSession` send queues to `10–16` frames (`75–160 ms` max age) without re-enqueueing expired IDRs, debounced overflow PLI requests (`max(850 ms, 1.6×RTT)`), added high-RTT (`>= 280 ms`) / high-loss (`>= 18%`) NACK circuit breakers + rate-proportional retransmit caps, stopped wire-budget FEC inflation during congestion, added a unified `>= 420 ms` RTT / `>= 14%` loss collapse breaker for both auto and manual tiers, and replaced blocking `remoteConn.Write` in `bobo-tsnet`'s `/udp-bridge` with a bounded 32-datagram drop-oldest channel + `250 ms` write timeout.

- **High-Polling-Rate Zero-Lag Direct Window Drag & Win10 DWM Relief (`v7.6.17`)**:
  - **Eliminated Sticky / Rubber-Banding Top-Bar Dragging**: Added `SmoothWindowDragger` to handle `MainForm` and windowed `NativeStreamForm` top-bar dragging directly, bypassing Windows' synchronous `DefWindowProc(WM_NCLBUTTONDOWN, HTCAPTION)` modal `MoveWindow` loop (which saturated UI/DWM queues at `1000–8000 Hz` mouse polling rates across `165` child HWNDs with per-move `WM_GETMINMAXINFO` + `4px` start deadzone). Now coalesces moves to the display's real refresh rate (`CreateDC` + `GetDeviceCaps(VREFRESH)`, `~5.9 ms` at `144 Hz`), always reads live hardware `GetCursorPos`, moves with `SetWindowPos(SWP_NOSENDCHANGING)`, and flushes the exact final pixel via a `1 ms`-precision tail timer.
  - **Win10 DWM Frame Overhead Removed, Resize/Toolbar Coalesced & UIPI Wakeup Hardened**: Skips redundant Win10 `DwmExtendFrameIntoClientArea` glass-margin composition (retaining native Win11 `DWMWCP_ROUND` GPU corners/shadow), coalesces 8-edge window resizing (`WindowMessageFilter`) and floating toolbar dragging (`StreamToolbarOverlay`) with `SWP_NOSENDCHANGING`, caches `WM_NCHITTEST` DPI scale, and allows `WmShowExistingInstance` through UIPI via `ChangeWindowMessageFilterEx`.

- **Remote Double-Click Fix & Full-Pipeline Ultra-Low-Latency Smoothness Upgrade (`v7.6.16`)**:
  - **Fixed Remote Screen Double-Click Not Responding**: Removed `CS_DBLCLKS` from the native `BoBoV6InProcViewport` child window class and explicitly forwarded `WM_LBUTTONDBLCLK` / `WM_RBUTTONDBLCLK` / `WM_MBUTTONDBLCLK` / `WM_XBUTTONDBLCLK` in `ClientViewportWndProc` so the second click of every rapid double-click is faithfully injected into the remote host (covered by new native `21/21` and managed UDP double-click regression tests).
  - **Eliminated Capture/Encode VBlank Phase-Beating & Slow Hardware Presets**: Cached `ScreenCapturer` `ID3D11VideoProcessorInputView` / per-slot `OutputView[4]` (zero per-frame view recreation), bypassed competing software `nextDeadline` sleeps when DXGI capture runs at or above host refresh Hz so DWM VBlank drives capture directly, tuned `MfH264Encoder` `QualityVsSpeed` to the real-time single-pass low-latency range (`18–35`) while retaining crisp tiered `MinQP`/`MaxQP` quality separation (`2 ms` async MFT wait), and replaced per-mousemove heap-allocating monitor enumeration in `BoBoHost_InjectInput` with a zero-alloc `2 s` cached lookup.
  - **Client `1 ms` Timer Precision, Decoded InputView Caching & Ultra-Responsive Mouse/Transport**: Enabled `ScopedTimerResolution1ms` and `THREAD_PRIORITY_ABOVE_NORMAL` across host capture/encode and client decode loops (eliminating default `15.6 ms` Windows timer quantization on `Task.Delay` and `sock.Poll`); cached D3D11VA texture-array and `gpuCopyNv12` `InputView`s in `D3D11Renderer` while relaxing background idle screenshot VRAM copies to `2 s`; smoothed `skipPresent` to prevent `0ms/33ms` micro-stutter on harmless 2-packet bursts; tightened client mouse UDP coalescing to `2.0 ms` (`500 Hz`) with `2 ms` tail flush, added 64-packet batch socket draining, sped up parity-seen NACK triggers to `3–12 ms`, and added zero-sleep LAN P-frame bursting (`<= 64 KB`) with tighter non-key send-queue age bounds.

- **DWM Zero-Lag Dragging, Ghost-Free Smooth Wheel Scrolling & Hovered Card / Secondary Menu Polish (`v7.6.15`)**:
  - **DWM Native Drop Shadow & Kernel-Native `HTCAPTION` Window/Toolbar Drag**: Replaces GDI `CsDropShadow` drag hysteresis on `MainForm` and `StreamToolbarOverlay` with Windows 10/11 DWM drop shadows (`DWMWCP_ROUND` on Win11) and kernel-native `WM_NCHITTEST` (`HTCAPTION` + top resize borders + `5px` maximized drag-restore); the floating toolbar uses a `4px*scale` drag threshold with `1:1` `SetWindowPos` movement and cached rounded `Region`, while `NativeStreamForm` top-bar drag skips per-pixel viewport/region thrashing.
  - **Zero `BitBlt` Ghosting During Mouse-Wheel Scrolling**: Enables `WS_CLIPCHILDREN` on `WorkspaceFrame` and `SlimScrollViewport`, overrides `GridPanel.OnPaintBackground` to paint `ResolveSurface` directly (bypassing deep WinForms transparent parent walks), suppresses mid-scroll hover animations via `IsInsideScrollingViewport`, and flushes child controls/native dropdowns synchronously with `RedrawWindow(RdwAllChildren | RdwUpdateNow)` (`~8 ms` pacing).
  - **Seamless Hovered Card Surface, Crisp Codex `[Connect]` CTA & Non-Overlapping Submenus**: Propagates `Card.ActiveSurfaceColor()` recursively via `ResolveSurface` (eliminating `#FFFFFF` child background cutouts on hovered device cards), styles Codex `AccentSoft` `[ -> 连接 ]` buttons with crisp white paper + charcoal hover inversion, auto-widens ClearType-clean `StyledChoiceBox` dropdowns via `SyncDropDownWidth`, prevents right-edge multi-level cascading `StreamMenuPopupForm` overlap (`ComputeSubmenuLocation`), and aligns `CleanMenuRenderer` headers & `(i)` popovers.

- **Dual-Frontend Live UI Switcher (`CodexInset` ↔ `ClassicCard`), Single-Layer Spotlight Stream Command Panel & Cow-Cat Mascot Polish (`v7.6.14`)**:
  - **Zero-Restart Dual-Frontend Architecture**: Ships `CodexInset` by default — a `#F5F5F3` warm alabaster shell framing a `10px`-rounded pure `#FFFFFF` workspace canvas with `#181817` high-contrast ink controls — while keeping the classic blue grouped-card layout (`ClassicCard`) one click away via the top-bar pill switcher, the `≡` hamburger menu, or **Settings → General → Visual Layout** (persisted locally across launches). Wide windows (`>= 1060px` scaled) expand an adaptive right host telemetry & 4-switch permission inspector (with 1-click device-code copy feedback).
  - **Single-Layer Flat Spotlight Stream Command Panel (`CodexStreamCommandForm`)**: Opens directly from the floating toolbar in Codex mode with no cascading submenus, combining the anti-aliased cow-cat badge, live FPS/physical Hz readout, `H.265/H.264` toggle, 4 quality tiers + stepless `1–200 Mbps` slider (wheel `±5M`), `30–144 Hz` pills, `100%–300%` Windows host DPI scale controls, mute + `0–100%` volume slider, and a `4×3` 12-action quick grid (`ClassicCard` retains the cascading `StreamMenuPopupForm`).
  - **Halo-Free Brand Scaling, Tabular Mono Numerals & Legacy Identifier Cleanup**: Upgrades `DrawBrandMark` to bicubic `ImageAttributes(WrapMode.TileFlipXY)` filtering to eliminate alpha dark-halo edges, expands the custom vector glyph set to `79` icons, unifies device codes/PINs/telemetry on `Cascadia Mono` / `Consolas` with crisp Bold/Regular weight contrast, and removes all leftover competitor reference docs and legacy prefixes.
- **Effective High-Bitrate & High-FPS Tuning, Host DPI Scaling, First-Frame Reconfigure Rollback & In-Flight Permission Revocation (`v7.6.13`)**:
  - **MF Stream-Change Bitrate Preservation, DXGI High-FPS Pacing & Cached D3D11 OutputView**: Fixed `HandleOutputStreamChange` (`MF_E_TRANSFORM_STREAM_CHANGE`) dropping `MF_MT_AVG_BITRATE`/`MF_MT_FRAME_RATE` and low-latency `ICodecAPI` settings on GPU MFTs and widened bitrate-tiered `AVEncCommonQuality`/QP steps; fixed `90/120/144 Hz` DXGI capture pacing sleeping across VBlank; cached per-backbuffer `ID3D11VideoProcessorOutputView` in D3D11 (flushing cleanly before `ResizeSwapChain`/rebuild) and throttled continuous high-FPS screenshot copies (~`5.5 ms` self-test `P95` render).
  - **Host Display DPI Scaling (`100%–300%`) & `BoBoHost_ReconfigureEx` First-Frame Atomic Rollback**: Restored Windows DisplayConfig scaling (`SET_DISPLAY_SCALE` / `DISPLAY_SCALE_STATE`, auto-restored on disconnect via `BoBoHost_RestoreDisplayScale`) in Control Center alongside live measured FPS and host physical-Hz subtitles; monitor switches and quality reconfigs now confirm only upon the first real non-warmup encoded frame and roll back capture/encoder/input mapping cleanly while invalidating stale late completions.
  - **In-Flight Write/Share Revocation & Async `FILE_PULL_PREPARING`**: Keeps `activeWriteOpCts` registered across async `FILE_DONE` hashing and re-checks write permission right before `File.Move`; tracks `activeFileReadOps` by canonical path, cancels out-of-scope sends immediately when narrowing shared roots or disabling full-drive browse, and re-checks scope/read flags per chunk and at `FILE_PULL_DONE`; hashes pull files asynchronously with `FILE_PULL_PREPARING` progress heartbeats (decoupled from the 15s connect/auth timeout) and coalesces dialog UI updates.
  - **Mid-Reconnect `SESSION_ENDED` Abort, Healthy-Stream Relay Hold, Live Audio Rebind & Backup Preservation**: `ShouldAbortReconnectOnDisconnect` cancels active reconnect/first-frame waits immediately on `SESSION_ENDED`; soft-triggered relay migrations wait while the current stream renders healthy frames and report switch/rollback/fallback outcomes truthfully; WASAPI `DefaultRenderDeviceNotifyClient` (`IMMNotificationClient`) rebinds default speaker switches mid-playback; `RestoreRollbackBackup` keeps `.rollback-*` backups if restore fails, and `--smoke-check` verifies `BoBoCore.dll` native loading.
- **Permission Scoping, Explicit Disconnect Lockout, Truthful Privacy & High-Bitrate Reconfigure Closure (`v7.6.12`)**:
  - **Recursive Read-Lock Fix & Clean Popovers**: Switched `BoBoClientNativeHandle` / `BoBoHostNativeHandle` to `LockRecursionPolicy.SupportsRecursion` with viewport resize/focus re-entrancy guards (eliminating `LockRecursionException` on connect); fixed `CleanMenuRenderer.OnRenderItemText` duplicate right-column drawing, removed redundant copy glyphs on click-to-copy rows, and fixed the duplicate `M Mbps` HUD unit typo.
  - **71M+/High-FPS Effective Quality, 3-Buffer Tearing & GPU/Audio Recovery**: Added bitrate-tiered MF `MinQP`/`MaxQP`/`QualityVsSpeed` bounds, preserved user `TargetBitrateKbps` across ABR backpressure (`consecutiveManualBackpressures < 6`, `48f / 260ms` queue), made `BoBoHost_Reconfigure` await worker completion + reopen the encoder on same-resolution parameter changes, and added `requestId` ordering with input pause during monitor switches; upgraded D3D11 swapchain to 3 buffers + `ALLOW_TEARING` with `DXGI_ERROR_DEVICE_REMOVED` / decode-failure recovery keyframe nudges; moved WASAPI mute tracking/restoration onto per-device `IMMDevice::GetId()` with default-device rebinding.
  - **Unified Host Enablement & Handle-Verified File Scoping**: Enforced `AllowIncomingControl` uniformly across `AUTH_PROOF`, session RPCs, and file transfers; added independently revocable `AllowRemoteFileRead`, `AllowRemoteFileWrite`, and `AllowFullDriveBrowse` switches (defaulting to Desktop / Downloads / Documents + explicit shared roots), cancelling in-flight transfers immediately and verifying opened file/dir handles via `GetFinalPathNameByHandleW`.
  - **Honest Privacy, `SESSION_ENDED` No-Reconnect, Reliable Large-File Resume & Rollback Updater**: Added `SESSION_ENDED` (`allowAutoReconnect: false`) so host disconnects/revocations/superseded takeovers stay disconnected; wired `STREAM_STARTED.privacyActive` and post-disconnect curtain reporting to actual activation results; refreshed idle watchdog via `ActiveClientConnection.OnFrameSent`, kept `100%`-written `.part` files pending ACK, added deterministic `TransferId` + `.meta` cross-restart resume + visible **Continue Transfer** button; moved initial Tailscale probing off the critical path, switched relay congestion scoring to recent-window drop deltas with verified first-frame relay promotion + rollback, and added `.rollback-*` backup + `--smoke-check` launch validation to `AppUpdater`.
- **Pinned Identity, True-Frame Reconnect, UAC-Safe Lock & Cross-Platform Quality Parity (`v7.6.11`)**:
  - **End-to-End Target Identity Pinning**: Pins the chosen device's `NodeId` and leaf certificate thumbprint on card selection across endpoint probing, pairing, streaming, reconnects, and file send/browse/pull (`IdentityConflict` skips conflicting alternates instead of silently landing on another paired host).
  - **Real Presented-Frame Reconnect Gate, Warmup Suppression & D3D11 Recovery**: Holds reconnect completion until a real desktop frame presents on the D3D11 Swapchain (suppressing host `warmupOnly` blank frames, advancing across verified alternates under a bounded total recovery budget), caps `skipPresent` streaks at `33 ms`, and adds runtime `VideoProcessor` fallback plus `DXGI_ERROR_DEVICE_REMOVED` HW-to-WARP recovery.
  - **UAC-Safe Session Lock Confirmation & Honest Service Upgrade Reporting**: Replaces desktop-open heuristics with `BoBoCore_QuerySessionLockState` (`WTSQuerySessionInformation` session lock state) so UAC secure-desktop prompts no longer trigger premature lock confirmations or privacy teardowns; updater/installer track main app and `BoBoRemoteService` versions separately (`--service-upgrade-incomplete`).
  - **Four-Platform Reconfigure Rollback & Working Control Center Quality/120Hz/49M**: `Windows`, `Android`, `macOS`, and `iOS` handle `RECONFIGURED` `ok`/`error`/`notice`/5s timeouts uniformly (retaining existing picture/settings without Apple extra keyframe blackouts); aligns encoder wire-budget inversion for `49 Mbps`, protects manual bitrate presets against single-feedback dips, unlocks WAN `120/144 Hz` with host physical refresh-rate hints, honors `preserveNativeResolution` / `preferHevc`, removes non-functional switches, and shows congestion throttling on the HUD.
  - **In-Session Bidirectional File Transfer, Batch Drag-Drop & `bobo-relay` UDP Telemetry**: Adds `FILE_ACCEPT` `resumeOffset` + 20-minute dedup, multi-file send + drag-and-drop onto the stream window, and an in-session remote file browser/pull flow (`FILE_LIST_*` / `FILE_PULL_*`) that rejects reparse points and protected key/peer directories; adds `activeUdpSessions`, `maxUdpSessions`, `udpBandwidthMbps`, and `udpDroppedPackets` to `/bobo-relay/health` with scheduler penalty/failover weights.
- **Connectability, First-Frame Truth, Disconnect Lock & 200M Telemetry Closure (`v7.6.10`)**: Syncs disconnect-lock policy live (`SET_DISCONNECT_POLICY` / `DISCONNECT_POLICY_STATE` ACKs), flushes graceful `DISCONNECT` + `Shutdown(Send)` before canceling stream CTS (with lock confirmation tied to Windows `SessionLock` / desktop lock), preserves non-default TCP ports across LAN discovery, `authorized-peers.json`, endpoint probing, pairing, `HELLO_ACK`, file transfer & `BoBoTsNet` UDP `:49811` bridge splitting (`--udp-forward-target`), marks offline historical/manual entries `Unverified` without collapsing distinct same-named PCs, holds the waiting overlay until first D3D11 Swapchain frame presentation (`Presented` vs `Decoded` FPS + freeze watchdog + identity-pinned transient reconnect), reads back true OS UDP socket buffers and MFT `200 Mbps` mean bitrate alongside measured TX rate, captures clean remote screenshots directly from decoded D3D11 NV12->BGRA frames, enforces host `restoreMuteOnStop` across WASAPI/helper/host boundaries, and eliminates `MFStartup`/`MFShutdown` teardown races across encoders.
- **End-to-End Keyboard Sync, Zero-Stutter Un-Hijacked Wheel & Reliable Disconnect Lock (`v7.6.9`)**: Disables local IME interception on the stream viewport (`ImmAssociateContext`) with `VK_PROCESSKEY` scan-code recovery, unifies `L/R` modifiers & `Win+L` key-up swallowing, syncs `CapsLock`/`NumLock`/`ScrollLock`, expands UDP discrete piggybacking to 6 slots with key redundancy, releases all tracked held keys on focus loss/exit, and keeps focus locked to the viewport across top-bar clicks (`ProcessCmdKey` fallback); stops `MainForm` background wheel theft, exempts wheels from `2 ms` curtain bursts & per-packet `SyncInputDesktop`, and switches `SlimScrollViewport` to scrollbar-only redraw + direct hi-res touchpad scrolling; preserves `lockHostOnDisconnect` across window `×`/Alt+F4 closes with live pre-sync, graceful `FIN`, and a `240 ms` post-curtain lock verification check.
- **200M Custom Bitrate Slider, Instant Floating Toolbar, Remote Screenshot Sync & Win11 Disconnect Hardening (`v7.6.8`)**: Adds a stepless `1–200 Mbps` custom bitrate slider submenu (scroll `±5M` & preset chips) backed by `200M` HW encoder / `6 MiB` VBV / `260M` Pacer budget / `12 MiB` RTX cache / `24 MiB` decode queue; pops the floating toolbar cleanly to top-most on stream start with `50 ms` proximity wake; enables system & screenshot shortcut sync by default (`PrtScn`, `Win+Shift+S` region screenshot, `Win+L`, `Ctrl+Alt+End` → SAS); adds 3-state post-disconnect host actions (`Return to Desktop` / `Lock Screen` / `Keep Privacy Curtain`) and isolates Win10/Win11 `StyledChoiceBox` wheel scrolling.
- **Minimalist Grouped-Card UI, Spring Animations, 78 Matched Vector Icons & 6-Tier Typography (`v7.6.7`)**: Adds a critically damped `SpringSmooth` curve driving borderless white-thumb `Theme.Switch` physics, shared-pill `SlidingTabStrip` tabs, `SettingRow` + `IconTile` hover coupling, smooth scrolling, and `90°` chevron rotation; introduces ClearType-safe `5px` emerald `Online` badges and device status dots; standardizes `9.0pt–16.25pt` typography and `78` mapped vector icons across every tab and menu; consolidates **Privacy & Display** into **Settings**, declutters **All Devices** (deduped peers, manual add/alias/hide), and lets users click `• • • •` directly to generate pairing PINs.
- **First-Connect Resilience & Port Promotion (`v7.6.6`)**: Eliminates `.NET ObjectDisposedException` leaks when initial handshake timeouts cancel in-flight sockets, awaits embedded `tsnet` SOCKS5 readiness, pre-warms `BoBoCore.dll` off the UI thread, and auto-retries transient cold-wakeup failures; clears `HANDLE_FLAG_INHERIT`, falls back cleanly to `49820..49829` with `TryPromoteToRequestedPort()` restoration to `:49810`, and hot-updates `BoBoTsNet` via `POST /forward-target` without dropping WireGuard.
- **Cross-Vendor GPU Parity & `2.8K/4K @ 240 Hz` (Up to `200 Mbps` + `GPU CAS`) Media Pipeline (`v7.6.4` – `v7.6.25`)**: **DXGI** (GDI fallback) → GPU D3D11 NV12 (`OPTIMAL_QUALITY` + movie-denoise disabled) → **Media Foundation HW `H.265` / `H.264` (`CABAC` + Strict Low-Latency CBR + Crisp-Settle)** (NVIDIA NVENC / AMD AMF / Intel QSV + Optimus LUID NV12 upload ring, `15–240 Hz` & up to `200 Mbps` quality scaling, tight low-latency VBV, `16×8` alignment, complete `VPS/SPS/PPS` sync, `32f / 24 MiB` bounded decode queue with `MF_MT_MINIMUM_DISPLAY_APERTURE` crop + **tier-adaptive client GPU CAS sharpening**) + **WASAPI 48 kHz / `AAC-LC 96 kbps`**.
- **Low-Latency Transport, Embedded Tailscale & NAT Traversal**: Unified [**BoBo6.2**](protocol/BOBO6-SPEC.md) + **`AES-128-GCM` UDP** + **`1 ms` Wire-Budget Pacer** + **GCC ABR** + **Tight-FEC (`G=2/3/5/8`) / Sent-Only NACK**; pure-Go `BoBoTsNet` (`:49813` + `/udp-bridge`), kernel IPv6 racing, parallel `NAT-PMP + UPnP IGD`, stateless **`BOP7`** symmetric-NAT punching, and self-hosted dual TCP/UDP [`bobo-relay`](tools/bobo-relay/README.md).
- **Post-Logon Lock Screen, Hardware Privacy Shield & Four-Platform Parity**: ACL-locked `Program Files\BoBoRemote\Service` **`SYSTEM`** service (16-instance zero-gap pipe + caller binary verification) pierces `Win+L` / UAC / `Ctrl+Alt+Del` (`SendSAS`); STA `2 ms` burst privacy curtain (`WDA_EXCLUDEFROMCAPTURE` + hardware input lock); **2 GiB** SHA-256 encrypted file transfer; persistent Android `v2+v3` signing + PBKDF2/AES-256-GCM migration backup, macOS `ScreenCaptureKit`, and iOS `ReplayKit`.

> Full chronological engineering notes live in the [**Roadmap**](#roadmap) below.

<p align="center">
  <a href="#why-bobo-remote">Comparison</a> ·
  <a href="#six-core-highlights">Six Highlights</a> ·
  <a href="#four-platform-matrix--release-sizes">Four-Platform Matrix</a> ·
  <a href="#architecture--protocol-pipeline">Architecture</a> ·
  <a href="#ui-previews">Previews</a> ·
  <a href="#quick-start">Quick Start</a> ·
  <a href="#building-from-source--verification">Build & Checks</a> ·
  <a href="#roadmap">Roadmap</a>
</p>

<p align="center">
  <img src="assets/screenshot-devices.png" alt="BoBo Remote v7.6.25 Codex minimalist inset Devices workspace" width="900" />
</p>

---

## Why BoBo Remote?

| Dimension | Commercial Remote Desktop Suites | BoBo Remote (`v7.8.1`) |
| --- | --- | --- |
| **Accounts & Server Control** | Mandatory vendor accounts; device metadata & routing hosted on third-party clouds | **No BoBo vendor accounts, zero telemetry**: config & keys stay local; 1-click **in-app Tailscale (`:49813`)** + **IPv6/STUN/NAT-PMP/UPnP P2P punching** + **BYO-VPS TCP+UDP relay (windowed UDP drop scoring)** |
| **Licensing & Feature Gates** | Proprietary; high FPS, 2K/4K, privacy shield, fast file transfer, and mobile features paywalled | **100% MIT open-source with all features unlocked**: **HW H.265 / H.264**, **2.8K/4K @ 240 Hz (up to 200 Mbps + GPU CAS)**, **Post-Logon Lock/UAC access**, Super Display, privacy shield, and **in-session bidirectional file browser / drag-drop / cross-restart resume transfer (2 GiB)** |
| **Install Mode & Lock-Screen Access** | Bundled closed-source system services and ads | **Portable or Protected `SYSTEM` Service**: runs portable without daemons, or stages open-source **`BoBoRemoteService`** into ACL-locked `Program Files\BoBoRemote\Service` for **post-logon `Win+L` unlock, UAC & `Ctrl+Alt+Del`** |
| **Weak-Network Media Engine** | Black-box transport and throttled vendor relays | **HW `H.265` + `AES-128-GCM` UDP + Stateless `BOP7`/IPv6/UPnP punching + `1 ms` Wire-Budget Pacer + Tiered QP & 3-Buffer Tear-Capable Render + Tight-FEC/`NACK` + `AAC-LC 96k`** |
| **Security & Privacy Shield** | Superficial black screens often leave taskbars clickable or leak IME popups | **Explicit pairing + pinned `NodeId`/thumbprint + handle-verified shared file scoping + `SESSION_ENDED` disconnect lockout + `WDA_EXCLUDEFROMCAPTURE` 2ms shield + truthful `privacyActive` / `WTS` lock + `--smoke-check` updater rollback** |

---

## Six Core Highlights

### 1. Ground-Up `BoBo6.2` Wire Spec & Cross-Language Parity
- [`protocol/BOBO6-SPEC.md`](protocol/BOBO6-SPEC.md) defines a **9-byte little-endian frame header** across eight payload types (`ControlJson`, `VideoH264`, `AudioAdpcm`, `InputEvent`, `FileChunk`, `CursorShape`, `AudioAac`, `VideoHevc`), spanning desktop mouse/keyboard, multi-touch pointers (`kind=7`), and mobile OS navigation actions (`kind=8`: Back / Home / Recents / Notifications / Lock / Volume / Power).
- All four clients implement **zero-dependency** crypto and framing stacks validated against shared [`protocol/golden-vectors.json`](protocol/golden-vectors.json) (including `v7.3` `udpAesGcm`).

### 2. Standard AEAD `AES-128-GCM` & Cross-Platform `UDP + FEC/NACK` + GCC ABR
- **P1-A Standard AEAD Security Hardening**: [`BoBoUdpCrypto`](src/Backend/BoBoUdpTransport.cs) defaults to **`AES-128-GCM`** (128-bit auth tag via Windows CNG `bcrypt.dll`, Android `javax.crypto`, and Apple `CryptoKit`) with backwards-compatible `aes-128-ctr-hmac` negotiation, direction-isolated HMAC-SHA256 subkeys (`BoBo7.3-UDP-GCM-H2C` / `BoBo7.3-UDP-GCM-C2H`), **verify-before-replay-mutation** inside the 512-packet sliding window, a **fail-closed `0xFFFFFF00` sequence cap** to prevent 32-bit nonce wrap, and explicit key zeroization on `Dispose()`.
- **P1-B GCC-Inspired Delay-Gradient Congestion Control & Dynamic FEC**: Smoothly tracks RTT delay gradients against an adaptive noise floor (`Normal / Hold / Overuse`) with multi-sample single-spike immunity, ingests client `jitterX10` telemetry (`Feedback[4..5]`), scales pacer headroom (`1.35x / 1.22x / 1.12x`), and tunes `SelectFecParams` redundancy groups (`2 / 3 / 5 / 8`) from live loss, burst streaks, RTT, and jitter.
- **P1-C Four-Platform Encrypted UDP Rollout**: [`BoBoUdpTransport.kt`](android/app/src/main/java/com/bobo/remote/network/BoBoUdpTransport.kt) and [`BoBoUdpTransport.swift`](apple/BoBoAppleCore/Sources/BoBoAppleCore/BoBoUdpTransport.swift) deliver full `AES-128-GCM` UDP media/input/feedback, interleaved XOR FEC, selective NACK, and seamless `> 3.5s` silence fallback to `TCP+TLS`.

### 3. Embedded Tailnet UDP + IPv6/STUN Punching + TCP/UDP VPS Relay
- **Zero-Install Embedded Tailnet UDP ([`BoBoTsNet`](native/bobo-tsnet/main.go) · [`BoBoEmbeddedTailnet`](src/Backend/BoBoEmbeddedTailnet.cs))**: Compressed inside `BoBo远程.exe`, signed into via 1-click browser auth with zero TUN driver conflicts, forwarding host `:49811` UDP with `/udp-bridge` (`1060 B` MTU shards), hot-switching via `/forward-target` without dropping WireGuard, and falling back to `49820..49829` with `TryPromoteToRequestedPort()` auto-promotion back to `:49810`.
- **IPv6 Direct Racing & Domestic STUN / ICE-Lite Punching ([`BoBoNatTraversal`](src/Backend/BoBoNatTraversal.cs))**: Exchanges Global IPv6, LAN IPv4, and concurrent RFC 5389 STUN (`stun.miwifi.com`, `stun.chat.bilibili.com`, `stun.qq.com`, custom VPS STUN) mapped ports over TLS 1.2, punches concurrently using stateless HMAC **`"BOP7"`** probes (without consuming media replay sequence numbers or polluting active UDP RTT), and promotes live paths alongside parallel `NAT-PMP + UPnP IGD`.
- **Dual TCP+UDP `bobo-relay` + Built-In STUN ([`BoBoRelayScheduler`](src/Backend/BoBoRelayScheduler.cs) · [`tools/bobo-relay`](tools/bobo-relay/README.md))**: Adds `-udp-listen :49811` and `-stun-listen :49812` alongside `/bobo-relay/health` (`udpPort`/`stunPort`, CPU, sessions, Mbps) for load-aware failover and mid-session hot migration across up to 12 relays.

### 4. In-Process Native Media Core (`H.265` + `AAC-LC` + `2.8K/4K @ 240 Hz` + `GPU CAS` Cross-GPU Pipeline)
- **Windows (`BoBoCore.dll`)**: **DXGI Desktop Duplication** (GDI fallback) → GPU D3D11 NV12 (`AutoProcessingMode(FALSE)`) → **Media Foundation HW `H.265 (HEVC)` / `H.264` (`CABAC` + Crisp-Settle) encode** (supporting NVIDIA NVENC / AMD AMF / Intel QSV + Optimus LUID NV12 upload ring, `16×8` alignment, and complete `VPS/SPS/PPS` sync on forced IDRs) → **Bounded low-latency decode queue (`32 frames / 24 MiB / 250 ms` + `MF_MT_MINIMUM_DISPLAY_APERTURE` padding crop) + D3D11 Flip-Model `GPU CAS` sharpen render** → **WASAPI 48 kHz stereo + OS-native Media Foundation `AAC-LC 96 kbps` ADTS** (`AudioAac`); scales smoothly across `15–240 Hz` and custom **`1–200 Mbps`** bitrates.
- **Android / macOS / iOS**: Android `MediaCodec` zero-copy decode + rootless `MediaProjection` + `AccessibilityService` host; macOS driverless `ScreenCaptureKit` + VideoToolbox + `CGEventTap` + `⌘ → Ctrl`; iOS foreground controller + `ReplayKit Broadcast Extension`.

### 5. `v7.6.25` Repeated-Spike Median Immunity, System Tailscale UDP Fix & `160-Frame` RTX Cache (with Proxy Isolation & `240 Hz`)
- **Dual-Frontend Live Switcher, Spring Physics & Precision Design System ([`UiTransition.cs`](src/UiTransition.cs) · [`RemoteTheme.cs`](src/RemoteTheme.cs) · [`MainForm.Pages.cs`](src/MainForm.Pages.cs))**: Switches live across **`CodexInset` (warm alabaster shell + `10px` rounded `#FFFFFF` workspace + wide-mode right host telemetry/4-switch inspector)** and **`ClassicCard` (glacier-blue grouped white cards)** from three synced triggers with local persistence; `TileFlipXY` anti-aliased cow-cat logo, `120 Hz` on-demand `SpringSmooth` physics (`Theme.Switch`, `SlidingTabStrip`, `SettingRow` + `IconTile`, hi-res smooth scrolling in `SlimScrollViewport`, click ripples), ClearType-safe `5px` emerald `Online` badges, `9.0pt–16.25pt` typography + `Cascadia Mono` tabular numbers + `79` custom vector icons, decluttered **All Devices**, clickable PIN card, and Settings-integrated **Privacy & Display**.
- **Super Display v2, Dual Control Center (`CodexStreamCommandForm` + Host DPI Scaling) & In-Session File Transfer**: Provides the non-cascading `CodexStreamCommandForm` Spotlight stream command panel in Codex mode (`1–200 Mbps` slider, `30–240 Hz` adaptive physical refresh pills, `100%–300%` host DPI scaling, mute/volume slider, and `4×3` quick matrix; classic mode keeps cascading menus); four-platform `RECONFIGURED` ok/error/notice/5s-timeout rollback + `BoBoHost_ReconfigureEx` first-encoded-frame verification with measured FPS/physical Hz telemetry; in-session **File Transfer** (multi-select send, drag-and-drop, and `RemoteFileBrowserDialog` resume-capable pulls), 4-edge dockable ball, and **3-line frame-pipeline HUD**.

### 6. Zero-Trust Pairing, Physical Privacy Shield & 2 GiB Resume-Capable Transfer
- **RSA-2048 TOFU + 4-Digit Brute-Force-Hardened PIN**: TLS 1.2 host `NodeId` & cert `SHA-256` pinning + asymmetric client proof + single-use 4-digit PIN (120s TTL, locked after 5 failures); built-in **2 GiB** bidirectional file transfer with **20-min resume/dedup**, mandatory **SHA-256** verification, and reparse/protected-key directory isolation.
- **Dedicated STA Curtain Thread (`v7.3.1` 2 ms Burst Z-Order Lock) & Hardware Input Lock**: `WDA_EXCLUDEFROMCAPTURE` + `SetWinEventHook` + `2 ms` burst pulse & `WM_WINDOWPOSCHANGING` anti-demotion block activated taskbar hover/thumbnails and reused-HWND IME popups; enforces host `WH_MOUSE_LL` / `WH_KEYBOARD_LL` / `CGEventTap` input lock (`Ctrl+Alt+Shift+P` / `⌘+⌥+⇧+P` escape) with optional non-HDR `VCP 0x10` DDC/CI dimming.

---

## Four-Platform Matrix & Release Sizes

| Platform | OS Requirement | `v7.8.1` Release Artifact | As Controller (Receiving) | As Controlled Host (Sending) | Highlights |
| --- | --- | --- | --- | --- | --- |
| **Windows** | Windows 10 / 11 x64 | `BoBoRemote-Setup-x64.exe` (~9.5 MB)<br>`BoBoRemote-Portable-x64.zip` (~9.2 MB)<br>`BoBoRemote-Update-x64.zip` (~9.2 MB) | ✅ **Full · Encrypted UDP + TLS Fallback**<br>Includes Android nav, iOS viewing & remote file browser | ✅ **Full · Encrypted UDP+FEC/NACK + TLS Fallback**<br>DXGI/GDI + MF HEVC/H.264/AAC + **`Program Files` `SYSTEM` Service** | Embedded `BoBoCore.dll` (240 Hz / 200M + `GPU CAS` + `CABAC`/Crisp-Settle + atomic tremor-proof double-click + `Per-Monitor v2`) + stateless `BOP7`/IPv6/UPnP punching + **bidirectional/batch resume file transfer** + `:49813` `BoBoTsNet` |
| **Android** | Android 8.0+ (API 26+) | `BoBoRemote-Android.apk` (~1.1 MB) | ✅ **Full · Encrypted UDP + TLS Fallback**<br>`MediaCodec` decode + 48kHz stereo | ✅ **Rootless Full · Currently TLS Streaming**<br>`MediaProjection` + Accessibility | Persistent `v2+v3` signing, **encrypted Identity/Peer Backup Export & Import**, unified `RECONFIGURED` rollback, trackpad/touch, floating ball, Bluetooth VK map |
| **macOS** | macOS 13.0+ (Ventura+) | `BoBoRemote-macOS.dmg` (~2.6 MB)<br>Universal 2 (Apple Silicon & Intel) | ✅ **Full · Encrypted UDP + TLS Fallback**<br>`AVSampleBufferDisplayLayer` | ✅ **Full · Currently TLS Streaming**<br>`ScreenCaptureKit` audio + VideoToolbox | CryptoKit + VideoToolbox, black-screen-free `RECONFIGURED` rollback, Super Display, `⌘ → Ctrl`, capture-excluded shield + `CGEventTap` |
| **iOS / iPadOS** | iOS / iPadOS 16.0+ | `BoBoRemote-iOS-Unsigned.ipa` (~850 KB) | ✅ **Foreground Full · Encrypted UDP + TLS Fallback**<br>VideoToolbox decode + touch/trackpad | 👁️ **ReplayKit View-Only · Currently TLS Streaming** | Embedded ReplayKit Broadcast Extension + unified quality rollback; sign via Sideloadly / AltStore / SideStore / Xcode |

> Full permission & multi-platform setup steps live in [**Cross-Platform Installation & Setup Guide (`docs/CROSS-PLATFORM-GUIDE.md`)**](docs/CROSS-PLATFORM-GUIDE.md).

---

## Architecture & Protocol Pipeline

### Shipped Architecture (`BoBo6.2` · `v7.8.1`)

```mermaid
flowchart LR
  subgraph WINHOST["Windows Host Protected Dual-Layer Desktop Architecture (v7.8.1)"]
    direction TB
    SVC["BoBoRemoteService (ACL-Locked Program Files\BoBoRemote\Service)"]
    HLP["--desktop-helper (Session Console SYSTEM · Auto-Rebuild)"]
    DESK["WinSta0 Default <-> Post-Logon Winlogon Lock <-> UAC (SendSAS)"]
    PIPE["ACL-Secured Named Pipe (Lock-Free Codec & RPC/Media Split)"]
    SVC -->|CreateProcessAsUserW| HLP
    HLP <-->|Dynamic Desktop Sync & HWND-Free Input| DESK
    PIPE <--> HLP
  end

  subgraph PROTO["BoBo6.2 Protocol & Path-Isolated Real-Time Engine"]
    direction TB
    DISC["UDP 49812 / NAT-PMP+UPnP (Parallel Lease+Cleanup) + STUN"]
    TLS["TCP 49810 / tsnet (:49813+addrs) / Custom Relay · TLS 1.2+ TOFU + Isolated TLS RTT"]
    AUTH["RSA Challenge + 4-Digit PIN + Verified Privacy/Reconfig Ack"]
    UDP["UDP 49811 · AES-128-GCM · BOP7 Stateless Punch + Wire-Budget Pacer + Tight-FEC + NACK"]
    DISC --> TLS --> AUTH --> UDP
  end

  NET["Direct LAN > Direct IPv6 / NAT-PMP+UPnP / BOP7 Punch > VPS UDP Relay > tsnet (/udp-bridge)"]

  WINHOST <--> PROTO
  PROTO <--> NET
```

---

## UI Previews

<p align="center">
  <img src="assets/screenshot-privacy-display.png" alt="BoBo Remote v7.6.25 Settings Privacy & Display tab" width="450" />
  <img src="assets/screenshot-onboarding.png" alt="BoBo Remote v7.6.25 6-step ClearType spotlight onboarding tour" width="450" />
</p>

<details>
<summary>Click to view the host-side fullscreen privacy curtain rendering</summary>
<p align="center">
  <img src="assets/screenshot-privacy-wallpaper.png" alt="Host fullscreen privacy wallpaper rendering" width="760" />
</p>
</details>

---

## Quick Start

Download the artifact for your platform from [**GitHub Releases (latest)**](https://github.com/Gluxggg/BoBo-Remote/releases/latest) and verify hashes against `SHA256SUMS.txt`:

- **Windows 10 / 11 x64**: Run **`BoBoRemote-Setup-x64.exe`** (desktop UI installs to `%LOCALAPPDATA%\BoBoRemote`; when UAC is approved or triggered via **Settings → Network & Services**, **`BoBoRemoteService`** and SHA-256 verified `BoBoCore.dll` are staged separately into ACL-locked `%ProgramFiles%\BoBoRemote\Service\` with transactional upgrade/rollback and real status reporting).
- **Android 8.0+**: Install **`BoBoRemote-Android.apk`** (signed from `v7.6.1` onward with a persistent `v2+v3` certificate for seamless future upgrades; users upgrading from `v7.5.0`/`v7.6.0` can export an encrypted backup in **Settings → Identity & Pairing Migration** before uninstalling and re-import in one tap). Controlling requires zero permissions; rootless host mode uses **Screen Capture** and **Accessibility Touch Service**.
- **macOS 13.0+**: Open **`BoBoRemote-macOS.dmg`** (Universal 2) and drag `BoBoRemote.app` into `Applications`; grant **Screen & System Audio Recording** and **Accessibility** when hosting.
- **iOS / iPadOS 16.0+**: Sideload **`BoBoRemote-iOS-Unsigned.ipa`** via [Sideloadly](https://sideloadly.io/), [AltStore](https://altstore.io/), [SideStore](https://sidestore.io/), or Xcode, trust the developer certificate, and allow **Local Network** access.

### 4-Step First Full Connection
1. **Enable Protected Lock-Screen / UAC Service (Recommended on Windows Hosts)**: Approve installer UAC or click **Install/Repair** in **Settings → Network & Services** (`BoBo远程.exe --install-service`) so once logged into your desktop, `Win+L` lock screens, PIN/password unlock, UAC prompts, and `Ctrl+Alt+Del` continue seamlessly without dropping the stream (pre-logon cold boot before user logon does not expose `:49810`).
2. **Establish Reachability**: Keep peers on the same LAN (`UDP 49812`), click **Sign In** in the built-in Tailscale card (`BoBoTsNet` pins `:49813` and extracts peer public IPv6/IPv4 candidates to bypass DERP), dial IPv6, or configure [`bobo-relay`](tools/bobo-relay/README.md).
3. **Generate a 4-Digit PIN**: On the host, enable incoming control and click `• • • •` directly to generate a **4-digit temporary pairing PIN** (valid 120s).
4. **Pair & Connect**: Select the discovered host or enter its address/9-digit code on the controller to complete one-time TOFU pairing; future reconnects verify pinned certificates automatically.

### Keyboard Shortcuts

| Shortcut | Platform | Action |
| --- | --- | --- |
| `Ctrl + Alt` (tap) | Windows | Release locked mouse and summon floating controls |
| `Ctrl + Alt + F` | Windows | Toggle fullscreen / windowed mode |
| `Ctrl + Alt + U` | Windows | Toggle always-on-top mini window |
| `Ctrl + Alt + G` | Windows | Hide / show fullscreen floating ball |
| `Ctrl + Alt + M` | Windows | Toggle Free / Locked mouse mode |
| `Ctrl + Alt + →` | Windows | Cycle next remote monitor |
| `Ctrl + Alt + Shift + B` | Windows | Open / toggle Control Center |
| `Ctrl + Alt + Shift + S` | Windows | Toggle 3-line frame-pipeline HUD overlay (OSD) |
| `Ctrl + Alt + Shift + Q` | Windows | Disconnect active remote session |
| `Ctrl + Alt + Shift + P` | Windows | Emergency exit host privacy curtain |
| `⌘ + ⌥ + ⇧ + P` | macOS | Emergency exit host privacy shield |

---

## Building from Source & Verification

Run platform builds from the repository root ([CI workflow](.github/workflows/ci.yml) · [Release workflow](.github/workflows/release.yml)):

```powershell
# Windows x64 (requires MSVC Build Tools, Windows SDK 10.0.19041, Go 1.27.4+/GOTOOLCHAIN=auto, and .NET 4.8 csc.exe)
.\ci\build.ps1        # Builds BoBoCore.dll.gz + BoBoTsNet.exe.gz + BoBoRemote.exe + Setup and runs self-tests
.\build.ps1           # Assembles portable ZIP, light update ZIP, and GUI installer
```

```bash
# Android APK (JDK 17, Android SDK 34, Gradle 8.7)
(cd android && gradle :app:testDebugUnitTest :app:assembleRelease --stacktrace)

# Apple shared core tests & macOS Universal 2 DMG (macOS, Xcode)
(cd apple/BoBoAppleCore && swift test -v)
bash apple/scripts/package-macos-dmg.sh

# iOS / iPadOS unsigned IPA (macOS, Xcode, XcodeGen)
if ! command -v xcodegen >/dev/null 2>&1; then brew install xcodegen; fi
bash apple/scripts/package-ios-ipa.sh
```

**Verified Test Coverage (`v7.8.1`)**
- **Local Windows & Pure-Go suite**:
  - **`31/31`** native `BoBoCore.dll` self-tests (`MSVC /W4 /WX` zero warnings, including `v7.7.9` WASAPI anti-click fade-in/drift compression & 8000Hz Raw-Input coalescing barrier, `v7.7.8` live RCAS cached repaint & client WASAPI endpoint hot-switch, `v7.7.7` 192kbps AAC-LC & zero-flash Resize/ScaleMode repaint)
  - **`12/12`** pure-Go `native/bobo-tsnet` unit tests (including `TestShouldUseSystemProxySplitHorizon` + `/udp-bridge` `128`-slot burst stall-drop regression) + `--self-test`, and **`7/7`** pure-Go `tools/bobo-relay` unit tests
  - Full managed `BoBo远程.exe --self-test` & `--smoke-check` pass (adding **`v7.6.25`** 54s repeated-`480 ms`-spike immunity replay, `KindTailscale` vs `KindTsNet` path filter, `160-frame / 24 MiB` RTX retention across 140 frames, and static high-RTT no-fake-2M banner checks on top of `v7.6.24`–`BoBo6.2` regressions; 0 `/warn:4` warnings)
  - GUI installer `--self-test` (`EXIT=0`) and repository PowerShell AST syntax checks (`Errors=0`)
- **GitHub Actions Four-Platform Pipeline**: Automated CI (with explicit Windows `--self-test` failure log surfacing) & Release workflows test Go crates, build Windows x64, Android (`testDebugUnitTest` incl. encrypted backup migration + persistent `v2+v3` signed `assembleRelease`), macOS (`swift test` + Universal 2 DMG), and iOS (unsigned IPA), publishing all artifacts alongside `SHA256SUMS.txt`. (Live two-machine and desktop-to-mobile streaming, post-logon `Win+L` / UAC unlock, same-condition P95 latency/reconnect/quality comparisons, and campus/hotspot validation still require physical endpoint testing.)

---

## Project Structure

<details>
<summary>Expand full repository tree</summary>

```text
BoBo-Remote/
├── protocol/
│   ├── BOBO6-SPEC.md                        # Authoritative BoBo6.2 binary wire, AES-128-GCM & signaling spec
│   └── golden-vectors.json                  # Byte-exact C# / Kotlin / Swift test vectors (incl. udpAesGcm)
├── native/
│   ├── bobo-core/                           # Windows C++17 embedded native core (BoBoCore.dll)
│   │   ├── build-core.ps1
│   │   └── src/                             # bobo_core / screen_capture / mf_encoder / mf_audio_aac / wasapi_loopback / ima_adpcm
│   └── bobo-tsnet/                          # Windows pure-Go zero-install Tailscale engine (BoBoTsNet.exe.gz)
│       ├── build-tsnet.ps1
│       └── main.go / parent_windows.go / main_test.go
├── src/
│   ├── MainForm*.cs                         # Dual-frontend live-switch UI (Codex inset / classic cards), host inspector & pages
│   ├── NativeStreamForm.cs                  # Embedded stream window, Super Display, cursor, 3-line HUD & mobile nav bar
│   ├── StreamControlCenter.cs & StreamToolbarOverlay.cs
│   ├── PrivacyCurtainForm.cs                # Dedicated STA privacy curtain thread & WinEvent z-order lock
│   ├── OnboardingTour.cs                    # 6-step ClearType spotlight onboarding tour
│   ├── RemoteTheme.cs & UiTransition.cs     # Custom controls (WM_PRINTCLIENT-safe StyledChoiceBox), icons & animations
│   └── Backend/                             # BoBoProtocol / BoBoIdentity / BoBoHostServer / BoBoStreamClient /
│                                            # BoBoEmbeddedTailnet / BoBoUdpTransport (AEAD+GCC+FEC) / BoBoRelayStore /
│                                            # BoBoRelayScheduler / BoBoCoreInterop / AppUpdater / SelfTest
├── tools/
│   └── bobo-relay/                          # Open-source pure-Go BYO-VPS blind relay & /bobo-relay/health daemon
├── installer/
│   └── BoBoSetup.cs                         # Windows GUI installer / silent updater / uninstaller
├── android/
│   └── app/src/main/java/com/bobo/remote/   # protocol / network (BoBoUdpTransport.kt) / media / input / ui (Kotlin + Compose)
├── apple/
│   ├── BoBoAppleCore/                       # Pure Swift core package (CryptoKit AES-128-GCM UDP) + Golden Vectors XCTest
│   ├── BoBoRemoteMac/                       # macOS SwiftUI app (ScreenCaptureKit + CGEventTap + shield)
│   ├── BoBoRemoteiOS/                       # iOS / iPadOS app + ReplayKit Broadcast Extension
│   └── scripts/                             # package-macos-dmg.sh / package-ios-ipa.sh
├── docs/
│   └── CROSS-PLATFORM-GUIDE.md              # Cross-platform installation, permissions & troubleshooting
│   └── STREAMING-QOS-AND-CLARITY-ARCHITECTURE.md # Streaming anti-bufferbloat & clarity ladder investigation record
├── ci/
│   ├── build.ps1 & release-package.ps1      # Windows CI compilation & release assembly scripts
├── build.ps1                                # Windows single-file all-in-one packager
└── .github/workflows/                       # ci.yml & release.yml
```

</details>

---

## Security, Privacy & Honest Boundaries

- **Minimal Local State & Blind Relays**: No BoBo vendor directory. Embedded Tailscale state lives locally in `%LOCALAPPDATA%\双端远程\tsnet\` (wiped upon sign-out); even across Tailscale or custom VPS relays, TLS 1.2 and `AES-128-GCM` session keys remain strictly end-to-end on the endpoints.
- **Portable-First & Opt-In Auditable `SYSTEM` Service**: Runs completely portable without installing background daemons (closing stops `49810`, releases hooks, and kills `BoBoTsNet`). Only when the user approves installer UAC or explicitly clicks **Install/Repair** in **Settings → Network & Services** (or `--install-service`) is the open-source **`BoBoRemoteService`** (`NT AUTHORITY\SYSTEM`) registered to pierce `Winlogon`/UAC desktops; uninstalling or running `--uninstall-service` removes the service and firewall rules cleanly. If locked without the service, hosts send a throttled `HOST_NOTICE` prompt.
- **Safe DDC/CI Dimming Boundary**: Disabled by default; when enabled, adjusts backlight (`VCP 0x10`) on non-HDR displays only and restores brightness on recovery.
- **OS & Signing Constraints**: iOS controller/viewer requires foreground execution (`view_only` ReplayKit broadcast extension pauses in background); unsigned personal builds may prompt SmartScreen / Gatekeeper / iOS sideload trust steps on first install.

---

## Roadmap

| Phase | Milestones | Status |
| --- | --- | --- |
| **V1 – V5** | Custom WinForms theme & 6-step tour, privacy curtain & GUI installer/updater, embedded native stream window, Control Center & 4-edge ball | ✅ Done |
| **V6.0 – V6.2** | In-process C++17 `BoBoCore.dll`, `BoBo6.2` unified wire spec, physical input-lock shield, **4-platform Windows / Android / macOS / iOS release** | ✅ Done |
| **V7.0 – V7.2 (`v7.2.1`)** | Super Display v2, host-sized cursor, pure-Go zero-install `tsnet` Tailnet, load-aware BYO-VPS relay scheduling ([`tools/bobo-relay`](tools/bobo-relay/README.md)), **P0 bounded `12f/4MiB/250ms` decode queue + 3-line HUD** | ✅ Done |
| **V7.3 (`v7.3.0` – `v7.3.2`)** | **Full P1 + Minimalist UI, 2ms Curtain Hardening & 120 Hz Tactile Motion**: Standard AEAD `AES-128-GCM`, GCC delay-gradient ABR, four-platform `UDP+FEC/NACK`, `AAC-LC 96 kbps` audio, grouped-card UI redesign, `2 ms` curtain burst pump, and `120 Hz` on-demand easing engine | ✅ Done |
| **V7.4 (`v7.4.0`)** | **Cross-Network IPv6/STUN Direct Racing & 2K @ 90 Hz Engine**: ① End-to-end hardware **`H.265 (HEVC)`** negotiation & graceful H.264 fallback; ② Embedded `BoBoTsNet` **`:49811` UDP + `/udp-bridge`** with `1060 B` MTU shards; ③ **Global IPv6 direct racing + domestic RFC 5389 STUN / ICE-Lite bidirectional punching**; ④ **`bobo-relay` UDP `:49811` blind relay + built-in `:49812` STUN server**; ⑤ Anti-freeze TCP (`depth` scaling + `400 ms` IDR + telemetry recovery) & **2K @ 90 Hz / 30 Mbps** WAN ABR | ✅ Done |
| **V7.5 (`v7.5.0`)** | **Zero-Lag Cross-Network Punching, Always-On Anti-Bufferbloat & Decoupled 90 Hz Pipeline**: ① **Decoupled Capture + Encode + 4-Slot GPU NV12 Ring** + microsecond `YieldProcessor` VBlank pacing; ② **Always-on GCC Ceiling Mode (90 FPS preserved on fixed bitrate presets)**; ③ **Kernel-routed IPv6/STUN + Symmetric NAT port-delta punching + `1.4s` continuous probing & seamless direct promotion** + `2–4 MiB` UDP buffers; ④ **`36-frame / 4 MiB` high-RTT NACK recovery** | ✅ Done |
| **V7.6 (`v7.6.0` – `v7.6.25`)** | **Repeated-Spike Median Immunity & System Tailscale UDP Fix (`v7.6.25`) + Split-Horizon Proxy Bypass & Anti-2M ABR (`v7.6.24`) + Pre-Encode Weak-Net Anti-Blur & Host Standby (`v7.6.23`) + Zero-Bufferbloat CBR/GCC (`v7.6.22`) + Clarity Ladder & `240 Hz` (`v7.6.21`) + Win10/GPU CAS (`v7.6.0`–`v7.6.20`)**: ① **`v7.6.25` Independent Audit Closure**: `Median3` RTT filter + `120 ms` jitter-delta clamp + `deliveryGap` ceiling gate keep `45 Mbps / 144 fps` steady through 54s of `480 ms` spikes every 3s; `KindTailscale (Rank 30)` + `IsPacketFromActiveUdpPath` restore System Tailscale UDP media receive; `160-frame / 24 MiB` RTX cache matches `240 fps` + `550 ms` NACK; `appQuiet` high-RTT banner guard + `OnFrameWritten` true TCP byte accounting; ② **`v7.6.24` Proxy & Anti-Ratchet**: `boboSmartProxyFromEnv` DERP/IP direct bypass, Fake-IP/TUN filters, app-limited ABR & `2.5%` loss resilience; ③ **`v7.6.0`–`v7.6.23` Foundation**: `FrameDropper`, VBV/ABR, `240 Hz` & `SYSTEM` service | ✅ Done |
| **V8 / P2** | `AV1` / `H.264 4:4:4` codec negotiation (ultra-crisp text & IDE rendering), HDR / multi-monitor enhancements, native Android/Apple HEVC hardware encoding parity, `TCP 443` TURN fallback, and Linux client exploration | 🚧 Planned / Evolving |

---

## Star History

<p align="center">
  <a href="https://www.star-history.com/#Gluxggg/BoBo-Remote&Date">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=Gluxggg/BoBo-Remote&type=Date&theme=dark" />
      <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=Gluxggg/BoBo-Remote&type=Date&theme=light" />
      <img alt="Star History Chart" src="https://api.star-history.com/svg?repos=Gluxggg/BoBo-Remote&type=Date&theme=light" width="700" />
    </picture>
  </a>
</p>

## Contributing & License

- **Contributing**: Pull requests and issues are welcome! Please read [CONTRIBUTING.md](CONTRIBUTING.md) and verify platform builds & Golden Vectors tests pass before submitting.
- **MIT License**: All four-platform and `native/bobo-tsnet/` source code (`src/`, `native/`, `installer/`, `android/`, `apple/`, `protocol/`, `tools/`, `ci/`, `build.ps1`, and docs) is open-source under [**MIT License**](LICENSE); Go dependencies embedded in Windows via `tailscale.com/tsnet` follow `BSD-3-Clause`, and official release artifacts **bundle zero external third-party remote desktop engine binaries**. Notices: [THIRD-PARTY.md](THIRD-PARTY.md) · [NOTICE.md](NOTICE.md) · [V5-NATIVE-STREAM-PLAN.md](docs/V5-NATIVE-STREAM-PLAN.md).
- **Independent Open-Source & Non-Affiliation Notice**: This project is an independent, ground-up open-source engineering and educational effort (wire protocol, native audio/video pipelines, NAT traversal, and four-platform apps implemented independently). It is **not affiliated with, endorsed by, sponsored by, or derived from any third-party commercial remote desktop vendor**; third-party names are referenced solely for technical comparison.

---

<p align="center"><sub>Built for private, zero-account, low-latency remote control across all your devices · BoBo Remote</sub></p>
