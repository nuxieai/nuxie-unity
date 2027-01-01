# Changelog

## [0.18.0]

- Bumped wrapper version and native pins (`NATIVE-PINS.json`) to `nuxie-ios` `0.18.0` (`793ca4daec7762de51340d12e3a9f39d74137728`) and `nuxie-android` `0.18.0` (`b754d0be31d749d138027f51931a482930e5432e`), advancing the embedded runtime to `nux` `0.20.0` (`nux-apple-v0.20.0` / `nux-android-v0.20.0`, `26d4eb69370589345adfd748b0766772d41bbe01`) across iOS and Android.
- Inherited native `0.18.0` updates from `nuxie-ios` and `nuxie-android`: TalkBack semantic accessibility for engine-drawn Android Experiences, live-synthesized Luau audio (`Audio.start(...)`) on Android via AAudio/AudioTrack, Wave A `passiveStoreSync` coexistence & Wave E sync migration directives, and `nux` `0.20.0` rendering/Primer improvements.
- Updated UPM/Gradle bridge packaging (`ai.nuxie:nuxie-unity-bridge:0.18.0`), Bazel module metadata, native sync fixtures, tests, and install documentation for `0.18.0`.

## [0.17.0]

- Bumped wrapper version and native pins (`NATIVE-PINS.json`) to `nuxie-ios` `0.17.0` (`a1f1b651e87fc5359ae095d2613b06e14ead2bc4`) and `nuxie-android` `0.17.0` (`691dc594c63e2cdbc14d55647574a49a57aea374`), advancing the embedded runtime to `nux` `0.19.0` (`nux-apple-v0.19.0` / `nux-android-v0.19.0`, strict `PRMP` v44 / wire v8 floor, named slots & `has_slot`, `match` variant destructuring, resource `retry`, `append` list mutations, anchored overlays & declarative focus) across iOS and Android.
- **Breaking standalone bundle format change (`PRMP` v37 → v44, wire v8):** Underlying `nuxie-ios` and `nuxie-android` `0.17.0` runtimes enforce a strict `PRMP` v44 / wire v8 floor for standalone `.nux` bundles. Rebuild standalone bundles with a `PRMP` v44-compatible `nux` compiler (`0.19.0+`), re-sign signed bundles, and increment the bundle `version` when anti-rollback protection is enabled.
- Inherited native `0.17.0` updates from `nuxie-ios` and `nuxie-android`, including Wave 6B anchored overlay hit-test yielding / declarative focus & blur plumbing, native presentation settlement (`nux_machine_presentation_settled`), iOS store ownership recovery fix, and Android custom-data SQLite resilience fixes.
- Updated UPM/Gradle bridge packaging (`ai.nuxie:nuxie-unity-bridge:0.17.0`), Bazel module metadata, native sync fixtures, tests, and install documentation for `0.17.0`.

## [0.16.0]

- Bumped wrapper version and native pins (`NATIVE-PINS.json`) to `nuxie-ios` `0.16.0` (`2f59535ac2a631735a2bf490333f3da97afb5c7b`) and `nuxie-android` `0.16.0` (`69c6ac7827a9de7d72d0bd338c002b9dc53fd981`), adopting the embedded `nux` `0.18.0` runtimes (`nux-apple-v0.18.0` / `nux-android-v0.18.0`, `PRMP` v37 / wire v7 floor) across iOS and Android.
- **Breaking standalone bundle format change (`PRMP` v36 → v37, wire v7):** Underlying `nuxie-ios` and `nuxie-android` `0.16.0` runtimes enforce a strict `PRMP` v37 / wire v7 floor for standalone `.nux` bundles. Rebuild standalone bundles with a `PRMP` v37-compatible `nux` compiler (`0.18.0+`), re-sign signed bundles, and increment the bundle `version` when anti-rollback protection is enabled.
- Inherited native `0.16.0` (and `0.15.1`) updates from `nuxie-ios` and `nuxie-android`, including preview `Show` live-swap sync ordering and teardown serialization fixes, SDK custom data (`sdk_public_read`, `GET /v1/custom-data`) and signed customer identity proof runtime support, plus iOS `Scene3d`/Luau audio routing and `NuxMachine` component artboard and transition improvements.
- Improved CI and native build preparation to reuse validated native SDK bundles across protected CI and release jobs, validate precise artifact variants, and recognize the Android producer lock in populated Maven outputs.
- Updated UPM/Gradle bridge packaging (`ai.nuxie:nuxie-unity-bridge:0.16.0`), Bazel module metadata, native sync fixtures, tests, and install documentation for `0.16.0`.

## [0.15.0]

- Bumped wrapper version and native pins (`NATIVE-PINS.json`) to `nuxie-ios` `0.15.0` (`e66aa593a13edb5033c68f7c0112d588ac16ce79`) and `nuxie-android` `0.15.0` (`e8edf8b787b6bdf921ddc78054feffdd58da9a65`), keeping the embedded `nux` `0.17.0` runtimes (`nux-apple-v0.17.0` / `nux-android-v0.17.0`, C-API ABI v5, `PRMP` v36) across iOS and Android.
- Inherited native `0.15.0` updates from `nuxie-ios` and `nuxie-android`, including Host-App QR preview links with build gating and URL scheme discovery, retirement of `NuxieRuntimeMode.staging` / `pk_draft`, and Android API 23–25 dialog navigation bar scrim hardening.
- Adapted the iOS (`Runtime/Plugins/iOS/NuxieUnityBridge.swift`) and Android (`Native~/Android/src/main/kotlin/ai/nuxie/unity/NuxieUnityBridge.kt`) `handleDeepLink` / `handleIntent` bridges for the native `NuxieDeepLinkResult?` return type so Host-App preview links route natively while web-claim links return `WebClaimRedemptionResult`.
- Updated UPM/Gradle bridge packaging (`ai.nuxie:nuxie-unity-bridge:0.15.0`), Bazel module metadata, native sync fixtures, tests, and install documentation for `0.15.0`.

## [0.14.0]

- Bumped wrapper version and native pins (`NATIVE-PINS.json`) to `nuxie-ios` `0.14.0` (`12540acde66275422ecb6579f76e158bf3fa1143`) and `nuxie-android` `0.14.0` (`820f6f6f3c6879dcaff7d1753b6d79324a79ec87`), adopting embedded `nux` `0.17.0` runtimes (`nux-apple-v0.17.0` / `nux-android-v0.17.0`, C-API ABI v5, zero legacy `.riv` runtime code) across iOS and Android.
- **Breaking standalone bundle format change (`PRMP` v35 → v36):** Underlying `nuxie-ios` and `nuxie-android` `0.14.0` runtimes enforce a strict `PRMP` v36 floor for standalone `.nux` bundles. Rebuild standalone bundles with a `PRMP` v36-compatible `nux` compiler (`0.17.0+`), re-sign signed bundles, and increment the bundle `version` when anti-rollback protection is enabled.
- Inherited native runtime improvements from `nuxie-ios` and `nuxie-android` `0.14.0`, including Primer root `status-bar`/`home-bar` appearance wiring and `pk_draft` staging key / W25 `PreviewSession` support.
- Updated UPM/Gradle bridge packaging (`ai.nuxie:nuxie-unity-bridge:0.14.0`), Bazel module metadata, native sync fixtures, tests, and install documentation for `0.14.0`.

## [0.13.0]

- Bumped wrapper version and native pins (`NATIVE-PINS.json`) to `nuxie-ios` `0.13.0` (`0617d83b8e8e8c7eac2095e1a2da0c2b13d4db2a`) and `nuxie-android` `0.13.0` (`da04c2d15ba0881372da40c0200cc5176ecd219a`), adopting embedded `nux` `0.16.0` runtimes across iOS and Android.
- **Breaking standalone bundle format change (`PRMP` v30 → v35):** Underlying `nuxie-ios` and `nuxie-android` `0.13.0` runtimes enforce a strict `PRMP` v35 floor for standalone `.nux` bundles. Rebuild standalone bundles with a `PRMP` v35-compatible `nux` compiler (`0.16.0+`), re-sign signed bundles, and increment the bundle `version` when anti-rollback protection is enabled.
- Updated UPM/Gradle bridge packaging (`ai.nuxie:nuxie-unity-bridge:0.13.0`), Bazel module metadata, native sync fixtures, tests, and install documentation for `0.13.0`.

## [0.12.0]

- Migrated `NATIVE-PINS.json` to unified v2 schema (`schemaVersion: 2`) aligned with `nuxie-ios` `0.12.0` (`d1899937186b4b0d58c6814440e7bcc92d863854`) and `nuxie-android` `0.12.0` (`7365977f6d060f74150edada867d5fd14ce03025`).
- Migrated iOS (`Runtime/Plugins/iOS/NuxStandaloneBridge.swift`) and Android (`Native~/Android/src/main/kotlin/ai/nuxie/unity/NuxStandaloneBridge.kt`) standalone Nux bridges to delegate lifecycle, wire serialization, `antiRollbackTrustDomain`, and checkpoint-preserving modal teardown to shared `NuxStandaloneBridgeCore` + `NuxBridgeWire` in `nuxie-ios` / `nuxie-android`.
- Added `NuxieDiagnostics` and `INuxieClient.Diagnose()` for safe, secret-free point-in-time client diagnostics and JSON serialization.
- Fixed async continuation teardown races in `Client.ConfigureCore` and `Client.ShutdownCore`.
- Fixed IL2CPP stripping preservation in `Runtime/link.xml` (replacing stale `NativeTransport/AndroidCallback` with `SharedNativeChannel`, `SharedNativeChannel/AndroidCallback`, wire codecs, diagnostics, and Unity serialized components) and added automated IL2CPP stripping guard tests.
- Tightened C# tagged `NuxValue` wire validation and `NuxSource.Remote` loopback HTTP checks, and added wire conformance tests against canonical `nux-bridge-conformance.json` vectors.
- Updated `package.json` metadata and `README.md` with consistent `0.12.0` release tarball, OpenUPM, and UPM Git-URL install documentation.

## [0.11.0]

- Reset pre-1.0 wrapper version to `0.11.0` aligned with native `nuxie-ios` `0.11.0` and `nuxie-android` `0.11.0`.
- Cut over native runtime imports from `NuxieRuntime` to `Nux` + `NuxMachine` (`NuxC` + `NuxMachineC`) and `NUX_RUNTIME_USE_LOCAL=0` / `NUX_MACHINE_USE_LOCAL=0` during native preparation.
- Adopted Sync API parity across C#, iOS Swift bridge, Android Kotlin bridge, and the Editor simulator:
  - Replaced `ConsumeFeatureAsync` / `FeatureCommand` / `FeatureConsumption` with `SpendFeatureAsync` / `FeatureSpend` / `SpendResult`.
  - Updated `FeatureAccess` to Sync fields (`FeatureId`, `Allowed`, `IsMetered`, `Unlimited`, `Balance`, `EndsAtMs`, `StaleAtMs`, `HasAccess`, `HasBalance`, `CanAfford`).
  - Updated `HasFeatureAsync` / `FeatureQuery` to `RequiredBalance` (`int`) and `Refresh` (`bool`), and added `RefreshFeaturesAsync` and `NavigateAsync`.
  - Added `NuxieOptions.ExperiencesEnabled` and removed `LocaleIdentifier`, `SetLocaleAsync`, `ExperienceRef.JourneyId`, and `NuxieActivity` / `SubscribeActivity`.
  - Bumped private bridge contract version to `2`.

## 1.0.0

First public stable release of the Nuxie Unity SDK for iOS and Android.
