using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace CodexProfileSwitcher
{
    internal sealed class SavedChat
    {
        internal Profile Source { get; set; }
        internal string Id { get; set; }
        internal string Title { get; set; }
        internal string Folder { get; set; }
        internal string Rollout { get; set; }
        internal string HistoryMode { get; set; }
        internal long UpdatedAt { get; set; }

        internal bool IsLegacy { get { return HistoryMode == "legacy"; } }
    }

    internal sealed class ChatHistory
    {
        private readonly string executable;

        internal ChatHistory(string executable)
        {
            this.executable = executable;
        }

        internal List<SavedChat> List(Profile source)
        {
            List<SavedChat> chats = new List<SavedChat>();
            using (CodexAppServer server = new CodexAppServer(executable, source.CodeXHome))
            {
                string cursor = null;
                HashSet<string> cursors = new HashSet<string>(StringComparer.Ordinal);
                do
                {
                    IDictionary<string, object> page = server.Request("thread/list", new
                    {
                        cursor = cursor,
                        limit = 100,
                        sortKey = "updated_at",
                        modelProviders = new string[0],
                        currentAccountOnly = false,
                        useStateDbOnly = SharedHistory.ForHome(source.CodeXHome) != null
                    });
                    foreach (IDictionary<string, object> row in Rows(page, "data"))
                    {
                        Guid id;
                        if (!Guid.TryParse(Field(row, "id"), out id)) continue;
                        string title = Field(row, "name");
                        if (String.IsNullOrWhiteSpace(title)) title = Field(row, "preview");
                        long updated;
                        Int64.TryParse(Convert.ToString(CodexAppServer.Value(row, "updatedAt"), CultureInfo.InvariantCulture), out updated);
                        chats.Add(new SavedChat
                        {
                            Source = source,
                            Id = id.ToString("D"),
                            Title = DisplayTitle(title),
                            Folder = Field(row, "cwd"),
                            Rollout = Field(row, "path"),
                            HistoryMode = Field(row, "historyMode"),
                            UpdatedAt = updated
                        });
                    }
                    cursor = Field(page, "nextCursor");
                } while (!String.IsNullOrEmpty(cursor) && cursors.Add(cursor));
            }
            return chats;
        }

        internal static bool SameHome(Profile left, Profile right)
        {
            return String.Equals(Path.GetFullPath(left.CodeXHome).TrimEnd('\\', '/'),
                Path.GetFullPath(right.CodeXHome).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        internal string Continue(SavedChat chat, Profile destination)
        {
            if (SameHome(chat.Source, destination) || SharedHistory.Same(chat.Source, destination)) return chat.Id;
            if (!chat.IsLegacy && chat.HistoryMode != "paginated")
                throw new InvalidOperationException("Эта версия Codex не сообщила формат истории. Откройте чат в исходном профиле.");

            string scratch = null;
            try
            {
                string rollout = chat.Rollout;
                if (!chat.IsLegacy)
                {
                    scratch = Path.Combine(Path.GetTempPath(), "codex-profile-history-" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(scratch);
                    rollout = WriteTextHistory(chat, scratch);
                }
                else if (String.IsNullOrWhiteSpace(rollout) || !Path.IsPathRooted(rollout))
                {
                    throw new InvalidOperationException("Codex не сообщил путь сохранённого чата. Обновите список истории.");
                }

                using (CodexAppServer server = new CodexAppServer(executable, destination.CodeXHome, true))
                {
                    IDictionary<string, object> response = server.Request("thread/fork", new
                    {
                        threadId = chat.Id,
                        path = rollout,
                        excludeTurns = true
                    });
                    IDictionary<string, object> fork = CodexAppServer.Value(response, "thread") as IDictionary<string, object>;
                    Guid forkId;
                    if (!Guid.TryParse(Field(fork, "id"), out forkId) || String.IsNullOrEmpty(Field(fork, "path")))
                        throw new IOException("Codex did not return a saved fork.");

                    string id = forkId.ToString("D");
                    if (!chat.IsLegacy)
                    {
                        try { server.Request("thread/name/set", new { threadId = id, name = chat.Title }); }
                        catch (CodexAppServerException) { }
                        catch (TimeoutException) { }
                    }
                    return id;
                }
            }
            finally
            {
                if (scratch != null)
                {
                    foreach (string file in Directory.GetFiles(scratch)) File.Delete(file);
                    Directory.Delete(scratch);
                }
            }
        }

        private string WriteTextHistory(SavedChat chat, string scratch)
        {
            // The installed server's native fork for paginated histories requires access
            // to the source home's thread store. Export just its visible messages for a
            // portable legacy fork, using the same record types as Codex's session importer.
            DateTime stamp = DateTime.UtcNow;
            string rollover = stamp.ToString("yyyy-MM-dd'T'HH-mm-ss", CultureInfo.InvariantCulture);
            string path = Path.Combine(scratch, "rollout-" + rollover + "-" + chat.Id + ".jsonl");
            string timestamp = stamp.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            string cwd = Directory.Exists(chat.Folder) ? chat.Folder : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            bool exportedUserMessage = false;
            JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
            using (CodexAppServer server = new CodexAppServer(executable, chat.Source.CodeXHome))
            using (StreamWriter writer = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                WriteLine(json, writer, timestamp, "session_meta", new
                {
                    session_id = chat.Id,
                    id = chat.Id,
                    timestamp = timestamp,
                    cwd = cwd,
                    originator = "codex_profiles",
                    cli_version = "0.173.0",
                    source = "cli"
                });
                string cursor = null;
                HashSet<string> cursors = new HashSet<string>(StringComparer.Ordinal);
                do
                {
                    IDictionary<string, object> page = server.Request("thread/turns/list", new
                    {
                        threadId = chat.Id,
                        cursor = cursor,
                        limit = 3,
                        sortDirection = "asc",
                        itemsView = "full"
                    });
                    foreach (IDictionary<string, object> turn in Rows(page, "data"))
                        exportedUserMessage = WriteTurn(json, writer, timestamp, turn) || exportedUserMessage;
                    cursor = Field(page, "nextCursor");
                    if (!String.IsNullOrEmpty(cursor) && !cursors.Add(cursor))
                        throw new IOException("Codex repeated a history cursor.");
                } while (!String.IsNullOrEmpty(cursor));
            }
            if (!exportedUserMessage)
                throw new InvalidOperationException("В сохранённой истории нет текстовых сообщений пользователя для переноса.");
            return path;
        }

        private static bool WriteTurn(JavaScriptSerializer json, StreamWriter writer, string timestamp, IDictionary<string, object> turn)
        {
            // Archived and in-progress state stays in the source profile.
            if (Field(turn, "status") == "inProgress") return false;
            string turnId = Field(turn, "id");
            if (String.IsNullOrEmpty(turnId)) return false;
            bool started = false;
            foreach (IDictionary<string, object> item in Rows(turn, "items"))
            {
                string kind = Field(item, "type");
                if (kind != "userMessage" && kind != "agentMessage") continue;
                bool user = kind == "userMessage";
                string message = user
                    ? String.Join("\n", Rows(item, "content").Where(part => Field(part, "type") == "text").Select(part => Field(part, "text")))
                    : Field(item, "text");
                if (String.IsNullOrWhiteSpace(message) || (!started && !user)) continue;
                if (!started)
                {
                    WriteLine(json, writer, timestamp, "event_msg", new { type = "task_started", turn_id = turnId, model_context_window = (int?)null });
                    started = true;
                }
                if (user)
                    WriteLine(json, writer, timestamp, "event_msg", new { type = "user_message", message = message, text_elements = new object[0], local_images = new string[0] });
                else
                    WriteLine(json, writer, timestamp, "event_msg", new { type = "agent_message", message = message });
                WriteLine(json, writer, timestamp, "response_item", new
                {
                    type = "message",
                    role = user ? "user" : "assistant",
                    content = new[] { new { type = user ? "input_text" : "output_text", text = message } }
                });
            }
            if (started) WriteLine(json, writer, timestamp, "event_msg", new { type = "task_complete", turn_id = turnId });
            return started;
        }

        private static void WriteLine(JavaScriptSerializer json, StreamWriter writer, string timestamp, string type, object payload)
        {
            writer.WriteLine(json.Serialize(new { timestamp = timestamp, type = type, payload = payload }));
        }

        private static IEnumerable<IDictionary<string, object>> Rows(IDictionary<string, object> container, string name)
        {
            object[] items = CodexAppServer.Value(container, name) as object[];
            return (items ?? new object[0]).OfType<IDictionary<string, object>>();
        }

        private static string Field(IDictionary<string, object> dictionary, string name)
        {
            return CodexAppServer.Value(dictionary, name) as string;
        }

        private static string DisplayTitle(string title)
        {
            if (String.IsNullOrWhiteSpace(title)) return "Чат без названия";
            string line = title.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            return line.Length > 120 ? line.Substring(0, 120) + "…" : line;
        }
    }
}
