namespace RollCallCore
{
    public interface IWeightStateStore
    {
        DynamicWeightSnapshot Load(string filePath);
        void Save(string filePath, DynamicWeightSnapshot snapshot);
    }
}
