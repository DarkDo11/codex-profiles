using System;
using System.Xml.Serialization;

namespace CodexProfileSwitcher
{
    [Serializable]
    public sealed class Profile
    {
        public Profile()
        {
        }

        public string Id { get; set; }

        public string Name { get; set; }

        public string Kind { get; set; }

        [XmlElement("CODEX_HOME")]
        public string CodeXHome { get; set; }

        public string ProviderName { get; set; }

        public string BaseUrl { get; set; }

        public string Model { get; set; }

        public DateTime CreatedUtc { get; set; }

        public bool IsExternalHome { get; set; }

        // Retained descriptors authorize existing homes but are absent from the manager list.
        public bool IsRemoved { get; set; }

        public string LegacyHomeAlias { get; set; }

        public bool RequiresBoundApiToken { get; set; }
    }
}
