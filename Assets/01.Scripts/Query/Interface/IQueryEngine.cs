using System;

public interface IQueryEngine
{
    string FormatName { get; }

    // 검증 및 범용 콘솔 출력용 (QueryResult 반환)
    QueryResult Execute(QuerySpec query);
}

/// <summary>
/// 커넥션 Open/Close 및 쿼리 컴파일 비용을 측정에서 분리하기 위한 세션 인터페이스.
/// Warmup + N회 반복 측정 시 재사용한다.
/// </summary>
public interface IQueryBenchmarkSession : IDisposable
{
    string FormatName { get; }

    // 1. 정확도 검증용 (측정 루프 밖에서 1회 실행)
    QueryResult ExecuteForVerification(QuerySpec query);

    // 2. 순수 성능/GC 측정용 사전 준비 (SQL 컴파일, BsonExpression 빌드, 키 바이트 인코딩 등)
    void Prepare(QuerySpec query);

    // 3. 공정한 성능/GC 측정용 실행.
    //    엔진별 최적화 경로를 사용하되, 모든 구현은 동일한 QuerySpec의
    //    필터/관계/Projection/정렬 의미를 수행하고 실제 QueryResult를 반환한다.
    QueryResult ExecuteForMeasurement(QuerySpec query);
}
