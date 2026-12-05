using System;
using System.IO;

namespace CodexProfileSwitcher
{
    public static class TokenCommand
    {
        public static int Run(string profileId, SecretStore store, TextWriter output, TextWriter error)
        {
            return Run(profileId, null, store, output, error);
        }

        internal static int Run(string profileId, string endpointBinding, SecretStore store, TextWriter output, TextWriter error)
        {
            if (output == null || error == null) throw new ArgumentNullException("output");
            try
            {
                Guid id;
                if (store == null || !Guid.TryParse(profileId, out id)) throw new InvalidOperationException();
                string normalized = id.ToString("D");
                return ApiProfileEdits.Locked(store.StorageRoot, delegate
                {
                    if (ApiProfileEdits.IsPending(store.StorageRoot, normalized)) throw new InvalidOperationException();
                    Profile profile = new ProfileStore(store.StorageRoot).FindRegistered(normalized);
                    if (profile == null || !String.Equals(profile.Kind, "API", StringComparison.OrdinalIgnoreCase) ||
                        (profile.RequiresBoundApiToken && endpointBinding != CodexConfigWriter.EndpointBinding(profile.BaseUrl)))
                        throw new InvalidOperationException();
                    string key = store.Read(normalized);
                    if (String.IsNullOrEmpty(key)) throw new InvalidOperationException();
                    output.Write(key);
                    output.Flush();
                    return 0;
                });
            }
            catch
            {
                error.WriteLine("The requested API credential is unavailable.");
                return 1;
            }
        }
    }
}
