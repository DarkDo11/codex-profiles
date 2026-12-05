using System;
using System.Diagnostics;
using System.IO;

namespace CodexProfileSwitcher
{
    public sealed class LoginStatus
    {
        public bool IsSignedIn { get; internal set; }
        public string Message { get; internal set; }
    }

    public sealed class LoginResult
    {
        public bool Success { get; internal set; }
        public bool Canceled { get; internal set; }
        public LoginStatus Status { get; internal set; }
        public string Message { get; internal set; }
    }

    public sealed class CodexLogin
    {
        private readonly IProcessRunner processRunner;

        public CodexLogin(IProcessRunner processRunner)
        {
            if (processRunner == null) throw new ArgumentNullException("processRunner");
            this.processRunner = processRunner;
        }

        // Runs synchronously; desktop callers must use a worker thread. The user can
        // cancel the official browser flow by closing its dedicated login console.
        public LoginResult Start(string codexPath, Profile profile)
        {
            ValidateProfile(codexPath, profile);
            string home = Path.GetFullPath(profile.CodeXHome);
            string defaultHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            string inheritedHome = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (profile.IsExternalHome || SamePath(home, defaultHome) ||
                (!String.IsNullOrWhiteSpace(inheritedHome) && SamePath(home, inheritedHome)))
                throw new ArgumentException("New logins require an isolated managed home.", "profile");

            LoginResult result = new LoginResult { Status = SignedOut(), Message = "Login did not complete." };
            try
            {
                Directory.CreateDirectory(home);
                using (Process process = processRunner.Start(CreateStartInfo(codexPath, home, "login", false)))
                {
                    if (process == null) return result;
                    process.WaitForExit();
                    result.Canceled = process.ExitCode == unchecked((int)0xC000013A);
                    if (process.ExitCode != 0) return result;
                }
                result.Status = CheckStatus(codexPath, profile);
                result.Success = result.Status.IsSignedIn;
                result.Message = result.Success ? "Signed in." : "Login could not be verified.";
            }
            catch
            {
                // CLI output and exception details can contain account or credential data.
                result.Message = "Login could not be completed.";
            }
            return result;
        }

        public LoginStatus CheckStatus(string codexPath, Profile profile)
        {
            ValidateProfile(codexPath, profile);
            try
            {
                ProcessResult result = processRunner.Run(CreateStartInfo(codexPath,
                    Path.GetFullPath(profile.CodeXHome), "login status", true));
                bool signedIn = result != null && !result.Canceled && result.ExitCode == 0;
                return new LoginStatus { IsSignedIn = signedIn, Message = signedIn ? "Signed in." : "Not signed in." };
            }
            catch
            {
                return SignedOut();
            }
        }

        private static LoginStatus SignedOut()
        {
            return new LoginStatus { IsSignedIn = false, Message = "Not signed in." };
        }

        private static ProcessStartInfo CreateStartInfo(string codexPath, string home, string arguments, bool hidden)
        {
            ProcessStartInfo info = new ProcessStartInfo(codexPath, arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = hidden;
            info.EnvironmentVariables["CODEX_HOME"] = home;
            return info;
        }

        private static void ValidateProfile(string codexPath, Profile profile)
        {
            if (String.IsNullOrWhiteSpace(codexPath)) throw new ArgumentException("A Codex executable is required.", "codexPath");
            if (profile == null || String.IsNullOrWhiteSpace(profile.CodeXHome) ||
                !Path.IsPathRooted(profile.CodeXHome) || !String.Equals(profile.Kind, "ChatGPT", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("A ChatGPT profile with an absolute home path is required.", "profile");
        }

        private static bool SamePath(string first, string second)
        {
            return String.Equals(Path.GetFullPath(first).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(second).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
        }
    }
}
