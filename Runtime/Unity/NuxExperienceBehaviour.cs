#if UNITY_5_3_OR_NEWER
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Events;

namespace Nuxie.Unity
{
    public sealed class NuxExperienceBehaviour : MonoBehaviour
    {
        [SerializeField] private NuxSourceKind sourceKind = NuxSourceKind.AppBundle;
        [SerializeField] private NuxTrustPolicyKind trustPolicy = NuxTrustPolicyKind.Signed;
        [SerializeField] private string sourceLocation = "";
        [SerializeField] private string bundleId = "";
        [SerializeField] private string publicKey = "";
        [SerializeField] private string startEvent = "";
        [SerializeField] private NuxColorSchemeMode colorScheme = NuxColorSchemeMode.System;
        [SerializeField] private bool presentOnStart;

        public UnityEvent Exited = new UnityEvent();
        public UnityEvent<string> Dismissed = new UnityEvent<string>();
        public UnityEvent<string> Failed = new UnityEvent<string>();

        private NuxPresentationHandle activeHandle;
        private long presentationToken;
        private bool isPresenting;

        public NuxPresentationHandle ActiveHandle => activeHandle;

        private void Start()
        {
            if (presentOnStart)
            {
                _ = PresentAsync();
            }
        }

        public async Task PresentAsync(NuxConfiguration configuration = null)
        {
            if (isPresenting || activeHandle != null)
            {
                if (this != null)
                {
                    Failed.Invoke("A standalone Nux presentation is already active on this NuxExperienceBehaviour.");
                }
                return;
            }

            NuxSource source;
            try
            {
                source = BuildSource();
            }
            catch (Exception e)
            {
                if (this != null) Failed.Invoke(e.Message);
                Debug.LogException(e);
                return;
            }

            var token = ++presentationToken;
            isPresenting = true;
            try
            {
                var config = configuration != null
                    ? configuration.Clone()
                    : new NuxConfiguration
                    {
                        StartEvent = string.IsNullOrWhiteSpace(startEvent) ? null : startEvent,
                        ColorScheme = colorScheme,
                    };
                var originalOutcome = config.OnOutcome;
                config.OnOutcome = outcome =>
                {
                    if (presentationToken == token)
                    {
                        activeHandle = null;
                    }
                    originalOutcome?.Invoke(outcome);
                    if (this == null) return;
                    if (outcome.Kind == NuxOutcomeKind.Exited) Exited.Invoke();
                    else if (outcome.Kind == NuxOutcomeKind.Dismissed) Dismissed.Invoke(outcome.Reason ?? "");
                    else Failed.Invoke(outcome.ErrorMessage ?? outcome.ErrorCode ?? "Failed");
                };
                var handle = await Nux.PresentAsync(source, config);
                if (presentationToken == token && handle.Outcome == null)
                {
                    activeHandle = handle;
                }
            }
            catch (Exception e)
            {
                if (this != null) Failed.Invoke(e.Message);
                Debug.LogException(e);
            }
            finally
            {
                if (presentationToken == token)
                {
                    isPresenting = false;
                }
            }
        }

        public Task SetResourceAsync(string name, NuxValue value) =>
            activeHandle != null ? activeHandle.SetResourceAsync(name, value) : Task.CompletedTask;

        public Task UpdateResourcesAsync(IReadOnlyDictionary<string, NuxValue> resources) =>
            activeHandle != null ? activeHandle.UpdateResourcesAsync(resources) : Task.CompletedTask;

        public Task DismissAsync(string reason = null) =>
            activeHandle != null ? activeHandle.DismissAsync(reason) : Task.CompletedTask;

        private NuxSource BuildSource()
        {
            switch (sourceKind)
            {
                case NuxSourceKind.AppBundle:
                    return NuxSource.AppBundle(sourceLocation);
                case NuxSourceKind.Directory:
                    return NuxSource.Directory(sourceLocation, BuildTrustPolicy());
                case NuxSourceKind.Archive:
                    return NuxSource.Archive(sourceLocation, BuildTrustPolicy());
                case NuxSourceKind.Remote:
                    return NuxSource.Remote(sourceLocation, BuildTrustPolicy());
                default:
                    throw new NuxieException("invalidArgument", "Unsupported NuxSourceKind.");
            }
        }

        private NuxTrustPolicy BuildTrustPolicy()
        {
            var hasPublicKey = !string.IsNullOrWhiteSpace(publicKey);
            var hasBundleId = !string.IsNullOrWhiteSpace(bundleId);
            switch (trustPolicy)
            {
                case NuxTrustPolicyKind.Signed:
                    if (!hasPublicKey || !hasBundleId)
                    {
                        throw new NuxieException(
                            "invalidTrustPolicy",
                            "Signed Inspector trust policy requires both publicKey and bundleId.");
                    }
                    return NuxTrustPolicy.Signed(new[] { new NuxPublicKey(publicKey) }, bundleId);
                case NuxTrustPolicyKind.Development:
                    if (hasPublicKey || hasBundleId)
                    {
                        throw new NuxieException(
                            "invalidTrustPolicy",
                            "Clear publicKey and bundleId or switch trustPolicy to Signed; refusing to silently downgrade signing settings to Development.");
                    }
                    return NuxTrustPolicy.Development();
                case NuxTrustPolicyKind.UnsignedRemoteUnsafe:
                    if (hasPublicKey || hasBundleId)
                    {
                        throw new NuxieException(
                            "invalidTrustPolicy",
                            "Clear publicKey and bundleId or switch trustPolicy to Signed; refusing to use UnsignedRemoteUnsafe with signing fields configured.");
                    }
                    return NuxTrustPolicy.UnsignedRemoteUnsafe();
                case NuxTrustPolicyKind.AppBundle:
                    throw new NuxieException(
                        "invalidTrustPolicy",
                        "NuxTrustPolicyKind.AppBundle is only valid for NuxSourceKind.AppBundle.");
                default:
                    throw new NuxieException("invalidTrustPolicy", "Unsupported NuxTrustPolicyKind.");
            }
        }
    }
}
#endif
