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
            await client.ShutdownAsync();
        }
    }
}
