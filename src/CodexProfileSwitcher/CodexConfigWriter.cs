using System;
using System.IO;
using System.Text;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace CodexProfileSwitcher
{
    public sealed class CodexConfigWriter
    {
        public string WriteApiProfile(Profile profile, string helperPath)
        {
            string config = BuildApiProfile(profile, helperPath);
            Directory.CreateDirectory(profile.CodeXHome);
            string path = Path.Combine(profile.CodeXHome, "config.toml");
            WriteAtomically(path, config);
            return path;
        }

        private static string BuildApiProfile(Profile profile, string helperPath)
        {
            Guid id;
            if (profile == null || !String.Equals(profile.Kind, "API", StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParse(profile.Id, out id) || String.IsNullOrWhiteSpace(profile.CodeXHome) ||
                profile.IsExternalHome || String.IsNullOrWhiteSpace(helperPath) ||
                String.IsNullOrWhiteSpace(profile.BaseUrl) || String.IsNullOrWhiteSpace(profile.Model))
                throw new ArgumentException("A managed API profile and token helper are required.");
            string providerId = "profile_" + id.ToString("N");
            return "model = " + EncodeTomlString(profile.Model) + "\n" +
                "model_provider = " + EncodeTomlString(providerId) + "\n\n" +
                "[model_providers." + providerId + "]\n" +
                "name = " + EncodeTomlString(profile.ProviderName ?? profile.Name) + "\n" +
                "base_url = " + EncodeTomlString(profile.BaseUrl) + "\n" +
                "wire_api = \"responses\"\n\n" +
                "[model_providers." + providerId + ".auth]\n" +
                "command = " + EncodeTomlString(Path.GetFullPath(helperPath)) + "\n" +
                "args = [\"token\", " + EncodeTomlString(id.ToString("D"))
                    + (profile.RequiresBoundApiToken ? ", " + EncodeTomlString(EndpointBinding(profile.BaseUrl)) : "") + "]\n" +
                "timeout_ms = 5000\nrefresh_interval_ms = 300000\n";
        }

        internal static string EndpointBinding(string url)
        {
            using (SHA256 hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(url))).Replace("-", "");
        }

        internal string PrepareApiEdit(Profile previous, Profile updated, string helperPath)
        {
            string path = Path.Combine(previous.CodeXHome, "config.toml");
            string next = BuildApiProfile(updated, helperPath);
            if (!File.Exists(path)) return next;

            string current = File.ReadAllText(path);
            string[] oldLines = BuildApiProfile(previous, helperPath).Split('\n');
            string[] newLines = next.Split('\n');
            string provider = oldLines[3];
            string auth = oldLines[8];
            int providerStart = Locate(current, provider, 0).Index;
            int authStart = Locate(current, auth, providerStart).Index;
            int providerEnd = NextSection(current, providerStart + provider.Length);
            int authEnd = NextSection(current, authStart + auth.Length);
            int topEnd = NextSection(current, 0);
            string authSection = ReplaceLine(current.Substring(authStart, authEnd - authStart), oldLines[10], newLines[10]);
            string providerSection = ReplaceStringAssignment(current.Substring(providerStart, providerEnd - providerStart), "name", updated.ProviderName);
            providerSection = ReplaceStringAssignment(providerSection, "base_url", updated.BaseUrl);
            string top = ReplaceStringAssignment(current.Substring(0, topEnd), "model", updated.Model);
            return top + current.Substring(topEnd, providerStart - topEnd) + providerSection +
                current.Substring(providerEnd, authStart - providerEnd) + authSection + current.Substring(authEnd);
        }

        private static Match Locate(string content, string line, int start)
        {
            Regex pattern = new Regex("(?m)^" + Regex.Escape(line) + "\\r?$");
            Match match = pattern.Match(content, start);
            if (!match.Success || match.NextMatch().Success)
                throw new InvalidOperationException("Строки провайдера в config.toml изменены вручную. Восстановите настройки этого профиля в файле и повторите редактирование.");
            return match;
        }

        private static int NextSection(string content, int start)
        {
            Match section = new Regex(@"(?m)^[ \t]*\[").Match(content, start);
            return section.Success ? section.Index : content.Length;
        }

        private static string ReplaceLine(string content, string oldLine, string newLine)
        {
            if (oldLine == newLine) return content;
            Match match = new Regex("(?m)^" + Regex.Escape(oldLine) + "\\r?$").Match(content);
            if (!match.Success)
            {
                Locate(content, newLine, 0);
                return content;
            }
            if (match.NextMatch().Success)
                throw new InvalidOperationException("В config.toml найдены повторяющиеся настройки API-профиля.");
            return content.Remove(match.Index, oldLine.Length).Insert(match.Index, newLine);
        }

        private static string ReplaceStringAssignment(string content, string name, string value)
        {
            string key = "(?m)^[ \t]*" + Regex.Escape(name) + "[ \t]*=[ \t]*";
            Match assignment = new Regex(key + "([^\r\n]*)").Match(content);
            if (!assignment.Success || assignment.NextMatch().Success)
                throw new InvalidOperationException("Не удалось однозначно найти настройку «" + name + "» в config.toml.");
            Group current = assignment.Groups[1];
            Match singleLine = Regex.Match(current.Value, @"^(""(?:[^""\\]|\\.)*""|'[^']*')[ \t]*(?:#.*)?$");
            if (!singleLine.Success)
                throw new InvalidOperationException("Настройку «" + name + "» в config.toml нужно записать в одной строке.");
            return content.Remove(current.Index, singleLine.Groups[1].Length).Insert(current.Index, EncodeTomlString(value));
        }

        internal static void WriteAtomically(string path, string content)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (FileStream stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = Encoding.UTF8.GetBytes(content);
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        public static string EncodeTomlString(string value)
        {
            if (value == null) throw new ArgumentNullException("value");
            StringBuilder result = new StringBuilder("\"");
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': result.Append("\\\""); break;
                    case '\\': result.Append("\\\\"); break;
                    case '\b': result.Append("\\b"); break;
                    case '\t': result.Append("\\t"); break;
                    case '\n': result.Append("\\n"); break;
                    case '\f': result.Append("\\f"); break;
                    case '\r': result.Append("\\r"); break;
                    default:
                        if (c < 0x20 || c == 0x7f) result.Append("\\u" + ((int)c).ToString("X4"));
                        else result.Append(c);
                        break;
                }
            }
            return result.Append('"').ToString();
        }
    }
}
