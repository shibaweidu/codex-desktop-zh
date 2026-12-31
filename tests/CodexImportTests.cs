using System;
using System.IO;
using System.Linq;
using System.Text;

namespace CodexZhLauncher
{
    internal static class CodexImportTests
    {
        private const string Id = "0123456789abcdef0123456789abcdef";
        private const string Key = "sk-fixture-only+123/xyz";
        private const string Payload = "{\"format\":\"codexzh-v1\",\"id\":\"" + Id + "\",\"name\":\"测试站\"," +
            "\"endpoint\":\"https://example.test/gateway/v1/\",\"apiKey\":\"" + Key +
            "\",\"model\":\"gpt-6.1-sol\",\"transport\":\"websocket\"}";

        private static bool Rejected(Action action)
        {
            try { action(); }
            catch (InvalidDataException ex) { return !ex.ToString().Contains(Key); }
            return false;
        }

        internal static void Run(Action<bool, string> check)
        {
            var link = "codexzh://v1/import?id=" + Id;
            var id = CodexImport.GetImportId(link);
            check(id == Id && new[] { null, link + "&apiKey=" + Key, link + "#fragment", link + "\n",
                link.Replace("v1/", "v2/"), link.Replace("import?", "import/other?"),
                link.Replace("codexzh:", "ccswitch:"), link.Substring(0, link.Length - 1)
            }.All(value => CodexImport.GetImportId(value) == null), "codex_import_only_accepts_handoff_id");

            var input = CodexImport.FromClipboard(Payload, id);
            check(input.Name == "测试站" && input.Model == "gpt-6.1-sol" && input.ApiKey == Key &&
                input.Endpoint == "https://example.test/gateway/v1" && input.WebSocket, "codex_import_matched_websocket");
            check(!CodexImport.FromClipboard(Payload.Replace("websocket", "http"), null).WebSocket,
                "codex_import_manual_clipboard_http");
            check(Rejected(() => CodexImport.FromClipboard(Payload, new string('a', 32))) &&
                Rejected(() => CodexImport.FromClipboard(Payload.Replace(Id, "bad-id"), null)),
                "codex_import_rejects_mismatched_or_malformed_id");
            var invalidPayloads = new[] {
                Key + "{", "[]", Payload + new string(' ', 16384), Payload.Replace("codexzh-v1", "codexzh-v2"),
                Payload.Replace("}", ",\"usageScript\":\"ignored\"}"), Payload.Replace("}", ",\"config\":\"ignored\"}"),
                Payload.Replace("\"websocket\"", "true"), Payload.Replace("websocket", "ftp"),
                Payload.Replace("测试站", "site\\n[features]"), Payload.Replace("gpt-6.1-sol", "invalid\\\"model"),
                Payload.Replace(Key, Key + "\\nnotify"), Payload.Replace(Key, "sk-****")
            };
            for (var i = 0; i < invalidPayloads.Length; i++)
                check(Rejected(() => CodexImport.FromClipboard(invalidPayloads[i], Id)),
                    "codex_import_rejects_bad_payload_without_key_in_error_" + i);

            check(ForEndpoint("https://example.test/").Endpoint == "https://example.test/v1" &&
                ForEndpoint("https://example.test/a/v1/v1/").Endpoint == "https://example.test/a/v1" &&
                ForEndpoint("http://127.0.0.1:8080").Endpoint == "http://127.0.0.1:8080/v1", "codex_import_normalizes_base_url");
            var unsafeEndpoints = new[] {
                "http://example.test", "file:///C:/file", "https://user:pass@example.test", "https://example.test/v1/responses/",
                "https://example.test?key=" + Key, "https://example.test/#fragment", "https://example.test\\x"
            };
            for (var i = 0; i < unsafeEndpoints.Length; i++)
                check(Rejected(() => ForEndpoint(unsafeEndpoints[i])), "codex_import_rejects_unsafe_endpoint_without_key_in_error_" + i);

            TestMerge(check, input);
            TestFiles(check, input);
        }

        private static CodexImport ForEndpoint(string endpoint)
        {
            return new CodexImport("Provider", endpoint, CodexImport.DefaultModel, Key, "http");
        }

        private static void TestMerge(Action<bool, string> check, CodexImport input)
        {
            const string untouched = "notes = \"\"\"\nmodel = 'inside'\n[model_providers.codexzh]\n\"\"\"\n" +
                "paths = [\n  'a#b', # comment\n  \"[not a table]\",\n]\n" +
                "[model_providers.old]\nbase_url = 'https://old.test/v1'\n" +
                "[profiles.dev]\nmodel = 'other'\n[features]\ngoals = true\n";
            var merged = CodexConfigFile.Merge("# old config\n'model' = 'a#b'  # keep\nmodel_provider=\"old\"\n" + untouched, input);
            check(merged.Contains("# old config\n'model' = \"gpt-6.1-sol\"  # keep\nmodel_provider=\"codexzh\"\n" + untouched),
                "codex_import_preserves_comments_multiline_arrays_and_unrelated_tables");
            check(merged.Contains("[model_providers.codexzh]") && merged.Contains("name = \"测试站\"") &&
                merged.Contains("base_url = \"https://example.test/gateway/v1\"") && merged.Contains("wire_api = \"responses\"") &&
                merged.Contains("requires_openai_auth = false") && merged.Contains("experimental_bearer_token = \"" + Key + "\"") &&
                merged.Contains("supports_websockets = true"), "codex_import_writes_responses_provider");
            check(merged == CodexConfigFile.Merge(merged, input), "codex_import_repeat_does_not_duplicate_settings");
            var next = new CodexImport("New \"site\"", "https://new.test", "vendor/model-v2", "sk-\"a\\b", "http");
            var changed = CodexConfigFile.Merge(merged, next);
            check(changed.Contains("name = \"New \\\"site\\\"\"") && changed.Contains("experimental_bearer_token = \"sk-\\\"a\\\\b\"") &&
                !changed.Contains(Key) && changed.Contains("supports_websockets = false") && changed.Contains(untouched),
                "codex_import_rotates_key_escapes_strings_and_preserves_user_config");
            var crlf = CodexConfigFile.Merge("\uFEFF[features]\r\ngoals = true\r\n", input);
            check(crlf[0] == '\uFEFF' && !crlf.Replace("\r\n", "").Contains("\n") &&
                crlf.IndexOf("model_provider =", StringComparison.Ordinal) < crlf.IndexOf("[features]", StringComparison.Ordinal) &&
                crlf.Contains("model = \"gpt-6.1-sol\"\r\n"), "codex_import_global_keys_before_tables_preserves_bom_crlf");

            var conflicts = new[] { "[model_providers.codexzh]\nname='mine'", "[model_providers.'codexzh'.auth]",
                "[model_providers.\"code\\u0078zh\"]", "model.name = 'old'", "[model_provider]", "arr = [}",
                "model_providers = {}", "model = 'old'\nmodel = 'duplicate'", "paths = [", "x = '''unclosed",
                merged + "env_key = 'do-not-overwrite'\n" };
            for (var i = 0; i < conflicts.Length; i++)
                check(Rejected(() => CodexConfigFile.Merge(conflicts[i], input)), "codex_import_refuses_ambiguous_toml_" + i);
        }

        private static void TestFiles(Action<bool, string> check, CodexImport input)
        {
            var root = Path.Combine(Path.GetTempPath(), "CodexImportTests-" + Guid.NewGuid().ToString("N"));
            var originalHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            try
            {
                Environment.SetEnvironmentVariable("CODEX_HOME", root);
                var path = Path.Combine(root, "config.toml");
                check(CodexConfigFile.ResolvePath() == path, "codex_import_respects_custom_home");
                check(CodexConfigFile.Write(path, input) == null && File.ReadAllText(path).Contains(Key) &&
                    Directory.GetFiles(root).Length == 1, "codex_import_initial_write_only_creates_config");
                check(CodexConfigFile.Write(path, input) == null && Directory.GetFiles(root).Length == 1,
                    "codex_import_unchanged_no_secret_backup");

                var auth = Path.Combine(root, "auth.json");
                File.WriteAllText(auth, "existing login fixture");
                File.WriteAllText(path, "# original\r\n[features]\r\ngoals = true\r\n", new UTF8Encoding(true));
                var before = File.ReadAllBytes(path);
                using (File.Open(auth, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    var backup = CodexConfigFile.Write(path, input);
                    check(Path.GetDirectoryName(backup) == root && File.ReadAllBytes(backup).SequenceEqual(before) &&
                        File.ReadAllText(path).Contains(Key), "codex_import_byte_exact_backup_without_auth_access");
                }
                check(File.ReadAllText(auth) == "existing login fixture", "codex_import_preserves_existing_login");
                const string conflict = "[model_providers.codexzh]\nname = 'existing'\n";
                File.WriteAllText(path, conflict);
                check(Rejected(() => CodexConfigFile.Write(path, input)) && File.ReadAllText(path) == conflict &&
                    Directory.GetFiles(root, "*.tmp").Length == 0 && Directory.GetFiles(root, "*.bak").Length == 1,
                    "codex_import_conflict_no_write_or_temp_files");
            }
            finally
            {
                Environment.SetEnvironmentVariable("CODEX_HOME", originalHome);
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
