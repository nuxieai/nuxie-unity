# Nuxie for Unity

**Native Experiences. Live Feature access. Built for your game.**

Bring remotely authored onboarding, offers, paywalls and other Experiences into your iOS and Android game. Nuxie's native SDKs handle presentation, purchases and access; your C# code decides when the moment is right.

```csharp
await Nuxie.Client.TriggerAsync("shop_requested");
```

Triggering records an event. The native SDK decides whether a Journey should run. The returned Task does not mean an Experience was shown or a purchase completed.

## One package, both mobile platforms

| Environment | Integration |
| --- | --- |
| Unity 6, iOS IL2CPP | Native Nuxie presentation and commerce |
| Unity 6, Android IL2CPP | Activity and GameActivity hosts |
| Unity Editor | Explicit simulator for game integration testing |
| Desktop players, WebGL, consoles | Unsupported in this release |

The example targets **Unity 6000.6.7f1**, iOS 15+ and Android API 25+ with IL2CPP arm64. See [qualification](Documentation~/testing-and-validation.md) for completed checks and limitations, and [native pins](NATIVE-PINS.json) for the exact SDK inputs. Editor simulation is not a backend or store test.

## Install

### Release tarball (recommended for iOS + Android)

Download [`com.nuxie.unity-0.15.0.tgz`](https://github.com/nuxieai/nuxie-unity/releases/download/v0.15.0/com.nuxie.unity-0.15.0.tgz) and install via **Window → Package Manager → Add package from tarball**. The release archive includes the prepared Android Maven artifacts so consumers do not compile Kotlin or clone the native Android repository.

### OpenUPM

```sh
openupm add com.nuxie.unity@0.15.0
```

Or add the OpenUPM scoped registry (`https://package.openupm.com`, scope `com.nuxie`) to `Packages/manifest.json` and depend on `"com.nuxie.unity": "0.15.0"`.

### UPM Git URL

In **Window → Package Manager → Add package from git URL**, enter:

```text
https://github.com/nuxieai/nuxie-unity.git#v0.15.0
```

Git-URL installs work directly for iOS exports and Editor simulation. For Android builds, install the prepared release tarball or OpenUPM package, or stage the Android artifacts from a source checkout below.

### From a source checkout

```sh
python3 scripts/prepare-native.py
python3 scripts/pack.py
```

The pack command also stages `.native/package`, which `ExampleProject` references. Do not install the repository root as a local package: it contains the example project itself.

Nuxie is one UPM package, `com.nuxie.unity`. It declares its managed dependencies and carries prepared Android artifacts. The iOS export hook adds the pinned native Swift package. You do not manually edit AppDelegate or replace your Android Activity.

Import **SDK Lab** from the package's Samples tab to explore the interface. The repository also includes a complete example project with the exact tested Editor version.

## Connect

Call once from your game's startup code on Unity's main thread:

```csharp
using Nuxie.Unity;
using System.Threading.Tasks;

public static class GameServices
{
    public static async Task InitializeAsync()
    {
        await Nuxie.Client.ConfigureAsync(new NuxieOptions {
            IosApiKey = "YOUR_IOS_PUBLIC_KEY",
            AndroidApiKey = "YOUR_ANDROID_PUBLIC_KEY",
            Environment = NuxieEnvironment.Development
        });
    }
}
```

Use public platform keys from the same Nuxie app. Workspace secrets belong on your server. Production, warning logging, Experiences enabled, and native billing are the defaults.

Inspector-first projects can create a **Nuxie Settings** asset and assign it to **Nuxie Bootstrap**. Both paths use the same client. Equivalent concurrent setup calls share initialization; conflicting options require explicit shutdown. Scene changes preserve the session. While attached, the callback dispatcher enables `Application.runInBackground` so native overlay callbacks can reach C#; shutdown restores the previous setting. Your game still owns pause, audio and input behavior.

Await startup from your own lifecycle and report exceptions in your game's error UI. Never block Unity's player thread with `.Wait()` or `.Result`.

## Know the player

```csharp
await Nuxie.Client.IdentifyAsync("player-123");
var identity = await Nuxie.Client.GetIdentityAsync();

// Sign out and rotate to a new anonymous identity.
await Nuxie.Client.ResetAsync();
```

Account changes invalidate observations from the previous customer. A delayed query for an old identity cannot become the new player's access.

## Observe access without polling

```csharp
using System;
using Nuxie.Unity;
using UnityEngine;

public sealed class PremiumAccess : MonoBehaviour
{
    [SerializeField] private GameObject loading;
    [SerializeField] private GameObject premiumContent;
    private IDisposable subscription;

    private void OnEnable()
    {
        subscription = Nuxie.Client.ObserveFeature("premium", state => {
            loading.SetActive(state.State == FeatureStateKind.Unknown);
            premiumContent.SetActive(state.Access != null && state.Access.Allowed);
        });
    }

    private void OnDisable()
    {
        subscription?.Dispose();
        subscription = null;
    }
}
```

`ObserveFeature` immediately supplies the current immutable selection and then relevant updates on Unity's main thread. **Unknown** means no current profile has been admitted. **Reconciling** includes native purchase reconciliation. **Ready** is authoritative and can legitimately contain no access.

Use the optional **Nuxie Feature Gate** component for Inspector-configured Unknown, Allowed and Denied events. Disabling a component stops its observation; it does not shut down Nuxie.

## Query and refresh feature access

```csharp
var access = await Nuxie.Client.HasFeatureAsync("energy", new FeatureQuery {
    RequiredBalance = 1,
    Refresh = true
});
var all = await Nuxie.Client.RefreshFeaturesAsync();
```

Queries read cached `facts` immediately when `Refresh` is `false` and the snapshot is current. Set `Refresh = true` or call `RefreshFeaturesAsync()` to force a fresh sync.

## Spend once, retry safely

```csharp
var result = await Nuxie.Client.SpendFeatureAsync("energy", new FeatureSpend {
    Amount = 1,
    Operation = savedActionId
});

if (result.Spent)
{
    // Execute or resume the game action associated with savedActionId.
}
```

Persist an operation ID with the game action and reuse it for retries. A new ID means a new spend. Native handles idempotent `POST /v1/spend` delivery; your game must also make its resulting action idempotent.

Check **Spent** and inspect **Reason** (for example, `"not_enough"`) when a spend is refused. `Amount` and `RequiredBalance` must be positive integers; `Balance` is an exact integer.

## Respond to authored actions

Subscribe with `Nuxie.Client.SubscribeAppAction(action => ...)`, and dispose the subscription when its owner is disabled. The action contains its authored name, payload, and `ExperienceRef` (`ExperienceId` and `ExperienceVersion`). Use it to route to your own game UI or start application work.

`NavigateAsync(url)` routes a deep link to a currently presented Experience. `DismissAsync()` awaits native dismissal. Nuxie does not change `Time.timeScale`, mute audio or choose your input policy.

## Choose who owns checkout

Native billing is the default. If your game already owns checkout, configure `Billing = NuxieBilling.External(controller)` with an `INuxiePurchaseController`.

The controller receives the exact selected store product/offer and returns a typed purchase outcome: Purchased, Cancelled, Pending or Failed. Restore returns Restored, NoPurchases or Failed. Nuxie owns callback deadlines and rejects late or duplicate completion. Starting checkout is not evidence of access; continue observing Features.

External billing leaves transaction finishing/acknowledgement to your host integration; Nuxie may still synchronize verified transactions according to the native provider authority. Native billing owns its transaction lifecycle.

Unity IAP is optional. Implement the controller around your existing store integration; preserve the exact selected offer and report pending purchases accurately. Do not run two checkout owners for the same Nuxie request.

## Try the SDK Lab

The complete project builds for iOS and Android and includes two scenes to demonstrate startup, scene transitions and subscriber cleanup.

Enter development keys, a customer, a metered Feature and two entities with disposable grants. **Run API Checks** performs real native/backend calls: identification, readiness, scoped query, one debit, same-ID retry, original receipt checks, entity isolation and reset/reidentify. Each fresh operation spends one unit.

Publish an Experience whose button emits an App Action. Trigger it, tap the actual native button, inspect the action log, dismiss, and verify game input/pause restoration. Simulator controls in the Editor are explicitly labelled simulated and are never counted as live validation.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Native call fails in Editor | Select the explicit simulator or run a mobile player. |
| Feature remains Unknown | Inspect setup/identity errors and profile synchronization; do not treat Unknown as a denial. |
| Trigger completes but no UI appears | Check the published trigger, audience and native activity log. Trigger completion is event acceptance. |
| Same operation appears twice | Reuse the original operation ID and make the game action idempotent. |
| Export fails | Use the qualified Unity/toolchain combination and inspect the package's preflight diagnostics. |
| Callback missing in Release | Inspect stripping/AOT diagnostics; qualify the release player, not only the Editor. |

Read the [API reference](Documentation~/api-reference.md), [native dependency guide](Documentation~/native-dependencies.md), [example setup](https://github.com/nuxieai/nuxie-unity/tree/main/ExampleProject), and [qualification record](Documentation~/testing-and-validation.md).

### Release checks on Buildkite

Set `NUXIE_SDK_ENGINE_CHECK=1` on an attended build to run the full engine check
on the remote Mac and retain its reports and package as Buildkite artifacts.
The job uses the existing Mac concurrency limit; portable and Android work can
use Linux with the already qualified split lanes.

The Mac needs licensed Unity 6000.6.7f1 with iOS and Android build support.
Set `UNITY_EDITOR` if it is installed outside the standard Unity Hub path.

## Build pool

With the homelab client configured, the existing SDK build/test frontends and
readiness gate submit to the shared pool automatically. A full readiness request
is split into independently placed portable, Android and Apple phases, plus an engine phase.
Portable checks run once; phases that consume build products prepare those
products on their selected host. The ordinary full-check command retains all
checks, and each phase returns its outputs before the next starts. Portable work can use
Linux, WSL or macOS; Apple work selects a Mac, and engine checks require the
pinned installed editor. Missing tools cause a refusal before execution.
Running builds are not restarted when the client is updated.

Products return to the checkout's declared artifact paths. Logs, test diagnostics
and request timings are retained under `.nuxie/homelab/` and
`.nuxie/homelab-timings/`. A failed remote test remains a failure and does not
fall back to local compilation. See the [SDK pool operations guide](https://github.com/nuxieai/nuxie-dev/blob/main/docs/operations/sdk-bazel-build.md#shared-pool-execution-for-every-sdk).
