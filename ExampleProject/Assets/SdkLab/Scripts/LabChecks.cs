using System;
using System.Threading.Tasks;
namespace Nuxie.Unity.Samples
{
    public static class LabChecks
    {
        public static async Task RunAsync(INuxieClient sdk,string customer,string feature,string operation,Action<string> record)
        {
            void Check(bool ok,string label) { if (!ok) throw new InvalidOperationException(label); record("PASS " + label); }
            await sdk.ResetAsync(); await sdk.IdentifyAsync(customer); await Ready(sdk);
            var identity = await sdk.GetIdentityAsync(); Check(identity.CustomerId == customer && identity.IsIdentified,"identity and sync readiness");
            var cached = await sdk.HasFeatureAsync(feature);
            var refreshed = await sdk.HasFeatureAsync(feature,new FeatureQuery { Refresh = true });
            Check(cached.Equals(refreshed),"cached query matches refreshed authority"); Check(cached.Allowed && cached.Balance >= 1,"feature has a spendable balance");
            var spend = new FeatureSpend { Operation = operation, Amount = 1 };
            var first = await sdk.SpendFeatureAsync(feature,spend); Check(first.Spent,"spend committed");
            var replay = await sdk.SpendFeatureAsync(feature,spend);
            Check(replay.Spent && first.Balance == replay.Balance && replay.Operation == operation && replay.FeatureId == feature,"retry preserves authoritative spend");
            var all = await sdk.RefreshFeaturesAsync();
            Check(all.TryGetValue(feature, out var after) && after.Balance == first.Balance,"refreshed features match spend balance");
            await sdk.ResetAsync(); var anonymous = await sdk.GetIdentityAsync(); Check(!anonymous.IsIdentified && anonymous.CustomerId == anonymous.AnonymousId && anonymous.AnonymousId != identity.AnonymousId,"reset rotates identity");
            await sdk.IdentifyAsync(customer); await Ready(sdk); record("API CHECKS PASSED: " + operation);
        }
        private static async Task Ready(INuxieClient sdk)
        {
            if (sdk.Features.State == FeatureStateKind.Ready) return;
            var ready = new TaskCompletionSource<bool>();
            using (sdk.SubscribeFeatures(s => { if (s.State == FeatureStateKind.Ready) ready.TrySetResult(true); }))
            {
                if (await Task.WhenAny(ready.Task,Task.Delay(15000)) != ready.Task) throw new TimeoutException("Native Feature sync did not become ready");
                await ready.Task;
            }
        }
    }
}
