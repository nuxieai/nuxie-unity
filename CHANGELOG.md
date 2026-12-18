# Changelog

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
