using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using CesiumLoader.SDK.Runtime;
using Core;
using Tools;

namespace RoomTitle.Modules.CustomRoom
{
    /// <summary>单次 HTTP 请求的结构化结果。</summary>
    internal sealed class RelayHttpResponse
    {
        internal long StatusCode;
        internal string Body = string.Empty;
        internal string RetryAfter = string.Empty;
        internal bool NetworkError;
        internal string ErrorMessage = string.Empty;

        internal bool IsSuccessStatus => !NetworkError && StatusCode >= 200 && StatusCode < 300;
    }

    /// <summary>
    /// 基于游戏区服属性的 HybridCLR 安全区服探测（兼容 3.3.0-2.0.0 移除 GAME_ZONE_TYPE 后的热更）。
    /// </summary>
    internal static class GameRegionDetector
    {
        private static bool _resolved;
        private static PropertyInfo _gameZoneTypeProp;
        private static PropertyInfo _isCnServerProp;
        private static PropertyInfo _countryProp;
        private static FieldInfo _countryField;

        private static void EnsureResolved()
        {
            if (_resolved) return;
            _resolved = true;

            const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
            try
            {
                Type globalType = typeof(StaticGlobalData);
                _gameZoneTypeProp = globalType.GetProperty("GAME_ZONE_TYPE", flags);
                _isCnServerProp = globalType.GetProperty("IS_CN_SEVER", flags);
            }
            catch
            {
            }

            try
            {
                Type settingsType = typeof(GameSettings);
                _countryProp = settingsType.GetProperty("COUNTRY", flags);
                if (_countryProp == null) _countryField = settingsType.GetField("COUNTRY", flags);
            }
            catch
            {
            }
        }

        /// <summary>自动识别当前游戏区服（cn / int / jp / kr / us），无法判定时回退到 cn。</summary>
        internal static string Detect()
        {
            EnsureResolved();

            if (_gameZoneTypeProp != null)
            {
                try
                {
                    object zone = _gameZoneTypeProp.GetValue(null, null);
                    if (zone != null)
                    {
                        string mapped = Normalize(zone.ToString());
                        if (mapped.Length > 0) return mapped;
                    }
                }
                catch
                {
                }
            }

            if (_isCnServerProp != null)
            {
                try
                {
                    object isCn = _isCnServerProp.GetValue(null, null);
                    if (isCn is bool flag) return flag ? "cn" : "int";
                }
                catch
                {
                }
            }

            if (_countryProp != null || _countryField != null)
            {
                try
                {
                    object raw = _countryProp != null
                        ? _countryProp.GetValue(null, null)
                        : _countryField.GetValue(null);
                    if (raw != null) return Convert.ToInt32(raw) == 2 ? "cn" : "int";
                }
                catch
                {
                }
            }

            return "cn";
        }

        /// <summary>将配置或枚举值规范化为区服代号；传入 auto 或空串时返回空串表示走自动探测。</summary>
        internal static string Normalize(string raw)
        {
            string value = (raw ?? string.Empty).Trim().ToLowerInvariant();
            if (value.Length == 0 || value == "auto") return string.Empty;

            switch (value)
            {
                case "cn":
                case "china":
                case "国服":
                    return "cn";
                case "int":
                case "intl":
                case "international":
                case "global":
                case "国际服":
                    return "int";
                case "jp":
                case "japan":
                case "日服":
                    return "jp";
                case "kr":
                case "korea":
                case "韩服":
                    return "kr";
                case "us":
                case "na":
                case "北美":
                    return "us";
                default:
                    return string.Empty;
            }
        }
    }

    /// <summary>
    /// 直接通过反射驱动引擎原生 <c>UnityWebRequest</c> 发起 POST 请求。
    ///
    /// 相比 <c>WebServerManager.UnityWebRequestPost</c> 的改进：
    /// 1. 按协议发送正确的 <c>Content-Type</c>（JSON v1 发 <c>application/json</c>，纯文本回退发 <c>text/plain</c>）；
    /// 2. 支持附加 <c>User-Agent</c>、<c>X-Client-Id</c>、<c>X-Client-Version</c>、<c>X-RoomTitle-Region</c> 请求头；
    /// 3. 返回完整 HTTP 状态码与 <c>Retry-After</c>，供上层做协议自动降级与限流退避；
    /// 4. 若反射不可用，自动回退到游戏原生的 <c>WebServerManager.UnityWebRequestPost</c>。
    /// </summary>
    internal static class RelayHttpClient
    {
        private static readonly Type RequestType = RuntimeAssemblyService.FindTypeBySimpleName("UnityWebRequest");
        private static readonly ConstructorInfo RequestCtor = RequestType?.GetConstructor(new[] { typeof(string), typeof(string) });
        private static readonly Type UploadRawType = RuntimeAssemblyService.FindTypeBySimpleName("UploadHandlerRaw");
        private static readonly ConstructorInfo UploadRawCtor = UploadRawType?.GetConstructor(new[] { typeof(byte[]) });
        private static readonly Type DownloadBufferType = RuntimeAssemblyService.FindTypeBySimpleName("DownloadHandlerBuffer");
        private static readonly MethodInfo SendWebRequestMethod = RequestType?.GetMethod("SendWebRequest", Type.EmptyTypes);
        private static readonly MethodInfo SetRequestHeaderMethod = RequestType?.GetMethod("SetRequestHeader", new[] { typeof(string), typeof(string) });
        private static readonly MethodInfo GetResponseHeaderMethod = RequestType?.GetMethod("GetResponseHeader", new[] { typeof(string) });
        private static readonly PropertyInfo UploadHandlerProp = RequestType?.GetProperty("uploadHandler");
        private static readonly PropertyInfo DownloadHandlerProp = RequestType?.GetProperty("downloadHandler");
        private static readonly PropertyInfo TimeoutProp = RequestType?.GetProperty("timeout");
        private static readonly PropertyInfo IsDoneProp = RequestType?.GetProperty("isDone");
        private static readonly PropertyInfo ResponseCodeProp = RequestType?.GetProperty("responseCode");
        private static readonly PropertyInfo ErrorProp = RequestType?.GetProperty("error");
        private static readonly PropertyInfo ResultProp = RequestType?.GetProperty("result");

        internal static bool SupportsDirectUnityWebRequest =>
            RequestType != null && RequestCtor != null
            && UploadRawType != null && UploadRawCtor != null
            && DownloadBufferType != null
            && SendWebRequestMethod != null
            && UploadHandlerProp != null && DownloadHandlerProp != null
            && IsDoneProp != null && ResponseCodeProp != null;

        internal static bool Post(
            string url,
            string body,
            string contentType,
            Dictionary<string, string> headers,
            int timeoutSeconds,
            Action<RelayHttpResponse> onComplete)
        {
            CoroutineManager coroutines = MonoSingletonProvider<CoroutineManager>.inst;
            if (coroutines == null) return false;

            if (SupportsDirectUnityWebRequest)
            {
                coroutines.CreateCoroutine(PostDirectRoutine(url, body ?? string.Empty, contentType, headers, timeoutSeconds, onComplete)).Start();
                return true;
            }

            WebServerManager fallback = WebServerManager.inst;
            if (fallback == null) return false;

            coroutines.CreateCoroutine(fallback.UnityWebRequestPost(url, body ?? string.Empty, text =>
            {
                onComplete?.Invoke(new RelayHttpResponse
                {
                    StatusCode = text != null ? 200 : 0,
                    Body = text ?? string.Empty,
                    NetworkError = text == null,
                });
            })).Start();
            return true;
        }

        private static IEnumerator PostDirectRoutine(
            string url,
            string body,
            string contentType,
            Dictionary<string, string> headers,
            int timeoutSeconds,
            Action<RelayHttpResponse> onComplete)
        {
            object request = null;
            object asyncOp = null;
            RelayHttpResponse response = null;

            try
            {
                request = RequestCtor.Invoke(new object[] { url, "POST" });
                byte[] payload = Encoding.UTF8.GetBytes(body);
                object upload = UploadRawCtor.Invoke(new object[] { payload });
                object download = Activator.CreateInstance(DownloadBufferType);

                UploadHandlerProp.SetValue(request, upload, null);
                DownloadHandlerProp.SetValue(request, download, null);

                if (TimeoutProp != null)
                {
                    TimeoutProp.SetValue(request, Math.Max(2, timeoutSeconds), null);
                }

                if (SetRequestHeaderMethod != null)
                {
                    if (!string.IsNullOrEmpty(contentType))
                    {
                        SetHeaderSafe(request, "Content-Type", contentType);
                    }

                    if (headers != null)
                    {
                        foreach (KeyValuePair<string, string> kv in headers)
                        {
                            if (!string.IsNullOrEmpty(kv.Key) && !string.IsNullOrEmpty(kv.Value))
                            {
                                SetHeaderSafe(request, kv.Key, kv.Value);
                            }
                        }
                    }
                }

                asyncOp = SendWebRequestMethod.Invoke(request, null);
            }
            catch (Exception e)
            {
                Exception inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                response = new RelayHttpResponse
                {
                    StatusCode = 0,
                    NetworkError = true,
                    ErrorMessage = inner.GetType().Name + ": " + inner.Message,
                };
            }

            if (response != null)
            {
                DisposeQuietly(request);
                InvokeQuietly(onComplete, response);
                yield break;
            }

            try
            {
                if (asyncOp != null)
                {
                    yield return asyncOp;
                }

                while (!IsRequestDone(request))
                {
                    yield return null;
                }

                response = ReadResponse(request);
            }
            finally
            {
                DisposeQuietly(request);
            }

            InvokeQuietly(onComplete, response ?? new RelayHttpResponse { NetworkError = true });
        }

        private static bool IsRequestDone(object request)
        {
            if (request == null || IsDoneProp == null) return true;
            try { return (bool)IsDoneProp.GetValue(request, null); }
            catch { return true; }
        }

        private static RelayHttpResponse ReadResponse(object request)
        {
            try
            {
                long statusCode = 0;
                try { statusCode = Convert.ToInt64(ResponseCodeProp.GetValue(request, null)); }
                catch { }

                int resultEnum = 0;
                try
                {
                    if (ResultProp != null) resultEnum = Convert.ToInt32(ResultProp.GetValue(request, null));
                }
                catch
                {
                }

                // UnityWebRequest.Result: 1=Success, 2=ConnectionError, 3=ProtocolError, 4=DataProcessingError
                bool isConnErr = resultEnum == 2 || resultEnum == 4 || statusCode == 0;
                string responseBody = ReadDownloadText(request);
                string retryAfter = ReadHeaderSafe(request, "Retry-After");
                string errText = string.Empty;
                try { errText = ErrorProp != null ? (ErrorProp.GetValue(request, null) as string ?? string.Empty) : string.Empty; }
                catch { }

                return new RelayHttpResponse
                {
                    StatusCode = statusCode,
                    Body = responseBody,
                    RetryAfter = retryAfter,
                    NetworkError = isConnErr,
                    ErrorMessage = errText,
                };
            }
            catch (Exception e)
            {
                Exception inner = e;
                while (inner.InnerException != null) inner = inner.InnerException;
                return new RelayHttpResponse
                {
                    StatusCode = 0,
                    NetworkError = true,
                    ErrorMessage = inner.GetType().Name + ": " + inner.Message,
                };
            }
        }

        private static void DisposeQuietly(object request)
        {
            try { (request as IDisposable)?.Dispose(); }
            catch { }
        }

        private static void InvokeQuietly(Action<RelayHttpResponse> onComplete, RelayHttpResponse response)
        {
            try { onComplete?.Invoke(response); }
            catch { }
        }

        private static void SetHeaderSafe(object request, string name, string value)
        {
            try { SetRequestHeaderMethod.Invoke(request, new object[] { name, value }); }
            catch { }
        }

        private static string ReadHeaderSafe(object request, string name)
        {
            if (GetResponseHeaderMethod == null) return string.Empty;
            try { return GetResponseHeaderMethod.Invoke(request, new object[] { name }) as string ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static string ReadDownloadText(object request)
        {
            try
            {
                object handler = DownloadHandlerProp.GetValue(request, null);
                if (handler == null) return string.Empty;
                PropertyInfo textProp = handler.GetType().GetProperty("text");
                return textProp != null ? (textProp.GetValue(handler, null) as string ?? string.Empty) : string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }
    }
}
