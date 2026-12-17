using System.Threading.Tasks;
using Nuxie.Unity.Internal;

namespace Nuxie.Unity
{
    /// <summary>
    /// Zero-cloud standalone entrypoint for loading, verifying, and presenting
    /// compiled <c>.nux</c> Experience bundles directly inside a Unity mobile app
    /// without calling <c>Nuxie.Client.ConfigureAsync</c>, without a Nuxie API
    /// key, and without any Nuxie Cloud connection.
    /// </summary>
    public static class Nux
    {
        private static StandaloneNuxClient standalone;

        private static StandaloneNuxClient Instance =>
            standalone ?? (standalone = new StandaloneNuxClient(new NativeTransport()));

        public static Task PreloadAsync(NuxSource source) => Instance.PreloadAsync(source);

        public static Task<NuxPresentationHandle> PresentAsync(
            NuxSource source,
            NuxConfiguration configuration = null) => Instance.PresentAsync(source, configuration);

        internal static void ResetRuntime()
        {
            standalone?.Detach();
            standalone = null;
        }
    }
}
