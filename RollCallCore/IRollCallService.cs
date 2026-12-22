using System;
using System.Collections.Generic;

namespace RollCallCore
{
    public interface IRollCallService : IDisposable
    {
        bool IsRolling { get; }
        int NameCount { get; }
        void LoadNames(IEnumerable<string> names);
        void StartRolling();
        void StopRolling();
        string CurrentName { get; }
        event Action<string> NameChanged;
    }
}
