using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CodexProfileSwitcher
{
    public sealed class ApiProfileDialog : Form
    {
        private readonly ProfileWorkflow workflow;
        private readonly IUserDialogs dialogs;
        private readonly TextBox name, provider, url, model, key;
        private readonly Profile existing;
        public Profile SavedProfile { get; private set; }
        public ApiProfileDialog(ProfileWorkflow workflow, IUserDialogs dialogs)
            : this(workflow, dialogs, null, false) { }

        public ApiProfileDialog(ProfileWorkflow workflow, IUserDialogs dialogs, Profile existing, bool dark)
        {
            this.workflow = workflow; this.dialogs = dialogs; this.existing = existing;
            Text = existing == null ? "Новый API-профиль" : "Редактировать API-профиль";
            Font = new Font("Segoe UI", 10);
            ClientSize = new Size(540, 535); FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            Label intro = UiStyle.Label(existing == null ? "Подключение к Responses API" : "Настройки Responses API", 17, UiStyle.Ink);
            intro.Location = new Point(26, 20); Controls.Add(intro);
            Label help = UiStyle.Label(existing == null ? "Ключ хранится в Windows DPAPI и не показывается после сохранения."
                : "Оставьте поле ключа пустым, чтобы сохранить текущий ключ.", 9, UiStyle.Muted);
            help.AutoSize = false; help.SetBounds(26, 57, 488, 40); Controls.Add(help);
            name = Field("Название профиля", "ProfileName", 100);
            provider = Field("Название провайдера", "ProviderName", 172);
            url = Field("Base URL Responses API", "BaseUrl", 244);
            model = Field("Модель", "Model", 316);
            key = Field(existing == null ? "API-ключ" : "Новый API-ключ", "ApiKey", 388);
            key.UseSystemPasswordChar = true; key.MaxLength = 16384;
            if (existing != null)
            {
                name.Text = existing.Name;
                provider.Text = existing.ProviderName;
                url.Text = existing.BaseUrl;
                model.Text = existing.Model;
            }
            Button save = UiStyle.Button("Сохранить профиль", true); save.Location = new Point(26, 477); save.Click += delegate { TrySave(); }; Controls.Add(save); AcceptButton = save;
            Button cancel = UiStyle.Button("Отмена", false); cancel.SetBounds(344, 477, 170, 38); cancel.DialogResult = DialogResult.Cancel; Controls.Add(cancel); CancelButton = cancel;
            FormClosed += delegate { key.Clear(); };
            UiStyle.Apply(this, dark);
        }
        private TextBox Field(string title, string controlName, int y)
        {
            Label label = UiStyle.Label(title, 10, UiStyle.Ink); label.Location = new Point(26, y); Controls.Add(label);
            TextBox field = new TextBox { Name = controlName, MaxLength = 200 }; field.SetBounds(26, y + 26, 488, 28); Controls.Add(field); return field;
        }
        public bool TrySave()
        {
            try
            {
                ApiProfileInput input = new ApiProfileInput { Name = name.Text, Provider = provider.Text, BaseUrl = url.Text, Model = model.Text, ApiKey = key.Text };
                SavedProfile = existing == null ? workflow.AddApi(input) : workflow.EditApi(existing.Id, input);
                key.Clear(); DialogResult = DialogResult.OK; return true;
            }
            catch (ArgumentException ex) { dialogs.ShowMessage(ex.Message); return false; }
            catch (InvalidOperationException ex) { dialogs.ShowMessage(ex.Message); return false; }
            catch { dialogs.ShowMessage("Не удалось сохранить профиль. Проверьте доступ к локальной папке данных и повторите попытку."); return false; }
        }
    }

    internal sealed class NameDialog : Form
    {
        private readonly TextBox input;
        public string Value { get { return input.Text; } }
        public NameDialog(string title, string initial, bool dark)
        {
            Text = title; Font = new Font("Segoe UI", 10); BackColor = Color.White; ClientSize = new Size(440, 170);
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; StartPosition = FormStartPosition.CenterParent;
            Label label = UiStyle.Label("Название профиля", 10, UiStyle.Ink); label.Location = new Point(22, 20); Controls.Add(label);
            input = new TextBox { Text = initial, MaxLength = 200 }; input.SetBounds(22, 50, 396, 28); Controls.Add(input);
            Button save = UiStyle.Button("Продолжить", true); save.SetBounds(22, 107, 190, 38); save.Click += delegate {
                if (String.IsNullOrWhiteSpace(input.Text)) { input.Focus(); return; } DialogResult = DialogResult.OK;
            }; Controls.Add(save); AcceptButton = save;
            Button cancel = UiStyle.Button("Отмена", false); cancel.SetBounds(228, 107, 190, 38); cancel.DialogResult = DialogResult.Cancel; Controls.Add(cancel); CancelButton = cancel;
            UiStyle.Apply(this, dark);
        }
    }

    internal sealed class NoticeDialog : Form
    {
        private NoticeDialog(string title, string message, bool confirm, bool dark)
        {
            Text = title; Font = new Font("Segoe UI", 10);
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent;
            Size measured = TextRenderer.MeasureText(message, Font, new Size(480, 0), TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);
            int height = Math.Max(60, Math.Min(measured.Height + 20, 360));
            ClientSize = new Size(540, height + 94);
            TextBox body = new TextBox { Multiline = true, ReadOnly = true, TabStop = false,
                BorderStyle = BorderStyle.None, ScrollBars = measured.Height > 340 ? ScrollBars.Vertical : ScrollBars.None,
                Text = message.Replace("\r\n", "\n").Replace("\n", "\r\n") };
            body.SetBounds(24, 22, 492, height); Controls.Add(body);
            Button accept = UiStyle.Button(confirm ? "Подтвердить" : "ОК", true);
            accept.SetBounds(confirm ? 146 : 366, height + 40, 150, 36);
            accept.DialogResult = DialogResult.OK;
            Controls.Add(accept);
            if (confirm)
            {
                Button cancel = UiStyle.Button("Отмена", false);
                cancel.SetBounds(366, height + 40, 150, 36);
                cancel.DialogResult = DialogResult.Cancel;
                Controls.Add(cancel); AcceptButton = cancel; CancelButton = cancel; ActiveControl = cancel;
            }
            else { AcceptButton = accept; CancelButton = accept; ActiveControl = accept; }
            UiStyle.Apply(this, dark);
            body.BackColor = UiStyle.Background(dark);
        }

        internal static bool Show(Form owner, string title, string text, bool confirm, bool dark)
        {
            using (NoticeDialog dialog = new NoticeDialog(title, text, confirm, dark))
            {
                if (owner == null || !owner.Visible)
                {
                    dialog.StartPosition = FormStartPosition.CenterScreen;
                    return dialog.ShowDialog() == DialogResult.OK;
                }
                Form active = Form.ActiveForm;
                return dialog.ShowDialog(active != null && active.Modal ? active : owner) == DialogResult.OK;
            }
        }
    }

    internal sealed class HiddenProfilesDialog : Form
    {
        internal string ProfileId { get; private set; }

        internal HiddenProfilesDialog(List<Profile> profiles, bool dark)
        {
            Text = "Скрытые профили";
            Font = new Font("Segoe UI", 10);
            ClientSize = new Size(520, 345);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            Label info = UiStyle.Label(profiles.Count == 0 ? "Скрытых профилей пока нет." :
                "Скрытие сохраняет папку, данные входа и ключ. Профиль можно вернуть в список.", 10, UiStyle.Muted);
            info.AutoSize = false; info.SetBounds(22, 19, 476, 45); Controls.Add(info);
            ListBox list = new ListBox { DisplayMember = "Name", IntegralHeight = false };
            list.SetBounds(22, 73, 476, 199);
            foreach (Profile profile in profiles) list.Items.Add(profile);
            Controls.Add(list);
            Button restore = UiStyle.Button("Вернуть в список", true);
            restore.SetBounds(22, 291, 212, 36);
            restore.Enabled = false;
            list.SelectedIndexChanged += delegate { restore.Enabled = list.SelectedIndex >= 0; };
            restore.Click += delegate
            {
                Profile selected = list.SelectedItem as Profile;
                if (selected == null) return;
                ProfileId = selected.Id;
                DialogResult = DialogResult.OK;
            };
            Controls.Add(restore); AcceptButton = restore;
            Button close = UiStyle.Button("Закрыть", false);
            close.SetBounds(358, 291, 140, 36);
            close.DialogResult = DialogResult.Cancel;
            Controls.Add(close); CancelButton = close;
            UiStyle.Apply(this, dark);
        }
    }
}
