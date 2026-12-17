using System;

namespace SQLiteMemoryEngine.ResearchData.Canonical
{
    /// <summary>B/C용 Master 수량 프로파일. RuntimeScale과 무관하게 고정된다.</summary>
    public enum MasterProfile { RuntimeDefaultV1 = 1 }

    /// <summary>Runtime 인벤토리 분포 프로파일.</summary>
    public enum DistributionProfile
    {
        FixedV1 = 1,    // 엔티티당 인벤토리 12, 장비 2
        WeightedV1 = 2, // 인벤토리 구간 10/40/40/9/1%, 장비 0~2
    }

    /// <summary>
    /// V2 Canonical 논리 생성 요청. Shape·Format·저장 경로·WorkloadSeed는 포함하지 않는다.
    /// </summary>
    public sealed class CanonicalDataSpec
    {
        public DataScale RuntimeScale = DataScale.S10K;
        public DataComplexity Complexity = DataComplexity.C2_Mid;
        public MasterProfile MasterProfile = MasterProfile.RuntimeDefaultV1;
        public int DataSeed = 42;
        public DistributionProfile Distribution = DistributionProfile.FixedV1;

        /// <summary>검증된 Scale의 정확한 Entity 수.</summary>
        public int RuntimeEntityCount
        {
            get
            {
                Validate();
                return (int)RuntimeScale;
            }
        }

        /// <summary>지원 범위 밖의 입력을 생성 전에 거부한다.</summary>
        public void Validate()
        {
            // DataScale에는 S100/S1K/S10K/S100K만 선언돼 있으므로 S1M 등 임의 값은 여기서 거부된다.
            if (!Enum.IsDefined(typeof(DataScale), RuntimeScale))
                throw new ArgumentException($"지원하지 않는 RuntimeScale: {(int)RuntimeScale}", nameof(RuntimeScale));
            if (!Enum.IsDefined(typeof(DataComplexity), Complexity))
                throw new ArgumentException($"지원하지 않는 Complexity: {(int)Complexity}", nameof(Complexity));
            if (!Enum.IsDefined(typeof(MasterProfile), MasterProfile))
                throw new ArgumentException($"지원하지 않는 MasterProfile: {(int)MasterProfile}", nameof(MasterProfile));
            if (!Enum.IsDefined(typeof(DistributionProfile), Distribution))
                throw new ArgumentException($"지원하지 않는 DistributionProfile: {(int)Distribution}", nameof(Distribution));
        }

        public CanonicalDataSpec Clone() => (CanonicalDataSpec)MemberwiseClone();

        public override string ToString() => $"{RuntimeScale}/{Complexity}/{Distribution}/seed={DataSeed}";
    }
}
