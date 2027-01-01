using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace CS2MCP
{
    /// <summary>
    /// A parsed HTTP request handed from a listener thread to the simulation
    /// thread. The listener thread blocks on WaitForResponse until the
    /// simulation thread calls Complete.
    /// </summary>
    public sealed class BridgeRequest
    {
        public string Method;
        public string Path;
        public Dictionary<string, string> Query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Body;
        public string Host;
        public string Origin;
        public string Token;
        public DateTime? ExpiresUtc;

        // Internal city-maker planning path: avoids main-thread JSON parsing.
        internal bool IsInternalPlanRequest { get; set; }
        internal CityPlanResult InternalPlanResult { get; set; }

        private volatile bool m_Cancelled;
        private readonly object m_CancelLock = new object();
        private Action m_OnCancel;

        private readonly TaskCompletionSource<BridgeResponse> m_Completion =
            new TaskCompletionSource<BridgeResponse>(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// True once the HTTP client gave up or the queue wait deadline passed.
        /// The simulation thread must skip expired requests instead of applying
        /// state changes the caller was already told failed.
        /// </summary>
        public bool IsExpired => m_Cancelled || (ExpiresUtc.HasValue && DateTime.UtcNow >= ExpiresUtc.Value);

        public void OnCancel(Action callback)
        {
            if (callback == null)
            {
                return;
            }
            bool runNow = false;
            lock (m_CancelLock)
            {
                if (m_Cancelled)
                {
                    runNow = true;
                }
                else
                {
                    m_OnCancel += callback;
                }
            }
            if (runNow)
            {
                SafeInvoke(callback);
            }
        }

        public void Cancel()
        {
            Action callback;
            lock (m_CancelLock)
            {
                if (m_Cancelled)
                {
                    return;
                }
                m_Cancelled = true;
                callback = m_OnCancel;
                m_OnCancel = null;
            }
            if (callback != null)
            {
                SafeInvoke(callback);
            }
        }

        private static void SafeInvoke(Action callback)
        {
            try
            {
                callback();
            }
            catch
            {
                // Cancellation callbacks are best-effort; never break request teardown.
            }
        }

        public bool TryGetInt(string key, out int value)
        {
            value = 0;
            return Query.TryGetValue(key, out string raw)
                && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        public bool TryGetFloat(string key, out float value)
        {
            value = 0f;
            return Query.TryGetValue(key, out string raw)
                && float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !float.IsNaN(value)
                && !float.IsInfinity(value);
        }

        public bool TryGetBool(string key, out bool value)
        {
            value = false;
            return Query.TryGetValue(key, out string raw) && bool.TryParse(raw, out value);
        }

        public bool IsCompleted => m_Completion.Task.IsCompleted;

        public BridgeResponse Result => m_Completion.Task.IsCompleted ? m_Completion.Task.Result : null;

        public void Complete(BridgeResponse response)
        {
            m_Completion.TrySetResult(response);
        }

        /// <summary>Returns null on timeout.</summary>
        public BridgeResponse WaitForResponse(int timeoutMs)
        {
            return m_Completion.Task.Wait(timeoutMs) ? m_Completion.Task.Result : null;
        }
    }

    public sealed class BridgeResponse
    {
        public int Status = 200;
        public string ContentType = "application/json; charset=utf-8";
        public byte[] Body = Array.Empty<byte>();

        public static BridgeResponse Json(object payload, int status = 200)
        {
            return new BridgeResponse
            {
                Status = status,
                Body = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload, Formatting.None)),
            };
        }

        public static BridgeResponse Error(int status, string message)
        {
            return Json(new { error = message }, status);
        }

        public static BridgeResponse Png(byte[] png)
        {
            return new BridgeResponse { ContentType = "image/png", Body = png };
        }
    }
}
