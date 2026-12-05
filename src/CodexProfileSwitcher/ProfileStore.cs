using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml.Serialization;

namespace CodexProfileSwitcher
{
    public sealed class ProfileStore
    {
        private const string MetadataFileName = "profiles.xml";
        private const string ActiveProfileFileName = "active-profile";
        private const string ManagedHomesDirectoryName = "homes";
        private static readonly object ProcessLock = new object();
        private readonly string storageRoot;
        private readonly string managedHomesRoot;
        private readonly bool enforceSocketLimit;
        internal string RootDirectory { get { return storageRoot; } }

        public ProfileStore(string storageRoot)
            : this(storageRoot, null)
        {
        }

        public ProfileStore(string storageRoot, string managedHomesRoot)
        {
            if (String.IsNullOrWhiteSpace(storageRoot))
            {
                throw new ArgumentException("A storage root is required.", "storageRoot");
            }

            this.storageRoot = Path.GetFullPath(storageRoot);
            this.managedHomesRoot = Path.GetFullPath(managedHomesRoot ?? Path.Combine(storageRoot, ManagedHomesDirectoryName));
            enforceSocketLimit = managedHomesRoot != null;
        }

        public string CreateManagedHomePath(string profileId)
        {
            return AllocateManagedHomePath(profileId, null);
        }

        private string AllocateManagedHomePath(string profileId, List<MigrationChange> reservations)
        {
            string id = Guid.Parse(NormalizeProfileId(profileId)).ToString("N");
            lock (ProcessLock)
            {
                List<Profile> registered = LoadRegistered();
                for (int length = 12; length <= 32; length += 4)
                {
                    string candidate = Path.Combine(managedHomesRoot, id.Substring(0, length));
                    if (enforceSocketLimit) ManagedHomePaths.EnsureSocketFits(candidate);
                    if (!Directory.Exists(candidate) && !File.Exists(candidate) &&
                        !registered.Any(profile => String.Equals(NormalizeHomePath(profile.CodeXHome), candidate, StringComparison.OrdinalIgnoreCase)) &&
                        (reservations == null || !reservations.Any(change => String.Equals(change.NewHome, candidate, StringComparison.OrdinalIgnoreCase))))
                        return candidate;
                }
                throw new InvalidOperationException("A distinct managed profile home could not be allocated.");
            }
        }

        public void MigrateManagedHomes(IUserEnvironmentStore environment, IEnvironmentNotifier notifier)
        {
            if (environment == null || notifier == null) throw new ArgumentNullException("environment");
            string legacyRoot = NormalizeHomePath(Path.Combine(storageRoot, ManagedHomesDirectoryName));
            if (String.Equals(legacyRoot, NormalizeHomePath(managedHomesRoot), StringComparison.OrdinalIgnoreCase)) return;
            lock (ProcessLock)
            {
                List<Profile> registered = LoadRegistered();
                // Persist the target and legacy alias before touching the filesystem.
                // The metadata then acts as a write-ahead migration journal: startup
                // can finish whether interruption happened before or after Directory.Move.
                List<MigrationChange> changes = new List<MigrationChange>();
                string previousHome = environment.Get("CODEX_HOME");
                bool hasNewIntent = false;
                foreach (Profile profile in registered)
                {
                    if (profile.IsExternalHome) continue;
                    string currentHome = NormalizeHomePath(profile.CodeXHome);
                    if (!String.IsNullOrWhiteSpace(profile.LegacyHomeAlias))
                    {
                        string alias = NormalizeHomePath(profile.LegacyHomeAlias);
                        if (!IsChildPath(legacyRoot, alias) ||
                            !IsChildPath(NormalizeHomePath(managedHomesRoot), currentHome))
                            throw new ManagedHomeMigrationException("Запись переноса профиля повреждена. Папки профиля не изменены.");
                        changes.Add(new MigrationChange { Profile = profile, OldHome = alias, NewHome = currentHome });
                    }
                    else if (IsChildPath(legacyRoot, currentHome))
                    {
                        string oldHome = currentHome;
                        string newHome = AllocateManagedHomePath(profile.Id, changes);
                        if (enforceSocketLimit) ManagedHomePaths.EnsureSocketFits(newHome);
                        profile.LegacyHomeAlias = oldHome;
                        profile.CodeXHome = newHome;
                        changes.Add(new MigrationChange { Profile = profile, OldHome = oldHome, NewHome = newHome });
                        hasNewIntent = true;
                    }
                }
                if (hasNewIntent)
                {
                    try { WriteRegistered(registered); }
                    catch
                    {
                        throw new ManagedHomeMigrationException("Не удалось сохранить план коротких путей профилей. Исходные папки не изменены.");
                    }
                }

                foreach (MigrationChange change in changes)
                {
                    string parent = Path.GetDirectoryName(change.OldHome);
                    EnsureNoReparsePointsOnPath(parent);
                    EnsureNoReparsePointsOnPath(Path.GetDirectoryName(change.NewHome));
                    if (Directory.Exists(change.OldHome))
                    {
                        FileAttributes oldAttributes = File.GetAttributes(change.OldHome);
                        if ((oldAttributes & FileAttributes.ReparsePoint) != 0)
                        {
                            if (!ManagedHomePaths.IsJunctionTo(change.OldHome, change.NewHome))
                                throw new ManagedHomeMigrationException("Старый путь профиля занят неизвестной ссылкой. Данные не изменены.");
                        }
                        else
                        {
                            EnsureNoReparsePointsOnPath(change.OldHome);
                            if (Directory.Exists(change.NewHome) || File.Exists(change.NewHome))
                                throw new ManagedHomeMigrationException("Короткий путь профиля занят. Исходные данные не перезаписаны.");
                            Directory.CreateDirectory(managedHomesRoot);
                            try { Directory.Move(change.OldHome, change.NewHome); }
                            catch { throw new ManagedHomeMigrationException("Не удалось перенести папку профиля. План сохранён; закройте использующие её окна и повторите запуск."); }
                        }
                    }
                    else if (File.Exists(change.OldHome))
                    {
                        throw new ManagedHomeMigrationException("Старый путь профиля занят файлом. Данные не изменены.");
                    }
                    else if (!Directory.Exists(change.NewHome)) Directory.CreateDirectory(change.NewHome);

                    if (Directory.Exists(change.OldHome))
                    {
                        if (!ManagedHomePaths.IsJunctionTo(change.OldHome, change.NewHome))
                            throw new ManagedHomeMigrationException("Старая папка профиля не указывает на сохранённые данные. Перенос остановлен без удаления файлов.");
                    }
                    else
                    {
                        try { ManagedHomePaths.CreateJunction(change.OldHome, change.NewHome); }
                        catch { throw new ManagedHomeMigrationException("Данные перенесены в короткую папку, но совместимая ссылка ещё не создана. План сохранён; повторно откройте менеджер для завершения переноса."); }
                    }

                    if (enforceSocketLimit) ManagedHomePaths.EnsureSocketFits(change.NewHome);
                }

                MigrationChange environmentChange = changes.FirstOrDefault(change => !String.IsNullOrWhiteSpace(previousHome) &&
                    (String.Equals(NormalizeHomePath(change.OldHome), NormalizeHomePath(previousHome), StringComparison.OrdinalIgnoreCase) ||
                     String.Equals(NormalizeHomePath(change.NewHome), NormalizeHomePath(previousHome), StringComparison.OrdinalIgnoreCase)));
                if (environmentChange != null)
                {
                    try
                    {
                        if (!String.Equals(NormalizeHomePath(previousHome), NormalizeHomePath(environmentChange.NewHome), StringComparison.OrdinalIgnoreCase))
                            environment.Set("CODEX_HOME", environmentChange.NewHome);
                        notifier.NotifyEnvironmentChanged();
                    }
                    catch
                    {
                        throw new ManagedHomeMigrationException("Папки профилей готовы, но CODEX_HOME не удалось обновить. Повторно откройте менеджер; при необходимости примените профиль ещё раз.");
                    }
                }
            }
        }

        public List<Profile> Load()
        {
            return LoadRegistered().Where(profile => !profile.IsRemoved).ToList();
        }

        internal List<Profile> LoadHidden()
        {
            return LoadRegistered().Where(profile => profile.IsRemoved).ToList();
        }

        internal void Restore(string profileId)
        {
            string id = NormalizeProfileId(profileId);
            lock (ProcessLock)
            {
                List<Profile> registered = LoadRegistered();
                Profile profile = registered.FirstOrDefault(item => item.Id == id && item.IsRemoved);
                if (profile == null) throw new InvalidOperationException("Скрытый профиль не найден.");
                profile.IsRemoved = false;
                WriteRegistered(registered);
            }
        }

        internal Profile UpdateApiDetails(Profile changes)
        {
            lock (ProcessLock)
            {
                List<Profile> registered = LoadRegistered();
                Profile profile = registered.FirstOrDefault(item => item.Id == changes.Id && !item.IsRemoved && item.Kind == "API");
                if (profile == null) throw new InvalidOperationException("API-профиль больше не доступен для редактирования.");
                profile.Name = changes.Name;
                profile.ProviderName = changes.ProviderName;
                profile.BaseUrl = changes.BaseUrl;
                profile.Model = changes.Model;
                profile.RequiresBoundApiToken = changes.RequiresBoundApiToken;
                WriteRegistered(registered);
                return profile;
            }
        }

        private List<Profile> LoadRegistered()
        {
            lock (ProcessLock)
            {
                string metadataPath = GetMetadataPath();
                if (!File.Exists(metadataPath))
                {
                    return new List<Profile>();
                }

                try
                {
                    List<Profile> profiles;
                    XmlSerializer serializer = new XmlSerializer(typeof(List<Profile>));
                    using (FileStream stream = File.OpenRead(metadataPath))
                    {
                        profiles = (List<Profile>)serializer.Deserialize(stream);
                    }

                    ValidateProfiles(profiles);
                    return profiles;
                }
                catch
                {
                    // Metadata can contain arbitrary user-provided values. Do not forward parser details.
                    throw new InvalidDataException("Profile metadata could not be loaded.");
                }
            }
        }

        public void Save(List<Profile> profiles)
        {
            if (profiles == null)
            {
                throw new ArgumentNullException("profiles");
            }

            lock (ProcessLock)
            {
                ValidateProfiles(profiles);
                List<Profile> registered = LoadRegistered();
                if (profiles.Any(profile => profile.IsRemoved || registered.Any(existing =>
                    existing.IsRemoved && String.Equals(existing.Id, profile.Id, StringComparison.OrdinalIgnoreCase))))
                {
                    throw new ArgumentException("Retained profile registrations cannot be replaced by a visible save.", "profiles");
                }

                List<Profile> merged = new List<Profile>(profiles);
                foreach (Profile existing in registered)
                {
                    if (!profiles.Any(profile => String.Equals(profile.Id, existing.Id, StringComparison.OrdinalIgnoreCase)))
                    {
                        existing.IsRemoved = true;
                        merged.Add(existing);
                    }
                }
                WriteRegistered(merged);
            }
        }

        // Only explicit full deletion may forget a retained registration. Visible saves retain it.
        internal void Forget(string profileId)
        {
            string normalizedId = NormalizeProfileId(profileId);
            lock (ProcessLock)
            {
                if (String.Equals(ReadActiveProfileId(), normalizedId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Activate another profile before deleting active profile data.");
                List<Profile> registered = LoadRegistered();
                registered.RemoveAll(profile => String.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
                WriteRegistered(registered);
            }
        }

        internal Profile FindRegistered(string profileId)
        {
            string normalizedId = NormalizeProfileId(profileId);
            return LoadRegistered().FirstOrDefault(profile => String.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
        }

        private void WriteRegistered(List<Profile> profiles)
        {
            ValidateProfiles(profiles);
            EnsureStorageRoot();

            string tempPath = GetMetadataPath() + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                XmlSerializer serializer = new XmlSerializer(typeof(List<Profile>));
                using (FileStream stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    serializer.Serialize(stream, profiles);
                    stream.Flush(true);
                }

                ReplaceFile(tempPath, GetMetadataPath());
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw new InvalidOperationException("Profile metadata could not be saved.");
            }

            string activeId = ReadActiveProfileId();
            if (!String.IsNullOrEmpty(activeId) && !profiles.Any(profile => !profile.IsRemoved && String.Equals(profile.Id, activeId, StringComparison.OrdinalIgnoreCase)))
            {
                ClearActiveProfileId();
            }
        }

        public void SetActiveProfileId(string profileId)
        {
            string normalizedId = NormalizeProfileId(profileId);
            lock (ProcessLock)
            {
                List<Profile> profiles = Load();
                if (!profiles.Any(profile => String.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException("The requested profile does not exist.", "profileId");
                }

                EnsureStorageRoot();
                WriteTextAtomically(GetActiveProfilePath(), normalizedId);
            }
        }

        public string GetActiveProfileId()
        {
            lock (ProcessLock)
            {
                string activeId = ReadActiveProfileId();
                if (String.IsNullOrEmpty(activeId))
                {
                    return null;
                }

                try
                {
                    string normalizedId = NormalizeProfileId(activeId);
                    List<Profile> profiles = Load();
                    return profiles.Any(profile => String.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase))
                        ? normalizedId
                        : null;
                }
                catch
                {
                    return null;
                }
            }
        }

        public void Add(Profile profile)
        {
            if (profile == null)
            {
                throw new ArgumentNullException("profile");
            }

            lock (ProcessLock)
            {
                if (String.IsNullOrWhiteSpace(profile.Id))
                {
                    profile.Id = Guid.NewGuid().ToString("D");
                }
                else
                {
                    profile.Id = NormalizeProfileId(profile.Id);
                }

                if (profile.CreatedUtc == default(DateTime))
                {
                    profile.CreatedUtc = DateTime.UtcNow;
                }

                List<Profile> profiles = LoadRegistered();
                if (profiles.Any(existing => String.Equals(existing.Id, profile.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ArgumentException("A profile with this ID already exists.", "profile");
                }

                if (profile.IsRemoved) throw new ArgumentException("New profiles must be visible.", "profile");
                profiles.Add(profile);
                WriteRegistered(profiles);
            }
        }

        public void Remove(string profileId)
        {
            string normalizedId = NormalizeProfileId(profileId);
            lock (ProcessLock)
            {
                List<Profile> profiles = LoadRegistered();
                Profile removed = profiles.FirstOrDefault(profile => String.Equals(profile.Id, normalizedId, StringComparison.OrdinalIgnoreCase));
                if (removed == null || removed.IsRemoved)
                {
                    return;
                }

                removed.IsRemoved = true;
                WriteRegistered(profiles);
            }
        }

        public void DeleteManagedProfileData(string profileId)
        {
            string normalizedId = NormalizeProfileId(profileId);
            lock (ProcessLock)
            {
                Profile profile = FindRegistered(normalizedId);
                if (profile == null)
                {
                    throw new ArgumentException("The requested profile does not exist.", "profileId");
                }
                if (String.Equals(ReadActiveProfileId(), normalizedId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("Activate another profile before deleting active profile data.");
                }
                if (profile.IsExternalHome)
                {
                    throw new InvalidOperationException("External profile data cannot be deleted by the manager.");
                }

                if (String.IsNullOrWhiteSpace(profile.CodeXHome))
                {
                    throw new InvalidOperationException("The profile has no managed home directory.");
                }

                string homesRoot = NormalizeHomePath(Path.Combine(storageRoot, ManagedHomesDirectoryName));
                string homePath = NormalizeHomePath(profile.CodeXHome);
                if (!IsChildPath(homesRoot, homePath) && !IsChildPath(NormalizeHomePath(managedHomesRoot), homePath))
                {
                    throw new InvalidOperationException("The profile home is outside the manager's managed data directory.");
                }

                EnsureNoReparsePointsOnPath(homePath);
                EnsureNoReparsePointsInTree(homePath);

                List<string> retainedHistory = new SharedHistory(this).RetainFiles(profile);

                if (!String.IsNullOrWhiteSpace(profile.LegacyHomeAlias))
                {
                    string alias = NormalizeHomePath(profile.LegacyHomeAlias);
                    if (!IsChildPath(homesRoot, alias) || !ManagedHomePaths.IsJunctionTo(alias, homePath))
                        throw new InvalidOperationException("The legacy profile alias is outside its managed location or no longer points to this profile.");
                    EnsureNoReparsePointsOnPath(Path.GetDirectoryName(alias));
                    // Remove the compatibility alias while its target is still valid.
                    // If home deletion then fails, the persisted intent recreates it on next startup.
                    ManagedHomePaths.DeleteJunction(alias);
                }

                try
                {
                    if (Directory.Exists(homePath)) Directory.Delete(homePath, true);
                    else if (File.Exists(homePath)) File.Delete(homePath);
                }
                finally
                {
                    foreach (string retained in retainedHistory)
                    {
                        string original = Path.Combine(homePath, Path.GetFileName(retained));
                        if (!Directory.Exists(original)) ManagedHomePaths.CreateJunction(original, retained);
                    }
                    if (retainedHistory.Count > 0 && !String.IsNullOrWhiteSpace(profile.LegacyHomeAlias) && !Directory.Exists(profile.LegacyHomeAlias))
                        ManagedHomePaths.CreateJunction(profile.LegacyHomeAlias, homePath);
                }
            }
        }

        public Profile TryRegisterExistingHome(string codexHome, Func<string, bool> isSignedIn)
        {
            if (String.IsNullOrWhiteSpace(codexHome))
            {
                throw new ArgumentException("A Codex home is required.", "codexHome");
            }
            if (isSignedIn == null)
            {
                throw new ArgumentNullException("isSignedIn");
            }

            string fullPath = NormalizeHomePath(codexHome);
            if (!Directory.Exists(fullPath) || !isSignedIn(fullPath))
            {
                return null;
            }

            lock (ProcessLock)
            {
                List<Profile> profiles = LoadRegistered();
                Profile existing = profiles.FirstOrDefault(profile =>
                    !String.IsNullOrWhiteSpace(profile.CodeXHome) &&
                    String.Equals(NormalizeHomePath(profile.CodeXHome), fullPath, StringComparison.OrdinalIgnoreCase));
                if (existing != null)
                {
                    if (existing.IsRemoved)
                    {
                        existing.IsRemoved = false;
                        WriteRegistered(profiles);
                    }
                    return existing;
                }

                Profile profileToAdd = new Profile
                {
                    Id = Guid.NewGuid().ToString("D"),
                    Name = "Existing Codex home",
                    Kind = "ChatGPT",
                    CodeXHome = fullPath,
                    ProviderName = String.Empty,
                    BaseUrl = String.Empty,
                    Model = String.Empty,
                    CreatedUtc = DateTime.UtcNow,
                    IsExternalHome = true
                };
                profiles.Add(profileToAdd);
                WriteRegistered(profiles);
                return profileToAdd;
            }
        }

        private void ValidateProfiles(IList<Profile> profiles)
        {
            if (profiles == null)
            {
                throw new ArgumentNullException("profiles");
            }

            HashSet<string> seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> seenHomePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Profile profile in profiles)
            {
                if (profile == null)
                {
                    throw new ArgumentException("The profile list contains an empty entry.", "profiles");
                }

                profile.Id = NormalizeProfileId(profile.Id);
                if (!seenIds.Add(profile.Id))
                {
                    throw new ArgumentException("Profile IDs must be unique.", "profiles");
                }
                if (String.IsNullOrWhiteSpace(profile.Name))
                {
                    throw new ArgumentException("A profile name is required.", "profiles");
                }
                if (String.IsNullOrWhiteSpace(profile.Kind))
                {
                    throw new ArgumentException("A profile kind is required.", "profiles");
                }
                if (String.IsNullOrWhiteSpace(profile.CodeXHome))
                {
                    throw new ArgumentException("A profile home directory is required.", "profiles");
                }

                string normalizedHomePath = NormalizeHomePath(profile.CodeXHome);
                if (!seenHomePaths.Add(normalizedHomePath))
                {
                    throw new ArgumentException("Each profile must use a distinct home directory.", "profiles");
                }
            }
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

        private static string NormalizeHomePath(string homePath)
        {
            if (String.IsNullOrWhiteSpace(homePath))
            {
                throw new ArgumentException("A profile home directory is required.", "homePath");
            }

            string fullPath = Path.GetFullPath(homePath);
            string pathRoot = Path.GetPathRoot(fullPath);
            if (!String.Equals(fullPath, pathRoot, StringComparison.OrdinalIgnoreCase))
            {
                fullPath = fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            return fullPath;
        }

        private static bool IsChildPath(string parentPath, string candidatePath)
        {
            string prefix = parentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return candidatePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        private sealed class MigrationChange
        {
            public Profile Profile { get; set; }
            public string OldHome { get; set; }
            public string NewHome { get; set; }
        }

        private static void EnsureNoReparsePointsOnPath(string path)
        {
            string currentPath = Path.GetFullPath(path);
            while (!String.IsNullOrEmpty(currentPath))
            {
                FileAttributes attributes;
                if (TryGetFileAttributes(currentPath, out attributes) && (attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException("Managed profile homes cannot include reparse points.");
                }

                string parentPath = Path.GetDirectoryName(currentPath);
                if (String.IsNullOrEmpty(parentPath) || String.Equals(parentPath, currentPath, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
                currentPath = parentPath;
            }
        }

        private static void EnsureNoReparsePointsInTree(string homePath)
        {
            if (!Directory.Exists(homePath))
            {
                return;
            }

            Stack<string> directories = new Stack<string>();
            directories.Push(homePath);
            while (directories.Count > 0)
            {
                string currentDirectory = directories.Pop();
                foreach (string entryPath in Directory.EnumerateFileSystemEntries(currentDirectory))
                {
                    FileAttributes attributes;
                    if (!TryGetFileAttributes(entryPath, out attributes))
                    {
                        continue;
                    }
                    if ((attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        throw new InvalidOperationException("Managed profile homes cannot include reparse points.");
                    }
                    if ((attributes & FileAttributes.Directory) != 0)
                    {
                        directories.Push(entryPath);
                    }
                }
            }
        }

        private static bool TryGetFileAttributes(string path, out FileAttributes attributes)
        {
            try
            {
                attributes = File.GetAttributes(path);
                return true;
            }
            catch (FileNotFoundException)
            {
                attributes = 0;
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                attributes = 0;
                return false;
            }
            catch
            {
                throw new InvalidOperationException("The managed profile path could not be checked safely.");
            }
        }

        private string GetMetadataPath()
        {
            return Path.Combine(storageRoot, MetadataFileName);
        }

        private string GetActiveProfilePath()
        {
            return Path.Combine(storageRoot, ActiveProfileFileName);
        }

        private string ReadActiveProfileId()
        {
            string path = GetActiveProfilePath();
            if (!File.Exists(path))
            {
                return null;
            }

            try
            {
                return File.ReadAllText(path, Encoding.UTF8).Trim();
            }
            catch
            {
                return null;
            }
        }

        private void ClearActiveProfileId()
        {
            TryDeleteFile(GetActiveProfilePath());
        }

        private void EnsureStorageRoot()
        {
            Directory.CreateDirectory(storageRoot);
        }

        private static void WriteTextAtomically(string path, string content)
        {
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, content, new UTF8Encoding(false));
                ReplaceFile(tempPath, path);
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw new InvalidOperationException("The active profile could not be saved.");
            }
        }

        private static void ReplaceFile(string tempPath, string targetPath)
        {
            if (File.Exists(targetPath))
            {
                File.Replace(tempPath, targetPath, null);
            }
            else
            {
                File.Move(tempPath, targetPath);
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Cleanup is best effort; the caller emits only a safe, generic error.
            }
        }
    }
}
