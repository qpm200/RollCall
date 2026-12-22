namespace RollCallCore
{
    public sealed class RosterEntry
    {
        public string Name { get; }
        public bool IsExcluded { get; }

        public RosterEntry(string name, bool isExcluded = false)
        {
            Name = name ?? string.Empty;
            IsExcluded = isExcluded;
        }

        public RosterEntry WithExcluded(bool isExcluded)
        {
            return IsExcluded == isExcluded ? this : new RosterEntry(Name, isExcluded);
        }
    }
}
