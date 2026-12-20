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
            Assert.AreEqual("0.13.0",client.Status.WrapperVersion);
            var diagnostics = client.Diagnose();
            Assert.AreEqual("0.13.0",diagnostics.WrapperVersion);
            Assert.AreEqual("SIMULATED",diagnostics.NativeVersion);
            Assert.AreEqual(NuxieStatusKind.Configured,diagnostics.Status);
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

            var request = new WebSessionRequest
            {
                AuthoredExperienceId = "exp_sim",
                TargetRoute = "checkout",
                PersistedState = new Dictionary<string, object> { ["step"] = 2 },
            };
            var firstPrepared = await client.PrepareWebSessionAsync(request);
            var prepared = await client.PrepareWebSessionAsync(request);
            Assert.AreNotEqual(firstPrepared.SessionId, prepared.SessionId);
            Assert.AreEqual(WebSessionLifecycleStatus.Prepared, (await client.GetWebSessionStatusAsync(prepared.SessionId)).Status);
            var reused = await client.OpenWebSessionAsync(request);
            Assert.AreEqual(prepared, reused);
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

            WebFunnelException reopenError = null;
            try { await client.OpenWebSessionAsync(prepared); }
            catch (WebFunnelException ex) { reopenError = ex; }
            Assert.IsNotNull(reopenError);
            Assert.AreEqual("web_session_not_openable", reopenError.Code);

            WebFunnelException failedClaim = null;
            using (client.SubscribeWebClaimFailed(e => failedClaim = e))
            {
                WebFunnelException thrown = null;
                try { await client.RedeemWebClaimTokenAsync("short"); }
                catch (WebFunnelException ex) { thrown = ex; }
                Assert.IsNotNull(thrown);
                Assert.AreEqual("invalid_token", thrown.Code);
            }
            Assert.IsNotNull(failedClaim);
            Assert.AreEqual("invalid_token", failedClaim.Code);

            await client.ShutdownAsync();
        }
    }
}
