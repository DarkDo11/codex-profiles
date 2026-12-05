using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodexProfileSwitcher
{
    public interface IVsCodeExtensionRestarter
    {
        Task<LaunchResult> RestartAsync(Profile profile, string executable, string storageRoot);
    }

    internal sealed class VsCodeExtensionRestarter : IVsCodeExtensionRestarter
    {
        private const string BridgeVersion = "1.0.1";
        private static readonly SemaphoreSlim Installation = new SemaphoreSlim(1);
        private readonly IProcessRunner runner;
        internal VsCodeExtensionRestarter(IProcessRunner runner) { this.runner = runner; }
        private static readonly DateTime Epoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        public async Task<LaunchResult> RestartAsync(Profile profile, string executable, string storageRoot)
        {
            string requestPath = null, replyPath = null;
            try
            {
                await Installation.WaitAsync().ConfigureAwait(false);
                try { await Task.Run(delegate { EnsureInstalled(executable, storageRoot, profile); }).ConfigureAwait(false); }
                finally { Installation.Release(); }
                string root = Path.Combine(storageRoot, "vscode-control");
                Window target = null;
                DateTime ready = DateTime.UtcNow.AddSeconds(12);
                do
                {
                    target = FindWindow(root, profile.CodeXHome);
                    if (target != null) break;
                    await Task.Delay(150).ConfigureAwait(false);
                } while (DateTime.UtcNow < ready);
                if (target == null) return Failure("Не найдено открытое окно VS Code с выбранным профилем. Нажмите «Открыть отдельное окно VS Code с профилем», затем повторите перезапуск.", true);

                string nonce = Guid.NewGuid().ToString("N");
                string requests = Path.Combine(root, "requests"), replies = Path.Combine(root, "replies");
                Directory.CreateDirectory(requests); Directory.CreateDirectory(replies);
                requestPath = Path.Combine(requests, nonce + ".json");
                replyPath = Path.Combine(replies, nonce + ".json");
                JavaScriptSerializer json = new JavaScriptSerializer();
                CodexConfigWriter.WriteAtomically(requestPath, json.Serialize(new
                {
                    version = 1, nonce = nonce, session = target.Session, home = target.Home,
                    beforePid = target.Pid, focusedAt = target.FocusedAt, createdAt = (long)(DateTime.UtcNow - Epoch).TotalMilliseconds
                }));
                DateTime deadline = DateTime.UtcNow.AddSeconds(45);
                DateTime? failureSince = null;
                do
                {
                    IDictionary<string, object> reply = Read(replyPath);
                    if (reply != null && Text(reply, "nonce") == nonce && Text(reply, "session") == target.Session)
                    {
                        if (Text(reply, "status") == "failed")
                        {
                            // An older helper can report a closed RPC channel while the
                            // host is stopping. Let its replacement confirm the restart.
                            if (!failureSince.HasValue) failureSince = DateTime.UtcNow;
                            if (DateTime.UtcNow - failureSince.Value > TimeSpan.FromSeconds(5))
                                return Failure("VS Code не смог перезапустить расширения в окне выбранного профиля. Завершите текущие операции и повторите попытку.", false);
                        }
                        if (Text(reply, "status") == "restarted" && Number(reply, "beforePid") == target.Pid &&
                            Number(reply, "afterPid") > 0 && Number(reply, "afterPid") != target.Pid &&
                            Object.Equals(CodexAppServer.Value(reply, "codexActive"), true))
                            return new LaunchResult { Client = ClientKind.VisualStudioCode, Success = true,
                                Message = "Расширение Codex перезапущено в окне профиля «" + profile.Name + "». Окно VS Code открыто." };
                    }
                    await Task.Delay(150).ConfigureAwait(false);
                } while (DateTime.UtcNow < deadline);
                return Failure("VS Code не подтвердил повторный запуск расширения Codex. Проверьте окно выбранного профиля и повторите попытку.", false);
            }
            catch { return Failure("Не удалось подключиться к окну VS Code для перезапуска Codex. Проверьте установку VS Code и повторите попытку.", false); }
            finally
            {
                foreach (string file in new[] { requestPath, replyPath })
                {
                    if (file == null) continue;
                    try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                }
            }
        }

        private void EnsureInstalled(string executable, string storageRoot, Profile profile)
        {
            string extensions = WindowsClientDiscovery.VsCodeExtensionsDirectory;
            bool installed = false;
            if (Directory.Exists(extensions))
            {
                using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("CodexProfileSwitcher.VsCodeBridge.js"))
                using (StreamReader source = new StreamReader(resource))
                {
                    string script = source.ReadToEnd();
                    foreach (string directory in Directory.GetDirectories(extensions, "codex-profiles.codex-profiles-bridge-*"))
                    {
                        IDictionary<string, object> manifest = Read(Path.Combine(directory, "package.json"));
                        if (Text(manifest, "publisher") != "codex-profiles" || Text(manifest, "name") != "codex-profiles-bridge") continue;
                        // Open windows can keep the old extension description across a
                        // host restart. Update only our own runtime at those old paths.
                        string runtime = Path.Combine(directory, "extension.js");
                        if (!File.Exists(runtime) || File.ReadAllText(runtime) != script) CodexConfigWriter.WriteAtomically(runtime, script);
                        if (Text(manifest, "version") == BridgeVersion) installed = true;
                    }
                }
            }
            if (installed) return;
            string directoryRoot = Path.GetDirectoryName(executable);
            string cli = Path.Combine(directoryRoot, "resources", "app", "out", "cli.js");
            if (!File.Exists(cli)) cli = Directory.GetDirectories(directoryRoot)
                .Select(directory => Path.Combine(directory, "resources", "app", "out", "cli.js")).FirstOrDefault(File.Exists);
            if (cli == null || !File.Exists(cli)) throw new IOException("VS Code CLI is unavailable.");
            string root = Path.Combine(storageRoot, "vscode-control");
            Directory.CreateDirectory(root);
            string package = Path.Combine(root, "codex-profiles-bridge.vsix");
            using (Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("CodexProfileSwitcher.VsCodeBridge.vsix"))
            using (FileStream output = new FileStream(package, FileMode.Create, FileAccess.Write))
            {
                if (resource == null) throw new IOException("The VS Code helper package is missing.");
                resource.CopyTo(output);
            }
            string data = Path.Combine(storageRoot, "vscode", Guid.Parse(profile.Id).ToString("N"));
            ProcessStartInfo info = new ProcessStartInfo(executable, Quote(cli) + " --install-extension " + Quote(package) +
                " --extensions-dir " + Quote(extensions) + " --user-data-dir " + Quote(data) + " --force")
            { UseShellExecute = false, CreateNoWindow = true };
            ClientLauncher.PrepareVsCodeEnvironment(info);
            info.EnvironmentVariables["ELECTRON_RUN_AS_NODE"] = "1";
            info.EnvironmentVariables["CODEX_PROFILES_CONTROL_ROOT"] = root;
            ProcessResult result = runner.Run(info);
            if (result == null || result.ExitCode != 0) throw new IOException("The VS Code helper could not be installed.");
        }

        private static Window FindWindow(string root, string home)
        {
            string directory = Path.Combine(root, "windows");
            if (!Directory.Exists(directory)) return null;
            List<Window> matches = new List<Window>();
            foreach (string file in Directory.GetFiles(directory, "*.json"))
            {
                IDictionary<string, object> row = Read(file);
                if (row == null || !Regex.IsMatch(Text(row, "session") ?? "", "^[a-f0-9]{32}$")) continue;
                string actualHome = Text(row, "home");
                if (String.IsNullOrWhiteSpace(actualHome)) continue;
                bool same = String.Equals(Path.GetFullPath(actualHome).TrimEnd('\\','/'), Path.GetFullPath(home).TrimEnd('\\','/'), StringComparison.OrdinalIgnoreCase);
                if (!same && !ManagedHomePaths.IsJunctionTo(home, actualHome)) continue;
                long pid = Number(row, "pid"), stamp = Number(row, "updatedAt");
                if (pid <= 0 || pid > Int32.MaxValue || Math.Abs((DateTime.UtcNow - Epoch).TotalMilliseconds - stamp) > 20000) continue;
                try { using (Process process = Process.GetProcessById((int)pid)) { if (process.HasExited) continue; } }
                catch (ArgumentException) { continue; }
                matches.Add(new Window { Session = Text(row, "session"), Home = actualHome, Pid = (int)pid, FocusedAt = Number(row, "focusedAt") });
            }
            return matches.OrderByDescending(window => window.FocusedAt).FirstOrDefault();
        }

        private static IDictionary<string, object> Read(string path)
        {
            try
            {
                if (!File.Exists(path) || new FileInfo(path).Length > 65536) return null;
                return new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path)) as IDictionary<string, object>;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static string Text(IDictionary<string, object> row, string key) { return CodexAppServer.Value(row, key) as string; }
        private static long Number(IDictionary<string, object> row, string key)
        {
            object value = CodexAppServer.Value(row, key);
            return value is int ? (int)value : value is long ? (long)value : 0;
        }
        private static string Quote(string value) { return "\"" + value + "\""; }
        private static LaunchResult Failure(string message, bool reopen)
        { return new LaunchResult { Client = ClientKind.VisualStudioCode, RequiresReopen = reopen, Message = message }; }
        private sealed class Window { internal string Session, Home; internal int Pid; internal long FocusedAt; }
    }
}
