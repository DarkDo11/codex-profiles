using System;
using System.Security.Principal;
using System.Threading;

namespace CodexProfileSwitcher
{
    // Held for the lifetime of the GUI. Token helpers intentionally never acquire it.
    public sealed class GuiInstanceGuard : IDisposable
    {
        private Mutex mutex;

        private GuiInstanceGuard(Mutex mutex) { this.mutex = mutex; }

        public static GuiInstanceGuard TryAcquire()
        {
            string userSid;
            using (WindowsIdentity identity = WindowsIdentity.GetCurrent())
                userSid = identity.User.Value;
            // Global namespace covers separate Windows sessions for the same user.
            Mutex candidate = new Mutex(false, @"Global\CodexProfileSwitcher.Gui." + userSid);
            bool acquired = false;
            try
            {
                try { acquired = candidate.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                return acquired ? new GuiInstanceGuard(candidate) : null;
            }
            finally { if (!acquired) candidate.Dispose(); }
        }

        public void Dispose()
        {
            if (mutex == null) return;
            Mutex owned = mutex;
            mutex = null;
            try { owned.ReleaseMutex(); }
            finally { owned.Dispose(); }
        }
    }
}
