using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace CodexProfileSwitcher
{
    public interface IProcessRunner
    {
        ProcessResult Run(ProcessStartInfo startInfo);

        Process Start(ProcessStartInfo startInfo);
    }

    public sealed class ProcessResult
    {
        public int ExitCode { get; set; }

        public string StandardOutput { get; set; }

        public string StandardError { get; set; }

        public bool Canceled { get; set; }
    }

    public sealed class ProcessRunner : IProcessRunner
    {
        public ProcessResult Run(ProcessStartInfo startInfo)
        {
            if (startInfo == null)
            {
                throw new ArgumentNullException("startInfo");
            }

            startInfo.UseShellExecute = false;
            startInfo.RedirectStandardOutput = true;
            startInfo.RedirectStandardError = true;

            using (Process process = new Process())
            {
                process.StartInfo = startInfo;
                if (!process.Start())
                {
                    throw new InvalidOperationException("The requested process could not be started.");
                }

                Task<string> stdout = process.StandardOutput.ReadToEndAsync();
                Task<string> stderr = process.StandardError.ReadToEndAsync();
                process.WaitForExit();
                Task.WaitAll(stdout, stderr);

                return new ProcessResult
                {
                    ExitCode = process.ExitCode,
                    StandardOutput = stdout.Result,
                    StandardError = stderr.Result,
                    Canceled = false
                };
            }
        }

        public Process Start(ProcessStartInfo startInfo)
        {
            if (startInfo == null)
            {
                throw new ArgumentNullException("startInfo");
            }
            return Process.Start(startInfo);
        }
    }
}
