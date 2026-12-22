using System.Text;

namespace RollCallCore
{
    public sealed class RosterFileData
    {
        public RosterEntry[] Entries { get; }
        public bool FileExists { get; }
        public Encoding DetectedEncoding { get; }
        public string NewLine { get; }

        public RosterFileData(RosterEntry[] entries, bool fileExists, Encoding detectedEncoding, string newLine)
        {
            Entries = entries ?? new RosterEntry[0];
            FileExists = fileExists;
            DetectedEncoding = detectedEncoding ?? new UTF8Encoding(false);
            NewLine = string.IsNullOrEmpty(newLine) ? "\r\n" : newLine;
        }
    }
}
