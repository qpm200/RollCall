using System.Collections.Generic;
using System.Text;

namespace RollCallCore
{
    public interface IRosterStore : INameLoader
    {
        RosterFileData LoadRoster(string filePath);
        void SaveRoster(string filePath, IEnumerable<RosterEntry> entries, Encoding encoding = null, string newLine = null);
    }
}
