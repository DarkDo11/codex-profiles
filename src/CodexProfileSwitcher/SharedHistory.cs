using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CodexProfileSwitcher
{
    internal sealed class SharedHistory
    {
        internal const string Provider = "cps";
        private const string StateFile = "state_5.sqlite", ItemsFile = "thread_history_1.sqlite";
        private readonly ProfileStore store;
        internal string Root { get { return Path.Combine(store.RootDirectory, "history"); } }
        internal bool Enabled { get { return File.Exists(Path.Combine(Root, "enabled")); } }
        internal SharedHistory(ProfileStore store) { this.store = store; }

        internal void Enable() { Enable(false); }

        internal void Enable(bool includeDefault)
        {
            ApiProfileEdits.Locked(store.RootDirectory, delegate
            {
                Directory.CreateDirectory(Root);
                List<Profile> profiles = store.Load().Concat(store.LoadHidden()).ToList();
                List<string> homes = profiles.Select(p => p.CodeXHome).ToList();
                // Import the previous default history, but leave its settings and login alone.
                string defaultHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
                if (includeDefault && Directory.Exists(defaultHome) && !homes.Contains(defaultHome, StringComparer.OrdinalIgnoreCase)) homes.Add(defaultHome);
                List<Import> imports = new List<Import>();
                foreach (string home in homes)
                {
                    string state = Path.Combine(home, StateFile);
                    if (!File.Exists(state)) continue;
                    string key = CodexConfigWriter.EndpointBinding(Path.GetFullPath(home).ToUpperInvariant());
                    string stamp = FileStamp(state) + FileStamp(Path.Combine(home, ItemsFile));
                    string stampPath = Path.Combine(Root, "imports", key + ".txt");
                    if (File.Exists(stampPath) && File.ReadAllText(stampPath) == stamp) continue;
                    string backup = Path.Combine(Root, "backups", key, Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(backup);
                    HistoryDatabase.Snapshot(state, Path.Combine(backup, StateFile));
                    string items = Path.Combine(home, ItemsFile);
                    if (File.Exists(items)) HistoryDatabase.Snapshot(items, Path.Combine(backup, ItemsFile));
                    imports.Add(new Import { Backup = backup, Stamp = stamp, StampPath = stampPath });
                }
                foreach (string file in new[] { StateFile, ItemsFile })
                {
                    if (File.Exists(Path.Combine(Root, file))) continue;
                    string seed = imports.Select(i => Path.Combine(i.Backup, file)).Where(File.Exists)
                        .OrderByDescending(path => SchemaVersion(path)).FirstOrDefault();
                    if (seed != null) HistoryDatabase.Snapshot(seed, Path.Combine(Root, file));
                }
                foreach (Import import in imports)
                {
                    Merge(import.Backup);
                    Directory.CreateDirectory(Path.GetDirectoryName(import.StampPath));
                    CodexConfigWriter.WriteAtomically(import.StampPath, import.Stamp);
                }
                foreach (Profile profile in profiles) Configure(profile);
                if (!Enabled) CodexConfigWriter.WriteAtomically(Path.Combine(Root, "enabled"), "1");
                return true;
            });
        }

        private static long SchemaVersion(string path)
        {
            using (HistoryDatabase db = new HistoryDatabase(path, true))
                return Int64.Parse(db.Query("SELECT COALESCE(MAX(version),0) FROM _sqlx_migrations")[0][0]);
        }

        private static string FileStamp(string path)
        {
            StringBuilder stamp = new StringBuilder();
            foreach (string suffix in new[] { "", "-wal" })
            {
                FileInfo file = new FileInfo(path + suffix);
                stamp.Append(file.Exists ? file.Length + ":" + file.LastWriteTimeUtc.Ticks : "absent").Append(';');
            }
            return stamp.ToString();
        }

        private void Merge(string backup)
        {
            using (HistoryDatabase db = new HistoryDatabase(Path.Combine(Root, StateFile), false))
            {
                db.Execute("ATTACH " + HistoryDatabase.Literal(Path.Combine(backup, StateFile)) + " AS source");
                bool items = File.Exists(Path.Combine(backup, ItemsFile));
                if (items)
                {
                    db.Execute("ATTACH " + HistoryDatabase.Literal(Path.Combine(Root, ItemsFile)) + " AS history");
                    db.Execute("ATTACH " + HistoryDatabase.Literal(Path.Combine(backup, ItemsFile)) + " AS source_history");
                }
                db.Execute("BEGIN IMMEDIATE");
                try
                {
                    db.Execute("CREATE TEMP TABLE importing (id TEXT PRIMARY KEY, rollout_path TEXT NOT NULL)");
                    List<string[]> rows = db.Query("SELECT s.id,s.rollout_path,s.history_mode FROM source.threads s LEFT JOIN main.threads d ON d.id=s.id " +
                        "WHERE d.id IS NULL OR COALESCE(s.updated_at_ms,s.updated_at*1000)>COALESCE(d.updated_at_ms,d.updated_at*1000) " +
                        "OR (COALESCE(s.updated_at_ms,s.updated_at*1000)=COALESCE(d.updated_at_ms,d.updated_at*1000) AND d.rollout_path=s.rollout_path)");
                    foreach (string[] row in rows)
                    {
                        Guid id;
                        // A Framework WinExe uses legacy path handling, unlike the
                        // PowerShell host. Codex commonly persists extended paths.
                        row[1] = FileSystemPath(row[1]);
                        if (!Guid.TryParse(row[0], out id) || !File.Exists(row[1]))
                            throw new IOException("Не найден журнал сохранённого чата. Общая история не изменена; исходные базы сохранены.");
                        string rollout = CopyRollout(row[1], id.ToString("D"));
                        db.Execute("INSERT INTO importing VALUES(" + HistoryDatabase.Literal(row[0]) + "," + HistoryDatabase.Literal(rollout) + ")");
                    }
                    foreach (string table in new[] { "thread_sections", "projects", "project_roots" })
                        CopyTable(db, "main", "source", table, null, false);
                    // REPLACE would cascade-delete related history. An UPSERT updates the
                    // winning metadata while preserving existing references and UUIDs.
                    List<string> columns = Columns(db, "source", "threads");
                    CheckColumns(db, "main", "threads", columns);
                    string names = String.Join(",", columns.Select(HistoryDatabase.Identifier));
                    string values = String.Join(",", columns.Select(c => c == "model_provider" ? HistoryDatabase.Literal(Provider) :
                        c == "rollout_path" ? "i.rollout_path" : "s." + HistoryDatabase.Identifier(c)));
                    string updates = String.Join(",", columns.Where(c => c != "id").Select(c => HistoryDatabase.Identifier(c) + "=excluded." + HistoryDatabase.Identifier(c)));
                    db.Execute("INSERT INTO main.threads (" + names + ") SELECT " + values + " FROM source.threads s JOIN importing i ON i.id=s.id WHERE 1 ON CONFLICT(id) DO UPDATE SET " + updates);
                    foreach (string[] table in db.Query("SELECT name FROM source.sqlite_master WHERE type='table' AND (name LIKE 'thread_%' OR name='session_model_ids')"))
                    {
                        List<string> fields = Columns(db, "source", table[0]);
                        string relation = fields.Contains("thread_id") ? "thread_id" : fields.Contains("session_id") ? "session_id" : null;
                        if (relation != null) CopyTable(db, "main", "source", table[0], relation, true);
                    }
                    if (items)
                        foreach (string[] table in db.Query("SELECT name FROM source_history.sqlite_master WHERE type='table' AND name LIKE 'thread_%'"))
                            CopyTable(db, "history", "source_history", table[0], "thread_id", true);
                    db.Execute("COMMIT");
                }
                catch { db.Execute("ROLLBACK"); throw; }
            }
        }

        internal static string FileSystemPath(string path)
        {
            if (path != null && path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + path.Substring(8);
            if (path != null && path.StartsWith(@"\\?\", StringComparison.Ordinal)) return path.Substring(4);
            return path;
        }

        private static List<string> Columns(HistoryDatabase db, string schema, string table)
        {
            return db.Query("PRAGMA " + schema + ".table_info(" + HistoryDatabase.Identifier(table) + ")").Select(r => r[1]).ToList();
        }

        private static void CheckColumns(HistoryDatabase db, string schema, string table, List<string> fields)
        {
            List<string> target = Columns(db, schema, table);
            if (fields.Any(f => !target.Contains(f)))
                throw new IOException("Версии баз истории различаются. Обновите Codex в обоих профилях. Исходные данные сохранены.");
        }

        private static void CopyTable(HistoryDatabase db, string destination, string source, string table, string relation, bool replace)
        {
            List<string> columns = Columns(db, source, table);
            if (columns.Count == 0) return;
            CheckColumns(db, destination, table, columns);
            string names = String.Join(",", columns.Select(HistoryDatabase.Identifier));
            string filter = relation == null ? "" : " WHERE " + HistoryDatabase.Identifier(relation) + " IN (SELECT id FROM importing)";
            if (replace) db.Execute("DELETE FROM " + destination + "." + HistoryDatabase.Identifier(table) + filter);
            db.Execute("INSERT OR IGNORE INTO " + destination + "." + HistoryDatabase.Identifier(table) + " (" + names + ") SELECT " + names + " FROM " + source + "." + HistoryDatabase.Identifier(table) + filter);
        }

        private string CopyRollout(string original, string id)
        {
            string directory = Path.Combine(Root, "sessions", id, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            // Paginated Codex histories resolve their session ID from this filename.
            string target = Path.Combine(directory, Path.GetFileName(original));
            using (FileStream input = new FileStream(original, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (FileStream output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                long length = input.Length;
                List<byte> header = new List<byte>();
                int b;
                while ((b = input.ReadByte()) >= 0)
                {
                    if (b == 10) break;
                    header.Add((byte)b);
                    if (header.Count > 8 * 1024 * 1024) throw new IOException("Слишком большой заголовок чата. Исходная история сохранена.");
                }
                string first = Encoding.UTF8.GetString(header.ToArray());
                Match provider = Regex.Match(first, "\"model_provider\"[ \\t]*:[ \\t]*(\"(?:[^\"\\\\]|\\\\.)*\")");
                if (!provider.Success) throw new IOException("Codex не указал провайдера в журнале чата. Исходная история сохранена.");
                Group value = provider.Groups[1];
                string next = first.Remove(value.Index, value.Length).Insert(value.Index, "\"" + Provider + "\"");
                int padding = header.Count - Encoding.UTF8.GetByteCount(next);
                if (padding < 0) throw new IOException("Формат провайдера чата не поддерживается. Исходная история сохранена.");
                byte[] bytes = Encoding.UTF8.GetBytes(next + new string(' ', padding) + "\n");
                output.Write(bytes, 0, bytes.Length);
                // Keep all subsequent byte offsets, turn records, tool output and attachments.
                byte[] buffer = new byte[65536];
                long remaining = length - input.Position;
                while (remaining > 0)
                {
                    int read = input.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length));
                    if (read == 0) throw new IOException("Журнал чата изменился при чтении. Повторите переключение.");
                    output.Write(buffer, 0, read); remaining -= read;
                }
                output.Flush(true);
            }
            return target;
        }

        internal void Configure(Profile profile)
        {
            Directory.CreateDirectory(profile.CodeXHome);
            string path = Path.Combine(profile.CodeXHome, "config.toml");
            string current = File.Exists(path) ? File.ReadAllText(path) : "";
            string next = Regex.Replace(current, "(?ms)^# BEGIN CODEX PROFILES HISTORY\\r?\\n.*?^# END CODEX PROFILES HISTORY\\r?\\n?", "");
            next = SetTop(next, "sqlite_home", CodexConfigWriter.EncodeTomlString(Root));
            next = SetTop(next, "model_provider", "\"" + Provider + "\"");
            if (Regex.IsMatch(next, @"(?m)^\s*\[model_providers\.cps(?:\]|\.)"))
                throw new InvalidOperationException("Профиль уже содержит ручную настройку cps. Общая история не применилась; исходные настройки сохранены.");
            if (profile.Kind == "API")
            {
                string helper = Path.Combine(store.RootDirectory, "app", "CodexProfileSwitcher.exe");
                next = next.TrimEnd() + "\n\n# BEGIN CODEX PROFILES HISTORY\n[model_providers.cps]\nname = " + CodexConfigWriter.EncodeTomlString(profile.ProviderName ?? profile.Name) +
                    "\nbase_url = " + CodexConfigWriter.EncodeTomlString(profile.BaseUrl) + "\nwire_api = \"responses\"\n[model_providers.cps.auth]\ncommand = " + CodexConfigWriter.EncodeTomlString(helper) +
                    "\nargs = [\"token\", " + CodexConfigWriter.EncodeTomlString(profile.Id) + (profile.RequiresBoundApiToken ? ", " + CodexConfigWriter.EncodeTomlString(CodexConfigWriter.EndpointBinding(profile.BaseUrl)) : "") +
                    "]\ntimeout_ms = 5000\nrefresh_interval_ms = 300000\n# END CODEX PROFILES HISTORY\n";
            }
            else next = next.TrimEnd() + "\n\n# BEGIN CODEX PROFILES HISTORY\n[model_providers.cps]\nname = \"OpenAI\"\nwire_api = \"responses\"\nrequires_openai_auth = true\n# END CODEX PROFILES HISTORY\n";
            if (next == current)
            {
                WriteMarker(profile.CodeXHome);
                return;
            }
            if (File.Exists(path))
            {
                string backup = Path.Combine(Root, "backups", profile.Id, "config-before-shared-history.toml");
                Directory.CreateDirectory(Path.GetDirectoryName(backup));
                if (!File.Exists(backup)) CodexConfigWriter.WriteAtomically(backup, current);
            }
            CodexConfigWriter.WriteAtomically(path, next);
            WriteMarker(profile.CodeXHome);
        }

        private void WriteMarker(string home)
        {
            if (ForHome(home) != Root) CodexConfigWriter.WriteAtomically(Path.Combine(home, ".shared-history"), Root);
        }

        internal static string ForHome(string home)
        {
            string marker = Path.Combine(home, ".shared-history");
            return File.Exists(marker) ? File.ReadAllText(marker).Trim() : null;
        }

        internal static bool Same(Profile left, Profile right)
        {
            string first = ForHome(left.CodeXHome), second = ForHome(right.CodeXHome);
            return first != null && second != null && String.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        }

        // Keep absolute rollout/attachment references valid even after removing an
        // account's credentials. The retained directories contain no auth/config.
        internal List<string> RetainFiles(Profile profile)
        {
            List<string> retained = new List<string>();
            if (!Enabled) return retained;
            string archive = Path.Combine(Root, "retained", profile.Id, Guid.NewGuid().ToString("N"));
            foreach (string name in new[] { "sessions", "archived_sessions", "attachments" })
            {
                string source = Path.Combine(profile.CodeXHome, name);
                if (!Directory.Exists(source)) continue;
                string target = Path.Combine(archive, name);
                CopyDirectory(source, target);
                retained.Add(target);
            }
            return retained;
        }

        private static void CopyDirectory(string source, string destination)
        {
            if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Папка истории содержит неизвестную ссылку. Данные профиля не удалены.");
            Directory.CreateDirectory(destination);
            foreach (string file in Directory.GetFiles(source))
            {
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Файл истории содержит неизвестную ссылку. Данные профиля не удалены.");
                using (FileStream input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (FileStream output = new FileStream(Path.Combine(destination, Path.GetFileName(file)), FileMode.CreateNew, FileAccess.Write))
                { input.CopyTo(output); output.Flush(true); }
            }
            foreach (string directory in Directory.GetDirectories(source)) CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }

        private static string SetTop(string content, string key, string value)
        {
            Match section = Regex.Match(content, @"(?m)^\s*\[");
            int end = section.Success ? section.Index : content.Length;
            string top = content.Substring(0, end);
            string pattern = @"(?m)^[ \t]*" + Regex.Escape(key) + @"[ \t]*=[^\r\n]*";
            string assignment = key + " = " + value;
            return (Regex.IsMatch(top, pattern) ? Regex.Replace(top, pattern, assignment.Replace("$", "$$")) : assignment + "\n" + top) + content.Substring(end);
        }

        private sealed class Import { internal string Backup, Stamp, StampPath; }
    }
}
