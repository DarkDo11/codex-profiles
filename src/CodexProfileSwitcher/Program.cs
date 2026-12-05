using System;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace CodexProfileSwitcher
{
    public static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexProfileSwitcher");
            return Run(args, root);
        }

        public static int Run(string[] args, string storageRoot)
        {
            // WinExe has no console by default. Explicitly open the inherited pipe handles.
            using (TextWriter output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)))
            using (TextWriter error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)))
            {
                if ((args.Length == 2 || args.Length == 3) && args[0] == "token")
                {
                    return TokenCommand.Run(args[1], args.Length == 3 ? args[2] : null, new SecretStore(storageRoot), output, error);
                }
                if (args.Length != 0)
                {
                    error.WriteLine("Unknown command.");
                    return 1;
                }
                try
                {
                    using (GuiInstanceGuard guard = GuiInstanceGuard.TryAcquire())
                    {
                        if (guard == null)
                        {
                            MessageBox.Show("Менеджер профилей Codex уже открыт. Перейдите к существующему окну. Второй экземпляр не запущен, чтобы защитить данные профилей.", "Профили Codex", MessageBoxButtons.OK, MessageBoxIcon.Information);
                            return 0;
                        }
                        Application.EnableVisualStyles();
                        Application.SetCompatibleTextRenderingDefault(false);
                        ProfileStore profiles = new ProfileStore(storageRoot, ManagedHomePaths.DefaultRoot);
                        profiles.MigrateManagedHomes(new UserEnvironmentStore(), new WindowsEnvironmentNotifier());
                        ProcessRunner runner = new ProcessRunner();
                        SecretStore secrets = new SecretStore(storageRoot);
                        CodexConfigWriter writer = new CodexConfigWriter();
                        new ApiProfileEdits(profiles, secrets, writer).Recover();
                        new SharedHistory(profiles).Enable(true);
                        using (MainForm form = new MainForm(profiles, secrets, writer, new CodexLogin(runner),
                            new ClientLauncher(profiles, new UserEnvironmentStore(), new WindowsEnvironmentNotifier(), runner)))
                            Application.Run(form);
                        return 0;
                    }
                }
                catch (ManagedHomeMigrationException exception)
                {
                    MessageBox.Show(exception.Message, "Профили Codex", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                catch (IOException exception)
                {
                    MessageBox.Show(exception.Message, "История Codex", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                catch (InvalidOperationException exception)
                {
                    MessageBox.Show(exception.Message, "Профили Codex", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
                catch
                {
                    MessageBox.Show("Не удалось открыть менеджер профилей. Проверьте доступ к локальной папке CodexProfileSwitcher.", "Профили Codex", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    return 1;
                }
            }
        }
    }
}
