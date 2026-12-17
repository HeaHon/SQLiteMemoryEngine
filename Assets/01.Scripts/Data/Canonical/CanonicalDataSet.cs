using System;

namespace SQLiteMemoryEngine.ResearchData.Canonical
{
    /// <summary>저장소 독립적인 V2 논리 데이터셋. Shape·포맷·경로·Scale·Seed는 포함하지 않는다.</summary>
    public sealed class CanonicalDataSet
    {
        public const int SchemaVersion = 2;

        public DataComplexity Complexity { get; }
        public MasterData Master { get; }
        public RuntimeData Runtime { get; }

        public CanonicalDataSet(DataComplexity complexity, MasterData master, RuntimeData runtime)
        {
            Complexity = complexity;
            Master = master ?? throw new ArgumentNullException(nameof(master));
            Runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        }
    }
}
