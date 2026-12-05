using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace CodexProfileSwitcher
{
    public sealed class SecretStore
    {
        private readonly string storageRoot;

        public SecretStore(string storageRoot)
        {
            if (String.IsNullOrWhiteSpace(storageRoot))
            {
                throw new ArgumentException("A storage root is required.", "storageRoot");
            }
            this.storageRoot = Path.GetFullPath(storageRoot);
        }

        internal string StorageRoot { get { return storageRoot; } }

        public void Save(string profileId, string apiKey)
        {
            SaveProtected(profileId, Protect(profileId, apiKey));
        }

        internal byte[] Protect(string profileId, string apiKey)
        {
            string normalizedId = NormalizeProfileId(profileId);
            if (String.IsNullOrEmpty(apiKey))
            {
                throw new ArgumentException("An API key is required.", "apiKey");
            }

            byte[] plainBytes = Encoding.UTF8.GetBytes(apiKey);
            byte[] entropy = Encoding.UTF8.GetBytes(normalizedId);
            try
            {
                return ProtectedData.Protect(plainBytes, entropy, DataProtectionScope.CurrentUser);
            }
            finally
            {
                Array.Clear(plainBytes, 0, plainBytes.Length);
                Array.Clear(entropy, 0, entropy.Length);
            }
        }

        internal void SaveProtected(string profileId, byte[] protectedBytes)
        {
            string normalizedId = NormalizeProfileId(profileId);
            string tempPath = null;
            try
            {
                string secretDirectory = GetSecretDirectory();
                Directory.CreateDirectory(secretDirectory);
                string destination = GetSecretPath(normalizedId);
                tempPath = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(tempPath, protectedBytes);
                if (File.Exists(destination))
                {
                    File.Replace(tempPath, destination, null);
                }
                else
                {
                    File.Move(tempPath, destination);
                }
            }
            catch
            {
                if (tempPath != null)
                {
                    TryDeleteFile(tempPath);
                }
                throw new InvalidOperationException("The API key could not be saved.");
            }
        }

        public string Read(string profileId)
        {
            string normalizedId = NormalizeProfileId(profileId);
            string path = GetSecretPath(normalizedId);
            if (!File.Exists(path))
            {
                return null;
            }

            byte[] protectedBytes = null;
            byte[] entropy = Encoding.UTF8.GetBytes(normalizedId);
            byte[] plainBytes = null;
            try
            {
                protectedBytes = File.ReadAllBytes(path);
                plainBytes = ProtectedData.Unprotect(protectedBytes, entropy, DataProtectionScope.CurrentUser);
                return Encoding.UTF8.GetString(plainBytes);
            }
            catch
            {
                // Never surface DPAPI or file parser details near credentials.
                throw new InvalidOperationException("The API key could not be read.");
            }
            finally
            {
                if (protectedBytes != null) { Array.Clear(protectedBytes, 0, protectedBytes.Length); }
                Array.Clear(entropy, 0, entropy.Length);
                if (plainBytes != null) { Array.Clear(plainBytes, 0, plainBytes.Length); }
            }
        }

        public void Delete(string profileId)
        {
            string normalizedId = NormalizeProfileId(profileId);
            try
            {
                TryDeleteFile(GetSecretPath(normalizedId));
            }
            catch
            {
                throw new InvalidOperationException("The API key could not be deleted.");
            }
        }

        private string GetSecretDirectory()
        {
            return Path.Combine(storageRoot, "secrets");
        }

        private string GetSecretPath(string profileId)
        {
            return Path.Combine(GetSecretDirectory(), profileId + ".bin");
        }

        private static string NormalizeProfileId(string profileId)
        {
            Guid id;
            if (String.IsNullOrWhiteSpace(profileId) || !Guid.TryParse(profileId, out id))
            {
                throw new ArgumentException("A valid profile ID is required.", "profileId");
            }
            return id.ToString("D");
        }

        private static void TryDeleteFile(string path)
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
