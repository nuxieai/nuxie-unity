using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Nuxie.Unity.Editor;
namespace Nuxie.Unity.Tests
{
    public sealed class SimulatorTests
    {
        [Test] public async Task SimulatorIsExplicitAndReplaysSpend()
        {
            using var simulator = new NuxieEditorSimulator();
            var client = simulator.Client;
            await client.ConfigureAsync(new NuxieOptions { IosApiKey = "simulated", AndroidApiKey = "simulated" });
            Assert.AreEqual("SIMULATED",client.Status.NativeVersion);
            Assert.AreEqual("0.11.0",client.Status.WrapperVersion);
            await client.IdentifyAsync("player");
            var spend = new FeatureSpend { Amount = 1, Operation = "turn-1" };
            var first = await client.SpendFeatureAsync("energy",spend);
            var replay = await client.SpendFeatureAsync("energy",spend);
            Assert.IsTrue(first.Spent); Assert.IsTrue(replay.Spent); Assert.AreEqual(first.Balance,replay.Balance);
            var refreshed = await client.RefreshFeaturesAsync();
            Assert.AreEqual(first.Balance,refreshed["energy"].Balance);
            Assert.IsFalse(await client.NavigateAsync("https://app.example/paywall"));

            Assert.IsTrue(await client.CanHandleWebClaimUrlAsync("https://demo.nuxie.app/r/abcdefghijklmnop"));
            var redeemed = await client.RedeemWebClaimUrlAsync("https://demo.nuxie.app/r/abcdefghijklmnop");
            Assert.IsFalse(redeemed.IsWebSessionReturn);

            var prepared = await client.PrepareWebSessionAsync(new WebSessionRequest
            {
                AuthoredExperienceId = "exp_sim",
                TargetRoute = "checkout",
                PersistedState = new Dictionary<string, object> { ["step"] = 2 },
            });
            Assert.AreEqual(WebSessionLifecycleStatus.Prepared, (await client.GetWebSessionStatusAsync(prepared.SessionId)).Status);
            await client.OpenWebSessionAsync(prepared);
            Assert.AreEqual(WebSessionLifecycleStatus.Opened, (await client.GetWebSessionStatusAsync(prepared.SessionId)).Status);

            WebClaimRedemptionResult observed = null;
            using (client.SubscribeWebClaimRedeemed(r => observed = r))
            {
                await client.ReconcilePendingWebSessionAsync();
            }
            Assert.IsNotNull(observed);
            Assert.IsTrue(observed.IsWebSessionReturn);
            Assert.AreEqual(prepared.SessionId, observed.SessionId);
            Assert.AreEqual(WebSessionLifecycleStatus.Completed, (await client.GetWebSessionStatusAsync(prepared.SessionId)).Status);

            await client.ShutdownAsync();
        }
    }
}
