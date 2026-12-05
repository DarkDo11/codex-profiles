using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodexProfileSwitcher
{
    internal sealed class HistoryDialog : Form
    {
        private readonly List<Profile> sources;
        private readonly Profile destination;
        private readonly ClientLauncher launcher;
        private readonly bool dark;
        private readonly ListBox chats;
        private readonly TextBox search;
        private readonly ComboBox client;
        private readonly Label status;
        private readonly Label hint;
        private readonly Button open;
        private readonly Button refresh;
        private readonly Button close;
        private List<SavedChat> saved = new List<SavedChat>();
        private bool busy;

        private HistoryDialog(IEnumerable<Profile> profiles, Profile destination, ClientKind preferredClient,
            ClientLauncher launcher, bool dark)
        {
            sources = profiles.ToList();
            this.destination = destination;
            this.launcher = launcher;
            this.dark = dark;

            string defaultHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            Profile defaultProfile = new Profile { Name = "Стандартная папка Codex", CodeXHome = defaultHome };
            if (Directory.Exists(defaultHome) && !sources.Any(profile => ChatHistory.SameHome(profile, defaultProfile)))
                sources.Add(defaultProfile);

            Text = "История Codex";
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(800, 570);
            MinimumSize = new Size(730, 480);
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowInTaskbar = false;

            Label target = UiStyle.Label("Продолжить в профиле «" + destination.Name + "»", 13, UiStyle.Ink);
            target.AutoSize = false; target.AutoEllipsis = true;
            target.SetBounds(24, 16, 752, 28);
            target.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(target);

            Label searchLabel = UiStyle.Label("Поиск по названию или папке", 9, UiStyle.Muted);
            searchLabel.Location = new Point(24, 54); Controls.Add(searchLabel);
            search = new TextBox { Name = "HistorySearch" };
            search.SetBounds(24, 76, 564, 28);
            search.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            search.TextChanged += delegate { Filter(); };
            Controls.Add(search);
            refresh = UiStyle.Button("Обновить список", false);
            refresh.SetBounds(602, 72, 174, 34);
            refresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            refresh.Click += async delegate { await RefreshHistory(); };
            Controls.Add(refresh);

            chats = new ListBox { Name = "SavedChats", DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 46, IntegralHeight = false };
            chats.SetBounds(24, 118, 752, 312);
            chats.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            chats.DrawItem += DrawChat;
            chats.SelectedIndexChanged += delegate { UpdateAction(); };
            chats.DoubleClick += async delegate { if (open.Enabled) await OpenChat(); };
            Controls.Add(chats);

            status = UiStyle.Label("", 9, UiStyle.Muted);
            status.AutoSize = false; status.AutoEllipsis = true;
            status.SetBounds(24, 436, 752, 20);
            status.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(status);
            hint = UiStyle.Label("", 9, UiStyle.Muted);
            hint.AutoSize = false; hint.SetBounds(24, 458, 752, 46);
            hint.Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            Controls.Add(hint);

            client = UiStyle.Choice("HistoryClient");
            client.Items.Add("Codex в VS Code");
            client.Items.Add("Codex CLI");
            client.SelectedIndex = preferredClient == ClientKind.VisualStudioCode ? 0 : 1;
            client.SetBounds(24, 522, 228, 32);
            client.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            Controls.Add(client);
            open = UiStyle.Button("Открыть чат", true);
            open.SetBounds(395, 514, 220, 38);
            open.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            open.Click += async delegate { await OpenChat(); };
            Controls.Add(open);
            close = UiStyle.Button("Закрыть", false);
            close.SetBounds(628, 514, 148, 38);
            close.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            close.DialogResult = DialogResult.Cancel;
            Controls.Add(close);
            AcceptButton = open;
            CancelButton = close;

            UiStyle.Apply(this, dark);
            UpdateAction();
            Shown += async delegate { await RefreshHistory(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e) { e.Cancel = busy; };
        }

        internal string LastLaunchMessage { get; private set; }

        internal static string Show(Form owner, IEnumerable<Profile> profiles, Profile destination,
            ClientKind client, ClientLauncher launcher, bool dark)
        {
            using (HistoryDialog dialog = new HistoryDialog(profiles, destination, client, launcher, dark))
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.LastLaunchMessage : null;
        }

        private SavedChat Selected { get { return chats.SelectedItem as SavedChat; } }

        private async Task RefreshHistory()
        {
            ClientAvailability codex = launcher.FindClient(ClientKind.CodexCli);
            if (!codex.IsAvailable)
            {
                status.Text = "Для списка чатов нужен установленный Codex CLI.";
                return;
            }
            SetBusy(true);
            status.Text = "Читаю сохранённые чаты из профилей…";
            try
            {
                List<string> errors = new List<string>();
                List<SavedChat> result = await Task.Run(delegate
                {
                    ChatHistory history = new ChatHistory(codex.ExecutablePath);
                    List<SavedChat> found = new List<SavedChat>();
                    foreach (Profile source in sources)
                    {
                        if (!Directory.Exists(source.CodeXHome)) continue;
                        try { found.AddRange(history.List(source)); }
                        catch { errors.Add(source.Name); }
                    }
                    return found.GroupBy(chat => chat.Id).Select(group => group.First())
                        .OrderByDescending(chat => chat.UpdatedAt).ToList();
                });
                saved = result;
                Filter();
                status.Text = errors.Count == 0
                    ? (saved.Count == 0 ? "Сохранённых чатов пока нет." : "Сохранённых чатов: " + saved.Count)
                    : "Часть истории недоступна: " + String.Join(", ", errors);
            }
            finally { SetBusy(false); }
        }

        private void Filter()
        {
            SavedChat previous = Selected;
            string phrase = search.Text.Trim();
            chats.BeginUpdate();
            chats.Items.Clear();
            foreach (SavedChat chat in saved)
            {
                if (Contains(chat.Title, phrase) || Contains(chat.Source.Name, phrase) ||
                    Contains(chat.Folder, phrase) || Contains(chat.Id, phrase))
                    chats.Items.Add(chat);
            }
            if (previous != null && chats.Items.Contains(previous)) chats.SelectedItem = previous;
            chats.EndUpdate();
            UpdateAction();
        }

        private static bool Contains(string value, string phrase)
        {
            return value != null && value.IndexOf(phrase, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void DrawChat(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= chats.Items.Count) return;
            SavedChat chat = (SavedChat)chats.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (SolidBrush background = new SolidBrush(selected ? UiStyle.Selection(dark) : UiStyle.Surface(dark)))
                e.Graphics.FillRectangle(background, e.Bounds);
            Rectangle line = new Rectangle(e.Bounds.X + 8, e.Bounds.Y + 4, e.Bounds.Width - 16, 21);
            TextRenderer.DrawText(e.Graphics, chat.Title, Font, line, UiStyle.TextColor(dark), TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            line.Y += 21;
            string description = (SharedHistory.Same(chat.Source, destination) ? "Общая история" : chat.Source.Name) +
                (String.IsNullOrEmpty(chat.Folder) ? "" : "  ·  " + chat.Folder);
            TextRenderer.DrawText(e.Graphics, description, Font, line, UiStyle.Secondary(dark), TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            e.DrawFocusRectangle();
        }

        private async Task OpenChat()
        {
            SavedChat chat = Selected;
            if (chat == null || busy) return;
            ClientKind kind = client.SelectedIndex == 0 ? ClientKind.VisualStudioCode : ClientKind.CodexCli;
            ClientAvailability available = launcher.FindClient(kind);
            if (!available.IsAvailable) { status.Text = available.Message; return; }
            string id = chat.Id;
            if (!ChatHistory.SameHome(chat.Source, destination) && !SharedHistory.Same(chat.Source, destination))
            {
                SetBusy(true);
                status.Text = "Создаю копию в выбранном профиле…";
                try
                {
                    ClientAvailability codex = launcher.FindClient(ClientKind.CodexCli);
                    if (!codex.IsAvailable) { status.Text = "Для создания копии нужен Codex CLI."; return; }
                    id = await Task.Run(() => new ChatHistory(codex.ExecutablePath).Continue(chat, destination));
                }
                catch (InvalidOperationException failure) { status.Text = failure.Message; return; }
                catch { status.Text = "Codex не подтвердил перенос. Обновите список или откройте исходный чат."; return; }
                finally { SetBusy(false); }
            }
            LaunchResult launch = launcher.LaunchHistory(destination, kind, id, chat.Folder);
            if (!launch.Success)
            {
                if (id != chat.Id)
                {
                    SavedChat copy = new SavedChat { Id = id, Title = chat.Title, Folder = chat.Folder, Source = destination };
                    saved.Insert(0, copy);
                    Filter();
                    chats.SelectedItem = copy;
                }
                status.Text = id == chat.Id ? launch.Message : "Копия сохранена. " + launch.Message;
                return;
            }
            LastLaunchMessage = id == chat.Id ? launch.Message : "Копия создана. " + launch.Message;
            DialogResult = DialogResult.OK;
        }

        private void SetBusy(bool value)
        {
            busy = value;
            close.Enabled = refresh.Enabled = search.Enabled = client.Enabled = chats.Enabled = !value;
            UpdateAction();
        }

        private void UpdateAction()
        {
            SavedChat chat = Selected;
            if (chat == null)
            {
                hint.Text = "Выберите локальный чат Codex.";
                open.Text = "Открыть чат";
                open.Enabled = false;
                return;
            }
            bool same = ChatHistory.SameHome(chat.Source, destination) || SharedHistory.Same(chat.Source, destination);
            open.Text = same ? "Открыть чат" : "Продолжить копию";
            hint.Text = same ? "Откроется исходный чат в выбранном профиле."
                : chat.IsLegacy ? "Codex создаст отдельную ветку с новым ID. Исходная переписка сохранится."
                : chat.HistoryMode == "paginated"
                    ? "Новый чат получит текст сохранённых сообщений. Вложения, история действий инструментов и черновики останутся в исходном чате."
                    : "Для этого формата Codex доступно открытие в исходном профиле.";
            open.Enabled = !busy && (same || chat.IsLegacy || chat.HistoryMode == "paginated");
        }
    }
}
