using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace CodexProfileSwitcher
{
    public sealed class CodexAppServerException : Exception
    {
        public int? ErrorCode { get; private set; }

        internal CodexAppServerException(int? errorCode) : base("Codex app-server could not complete the request.")
        {
            ErrorCode = errorCode;
        }
    }

    // Each connection owns a separate stdio app-server, with requests sent serially.
    public sealed class CodexAppServer : IDisposable
    {
        private readonly Process process;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
        private StreamWriter input;
        private StreamReader output;
        private int requestId;
        private bool disposed;

        public CodexAppServer(string executable, string home) : this(executable, home, false) { }

        public CodexAppServer(string executable, string home, bool experimentalApi)
        {
            ProcessStartInfo startInfo = new ProcessStartInfo(executable, "app-server --listen stdio://")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            startInfo.EnvironmentVariables["CODEX_HOME"] = Path.GetFullPath(home);
            string sharedHistory = SharedHistory.ForHome(home);
            if (sharedHistory != null) startInfo.EnvironmentVariables["CODEX_SQLITE_HOME"] = sharedHistory;
            else startInfo.EnvironmentVariables.Remove("CODEX_SQLITE_HOME");
            foreach (string name in new[] { "OPENAI_API_KEY", "CODEX_API_KEY", "CODEX_ACCESS_TOKEN", "OPENAI_BASE_URL" })
                startInfo.EnvironmentVariables.Remove(name);
            startInfo.EnvironmentVariables["RUST_LOG"] = "off";

            process = new Process { StartInfo = startInfo };
            try
            {
                if (!process.Start()) throw new CodexAppServerException(null);
                process.BeginErrorReadLine();
                input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
                output = process.StandardOutput;
                Request("initialize", new
                {
                    clientInfo = new { name = "codex_profiles", version = "1.0.0" },
                    capabilities = new { experimentalApi = experimentalApi }
                });
                Send(new { method = "initialized" });
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public IDictionary<string, object> Request(string method, object parameters)
        {
            if (disposed) throw new ObjectDisposedException("CodexAppServer");
            int id = ++requestId;
            Dictionary<string, object> message = new Dictionary<string, object> { { "id", id }, { "method", method } };
            if (parameters != null) message.Add("params", parameters);
            Send(message);

            TimeSpan timeout = TimeSpan.FromSeconds(15);
            Stopwatch elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < timeout)
            {
                Task<string> line = output.ReadLineAsync();
                TimeSpan remaining = timeout - elapsed.Elapsed;
                if (remaining <= TimeSpan.Zero || !line.Wait(remaining)) break;
                if (line.Result == null) throw new CodexAppServerException(null);

                IDictionary<string, object> response;
                try { response = json.DeserializeObject(line.Result) as IDictionary<string, object>; }
                catch (ArgumentException) { throw new CodexAppServerException(null); }
                catch (InvalidOperationException) { throw new CodexAppServerException(null); }

                // Other messages (including sparse limit notifications) are unsolicited or for another request.
                if (!Object.Equals(Value(response, "id"), id) || Value(response, "method") != null) continue;
                IDictionary<string, object> result = Value(response, "result") as IDictionary<string, object>;
                if (result != null) return result;

                IDictionary<string, object> error = Value(response, "error") as IDictionary<string, object>;
                // Never pass app-server messages, config details or stderr to the UI or logs.
                throw new CodexAppServerException(Value(error, "code") as int?);
            }
            throw new TimeoutException("Codex app-server response timed out.");
        }

        private void Send(object message)
        {
            input.WriteLine(json.Serialize(message));
        }

        internal static object Value(IDictionary<string, object> dictionary, string name)
        {
            object value;
            return dictionary != null && dictionary.TryGetValue(name, out value) ? value : null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                if (input != null)
                {
                    // Closing stdin asks only this private process to exit normally.
                    try { input.Dispose(); }
                    catch (IOException) { }
                    process.WaitForExit(1000);
                }
            }
            finally
            {
                if (output != null) output.Dispose();
                process.Dispose();
            }
        }
    }
}
