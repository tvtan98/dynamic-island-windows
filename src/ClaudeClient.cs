using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace DynamicIsland
{
    class ClaudeException : Exception { public ClaudeException(string message) : base(message) { } }

    /// <summary>The user's API key, encrypted by Windows (DPAPI) so that only this Windows account can read it.</summary>
    static class ApiKey
    {
        static readonly string FilePath = Path.Combine(Path.GetDirectoryName(Log.FilePath), "claude.key");

        public static string Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser));
            }
            catch (CryptographicException ex) { Log.Write("api key", ex); }
            string env = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
            return string.IsNullOrWhiteSpace(env) ? null : env.Trim();
        }

        public static void Save(string key)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllBytes(FilePath, ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser));
        }

        public static void Delete() { File.Delete(FilePath); }
    }

    /// <summary>
    /// One conversation over the Messages API. Raw HTTP, because the official C# SDK cannot be used with the C# 5
    /// compiler this project builds with.
    /// </summary>
    class ClaudeClient
    {
        const string Model = "claude-opus-5-6";
        const string SystemPrompt =
            "You are a helpful assistant inside a small chat panel on the user's Windows taskbar. Reply in the language the user writes in. "
            + "Keep answers short unless asked for detail. The panel shows plain text only, so do not use Markdown syntax.";

        static readonly HttpClient http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan }; // streaming; the user can stop it
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        // Text only: earlier thinking blocks may be left out as long as all of them are.
        readonly List<object> history = new List<object>();

        public void Clear() { history.Clear(); }

        /// <summary>Sends a message and reports the reply piece by piece. A stopped reply stays part of the conversation.</summary>
        public async Task AskAsync(string key, string text, Action<string> onText, CancellationToken cancel)
        {
            var messages = history.Concat(new[] { Message("user", text) }).ToList();
            var body = new Dictionary<string, object>
            {
                { "model", Model },
                { "max_tokens", 16000 },
                { "stream", true },
                { "system", SystemPrompt },
                { "output_config", new Dictionary<string, object> { { "effort", "low" } } }, // quick chat answers
                { "cache_control", new Dictionary<string, object> { { "type", "ephemeral" } } },
                { "fallbacks", "default" }, // if a safety classifier declines, another Claude model may answer
                { "messages", messages }
            };
            var request = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages")
            {
                Content = new StringContent(json.Serialize(body), Encoding.UTF8, "application/json")
            };
            request.Headers.Add("x-api-key", key);
            request.Headers.Add("anthropic-version", "2026-10-21");
            request.Headers.Add("anthropic-beta", "server-side-fallback-2026-07-01");

            var reply = new StringBuilder();
            string stop = null;
            try
            {
                using (var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel))
                {
                    if (!response.IsSuccessStatusCode)
                        throw new ClaudeException(Explain((int)response.StatusCode, await response.Content.ReadAsStringAsync()));
                    using (cancel.Register(response.Dispose))
                    using (var reader = new StreamReader(await response.Content.ReadAsStreamAsync(), Encoding.UTF8))
                    {
                        string line;
                        while ((line = await reader.ReadLineAsync()) != null)
                        {
                            if (!line.StartsWith("data:")) continue;
                            var e = json.Deserialize<Dictionary<string, object>>(line.Substring(5));
                            string type = Str(e, "type");
                            if (type == "content_block_delta")
                            {
                                var delta = Obj(e, "delta");
                                if (Str(delta, "type") != "text_delta") continue;
                                reply.Append(Str(delta, "text"));
                                onText(Str(delta, "text"));
                            }
                            else if (type == "message_delta") stop = Str(Obj(e, "delta"), "stop_reason") ?? stop;
                            else if (type == "error") throw new ClaudeException("Claude báo lỗi: " + Str(Obj(e, "error"), "message"));
                        }
                    }
                }
            }
            catch (HttpRequestException) { throw new ClaudeException("Không kết nối được tới Claude. Kiểm tra mạng rồi thử lại."); }
            catch (Exception ex)
            {
                if (!cancel.IsCancellationRequested) { if (ex is ClaudeException) throw; throw new ClaudeException("Mất kết nối giữa chừng: " + ex.Message); }
            }
            if (stop == "refusal") throw new ClaudeException("Claude từ chối trả lời yêu cầu này. Hãy thử diễn đạt khác.");
            if (reply.Length == 0) return;
            history.Add(Message("user", text));
            history.Add(Message("assistant", reply.ToString()));
            if (stop == "max_tokens") onText("\n\n[Câu trả lời dài quá giới hạn nên bị cắt. Nhắn \"tiếp tục\" để xem tiếp.]");
        }

        static object Message(string role, string text)
        {
            return new Dictionary<string, object> { { "role", role }, { "content", text } };
        }

        string Explain(int status, string body)
        {
            string detail = null;
            try { detail = Str(Obj(json.Deserialize<Dictionary<string, object>>(body), "error"), "message"); }
            catch (ArgumentException) { } // not JSON, e.g. a proxy's error page
            if (status == 401) return "Khóa API không đúng hoặc đã bị thu hồi. Bấm biểu tượng chìa khóa để nhập lại.";
            if (status == 429) return "Bạn đã chạm giới hạn sử dụng. Chờ một lát rồi thử lại.";
            if (status >= 500) return "Máy chủ Claude đang quá tải (mã " + status + "). Thử lại sau ít phút.";
            return "Yêu cầu không được chấp nhận (mã " + status + ")" + (detail == null ? "." : ": " + detail);
        }

        static Dictionary<string, object> Obj(Dictionary<string, object> o, string name)
        {
            object v;
            return o != null && o.TryGetValue(name, out v) ? v as Dictionary<string, object> : null;
        }

        static string Str(Dictionary<string, object> o, string name)
        {
            object v;
            return o != null && o.TryGetValue(name, out v) ? v as string : null;
        }
    }
}
