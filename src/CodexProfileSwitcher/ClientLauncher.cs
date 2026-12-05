using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace CodexProfileSwitcher
{
    public enum ClientKind { CodexCli, VisualStudioCode }
    public sealed class ClientAvailability
    {
        public ClientKind Client { get; set; }
        public bool IsAvailable { get; set; }
        public string ExecutablePath { get; set; }
        public string Message { get; set; }
    }
    public sealed class ActivationResult
    {
        public bool Success { get; set; }
        public string Message { get; set; }
    }
    public sealed class LaunchResult
    {
        public ClientKind Client { get; set; }
        public bool Success { get; set; }
        public bool RequiresReopen { get; set; }
        public string Message { get; set; }
    }
    public interface IUserEnvironmentStore
    {
        string Get(string name);
        void Set(string name, string value);
    }
    public interface IEnvironmentNotifier { void NotifyEnvironmentChanged(); }
    public interface IClientDiscovery
    {
        ClientAvailability FindClient(ClientKind client);
    }
    public sealed class UserEnvironmentStore : IUserEnvironmentStore
    {
        public string Get(string name) { return Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User); }
        public void Set(string name, string value) { Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User); }
    }
    public sealed class WindowsEnvironmentNotifier : IEnvironmentNotifier
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam, string lParam, uint flags, uint timeout, out UIntPtr result);
        public void NotifyEnvironmentChanged()
        {
            UIntPtr result;
            if (SendMessageTimeout(new IntPtr(0xffff), 0x001a, UIntPtr.Zero, "Environment", 2, 5000, out result) == IntPtr.Zero)
                throw new InvalidOperationException("Windows could not broadcast the environment change.");
        }
    }
    public sealed class WindowsClientDiscovery : IClientDiscovery
    {
        internal static string VsCodeExtensionsDirectory
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".vscode\extensions"); }
        }

        public ClientAvailability FindClient(ClientKind client)
        {
            if (client != ClientKind.CodexCli && client != ClientKind.VisualStudioCode)
                return new ClientAvailability { Client = client, Message = "Поддерживаются только Codex CLI и расширение Codex в VS Code." };
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string known = null;
            string command = null;
            switch (client)
            {
                case ClientKind.CodexCli: known = Path.Combine(local, @"Programs\OpenAI\Codex\bin\codex.exe"); command = "codex.exe"; break;
                case ClientKind.VisualStudioCode:
                    known = Path.Combine(local, @"Programs\Microsoft VS Code\Code.exe"); command = "Code.exe";
                    if (!File.Exists(known)) known = Path.Combine(programFiles, @"Microsoft VS Code\Code.exe");
                    break;
            }
            if (known != null && File.Exists(known)) return Available(client, known);
            foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                try
                {
                    string directory = entry.Trim().Trim('"');
                    if (!Path.IsPathRooted(directory) || command == null) continue;
                    string candidate = Path.Combine(directory, command);
                    if (File.Exists(candidate)) return Available(client, candidate);
                    if (client == ClientKind.VisualStudioCode && File.Exists(Path.Combine(directory, "code.cmd")))
                    {
                        candidate = Path.GetFullPath(Path.Combine(directory, @"..\Code.exe"));
                        if (File.Exists(candidate)) return Available(client, candidate);
                    }
                }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
                catch (PathTooLongException) { }
            }
            return new ClientAvailability { Client = client, Message = "Установите нативную версию клиента для Windows и повторите запуск." };
        }
        private static ClientAvailability Available(ClientKind client, string path)
        {
            if (client == ClientKind.VisualStudioCode)
            {
                if (Directory.Exists(Path.Combine(Path.GetDirectoryName(path), "data")))
                    return new ClientAvailability { Client = client, Message = "Для отдельного профиля Codex требуется установленная версия VS Code. Переносная версия использует собственную папку данных." };
                string extensions = VsCodeExtensionsDirectory;
                if (!Directory.Exists(extensions) || !Directory.EnumerateDirectories(extensions, "openai.chatgpt-*")
                    .Any(directory => File.Exists(Path.Combine(directory, "package.json"))))
                    return new ClientAvailability { Client = client, Message = "Установите расширение Codex (OpenAI) в VS Code и повторите запуск." };
            }
            return new ClientAvailability { Client = client, IsAvailable = true, ExecutablePath = path, Message = "Available" };
        }
    }
    public sealed class ClientLauncher
    {
        private readonly ProfileStore profiles;
        private readonly IUserEnvironmentStore environment;
        private readonly IEnvironmentNotifier notifier;
        private readonly IProcessRunner runner;
        private readonly IClientDiscovery discovery;
        private readonly IVsCodeExtensionRestarter restarter;
        public ClientLauncher(ProfileStore profileStore, IUserEnvironmentStore userEnvironment, IEnvironmentNotifier notifier, IProcessRunner processRunner)
            : this(profileStore, userEnvironment, notifier, processRunner, new WindowsClientDiscovery()) { }
        public ClientLauncher(ProfileStore profileStore, IUserEnvironmentStore userEnvironment, IEnvironmentNotifier notifier, IProcessRunner processRunner, IClientDiscovery discovery)
            : this(profileStore, userEnvironment, notifier, processRunner, discovery, new VsCodeExtensionRestarter(processRunner)) { }
        public ClientLauncher(ProfileStore profileStore, IUserEnvironmentStore userEnvironment, IEnvironmentNotifier notifier, IProcessRunner processRunner, IClientDiscovery discovery, IVsCodeExtensionRestarter restarter)
        {
            if (profileStore == null || userEnvironment == null || notifier == null || processRunner == null || discovery == null || restarter == null) throw new ArgumentNullException("dependencies");
            profiles = profileStore; environment = userEnvironment; this.notifier = notifier; runner = processRunner; this.discovery = discovery;
            this.restarter = restarter;
        }
        public ClientAvailability FindClient(ClientKind client)
        {
            try { return discovery.FindClient(client); }
            catch { return new ClientAvailability { Client = client, Message = "Не удалось проверить доступность клиента. Проверьте установку приложения для Windows." }; }
        }
        private Profile StoredProfile(Profile profile)
        {
            if (profile == null) throw new ArgumentException("Select a saved profile.");
            Profile stored = profiles.Load().FirstOrDefault(item => String.Equals(item.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
            if (stored == null || !String.Equals(Path.GetFullPath(stored.CodeXHome), Path.GetFullPath(profile.CodeXHome), StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Reload profiles and select a saved profile with its original home.");
            return stored;
        }
        public ActivationResult Activate(Profile profile)
        {
            string previous = null;
            bool changed = false;
            try
            {
                Profile stored = StoredProfile(profile);
                SharedHistory history = new SharedHistory(profiles);
                if (history.Enabled) history.Enable();
                previous = environment.Get("CODEX_HOME");
                environment.Set("CODEX_HOME", stored.CodeXHome); changed = true;
                notifier.NotifyEnvironmentChanged();
                profiles.SetActiveProfileId(stored.Id);
                return new ActivationResult { Success = true, Message = "Profile activated for new native Windows clients. Reopen existing clients to apply it. WSL and SSH use their own homes." };
            }
            catch
            {
                bool restored = true;
                if (changed)
                {
                    try { environment.Set("CODEX_HOME", previous); }
                    catch { restored = false; }
                    try { notifier.NotifyEnvironmentChanged(); }
                    catch { restored = false; }
                }
                return new ActivationResult { Message = restored ? "Activation failed; the previous selection and user environment were retained. Reload profiles and check permission to update your user environment." : "Activation failed and recovery of the previous user environment was incomplete. Check user CODEX_HOME in Windows Environment Variables, reactivate the previous profile, then reopen terminals and clients so they receive the restored environment." };
            }
        }
        public ProcessStartInfo CreateStartInfo(Profile profile, string executable, string arguments)
        {
            Profile stored = StoredProfile(profile);
            if (String.IsNullOrWhiteSpace(executable)) throw new ArgumentException("A native executable is required.");
            SharedHistory history = new SharedHistory(profiles);
            if (history.Enabled) history.Enable();
            ProcessStartInfo info = new ProcessStartInfo(executable, arguments ?? String.Empty);
            info.UseShellExecute = false;
            info.CreateNoWindow = false;
            info.EnvironmentVariables["CODEX_HOME"] = stored.CodeXHome;
            if (history.Enabled) info.EnvironmentVariables["CODEX_SQLITE_HOME"] = history.Root;
            else info.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
            // Credentials/provider URL come from the selected home's config and auth files.
            foreach (string name in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "OPENAI_BASE_URL" }) info.EnvironmentVariables.Remove(name);
            return info;
        }
        public LaunchResult Launch(Profile profile, ClientKind client)
        {
            return Launch(profile, client, null, null);
        }

        public LaunchResult LaunchHistory(Profile profile, ClientKind client, string threadId, string workingDirectory)
        {
            Guid id;
            if (!Guid.TryParse(threadId, out id))
                return new LaunchResult { Client = client, Message = "Выберите сохранённый чат Codex." };
            if (client != ClientKind.CodexCli && client != ClientKind.VisualStudioCode)
                return new LaunchResult { Client = client, Message = "Для открытия чата выберите Codex CLI или Codex в VS Code." };
            return Launch(profile, client, id, workingDirectory);
        }

        private LaunchResult Launch(Profile profile, ClientKind client, Guid? threadId, string workingDirectory)
        {
            try
            {
                StoredProfile(profile);
                if (client != ClientKind.CodexCli && client != ClientKind.VisualStudioCode)
                    return new LaunchResult { Client = client, Message = "Выберите Codex CLI или Codex в VS Code." };
                ClientAvailability available = FindClient(client);
                if (!available.IsAvailable) return Unavailable(client, available);
                string arguments = String.Empty;
                if (client == ClientKind.VisualStudioCode) arguments = VsCodeArguments(profile, !threadId.HasValue);
                if (threadId.HasValue)
                {
                    string id = threadId.Value.ToString("D");
                    if (client == ClientKind.CodexCli) arguments = "resume " + id;
                    else arguments += " --open-url \"vscode://openai.chatgpt/local/" + id + "\"";
                }
                ProcessStartInfo info = CreateStartInfo(profile, available.ExecutablePath, arguments);
                if (client == ClientKind.CodexCli && !String.IsNullOrWhiteSpace(workingDirectory) &&
                    Path.IsPathRooted(workingDirectory) && Directory.Exists(workingDirectory))
                    info.WorkingDirectory = workingDirectory;
                if (client == ClientKind.VisualStudioCode)
                {
                    // A launch from an integrated terminal must open the selected editor instance.
                    PrepareVsCodeEnvironment(info);
                    info.EnvironmentVariables["CODEX_PROFILES_CONTROL_ROOT"] = Path.Combine(profiles.RootDirectory, "vscode-control");
                }
                Process process = runner.Start(info);
                if (process == null) return StartFailed(client);
                process.Dispose();
                string message = ClientName(client) + " — передана команда открытия с выбранным профилем.";
                if (threadId.HasValue && client == ClientKind.VisualStudioCode)
                    message += " Если VS Code запросит подтверждение ссылки Codex, выберите «Открыть».";
                return new LaunchResult { Client = client, Success = true, Message = message };
            }
            catch { return StartFailed(client); }
        }

        public LaunchResult RestartCodex(Profile profile)
        {
            return RestartCodexAsync(profile).GetAwaiter().GetResult();
        }

        public async Task<LaunchResult> RestartCodexAsync(Profile profile)
        {
            const ClientKind client = ClientKind.VisualStudioCode;
            try
            {
                Profile stored = StoredProfile(profile);
                ClientAvailability available = FindClient(client);
                if (!available.IsAvailable) return Unavailable(client, available);
                return await restarter.RestartAsync(stored, available.ExecutablePath, profiles.RootDirectory).ConfigureAwait(false);
            }
            catch { return new LaunchResult { Client = client, Message = "Не удалось перезапустить расширение Codex. Проверьте выбранный профиль и доступность VS Code." }; }
        }

        internal static void PrepareVsCodeEnvironment(ProcessStartInfo info)
        {
            foreach (string name in new[] { "VSCODE_CLI", "VSCODE_CWD", "VSCODE_IPC_HOOK", "VSCODE_IPC_HOOK_CLI", "VSCODE_PORTABLE", "ELECTRON_RUN_AS_NODE",
                "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "OPENAI_BASE_URL" }) info.EnvironmentVariables.Remove(name);
        }

        private string VsCodeArguments(Profile profile, bool newWindow)
        {
            // The VS Code singleton shares its initial process environment within each user-data-dir.
            string data = Path.Combine(profiles.RootDirectory, "vscode", Guid.Parse(profile.Id).ToString("N"));
            string user = Directory.CreateDirectory(Path.Combine(data, "User")).FullName;
            string settings = Path.Combine(user, "settings.json");
            if (!File.Exists(settings))
            {
                using (FileStream stream = new FileStream(settings, FileMode.CreateNew, FileAccess.Write))
                using (StreamWriter writer = new StreamWriter(stream))
                    writer.WriteLine("{\"chatgpt.openOnStartup\": true, \"workbench.startupEditor\": \"none\"}");
            }
            return (newWindow ? "--new-window" : "--reuse-window") + " --user-data-dir \"" + data + "\" --extensions-dir \"" + WindowsClientDiscovery.VsCodeExtensionsDirectory + "\"";
        }

        private static string ClientName(ClientKind client)
        {
            switch (client)
            {
                case ClientKind.VisualStudioCode: return "Codex в VS Code";
                case ClientKind.CodexCli: return "Codex CLI";
                default: return "Codex";
            }
        }

        private static LaunchResult StartFailed(ClientKind client)
        {
            return new LaunchResult { Client = client, Message = ClientName(client) + " — запуск не удался. Проверьте установку клиента и выберите сохранённый профиль." };
        }

        private static LaunchResult Unavailable(ClientKind client, ClientAvailability available)
        {
            return new LaunchResult { Client = client, Message = ClientName(client) + " — " +
                (available.Message ?? "Клиент недоступен. Проверьте установку приложения для Windows.") };
        }
    }
}
