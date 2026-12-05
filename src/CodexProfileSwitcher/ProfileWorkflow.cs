using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace CodexProfileSwitcher
{
    public interface IUserDialogs
    {
        bool Confirm(string text);
        void ShowMessage(string text);
    }

    public sealed class WindowsUserDialogs : IUserDialogs
    {
        internal System.Windows.Forms.Form Owner { get; set; }
        internal bool Dark { get; set; }
        public bool Confirm(string text) { return NoticeDialog.Show(Owner, "Подтверждение", text, true, Dark); }
        public void ShowMessage(string text) { NoticeDialog.Show(Owner, "Профили Codex", text, false, Dark); }
    }

    public sealed class ApiProfileInput
    {
        public string Name { get; set; }
        public string Provider { get; set; }
        public string BaseUrl { get; set; }
        public string Model { get; set; }
        public string ApiKey { get; set; }
    }

    // The same workflows serve the actual buttons and isolated boundary tests.
    public sealed class ProfileWorkflow
    {
        private readonly ProfileStore store;
        private readonly SecretStore secrets;
        private readonly CodexConfigWriter writer;
        private readonly CodexLogin login;
        private readonly ClientLauncher launcher;
        private readonly IUserDialogs dialogs;
        private readonly Dictionary<string, string> statuses = new Dictionary<string, string>();

        public ProfileWorkflow(ProfileStore store, SecretStore secrets, CodexConfigWriter writer, CodexLogin login, ClientLauncher launcher, IUserDialogs dialogs)
        {
            if (store == null || secrets == null || writer == null || login == null || launcher == null || dialogs == null) throw new ArgumentNullException("dependencies");
            this.store = store; this.secrets = secrets; this.writer = writer; this.login = login; this.launcher = launcher; this.dialogs = dialogs;
        }

        public List<Profile> Profiles { get { return store.Load(); } }
        public List<Profile> HiddenProfiles { get { return store.LoadHidden(); } }
        public string ActiveId { get { return store.GetActiveProfileId(); } }
        public void Restore(string id) { store.Restore(id); }
        private Profile Find(string id)
        {
            Profile p = Profiles.FirstOrDefault(item => item.Id == id);
            if (p == null) throw new InvalidOperationException("Выберите сохранённый профиль.");
            return p;
        }
        private static string Required(string value, string field)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("Заполните поле «" + field + "».");
            value = value.Trim();
            if (value.Length > 200 || value.Any(Char.IsControl)) throw new ArgumentException("Поле «" + field + "» должно содержать до 200 символов без переноса строки.");
            return value;
        }
        private Profile NewProfile(string name, string kind)
        {
            string id = Guid.NewGuid().ToString("D");
            return new Profile { Id = id, Name = Required(name, "Название"), Kind = kind,
                CodeXHome = store.CreateManagedHomePath(id), CreatedUtc = DateTime.UtcNow };
        }
        public Profile AddAccount(string name)
        {
            Profile p = NewProfile(name, "ChatGPT"); store.Add(p);
            SharedHistory history = new SharedHistory(store);
            if (history.Enabled) history.Configure(p);
            return p;
        }
        public Profile AddApi(ApiProfileInput input)
        {
            if (input == null) throw new ArgumentNullException("input");
            Profile p = NewProfile(input.Name, "API");
            ApplyApiFields(p, input);
            if (String.IsNullOrWhiteSpace(input.ApiKey)) throw new ArgumentException("Введите API-ключ.");
            // A new ID and home never overwrite an existing account or config.
            secrets.Save(p.Id, input.ApiKey);
            writer.WriteApiProfile(p, Path.Combine(secrets.StorageRoot, "app", "CodexProfileSwitcher.exe"));
            store.Add(p);
            SharedHistory history = new SharedHistory(store);
            if (history.Enabled) history.Configure(p);
            input.ApiKey = null;
            return p;
        }

        public Profile EditApi(string id, ApiProfileInput input)
        {
            if (input == null) throw new ArgumentNullException("input");
            Profile previous = Find(id);
            if (previous.Kind != "API" || previous.IsExternalHome)
                throw new InvalidOperationException("Эта форма редактирует управляемые API-профили.");
            Profile updated = new Profile { Id = previous.Id, CodeXHome = previous.CodeXHome, Kind = previous.Kind };
            ApplyApiFields(updated, input);
            try
            {
                string key = String.IsNullOrWhiteSpace(input.ApiKey) ? null : input.ApiKey;
                return new ApiProfileEdits(store, secrets, writer).Save(updated, key);
            }
            finally { input.ApiKey = null; }
        }

        private static void ApplyApiFields(Profile p, ApiProfileInput input)
        {
            p.Name = Required(input.Name, "Название");
            p.ProviderName = Required(input.Provider, "Провайдер");
            p.Model = Required(input.Model, "Модель");
            Uri url;
            if (!Uri.TryCreate(input.BaseUrl, UriKind.Absolute, out url) ||
                (url.Scheme != Uri.UriSchemeHttps && !(url.Scheme == Uri.UriSchemeHttp && url.IsLoopback)) ||
                !String.IsNullOrEmpty(url.UserInfo) || !String.IsNullOrEmpty(url.Query) || !String.IsNullOrEmpty(url.Fragment))
                throw new ArgumentException("Укажите абсолютный HTTPS URL для Responses API без логина, пароля, параметров и #фрагмента. HTTP разрешён только для localhost / loopback.");
            p.BaseUrl = url.AbsoluteUri;
        }
        public void Rename(string id, string name)
        {
            string validName = Required(name, "Название");
            List<Profile> profiles = Profiles;
            Profile p = profiles.FirstOrDefault(item => item.Id == id);
            if (p == null) throw new InvalidOperationException("Профиль больше не существует. Обновите список.");
            p.Name = validName; store.Save(profiles);
        }
        public bool Remove(string id, bool deleteData)
        {
            Profile p = deleteData ? store.FindRegistered(id) : Find(id);
            if (p == null) throw new InvalidOperationException("Выберите сохранённый профиль.");
            id = p.Id;
            if (ActiveId == id) throw new InvalidOperationException("Сначала активируйте другой профиль. Активный профиль нельзя убрать или удалить.");
            if (p.Kind == "API" && ApiProfileEdits.IsPending(secrets.StorageRoot, id))
                new ApiProfileEdits(store, secrets, writer).Recover();
            if (deleteData)
            {
                if (p.IsExternalHome) throw new InvalidOperationException("Внешняя папка не принадлежит менеджеру. Можно только убрать профиль из списка.");
                bool shared = new SharedHistory(store).Enabled;
                string question = shared ? "Удалить настройки, данные входа и сохранённый API-ключ профиля «" + p.Name + "»? Общая история и вложения сохранятся."
                    : "Безвозвратно удалить профиль «" + p.Name + "», историю в его папке, настройки, данные входа и сохранённый API-ключ?";
                if (!dialogs.Confirm(question + "\n\nПапка: " + p.CodeXHome)) return false;
                if (ActiveId == id) throw new InvalidOperationException("Профиль стал активным во время подтверждения. Сначала активируйте другой профиль. Данные не удалены.");
                store.DeleteManagedProfileData(id); secrets.Delete(id); store.Forget(id);
            }
            else store.Remove(id);
            statuses.Remove(id); return true;
        }
        public Profile RegisterExisting(string name, string home)
        {
            string validName = Required(name, "Название");
            string path = CodexPath();
            Profile p = store.TryRegisterExistingHome(home, delegate(string candidate) {
                return login.CheckStatus(path, new Profile { Kind = "ChatGPT", CodeXHome = candidate, IsExternalHome = true }).IsSignedIn;
            });
            if (p != null) { Rename(p.Id, validName); p.Name = validName; statuses[p.Id] = "Вход подтверждён"; }
            return p;
        }
        private string CodexPath()
        {
            ClientAvailability availability = launcher.FindClient(ClientKind.CodexCli);
            if (!availability.IsAvailable) throw new InvalidOperationException("Codex CLI недоступен. Установите нативный Codex для Windows и откройте менеджер заново.");
            return availability.ExecutablePath;
        }
        public string Status(Profile p)
        {
            if (p.Kind == "API") return "API-ключ сохранён · подключение не проверялось";
            string status;
            return statuses.TryGetValue(p.Id, out status) ? status : "Вход не проверен";
        }
        public async Task<string> CheckStatusAsync(string id)
        {
            Profile p = Find(id);
            if (p.Kind == "API") return Status(p);
            string path = CodexPath();
            bool signedIn = await Task.Run(delegate { return login.CheckStatus(path, p).IsSignedIn; });
            statuses[id] = signedIn ? "Вход подтверждён" : "Нет подтверждённого входа · можно повторить";
            return Status(p);
        }
        public async Task<bool> LoginAsync(string id)
        {
            Profile p = Find(id);
            if (p.Kind != "ChatGPT") throw new InvalidOperationException("Вход через браузер доступен для аккаунтов ChatGPT.");
            string path = CodexPath();
            bool alreadySignedIn = await Task.Run(delegate { return login.CheckStatus(path, p).IsSignedIn; });
            if (alreadySignedIn) { statuses[id] = "Вход подтверждён"; return true; }
            if (ActiveId == id || p.IsExternalHome) throw new InvalidOperationException("Для нового входа создайте отдельный аккаунт. Активная или внешняя папка не будет перезаписана.");
            LoginResult result = await Task.Run(delegate { return login.Start(path, p); });
            bool success = result.Success && result.Status != null && result.Status.IsSignedIn;
            statuses[id] = success ? "Вход подтверждён" : result.Canceled ? "Вход отменён · можно повторить" : "Вход не завершён · можно повторить";
            return success;
        }
        public async Task<bool> ActivateAsync(string id)
        {
            Profile p = Find(id);
            if (p.Kind == "ChatGPT")
            {
                await CheckStatusAsync(id);
                if (statuses[id] != "Вход подтверждён") { dialogs.ShowMessage("Вход не подтверждён. Нажмите «Войти / повторить» и завершите вход в браузере."); return false; }
            }
            else if (String.IsNullOrEmpty(secrets.Read(id))) { dialogs.ShowMessage("API-ключ недоступен. Введите новый ключ в окне редактирования профиля."); return false; }
            ActivationResult result = await Task.Run(delegate { return launcher.Activate(p); });
            dialogs.ShowMessage(result.Success
                ? "Профиль активирован для новых клиентов Windows. Из менеджера можно открыть нужного клиента с этим профилем. WSL и SSH используют отдельные настройки."
                : "Не удалось активировать профиль. Проверьте пользовательскую переменную CODEX_HOME в параметрах среды Windows, повторно активируйте предыдущий профиль и заново откройте клиенты и терминалы.");
            return result.Success;
        }
        public bool Launch(string id, ClientKind kind)
        {
            Profile p = Find(id);
            LaunchResult result = launcher.Launch(p, kind);
            if (!result.Success || result.RequiresReopen)
                dialogs.ShowMessage(result.Message);
            return result.Success;
        }

        public Task<AccountLimits> ReadLimitsAsync(string id)
        {
            return ReadLimitsAsync(id, false);
        }

        public Task<AccountLimits> ReadLimitsAsync(string id, bool refreshSubscription)
        {
            Profile profile = store.FindRegistered(id);
            if (profile == null) throw new InvalidOperationException("Профиль больше не существует. Обновите список.");
            return Task.Run(delegate
            {
                ClientAvailability availability = profile.Kind == "ChatGPT" ? launcher.FindClient(ClientKind.CodexCli) : null;
                return new CodexRateLimits().Read(availability != null && availability.IsAvailable ? availability.ExecutablePath : null, profile, refreshSubscription);
            });
        }

        internal bool HasPendingLimitReset(string id)
        {
            return File.Exists(LimitResetPath(id));
        }

        private string LimitResetPath(string id)
        {
            return Path.Combine(secrets.StorageRoot, "limit-resets", Guid.Parse(id).ToString("N") + ".txt");
        }

        public async Task<RateLimitResetOutcome?> UseLimitResetAsync(string id, long? available)
        {
            Profile profile = Find(id);
            if (profile.Kind != "ChatGPT") return null;

            string path = LimitResetPath(id);
            bool retry = File.Exists(path);
            if (!retry && !(available > 0)) return null;
            string question = retry
                ? "Вы уверены, что хотите повторить запрос сброса для аккаунта «" + profile.Name + "»?\n\nCodex проверит результат по тому же запросу."
                : "Вы уверены, что хотите использовать один сброс лимитов для аккаунта «" + profile.Name + "»?\n\nПри успешном сбросе будет списан один доступный сброс.";
            if (!dialogs.Confirm(question)) return null;

            string codex = CodexPath();
            Guid requestId;
            if (retry)
            {
                if (!Guid.TryParse(File.ReadAllText(path), out requestId))
                    throw new InvalidOperationException("Не удалось восстановить номер предыдущего запроса сброса.");
            }
            else
            {
                requestId = Guid.NewGuid();
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                CodexConfigWriter.WriteAtomically(path, requestId.ToString("D"));
            }
            RateLimitResetOutcome outcome = await Task.Run(delegate
            {
                return new CodexRateLimits().ConsumeReset(codex, profile, requestId);
            }).ConfigureAwait(false);
            if (outcome != RateLimitResetOutcome.Unconfirmed && (outcome != RateLimitResetOutcome.Unsupported || !retry))
            {
                // A failed cleanup still allows a safe replay of this request.
                try { File.Delete(path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return outcome;
        }
    }
}
