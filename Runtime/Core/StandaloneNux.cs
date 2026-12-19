using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Nuxie.Unity.Internal
{
    internal sealed class StandaloneNuxClient
    {
        private sealed class HandlerBox
        {
            public Dictionary<NuxExternKey, NuxExternHandler> SendHandlers;
            public Dictionary<NuxExternKey, NuxExternHandler> SourceHandlers;
            public Task UpdateChain = Task.CompletedTask;
        }

        private sealed class SessionRegistration
        {
            public HandlerBox Handlers;
            public bool UseDefaultAppAdapter;
            public NuxStoreConfig Store;
            public Action<NuxOutcome> OnOutcome;
            public NuxOutcome Outcome;
            public readonly TaskCompletionSource<NuxOutcome> Completion =
                new TaskCompletionSource<NuxOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private sealed class DrainingEntry
        {
            public readonly HandlerBox Box;
            public readonly long ExpiresAtMs;

            public DrainingEntry(HandlerBox box, long expiresAtMs)
            {
                Box = box;
                ExpiresAtMs = expiresAtMs;
            }
        }

        private const int MaxDrainingSessions = 32;
        private const long DrainingSessionTtlMs = 5_000L;
        private readonly ITransport transport;
        private readonly Dictionary<string, SessionRegistration> sessions = new Dictionary<string, SessionRegistration>();
        private readonly Dictionary<string, DrainingEntry> drainingSessions = new Dictionary<string, DrainingEntry>();
        private readonly Queue<string> drainingOrder = new Queue<string>();
        private int inFlightRequests;
        private int inFlightCallbacks;
        private bool subscribed;
        private bool detached;

        internal StandaloneNuxClient(ITransport transport)
        {
            this.transport = transport ?? throw new ArgumentNullException(nameof(transport));
        }

        private void EnsureReady()
        {
            transport.CheckThread();
            if (detached) throw new NuxieException("runtimeDetached", "Standalone Nux detached during Unity runtime reset.");
            if (transport.Platform != "ios" && transport.Platform != "android")
                throw new NuxieException("unsupportedPlatform", "Standalone Nux supports Unity iOS and Android players.");
            if (!subscribed)
            {
                transport.Event += OnEvent;
                if (transport is NativeTransport native) native.FrameTick += OnFrameTick;
                subscribed = true;
            }
        }

        private void OnFrameTick()
        {
            if (detached) return;
            if (drainingSessions.Count > 0)
            {
                PruneDrainingSessions(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                ReleaseChannelIfIdle();
            }
        }

        private void PruneDrainingSessions(long nowMs)
        {
            if (drainingSessions.Count == 0) return;
            var expired = new List<string>();
            foreach (var pair in drainingSessions)
            {
                if (nowMs >= pair.Value.ExpiresAtMs && pair.Value.Box.UpdateChain.IsCompleted)
                {
                    expired.Add(pair.Key);
                }
            }
            for (var i = 0; i < expired.Count; i++)
            {
                drainingSessions.Remove(expired[i]);
            }
            while (drainingOrder.Count > 0 && !drainingSessions.ContainsKey(drainingOrder.Peek()))
            {
                drainingOrder.Dequeue();
            }
        }

        private void ReleaseChannelIfIdle()
        {
            if (detached) return;
            if (sessions.Count == 0 && drainingSessions.Count == 0 && inFlightRequests == 0 && inFlightCallbacks == 0)
            {
                (transport as NativeTransport)?.DetachIfIdle();
            }
        }

        public async Task PreloadAsync(NuxSource source)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            EnsureReady();
            var sourceJson = Wire.Encode(source.ToWireJson());
            inFlightRequests++;
            try
            {
                await transport.Invoke("nuxPreload", new JObject { ["sourceJson"] = sourceJson });
            }
            finally
            {
                inFlightRequests--;
                ReleaseChannelIfIdle();
            }
        }

        public async Task<NuxPresentationHandle> PresentAsync(NuxSource source, NuxConfiguration configuration = null)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            EnsureReady();
            var config = configuration ?? new NuxConfiguration();
            if (config.PresentationMode == NuxPresentationMode.InlineOnly)
            {
                throw new NuxieException(
                    "unsupportedOperation",
                    "Unity standalone Nux only supports modal presentation (NuxPresentationMode.Automatic or NuxPresentationMode.NativeModals).");
            }
            var sessionId = Guid.NewGuid().ToString("N");
            var sendHandlers = CopyHandlers(config.SendHandlers);
            var sourceHandlers = CopyHandlers(config.SourceHandlers);
            var store = config.Store ?? NuxStoreConfig.NativeDefault();

            var startPayload = BuildStartPayload(sessionId, source, config, sendHandlers, sourceHandlers, store);
            var registration = new SessionRegistration
            {
                Handlers = new HandlerBox
                {
                    SendHandlers = sendHandlers,
                    SourceHandlers = sourceHandlers,
                },
                UseDefaultAppAdapter = config.UseDefaultAppAdapter,
                Store = store,
                OnOutcome = config.OnOutcome,
            };
            sessions[sessionId] = registration;
            inFlightRequests++;
            try
            {
                await transport.Invoke("nuxPresent", new JObject { ["startPayloadJson"] = Wire.Encode(startPayload) });
            }
            catch
            {
                sessions.Remove(sessionId);
                throw;
            }
            finally
            {
                inFlightRequests--;
                ReleaseChannelIfIdle();
            }

            return new NuxPresentationHandle(
                sessionId: sessionId,
                outcomeTask: registration.Completion.Task,
                getOutcome: () => registration.Outcome,
                updateResources: async resources =>
                {
                    if (registration.Outcome != null || resources == null || resources.Count == 0) return;
                    EnsureReady();
                    inFlightRequests++;
                    try
                    {
                        await transport.Invoke("nuxUpdateResources", new JObject
                        {
                            ["sessionId"] = sessionId,
                            ["resourcesJson"] = Wire.Encode(NuxValue.EncodeMap(resources)),
                        });
                    }
                    finally
                    {
                        inFlightRequests--;
                        ReleaseChannelIfIdle();
                    }
                },
                setColorScheme: async mode =>
                {
                    if (registration.Outcome != null) return;
                    EnsureReady();
                    inFlightRequests++;
                    try
                    {
                        await transport.Invoke("nuxSetColorScheme", new JObject
                        {
                            ["sessionId"] = sessionId,
                            ["colorScheme"] = mode.ToString().ToLowerInvariant(),
                        });
                    }
                    finally
                    {
                        inFlightRequests--;
                        ReleaseChannelIfIdle();
                    }
                },
                updateHandlers: async (nextSend, nextSource, nextApp, nextStore) =>
                {
                    var box = registration.Handlers;
                    var previous = box.UpdateChain;
                    var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    box.UpdateChain = gate.Task;
                    inFlightRequests++;
                    try
                    {
                        await previous;
                        if (registration.Outcome != null) return;
                        EnsureReady();
                        var resolvedSend = nextSend != null ? CopyHandlers(nextSend) : box.SendHandlers;
                        var resolvedSource = nextSource != null ? CopyHandlers(nextSource) : box.SourceHandlers;
                        var resolvedApp = nextApp ?? registration.UseDefaultAppAdapter;
                        var resolvedStore = nextStore ?? registration.Store;
                        var handlersObj = new JObject
                        {
                            ["sendKeys"] = EncodeKeys(resolvedSend.Keys),
                            ["sourceKeys"] = EncodeKeys(resolvedSource.Keys),
                            ["useDefaultAppAdapter"] = resolvedApp,
                            ["storeMode"] = resolvedStore.WireMode,
                        };
                        await transport.Invoke("nuxUpdateHandlers", new JObject
                        {
                            ["sessionId"] = sessionId,
                            ["handlersJson"] = Wire.Encode(handlersObj),
                        });
                        // Always commit acknowledged handler updates onto the shared HandlerBox
                        // so same-frame draining fire-and-forget sends observe the updated callbacks.
                        box.SendHandlers = resolvedSend;
                        box.SourceHandlers = resolvedSource;
                        if (registration.Outcome == null)
                        {
                            registration.UseDefaultAppAdapter = resolvedApp;
                            registration.Store = resolvedStore;
                        }
                    }
                    finally
                    {
                        gate.TrySetResult(true);
                        inFlightRequests--;
                        ReleaseChannelIfIdle();
                    }
                },
                dismiss: async reason =>
                {
                    if (registration.Outcome != null) return;
                    EnsureReady();
                    var args = new JObject { ["sessionId"] = sessionId };
                    if (reason != null) args["reason"] = reason;
                    inFlightRequests++;
                    try
                    {
                        await transport.Invoke("nuxDismiss", args);
                    }
                    finally
                    {
                        inFlightRequests--;
                        ReleaseChannelIfIdle();
                    }
                });
        }

        internal void Detach()
        {
            detached = true;
            if (subscribed)
            {
                transport.Event -= OnEvent;
                if (transport is NativeTransport native) native.FrameTick -= OnFrameTick;
                subscribed = false;
            }
            foreach (var pair in sessions)
            {
                if (pair.Value.Outcome == null)
                {
                    pair.Value.Outcome = NuxOutcome.Dismissed("runtime_detached");
                    pair.Value.Completion.TrySetResult(pair.Value.Outcome);
                }
            }
            sessions.Clear();
            drainingSessions.Clear();
            drainingOrder.Clear();
            transport.Dispose();
        }

        private void OnEvent(string message)
        {
            JObject envelope;
            try { envelope = Wire.ObjectNoDateParsing(message); }
            catch { return; }
            if (envelope["standalone"]?.Type != JTokenType.Boolean || !(bool)envelope["standalone"]) return;
            var name = (string)envelope["name"];
            var payload = envelope["payload"] as JObject;
            if (name == null || payload == null) return;

            switch (name)
            {
                case "nuxOutcome":
                    HandleOutcome(payload);
                    break;
                case "nuxExternCall":
                    _ = HandleExternCallAsync(payload);
                    break;
                case "nuxStoreRequest":
                    _ = HandleStoreRequestAsync(payload);
                    break;
            }
        }

        private void HandleOutcome(JObject payload)
        {
            var sessionId = (string)payload["sessionId"] ?? "";
            if (!sessions.TryGetValue(sessionId, out var registration) || registration.Outcome != null) return;
            sessions.Remove(sessionId);
            RetainForDrainingSends(sessionId, registration);
            var kind = (string)payload["kind"];
            NuxOutcome outcome;
            if (kind == "exited") outcome = NuxOutcome.Exited();
            else if (kind == "dismissed") outcome = NuxOutcome.Dismissed((string)payload["reason"]);
            else outcome = NuxOutcome.Failed((string)payload["errorCode"] ?? "error", (string)payload["errorMessage"] ?? "Standalone Nux execution failed.");
            registration.Outcome = outcome;
            registration.Completion.TrySetResult(outcome);
            try { registration.OnOutcome?.Invoke(outcome); } catch { }
            ReleaseChannelIfIdle();
        }

        private void RetainForDrainingSends(string sessionId, SessionRegistration registration)
        {
            var box = registration.Handlers;
            if (box.SendHandlers.Count == 0 && box.SourceHandlers.Count == 0 && box.UpdateChain.IsCompleted)
            {
                return;
            }
            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            PruneDrainingSessions(nowMs);
            if (!drainingSessions.ContainsKey(sessionId))
            {
                drainingOrder.Enqueue(sessionId);
            }
            drainingSessions[sessionId] = new DrainingEntry(box, nowMs + DrainingSessionTtlMs);
            while (drainingSessions.Count > MaxDrainingSessions && drainingOrder.Count > 0)
            {
                var oldest = drainingOrder.Dequeue();
                drainingSessions.Remove(oldest);
            }
        }

        private async Task HandleExternCallAsync(JObject payload)
        {
            inFlightCallbacks++;
            try
            {
                var requestId = (string)payload["requestId"] ?? "";
                var sessionId = (string)payload["sessionId"] ?? "";
                var kind = (string)payload["kind"] ?? "send";
                var library = (string)payload["library"];
                var name = (string)payload["name"] ?? "";
                var awaited = payload["awaited"]?.Type == JTokenType.Boolean ? (bool)payload["awaited"] : kind == "source";
                var expiresAtToken = payload["expiresAtMs"];
                var hasDeadline = awaited && expiresAtToken != null && expiresAtToken.Type == JTokenType.Integer;
                if (hasDeadline && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= (long)expiresAtToken)
                {
                    return;
                }
                var isFireAndForgetSend = !awaited && kind == "send";
                PruneDrainingSessions(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());

                HandlerBox box = null;
                if (sessions.TryGetValue(sessionId, out var activeReg))
                {
                    box = activeReg.Handlers;
                }
                else if (isFireAndForgetSend && drainingSessions.TryGetValue(sessionId, out var drainingEntry))
                {
                    box = drainingEntry.Box;
                }

                if (box != null)
                {
                    while (!box.UpdateChain.IsCompleted)
                    {
                        try { await box.UpdateChain; } catch { }
                        if (detached) return;
                    }
                }
                if (hasDeadline && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= (long)expiresAtToken)
                {
                    return;
                }

                NuxCallResult result;
                Dictionary<NuxExternKey, NuxExternHandler> sendHandlers = null;
                Dictionary<NuxExternKey, NuxExternHandler> sourceHandlers = null;
                if (sessions.TryGetValue(sessionId, out var registration))
                {
                    sendHandlers = registration.Handlers.SendHandlers;
                    sourceHandlers = registration.Handlers.SourceHandlers;
                }
                else if (isFireAndForgetSend && drainingSessions.TryGetValue(sessionId, out var draining))
                {
                    sendHandlers = draining.Box.SendHandlers;
                    sourceHandlers = draining.Box.SourceHandlers;
                }

                if (sendHandlers == null)
                {
                    result = NuxCallResult.Failure("session_closed", "Standalone Nux session is no longer active.", NuxFailureCode.Refused);
                }
                else
                {
                    var key = new NuxExternKey(name, library);
                    NuxExternHandler handler = null;
                    if (awaited || kind == "source")
                    {
                        if (!sourceHandlers.TryGetValue(key, out handler))
                            sendHandlers.TryGetValue(key, out handler);
                    }
                    else
                    {
                        if (!sendHandlers.TryGetValue(key, out handler))
                            sourceHandlers.TryGetValue(key, out handler);
                    }
                    if (handler == null)
                    {
                        result = NuxCallResult.Failure("unhandled_extern", "No C# handler registered for " + key.DisplayName, NuxFailureCode.Refused);
                    }
                    else
                    {
                        try
                        {
                            var args = NuxValue.DecodeMap(payload["arguments"] as JObject);
                            var call = new NuxExternCall(name, awaited, args, library);
                            result = await handler(call) ?? NuxCallResult.Ok();
                        }
                        catch (Exception error)
                        {
                            result = NuxCallResult.Failure("handler_exception", error.Message, NuxFailureCode.Error);
                        }
                    }
                }

                if (detached) return;
                string encodedResult;
                try
                {
                    encodedResult = Wire.Encode(result.ToWireJson());
                }
                catch (Exception encodeError)
                {
                    encodedResult = Wire.Encode(NuxCallResult.Failure(
                        "invalid_result",
                        encodeError.Message,
                        NuxFailureCode.Shape).ToWireJson());
                }
                try
                {
                    await transport.Invoke("completeNuxExternCall", new JObject
                    {
                        ["requestId"] = requestId,
                        ["resultJson"] = encodedResult,
                    });
                }
                catch { }
            }
            finally
            {
                inFlightCallbacks--;
                ReleaseChannelIfIdle();
            }
        }

        private async Task HandleStoreRequestAsync(JObject payload)
        {
            inFlightCallbacks++;
            try
            {
                var requestId = (string)payload["requestId"] ?? "";
                var sessionId = (string)payload["sessionId"] ?? "";
                var operation = (string)payload["operation"] ?? "";
                var productId = (string)payload["productId"] ?? "";
                var expiresAtToken = payload["expiresAtMs"];
                if (expiresAtToken != null && expiresAtToken.Type == JTokenType.Integer)
                {
                    var expiresAtMs = (long)expiresAtToken;
                    if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= expiresAtMs)
                    {
                        return;
                    }
                }

                if (sessions.TryGetValue(sessionId, out var activeReg))
                {
                    var box = activeReg.Handlers;
                    while (!box.UpdateChain.IsCompleted)
                    {
                        try { await box.UpdateChain; } catch { }
                        if (detached) return;
                    }
                }

                if (expiresAtToken != null && expiresAtToken.Type == JTokenType.Integer
                    && DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() >= (long)expiresAtToken)
                {
                    return;
                }

                INuxStoreDelegate storeDelegate = null;
                if (sessions.TryGetValue(sessionId, out var registration) && registration.Store.Mode == NuxStoreMode.Custom)
                {
                    storeDelegate = registration.Store.Delegate;
                }

                if (operation == "product")
                {
                    JObject response;
                    if (storeDelegate == null)
                    {
                        response = new JObject { ["found"] = false, ["errorCode"] = "other", ["errorMessage"] = "No custom INuxStoreDelegate is registered." };
                    }
                    else
                    {
                        try
                        {
                            var product = await storeDelegate.ProductAsync(productId);
                            response = product == null
                                ? new JObject { ["found"] = false }
                                : new JObject { ["found"] = true, ["product"] = product.ToWireJson() };
                        }
                        catch (NuxStoreException storeError)
                        {
                            response = new JObject { ["found"] = false, ["errorCode"] = storeError.Code.ToString().ToLowerInvariant(), ["errorMessage"] = storeError.Message };
                        }
                        catch (Exception error)
                        {
                            response = new JObject { ["found"] = false, ["errorCode"] = "other", ["errorMessage"] = error.Message };
                        }
                    }
                    if (detached) return;
                    try
                    {
                        await transport.Invoke("completeNuxStoreProduct", new JObject { ["requestId"] = requestId, ["responseJson"] = Wire.Encode(response) });
                    }
                    catch { }
                    return;
                }

                if (operation == "has")
                {
                    JObject response;
                    if (storeDelegate == null)
                    {
                        response = new JObject { ["owned"] = false, ["errorCode"] = "other", ["errorMessage"] = "No custom INuxStoreDelegate is registered." };
                    }
                    else
                    {
                        try
                        {
                            var owned = await storeDelegate.HasAsync(productId);
                            response = new JObject { ["owned"] = owned };
                        }
                        catch (NuxStoreException storeError)
                        {
                            response = new JObject { ["owned"] = false, ["errorCode"] = storeError.Code.ToString().ToLowerInvariant(), ["errorMessage"] = storeError.Message };
                        }
                        catch (Exception error)
                        {
                            response = new JObject { ["owned"] = false, ["errorCode"] = "other", ["errorMessage"] = error.Message };
                        }
                    }
                    if (detached) return;
                    try
                    {
                        await transport.Invoke("completeNuxStoreHas", new JObject { ["requestId"] = requestId, ["responseJson"] = Wire.Encode(response) });
                    }
                    catch { }
                    return;
                }

                if (operation == "purchase" || operation == "restore")
                {
                    var status = NuxStorePurchaseStatus.Failed;
                    if (storeDelegate != null)
                    {
                        try
                        {
                            status = operation == "purchase"
                                ? await storeDelegate.PurchaseAsync(productId)
                                : await storeDelegate.RestoreAsync();
                        }
                        catch { status = NuxStorePurchaseStatus.Failed; }
                    }
                    if (detached) return;
                    try
                    {
                        await transport.Invoke("completeNuxStoreStatus", new JObject
                        {
                            ["requestId"] = requestId,
                            ["status"] = status.ToString().ToLowerInvariant(),
                        });
                    }
                    catch { }
                }
            }
            finally
            {
                inFlightCallbacks--;
                ReleaseChannelIfIdle();
            }
        }

        private static Dictionary<NuxExternKey, NuxExternHandler> CopyHandlers(IReadOnlyDictionary<NuxExternKey, NuxExternHandler> input)
        {
            var copy = new Dictionary<NuxExternKey, NuxExternHandler>();
            if (input != null)
            {
                foreach (var pair in input)
                {
                    if (pair.Key != null && pair.Value != null) copy[pair.Key] = pair.Value;
                }
            }
            return copy;
        }

        private static JArray EncodeKeys(IEnumerable<NuxExternKey> keys)
        {
            var arr = new JArray();
            foreach (var key in keys) arr.Add(key.ToWireJson());
            return arr;
        }

        private static JObject BuildStartPayload(
            string sessionId,
            NuxSource source,
            NuxConfiguration config,
            Dictionary<NuxExternKey, NuxExternHandler> sendHandlers,
            Dictionary<NuxExternKey, NuxExternHandler> sourceHandlers,
            NuxStoreConfig store)
        {
            var presentationWire = config.PresentationMode == NuxPresentationMode.InlineOnly
                ? "inline_only"
                : config.PresentationMode == NuxPresentationMode.NativeModals ? "native_modals" : "automatic";
            var payload = new JObject
            {
                ["sessionId"] = sessionId,
                ["source"] = source.ToWireJson(),
                ["resources"] = NuxValue.EncodeMap(config.Resources),
                ["startArguments"] = NuxValue.EncodeMap(config.StartArguments),
                ["presentationMode"] = presentationWire,
                ["colorScheme"] = config.ColorScheme.ToString().ToLowerInvariant(),
                ["useDefaultAppAdapter"] = config.UseDefaultAppAdapter,
                ["storeMode"] = store.WireMode,
                ["sendKeys"] = EncodeKeys(sendHandlers.Keys),
                ["sourceKeys"] = EncodeKeys(sourceHandlers.Keys),
            };
            if (!string.IsNullOrEmpty(config.StartEvent)) payload["startEvent"] = config.StartEvent;
            if (!string.IsNullOrEmpty(config.PersistencePath)) payload["persistencePath"] = config.PersistencePath;
            return payload;
        }
    }
}
