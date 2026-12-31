using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace CodexZhLauncher
{
    internal static class CodexConfigFile
    {
        private const string Header = "[model_providers.codexzh] # Managed by Codex Zh";
        private const string Conflict = "无法安全合并此配置。请检查 config.toml 中的 model、model_provider 和 codexzh 服务商。";
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        public static string ResolvePath()
        {
            var home = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (String.IsNullOrWhiteSpace(home))
                home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            if (!Regex.IsMatch(home, @"\A[A-Za-z]:[\\/]"))
                throw new InvalidDataException("CODEX_HOME 必须是本机绝对路径。");
            return Path.Combine(Path.GetFullPath(home), "config.toml");
        }

        // Write a new, private file in the same directory. File.Replace creates a
        // byte-for-byte backup of the previous file as part of the replacement.
        public static string Write(string path, CodexImport input)
        {
            var directory = Path.GetDirectoryName(path);
            for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("配置目录含符号链接，请检查 CODEX_HOME。");
            Directory.CreateDirectory(directory);
            byte[] original = null;
            if (File.Exists(path))
            {
                var info = new FileInfo(path);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > 4 * 1024 * 1024)
                    throw new InvalidDataException("配置文件过大或为符号链接，无法自动导入。");
                original = File.ReadAllBytes(path);
            }
            var text = original == null ? "" : Utf8.GetString(original);
            var updated = Utf8.GetBytes(Merge(text, input));
            if (original != null && updated.SequenceEqual(original)) return null;
            var suffix = ".codexzh-" + Guid.NewGuid().ToString("N");
            var temp = path + suffix + ".tmp";
            var backup = path + suffix + ".bak";
            var acl = new FileSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User,
                FileSystemRights.FullControl, AccessControlType.Allow));
            var stream = new FileStream(temp, FileMode.CreateNew, FileSystemRights.FullControl,
                FileShare.None, 4096, FileOptions.None, acl);
            try
            {
                using (stream) { stream.Write(updated, 0, updated.Length); stream.Flush(true); }
                if (original == null) { File.Move(temp, path); return null; }
                if (!original.SequenceEqual(File.ReadAllBytes(path)))
                    throw new InvalidDataException("配置已被其他程序修改，请重新导入。");
                File.Replace(temp, path, backup);
                return backup;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private static string Quote(string text)
        {
            return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        }

        public static string Merge(string text, CodexImport input)
        {
            var bom = text.StartsWith("\uFEFF", StringComparison.Ordinal) ? "\uFEFF" : "";
            var nl = text.Contains("\r\n") ? "\r\n" : "\n";
            var lines = text.Substring(bom.Length).Replace("\r\n", "\n").Split('\n').ToList();
            var root = new Dictionary<string, string> {
                { "model_provider", Quote("codexzh") }, { "model", Quote(input.Model) }
            };
            var provider = new Dictionary<string, string> {
                { "name", Quote(input.Name) }, { "base_url", Quote(input.Endpoint) },
                { "wire_api", Quote("responses") }, { "requires_openai_auth", "false" },
                { "experimental_bearer_token", Quote(input.ApiKey) },
                { "supports_websockets", input.WebSocket ? "true" : "false" }
            };
            var remaining = new HashSet<string>(provider.Keys);
            bool top = true, managed = false, found = false, providers = false;
            var scan = new TomlLines();
            for (int i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                var statement = scan.AtBoundary;
                var end = scan.Read(line);
                var code = line.Substring(0, end).Trim();
                if (!statement || code.Length == 0) continue;
                if (code[0] == '[')
                {
                    if (!scan.AtBoundary || !code.EndsWith("]", StringComparison.Ordinal))
                        throw new InvalidDataException(Conflict);
                    top = false;
                    var table = code.Trim('[', ']').Trim();
                    providers = IsKey(table, "model_providers");
                    managed = line.Trim() == Header;
                    if (managed)
                    {
                        if (found) throw new InvalidDataException(Conflict);
                        found = true;
                    }
                    else if (Regex.IsMatch(table, @"^['""]?(?:model|model_provider)['""]?(?:\s*\.|$)") ||
                        Regex.IsMatch(table, @"^['""]?model_providers['""]?\s*\.\s*['""]?codexzh['""]?(?:\s*\.|$)") ||
                        (table.Contains("\\") && (table.StartsWith("\"", StringComparison.Ordinal) ||
                            Regex.IsMatch(table, @"^['""]?model_providers['""]?\s*\."))))
                        throw new InvalidDataException(Conflict);
                    continue;
                }
                if (!top && !managed && !providers) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0 || eq >= end) throw new InvalidDataException(Conflict);
                var key = line.Substring(0, eq).Trim();
                if (key.Contains("\\") || (top && Regex.IsMatch(key, @"^['""]?model_providers['""]?(?:\s*\.|$)")) ||
                    (top && Regex.IsMatch(key, @"^['""]?(?:model|model_provider)['""]?\s*\.")) ||
                    (providers && Regex.IsMatch(key, @"^['""]?codexzh['""]?(?:\s*\.|$)")))
                    throw new InvalidDataException(Conflict);
                if (managed)
                {
                    if (!remaining.Remove(key)) throw new InvalidDataException(Conflict);
                    lines[i] = ReplaceValue(line, eq, end, provider[key], scan.AtBoundary);
                }
                else if (top && (IsKey(key, "model") || IsKey(key, "model_provider")))
                {
                    key = key.Trim('"', '\'');
                    string value;
                    if (!root.TryGetValue(key, out value)) throw new InvalidDataException(Conflict);
                    lines[i] = ReplaceValue(line, eq, end, value, scan.AtBoundary);
                    root.Remove(key);
                }
            }
            if (!scan.AtBoundary || (found && remaining.Count != 0)) throw new InvalidDataException(Conflict);
            lines.InsertRange(0, root.Select(pair => pair.Key + " = " + pair.Value));
            if (!found)
            {
                if (lines[lines.Count - 1].Length != 0) lines.Add("");
                lines.Add(Header);
                lines.AddRange(provider.Select(pair => pair.Key + " = " + pair.Value));
                lines.Add("");
            }
            return bom + String.Join(nl, lines);
        }

        private static bool IsKey(string key, string name)
        {
            return key == name || key == "\"" + name + "\"" || key == "'" + name + "'";
        }

        private static string ReplaceValue(string line, int eq, int end, string value, bool complete)
        {
            var old = line.Substring(eq + 1, end - eq - 1).Trim();
            if (!complete || old.Length == 0 || (old[0] != '"' && old[0] != '\'' && old != "true" && old != "false"))
                throw new InvalidDataException(Conflict);
            int start = line.IndexOf(old, eq + 1, StringComparison.Ordinal);
            return line.Substring(0, start) + value + line.Substring(start + old.Length);
        }

        // Only locate statement boundaries. Never reserialize unrelated TOML,
        // including arrays, nested tables and strings containing fake headers.
        private sealed class TomlLines
        {
            private char multiline;
            private readonly Stack<char> closers = new Stack<char>();
            public bool AtBoundary { get { return multiline == 0 && closers.Count == 0; } }

            public int Read(string line)
            {
                char quote = multiline;
                for (int i = 0; i < line.Length; i++)
                {
                    var c = line[i];
                    if (quote != 0)
                    {
                        if (quote == '"' && c == '\\') { i++; continue; }
                        if (c != quote) continue;
                        if (multiline != 0)
                        {
                            if (i + 2 >= line.Length || line[i+1] != c || line[i+2] != c) continue;
                            i += 2;
                            while (i + 1 < line.Length && line[i+1] == c) i++;
                            multiline = '\0';
                        }
                        quote = '\0';
                    }
                    else if (c == '#') return i;
                    else if (c == '\'' || c == '"')
                    {
                        quote = c;
                        if (i + 2 < line.Length && line[i+1] == c && line[i+2] == c)
                        { multiline = c; i += 2; }
                    }
                    else if (c == '[' || c == '{') closers.Push(c == '[' ? ']' : '}');
                    else if ((c == ']' || c == '}') && (closers.Count == 0 || closers.Pop() != c))
                        throw new InvalidDataException(Conflict);
                }
                if (quote != multiline) throw new InvalidDataException(Conflict);
                return line.Length;
            }
        }
    }
}
