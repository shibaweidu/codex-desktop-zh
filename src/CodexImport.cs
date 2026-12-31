using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace CodexZhLauncher
{
    // Web links carry only a hand-off id. Never accept config files, scripts or
    // arbitrary provider options from a URL or a pasted object.
    internal sealed class CodexImport
    {
        public const string DefaultModel = "gpt-6.1-sol";
        public readonly string Name, Endpoint, Model, ApiKey;
        public readonly bool WebSocket;

        public CodexImport(string name, string endpoint, string model, string apiKey, string transport)
        {
            Name = (name ?? "").Trim();
            if (Name.Length < 1 || Name.Length > 80 || Regex.IsMatch(Name, @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))
                throw new InvalidDataException("请填写有效的服务商名称。");
            Endpoint = NormalizeEndpoint(endpoint);
            Model = (model ?? "").Trim();
            if (!Regex.IsMatch(Model, @"\A[A-Za-z0-9][A-Za-z0-9._:/-]{0,127}\z"))
                throw new InvalidDataException("请检查模型名称。");
            if (String.IsNullOrEmpty(apiKey) || !Regex.IsMatch(apiKey, @"\A[!-~]{1,4096}\z") ||
                apiKey.Contains("****") || apiKey.Contains("..."))
                throw new InvalidDataException("请填写完整的 API 密钥，不能包含空格、换行或掩码。");
            ApiKey = apiKey;
            if (transport != "http" && transport != "websocket")
                throw new InvalidDataException("请选择 HTTP 或 WebSocket。");
            WebSocket = transport == "websocket";
        }

        private static string NormalizeEndpoint(string input)
        {
            var raw = (input ?? "").Trim();
            Uri uri;
            if (raw.Length > 1024 || Regex.IsMatch(raw, @"[\\?#\s\p{Cc}\p{Cf}]") ||
                !Uri.TryCreate(raw, UriKind.Absolute, out uri) || !uri.IsWellFormedOriginalString() ||
                String.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 ||
                (uri.Scheme != "https" && !(uri.Scheme == "http" && uri.IsLoopback)))
                throw new InvalidDataException("请输入 HTTPS 接口地址，不能包含账号、查询参数或片段。本机回环地址可用 HTTP。");
            var path = uri.AbsolutePath.TrimEnd('/');
            while (path.EndsWith("/v1", StringComparison.Ordinal))
                path = path.Substring(0, path.Length - 3).TrimEnd('/');
            if (path.EndsWith("/responses", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请填写接口根地址，不要包含 /responses。");
            return uri.GetLeftPart(UriPartial.Authority) + path + "/v1";
        }

        public static string GetImportId(string link)
        {
            if (link == null || link.Length > 128) return null;
            var match = Regex.Match(link, @"\Acodexzh://v1/import\?id=([a-f0-9]{32})\z");
            return match.Success ? match.Groups[1].Value : null;
        }

        public static CodexImport FromClipboard(string text, string expectedId)
        {
            const string invalid = "没有找到匹配的导入配置。请在 API 密钥页重新选择「导入 Codex」。";
            if (String.IsNullOrWhiteSpace(text) || text.Length > 16384) throw new InvalidDataException(invalid);
            Dictionary<string, object> data;
            try
            {
                var json = new JavaScriptSerializer { MaxJsonLength = 16384, RecursionLimit = 3 };
                data = json.DeserializeObject(text) as Dictionary<string, object>;
            }
            catch (Exception) { throw new InvalidDataException(invalid); }

            if (data == null || data.Count != 7 || Field(data, "format") != "codexzh-v1")
                throw new InvalidDataException(invalid);
            var id = Field(data, "id");
            if (!Regex.IsMatch(id, @"\A[a-f0-9]{32}\z") || (expectedId != null && id != expectedId))
                throw new InvalidDataException(invalid);
            return new CodexImport(Field(data, "name"), Field(data, "endpoint"), Field(data, "model"),
                Field(data, "apiKey"), Field(data, "transport"));
        }

        private static string Field(Dictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) ? value as string ?? "" : "";
        }
    }
}
