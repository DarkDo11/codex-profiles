using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml.Serialization;

namespace CodexProfileSwitcher
{
    public sealed class PendingApiEdit
    {
        public Profile Previous { get; set; }
        public Profile Updated { get; set; }
        public byte[] ProtectedKey { get; set; }
    }

    internal sealed class ApiProfileEdits
    {
        private readonly ProfileStore store;
        private readonly SecretStore secrets;
        private readonly CodexConfigWriter writer;
        private readonly string pendingPath;
        private readonly string helperPath;

        internal ApiProfileEdits(ProfileStore store, SecretStore secrets, CodexConfigWriter writer)
        {
            this.store = store;
            this.secrets = secrets;
            this.writer = writer;
            pendingPath = Path.Combine(secrets.StorageRoot, "pending-api-edit.xml");
            helperPath = Path.Combine(secrets.StorageRoot, "app", "CodexProfileSwitcher.exe");
        }

        internal Profile Save(Profile updated, string key)
        {
            return Locked(secrets.StorageRoot, delegate
            {
                if (File.Exists(pendingPath)) Complete(ReadPending(pendingPath));
                Profile previous = store.FindRegistered(updated.Id);
                if (previous == null || previous.IsRemoved || previous.Kind != "API" || previous.IsExternalHome)
                    throw new InvalidOperationException("API-профиль больше не доступен для редактирования.");
                updated.CodeXHome = previous.CodeXHome;
                updated.RequiresBoundApiToken = previous.RequiresBoundApiToken || previous.BaseUrl != updated.BaseUrl;
                writer.PrepareApiEdit(previous, updated, helperPath);
                PendingApiEdit edit = new PendingApiEdit
                {
                    Previous = previous,
                    Updated = updated,
                    ProtectedKey = String.IsNullOrEmpty(key) ? null : secrets.Protect(updated.Id, key)
                };
                using (StringWriter buffer = new Utf8StringWriter())
                {
                    new XmlSerializer(typeof(PendingApiEdit)).Serialize(buffer, edit);
                    CodexConfigWriter.WriteAtomically(pendingPath, buffer.ToString());
                }
                return Complete(edit);
            });
        }

        internal void Recover()
        {
            Locked(secrets.StorageRoot, delegate
            {
                if (File.Exists(pendingPath)) Complete(ReadPending(pendingPath));
                return true;
            });
        }

        private Profile Complete(PendingApiEdit edit)
        {
            Profile current = store.FindRegistered(edit.Updated.Id);
            if (current == null || current.Kind != "API" || current.IsRemoved || current.IsExternalHome ||
                edit.Previous.Id != current.Id)
                throw new InvalidOperationException("Не удалось восстановить сохранение API-профиля.");

            edit.Previous.CodeXHome = current.CodeXHome;
            edit.Updated.CodeXHome = current.CodeXHome;
            string config = writer.PrepareApiEdit(edit.Previous, edit.Updated, helperPath);
            CodexConfigWriter.WriteAtomically(Path.Combine(current.CodeXHome, "config.toml"), config);
            if (edit.ProtectedKey != null) secrets.SaveProtected(current.Id, edit.ProtectedKey);
            Profile saved = store.UpdateApiDetails(edit.Updated);
            SharedHistory history = new SharedHistory(store);
            if (history.Enabled) history.Configure(saved);
            File.Delete(pendingPath);
            return saved;
        }

        internal static bool IsPending(string root, string id)
        {
            string path = Path.Combine(root, "pending-api-edit.xml");
            return File.Exists(path) && ReadPending(path).Updated.Id == id;
        }

        private static PendingApiEdit ReadPending(string path)
        {
            using (FileStream stream = File.OpenRead(path))
                return (PendingApiEdit)new XmlSerializer(typeof(PendingApiEdit)).Deserialize(stream);
        }

        internal static T Locked<T>(string root, Func<T> operation)
        {
            string hash = CodexConfigWriter.EndpointBinding(root.TrimEnd('\\', '/').ToUpperInvariant());
            using (Mutex mutex = new Mutex(false, "Global\\CodexProfiles.ApiEdit." + hash))
            {
                try
                {
                    if (!mutex.WaitOne(TimeSpan.FromSeconds(4)))
                        throw new InvalidOperationException("Сохранение API-профиля ещё выполняется.");
                }
                catch (AbandonedMutexException) { }
                try { return operation(); }
                finally { mutex.ReleaseMutex(); }
            }
        }

        private sealed class Utf8StringWriter : StringWriter
        {
            public override Encoding Encoding { get { return Encoding.UTF8; } }
        }
    }
}
