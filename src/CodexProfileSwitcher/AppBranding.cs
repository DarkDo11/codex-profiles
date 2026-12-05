using System;
using System.Drawing;
using System.IO;
using System.Reflection;

namespace CodexProfileSwitcher
{
    internal static class AppBranding
    {
        private static readonly Lazy<Icon> ApplicationIcon = new Lazy<Icon>(delegate
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("CodexProfileSwitcher.AppIcon.ico"))
            using (Icon icon = new Icon(stream, new Size(256, 256))) return (Icon)icon.Clone();
        });
        internal static Icon Icon { get { return ApplicationIcon.Value; } }
    }
}
