# Changelog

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
