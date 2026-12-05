using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodexProfileSwitcher
{
    public sealed class MainForm : Form
    {
        private readonly ProfileWorkflow workflow;
        private readonly IUserDialogs dialogs;
        private readonly ClientLauncher launcher;
        private readonly string themePath;
        private readonly ListBox profiles;
        private readonly Label title, badge, details, subscription, status, footer;
        private readonly Label fiveHours, sevenDays, limitStatus, resetCount;
        private readonly Panel actions, sidebar;
        private readonly Button activate, signIn, check, rename, remove, delete, refresh, refreshAll, redeem, theme;
        private readonly Dictionary<string, AccountLimits> limits = new Dictionary<string, AccountLimits>();
        private readonly HashSet<string> refreshing = new HashSet<string>();
        private readonly Dictionary<string, Task> refreshTasks = new Dictionary<string, Task>();
        private bool dark, busy, loading, shown, loadingProfileLimits, hasAccounts;
        private string activeId;
        private const string DefaultHint = "Если панель скрыта, вызовите Open Codex Sidebar через Ctrl+Shift+P в VS Code.";

        public MainForm(ProfileStore store, SecretStore secrets, CodexConfigWriter configWriter, CodexLogin login, ClientLauncher launcher)
            : this(store, secrets, configWriter, login, launcher, new WindowsUserDialogs()) { }

        public MainForm(ProfileStore store, SecretStore secrets, CodexConfigWriter configWriter, CodexLogin login, ClientLauncher launcher, IUserDialogs dialogs)
        {
            this.dialogs = dialogs;
            this.launcher = launcher;
            workflow = new ProfileWorkflow(store, secrets, configWriter, login, launcher, dialogs);
            themePath = Path.Combine(secrets.StorageRoot, "theme");
            dark = ReadTheme();
            Text = "Профили Codex";
            Font = new Font("Segoe UI", 10);
            ClientSize = new Size(1000, 665);
            MinimumSize = new Size(1000, 700);
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;

            sidebar = new Panel { Name = "Sidebar", Dock = DockStyle.Left, Width = 282 };
            Controls.Add(sidebar);
            Label brand = UiStyle.Label("CODEX", 11, UiStyle.Accent);
            brand.Font = new Font("Segoe UI", 11, FontStyle.Bold);
            brand.SetBounds(18, 19, 240, 26);
            sidebar.Controls.Add(brand);
            Label caption = UiStyle.Label("Ваши профили", 22, UiStyle.Ink);
            caption.SetBounds(17, 47, 246, 40);
            sidebar.Controls.Add(caption);

            profiles = new ListBox { Name = "ProfileList", AccessibleName = "Профили Codex", DisplayMember = "Name",
                BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 84, IntegralHeight = false, Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            profiles.SetBounds(10, 144, 262, 300);
            profiles.DrawItem += DrawProfile;
            profiles.SelectedIndexChanged += async delegate
            {
                if (loading) return;
                UpdateSelection();
                if (shown) await RefreshLimits(Selected, false);
            };
            sidebar.Controls.Add(profiles);
            refreshAll = AddButton(sidebar, "Обновить все аккаунты", 17, 99, 248, false, async delegate
            {
                await RunUiAsync(RefreshAllAccounts, "Проверяю лимиты и подписки всех аккаунтов…");
            });
            refreshAll.Name = "RefreshAllAccounts";
            refreshAll.Height = 32;
            refreshAll.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            AddSidebar("Скрытые профили…", 454, false, delegate { Guard(ShowHidden); });
            AddSidebar("+  Аккаунт ChatGPT", 503, true, async delegate { await RunUiAsync(AddAccount); });
            AddSidebar("+  API-провайдер", 553, false, delegate { Guard(delegate { EditApi(null); }); });
            AddSidebar("Подключить папку…", 603, false, async delegate { await RunUiAsync(RegisterExisting); });

            Panel main = new Panel { Dock = DockStyle.Fill };
            Controls.Add(main); main.BringToFront();
            title = AddLabel(main, "ProfileTitle", "Выберите профиль", 25, UiStyle.Ink, 26, 23, 530, 53);
            title.AutoEllipsis = true;
            title.Anchor |= AnchorStyles.Right;
            theme = AddButton(main, "", 575, 29, 115, false, delegate { Guard(ToggleTheme); });
            theme.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            badge = AddLabel(main, "ActiveBadge", "", 10, UiStyle.Accent, 27, 86, 650, 24);
            details = AddLabel(main, "ProfileDetails", "", 10, UiStyle.Muted, 27, 117, 652, 91);
            details.AutoEllipsis = true;
            details.Anchor |= AnchorStyles.Right;
            subscription = AddLabel(main, "SubscriptionDetails", "", 10, UiStyle.Ink, 27, 117, 652, 91);
            subscription.AutoEllipsis = true;
            subscription.Anchor |= AnchorStyles.Right;
            subscription.Visible = false;
            status = AddLabel(main, "ProfileStatus", "", 10, UiStyle.Ink, 27, 209, 652, 28);
            status.Anchor |= AnchorStyles.Right;

            Panel limitsPanel = new Panel { Name = "LimitsPanel", Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            limitsPanel.SetBounds(27, 249, 663, 115);
            main.Controls.Add(limitsPanel);
            AddLabel(limitsPanel, "", "Лимиты Codex", 12, UiStyle.Ink, 14, 12, 260, 24);
            fiveHours = AddLabel(limitsPanel, "FiveHourLimit", "", 10, UiStyle.Ink, 14, 43, 268, 39);
            sevenDays = AddLabel(limitsPanel, "SevenDayLimit", "", 10, UiStyle.Ink, 294, 43, 261, 39);
            limitStatus = AddLabel(limitsPanel, "LimitStatus", "", 9, UiStyle.Muted, 14, 89, 450, 21);
            limitStatus.AutoEllipsis = true;
            resetCount = AddLabel(limitsPanel, "RateLimitResetCount", "", 10, UiStyle.Ink, 294, 15, 225, 24);
            redeem = AddButton(limitsPanel, "Использовать сброс…", 475, 84, 174, false, async delegate
            {
                await RunUiAsync(UseLimitReset, "Проверка сброса лимитов…");
            });
            redeem.Name = "UseRateLimitReset";
            redeem.Height = 27;
            redeem.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            refresh = AddButton(limitsPanel, "Обновить", 532, 11, 117, false, async delegate { await RefreshLimits(Selected, true); });
            refresh.Height = 30;
            refresh.Name = "RefreshSelectedAccount";
            refresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            actions = new Panel { Name = "ProfileActions", Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            actions.SetBounds(27, 387, 663, 228);
            main.Controls.Add(actions);
            Button nativeCodex = AddButton(actions, "Открыть отдельное окно VS Code с профилем", 0, 0, 320, true,
                delegate { Guard(delegate { workflow.Launch(Selected.Id, ClientKind.VisualStudioCode); }); });
            nativeCodex.Name = "OpenNativeCodex";
            Button history = AddButton(actions, "История Codex…", 333, 0, 330, false, delegate { Guard(ShowHistory); });
            history.Name = "OpenCodexHistory";
            Button restart = AddButton(actions, "Перезапустить Codex", 0, 48, 320, false, async delegate
            {
                LaunchResult result = null;
                await RunUiAsync(async delegate
                {
                    result = await launcher.RestartCodexAsync(Selected);
                    if (!result.Success) dialogs.ShowMessage(result.Message);
                }, "Перезапускаю расширение Codex в окне выбранного профиля…");
                if (result != null && result.Success) footer.Text = result.Message;
            });
            restart.Name = "RestartNativeCodex";
            AddLabel(actions, "", "Перезапуск хоста расширений в окне выбранного профиля.", 9, UiStyle.Muted, 333, 48, 330, 40);
            activate = AddButton(actions, "Активировать профиль", 0, 103, 208, true, async delegate { await RunUiAsync(async delegate {
                await workflow.ActivateAsync(Selected.Id);
                Reload(Selected.Id);
            }); });
            signIn = AddButton(actions, "Войти / повторить", 227, 103, 208, false, async delegate { await RunUiAsync(LoginSelected); });
            check = AddButton(actions, "Проверить вход", 455, 103, 208, false, async delegate { await RunUiAsync(async delegate {
                await workflow.CheckStatusAsync(Selected.Id);
                UpdateSelection();
            }); });
            rename = AddButton(actions, "Переименовать", 0, 151, 208, false, delegate { Guard(EditSelected); });
            remove = AddButton(actions, "Скрыть профиль", 227, 151, 208, false, delegate { Guard(HideSelected); });
            delete = AddButton(actions, "Удалить данные…", 455, 151, 208, false, delegate {
                Guard(delegate { if (workflow.Remove(Selected.Id, true)) Reload(null); });
            });
            delete.ForeColor = UiStyle.Danger;

            footer = AddLabel(main, "Footer", DefaultHint, 9, UiStyle.Muted, 27, 625, 660, 32);
            footer.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (!busy) return;
                e.Cancel = true;
                dialogs.ShowMessage("Дождитесь завершения операции.");
            };
            Shown += async delegate { shown = true; await LoadProfileLimits(); };
            ApplyTheme();
            Guard(delegate { Reload(workflow.ActiveId); });
        }

        private Button AddSidebar(string text, int y, bool primary, EventHandler handler)
        {
            Button button = AddButton(sidebar, text, 17, y, 248, primary, handler);
            button.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            return button;
        }

        private static Button AddButton(Control parent, string text, int x, int y, int width, bool primary, EventHandler handler)
        {
            Button button = UiStyle.Button(text, primary);
            button.SetBounds(x, y, width, 38);
            button.Click += handler;
            parent.Controls.Add(button);
            return button;
        }

        private static Label AddLabel(Control parent, string name, string text, float size, Color color, int x, int y, int width, int height)
        {
            Label label = UiStyle.Label(text, size, color);
            label.AutoSize = false; label.Name = name;
            label.SetBounds(x, y, width, height);
            parent.Controls.Add(label);
            return label;
        }

        private Profile Selected { get { return profiles.SelectedItem as Profile; } }

        private bool ReadTheme()
        {
            try { return !File.Exists(themePath) || File.ReadAllText(themePath).Trim() != "light"; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        private void ToggleTheme()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(themePath));
            CodexConfigWriter.WriteAtomically(themePath, dark ? "light" : "dark");
            dark = !dark;
            ApplyTheme();
        }

        private void ApplyTheme()
        {
            theme.Text = dark ? "Светлая тема" : "Тёмная тема";
            WindowsUserDialogs windowsDialogs = dialogs as WindowsUserDialogs;
            if (windowsDialogs != null) { windowsDialogs.Owner = this; windowsDialogs.Dark = dark; }
            UiStyle.Apply(this, dark);
        }

        private void DrawProfile(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            Profile p = (Profile)profiles.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush brush = new SolidBrush(selected ? UiStyle.Selection(dark) : sidebar.BackColor))
                e.Graphics.FillRectangle(brush, e.Bounds);
            Rectangle name = new Rectangle(e.Bounds.X + 11, e.Bounds.Y + 5, e.Bounds.Width - 22, 22);
            TextRenderer.DrawText(e.Graphics, p.Name, Font, name, UiStyle.TextColor(dark), TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            Rectangle sub = new Rectangle(name.X, name.Y + 22, name.Width, 18);
            AccountLimits result;
            limits.TryGetValue(p.Id, out result);
            string kind = p.Kind == "API" ? "API-провайдер" : FormatSubscription(result == null ? null : result.Subscription);
            TextRenderer.DrawText(e.Graphics, (activeId == p.Id ? "● Активный · " : "") + kind, Font, sub, UiStyle.Secondary(dark),
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            if (p.Kind == "ChatGPT")
            {
                Rectangle remaining = new Rectangle(name.X, name.Y + 40, name.Width, 18);
                Rectangle reset = new Rectangle(name.X, name.Y + 58, name.Width, 18);
                TextRenderer.DrawText(e.Graphics, FormatCompactRemaining(result), Font, remaining, UiStyle.Secondary(dark),
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                TextRenderer.DrawText(e.Graphics, FormatCompactResets(result), Font, reset, UiStyle.Secondary(dark),
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            }
            e.DrawFocusRectangle();
        }

        private void Reload(string id)
        {
            loading = true;
            profiles.BeginUpdate();
            try
            {
                List<Profile> saved = workflow.Profiles;
                hasAccounts = saved.Concat(workflow.HiddenProfiles).Any(p => p.Kind == "ChatGPT");
                activeId = workflow.ActiveId;
                profiles.Items.Clear();
                foreach (Profile profile in saved) profiles.Items.Add(profile);
                if (saved.Count > 0) profiles.SelectedIndex = Math.Max(0, saved.FindIndex(p => p.Id == id));
            }
            finally { profiles.EndUpdate(); loading = false; }
            UpdateSelection();
            profiles.Invalidate();
            if (shown && !busy) RefreshSelection();
        }

        private async void RefreshSelection()
        {
            await RefreshLimits(Selected, false);
            await LoadProfileLimits();
        }

        private void UpdateSelection()
        {
            Profile p = Selected;
            actions.Enabled = !busy && p != null;
            if (p == null)
            {
                title.Text = "Добавьте первый профиль";
                badge.Text = "";
                details.Text = "Добавьте аккаунт ChatGPT или провайдера с поддержкой Responses API.";
                status.Text = "";
            }
            else
            {
                title.Text = p.Name;
                bool active = activeId == p.Id;
                badge.Text = active ? "● Активный профиль Windows" : "Выбран для запуска";
                details.Text = (p.Kind == "API" ? "API · " + p.ProviderName + "\nМодель: " + p.Model + "\nURL: " + p.BaseUrl
                    : "Аккаунт ChatGPT · официальный вход через браузер") + "\nПапка: " + p.CodeXHome +
                    (p.IsExternalHome ? "\nПодключённая внешняя папка" : "");
                status.Text = workflow.Status(p);
                signIn.Enabled = p.Kind == "ChatGPT";
                check.Enabled = p.Kind == "ChatGPT";
                remove.Enabled = !active;
                delete.Enabled = !active && !p.IsExternalHome;
                activate.Text = active ? "Применить повторно" : "Активировать профиль";
                rename.Text = p.Kind == "API" ? "Редактировать" : "Переименовать";
            }
            ShowLimits();
        }

        private void ShowLimits()
        {
            Profile p = Selected;
            AccountLimits result = null;
            if (p != null) limits.TryGetValue(p.Id, out result);
            bool pending = p != null && refreshing.Contains(p.Id);
            bool chat = p != null && p.Kind == "ChatGPT";
            details.Visible = !chat;
            subscription.Visible = chat;
            if (chat)
            {
                AccountSubscription plan = result == null ? null : result.Subscription;
                subscription.Text = FormatSubscription(plan) + "\n" + FormatSubscriptionEnd(plan) + "\nПапка: " + p.CodeXHome;
                if (plan != null && !String.IsNullOrEmpty(plan.Message)) subscription.Text += "\n" + plan.Message;
            }
            bool retryReset = chat && workflow.HasPendingLimitReset(p.Id);
            long? count = result == null ? null : result.AvailableResets;
            if (chat && result != null && (result.FiveHours != null || result.SevenDays != null) && status.Text == "Вход не проверен")
                status.Text = "Вход подтверждён";
            refresh.Enabled = !busy && chat && !pending;
            refreshAll.Enabled = !busy && hasAccounts;
            resetCount.Text = count.HasValue ? "Доступно сбросов " + count.Value : "Сбросы · нет данных";
            resetCount.Visible = redeem.Visible = chat;
            redeem.Enabled = !busy && chat && !pending && (retryReset || count > 0);
            redeem.Text = retryReset ? "Повторить сброс…" : "Использовать сброс…";
            fiveHours.Text = chat ? FormatWindow("5 часов", result == null ? null : result.FiveHours) : "";
            sevenDays.Text = chat ? FormatWindow("7 дней", result == null ? null : result.SevenDays) : "";
            if (p == null) limitStatus.Text = "";
            else if (!chat) limitStatus.Text = "Нет данных о лимитах API-провайдера";
            else if (pending) limitStatus.Text = "Обновление…";
            else if (result == null) limitStatus.Text = "Данные ещё не получены";
            else if (!String.IsNullOrEmpty(result.Message)) limitStatus.Text = result.Message;
            else if (result.UpdatedAtUtc.HasValue) limitStatus.Text = "Обновлено " + result.UpdatedAtUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        }

        private static string FormatWindow(string label, RateLimitWindow window)
        {
            if (window == null) return label + " · нет данных";
            return label + " · использовано " + window.UsedPercent + "%\n" +
                (window.ResetsAtUtc.HasValue ? "Сброс " + window.ResetsAtUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                : "Время сброса недоступно");
        }

        private static string FormatSubscription(AccountSubscription plan)
        {
            return plan == null || String.IsNullOrEmpty(plan.PlanName) ? "Подписка: нет данных" : "Подписка " + plan.PlanName;
        }

        private static string FormatSubscriptionEnd(AccountSubscription plan)
        {
            if (plan != null && plan.PlanName == "Free") return "Без платной подписки";
            if (plan == null || !plan.ActiveUntilUtc.HasValue) return "Подписка до: дата недоступна";
            DateTime date = TimeZoneInfo.ConvertTimeFromUtc(plan.ActiveUntilUtc.Value, TimeZoneInfo.FindSystemTimeZoneById("Russian Standard Time"));
            return "Подписка до: " + date.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string FormatCompactRemaining(AccountLimits data)
        {
            return "Осталось: " + FormatRemaining(data == null ? null : data.FiveHours) + "/" +
                FormatRemaining(data == null ? null : data.SevenDays);
        }

        private static string FormatCompactResets(AccountLimits data)
        {
            return "Сброс: " + FormatReset(data == null ? null : data.FiveHours, "HH:mm") + "/" +
                FormatReset(data == null ? null : data.SevenDays, "dd.MM");
        }

        private static string FormatRemaining(RateLimitWindow window)
        {
            return window == null ? "—" : Math.Max(0, 100 - window.UsedPercent) + "%";
        }

        private static string FormatReset(RateLimitWindow window, string format)
        {
            return window != null && window.ResetsAtUtc.HasValue
                ? window.ResetsAtUtc.Value.ToLocalTime().ToString(format, System.Globalization.CultureInfo.InvariantCulture) : "—";
        }

        private async Task LoadProfileLimits()
        {
            if (loadingProfileLimits || busy || IsDisposed) return;
            loadingProfileLimits = true;
            try
            {
                await RefreshLimits(Selected, false);
                if (IsDisposed) return;
                foreach (Profile profile in profiles.Items.Cast<Profile>().ToArray())
                {
                    if (busy || IsDisposed) break;
                    if (!limits.ContainsKey(profile.Id)) await RefreshLimits(profile, false);
                }
            }
            finally { loadingProfileLimits = false; }
        }

        private async Task RefreshLimits(Profile p, bool force)
        {
            if (IsDisposed || p == null || p.Kind != "ChatGPT") return;
            Task pending;
            if (refreshTasks.TryGetValue(p.Id, out pending))
            {
                await pending;
                if (!force || IsDisposed) return;
            }
            AccountLimits previous;
            if (!force && limits.TryGetValue(p.Id, out previous) && previous.UpdatedAtUtc.HasValue &&
                DateTime.UtcNow - previous.UpdatedAtUtc.Value < TimeSpan.FromMinutes(1)) return;
            Task task = ReadAccountSnapshot(p, force);
            refreshTasks[p.Id] = task;
            try { await task; }
            finally { refreshTasks.Remove(p.Id); }
        }

        private async Task ReadAccountSnapshot(Profile p, bool force)
        {
            refreshing.Add(p.Id);
            ShowLimits();
            profiles.Invalidate();
            try { limits[p.Id] = await workflow.ReadLimitsAsync(p.Id, force); }
            catch { limits[p.Id] = new AccountLimits { Message = "Не удалось обновить лимиты. Повторите попытку." }; }
            finally
            {
                refreshing.Remove(p.Id);
                if (!IsDisposed)
                {
                    ShowLimits();
                    profiles.Invalidate();
                }
            }
        }

        private async Task RefreshAllAccounts()
        {
            Profile[] accounts = workflow.Profiles.Concat(workflow.HiddenProfiles).Where(p => p.Kind == "ChatGPT").ToArray();
            int completed = 0;
            using (SemaphoreSlim slots = new SemaphoreSlim(3))
            {
                try
                {
                    await Task.WhenAll(accounts.Select(async profile =>
                    {
                        await slots.WaitAsync();
                        try { await RefreshLimits(profile, true); }
                        finally
                        {
                            slots.Release();
                            refreshAll.Text = "Проверено " + (++completed) + " из " + accounts.Length;
                        }
                    }));
                }
                finally { refreshAll.Text = "Обновить все аккаунты"; }
            }
        }

        private async Task UseLimitReset()
        {
            Profile profile = Selected;
            if (profile == null) return;
            AccountLimits current;
            limits.TryGetValue(profile.Id, out current);
            RateLimitResetOutcome? outcome = await workflow.UseLimitResetAsync(profile.Id, current == null ? null : current.AvailableResets);
            if (!outcome.HasValue) return;
            await RefreshLimits(profile, true);
            switch (outcome.Value)
            {
                case RateLimitResetOutcome.Reset:
                    dialogs.ShowMessage("Codex подтвердил сброс лимитов.");
                    break;
                case RateLimitResetOutcome.NothingToReset:
                    dialogs.ShowMessage("Codex сообщил, что сейчас нет лимита, который можно сбросить.");
                    break;
                case RateLimitResetOutcome.NoCredit:
                    dialogs.ShowMessage("Codex сообщил, что доступных сбросов нет.");
                    break;
                case RateLimitResetOutcome.Unsupported:
                    dialogs.ShowMessage("Установленный Codex CLI не поддерживает сброс лимитов.");
                    break;
                default:
                    dialogs.ShowMessage("Codex не подтвердил результат. Кнопка «Повторить сброс…» повторит тот же запрос.");
                    break;
            }
        }

        private void EditApi(Profile profile)
        {
            using (ApiProfileDialog dialog = new ApiProfileDialog(workflow, dialogs, profile, dark))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                Reload(dialog.SavedProfile.Id);
                if (profile != null) footer.Text = "Настройки сохранены. Заново откройте клиент, чтобы применить изменения.";
            }
        }

        private void EditSelected()
        {
            Profile p = Selected;
            if (p.Kind == "API") { EditApi(p); return; }
            using (NameDialog dialog = new NameDialog("Переименовать профиль", p.Name, dark))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                workflow.Rename(p.Id, dialog.Value);
                Reload(p.Id);
            }
        }

        private void HideSelected()
        {
            if (!workflow.Remove(Selected.Id, false)) return;
            Reload(null);
            footer.Text = "Профиль скрыт. Данные и вход сохранены. Вернуть его можно из «Скрытых профилей».";
        }

        private void ShowHidden()
        {
            using (HiddenProfilesDialog dialog = new HiddenProfilesDialog(workflow.HiddenProfiles, dark))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                workflow.Restore(dialog.ProfileId);
                Reload(dialog.ProfileId);
            }
        }

        private void ShowHistory()
        {
            string message = HistoryDialog.Show(this, workflow.Profiles.Concat(workflow.HiddenProfiles).ToArray(), Selected, ClientKind.VisualStudioCode, launcher, dark);
            if (!String.IsNullOrEmpty(message)) footer.Text = message;
        }

        private void Guard(Action action)
        {
            try { action(); }
            catch (ArgumentException ex) { dialogs.ShowMessage(ex.Message); }
            catch (InvalidOperationException ex) { dialogs.ShowMessage(ex.Message); }
            catch { dialogs.ShowMessage("Операция не завершена. Проверьте доступ к папке профиля и повторите попытку."); }
        }

        private async Task RunUiAsync(Func<Task> action, string operationMessage = null)
        {
            if (busy) return;
            busy = true; sidebar.Enabled = false; actions.Enabled = false;
            refresh.Enabled = refreshAll.Enabled = redeem.Enabled = false; UseWaitCursor = true;
            footer.Text = operationMessage ?? "Выполняется операция. Чтобы отменить вход, закройте отдельную консоль входа Codex.";
            try { await action(); }
            catch (ArgumentException ex) { dialogs.ShowMessage(ex.Message); }
            catch (InvalidOperationException ex) { dialogs.ShowMessage(ex.Message); }
            catch { dialogs.ShowMessage("Операция не завершена. Проверьте Codex CLI и доступ к папке."); }
            finally
            {
                busy = false; sidebar.Enabled = true; UseWaitCursor = false;
                footer.Text = DefaultHint;
                UpdateSelection();
            }
            await LoadProfileLimits();
        }

        private async Task AddAccount()
        {
            using (NameDialog dialog = new NameDialog("Новый аккаунт ChatGPT", "", dark))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                Profile p = workflow.AddAccount(dialog.Value);
                Reload(p.Id);
                await LoginSelected();
            }
        }

        private async Task LoginSelected()
        {
            dialogs.ShowMessage("Завершите официальный вход Codex в браузере. Для отмены закройте отдельное окно консоли входа.\n\nПосле входа можно активировать профиль или открыть с ним отдельного клиента.");
            string id = Selected.Id;
            bool success = await workflow.LoginAsync(id);
            if (success) limits.Remove(id);
            UpdateSelection();
            dialogs.ShowMessage(success ? "Вход подтверждён." : "Вход отменён или не подтверждён. Профиль сохранён для повторной попытки.");
        }

        private async Task RegisterExisting()
        {
            using (FolderBrowserDialog folder = new FolderBrowserDialog
            {
                Description = "Выберите существующую папку CODEX_HOME с выполненным входом",
                ShowNewFolderButton = false
            })
            {
                if (folder.ShowDialog(this) != DialogResult.OK) return;
                using (NameDialog name = new NameDialog("Подключить существующую папку", "Существующий аккаунт", dark))
                {
                    if (name.ShowDialog(this) != DialogResult.OK) return;
                    Profile p = await Task.Run(delegate { return workflow.RegisterExisting(name.Value, folder.SelectedPath); });
                    if (p == null) dialogs.ShowMessage("В выбранной папке нет подтверждённого входа Codex.");
                    else Reload(p.Id);
                }
            }
        }
    }
}
