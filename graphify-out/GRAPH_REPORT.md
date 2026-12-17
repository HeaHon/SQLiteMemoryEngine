# Graph Report - SQLiteMemoryEngine  (2026-12-10)

## Corpus Check
- cluster-only mode — file stats not available

## Summary
- 1565 nodes · 3150 edges · 96 communities (75 shown, 21 thin omitted)
- Extraction: 93% EXTRACTED · 7% INFERRED · 0% AMBIGUOUS · INFERRED: 234 edges (avg confidence: 0.82)
- Token cost: 0 input · 0 output

## Graph Freshness
- Built from commit: `65b82e0a`
- Run `git rev-parse HEAD` and compare to check if the graph is stale.
- Run `graphify update .` after code changes (no API cost).

## Community Hubs (Navigation)
- Community 0
- Community 1
- Community 2
- Community 3
- Community 4
- Community 5
- Community 6
- Community 7
- Community 8
- Community 9
- Community 10
- Community 11
- Community 12
- Community 13
- Community 14
- Community 15
- Community 17
- Community 18
- Community 19
- Community 20
- Community 21
- Community 22
- Community 23
- Community 24
- Community 25
- Community 26
- Community 27
- Community 28
- Community 29
- Community 30
- Community 31
- Community 32
- Community 33
- Community 34
- Community 35
- Community 36
- Community 37
- Community 38
- Community 40
- Community 41
- Community 42
- Community 43
- Community 44
- Community 45
- Community 46
- Community 47
- Community 48
- Community 49
- Community 50
- Community 51
- Community 52
- Community 53
- Community 54
- Community 55
- Community 56
- Community 57
- Community 58
- Community 59
- Community 60
- Community 61
- Community 62
- Community 63
- Community 64
- Community 65
- Community 66
- Community 67
- Community 68
- Community 69
- Community 70
- Community 71
- Community 72
- Community 73
- Community 74
- Community 75
- Community 76
- Community 77
- Community 78
- Community 79
- Community 80
- Community 81
- Community 82
- Community 83
- Community 84
- Community 85
- Community 86
- Community 87
- Community 88
- Community 89
- Community 90
- Community 91
- Community 92
- Community 93
- Community 94
- Community 95

## God Nodes (most connected - your core abstractions)
1. `QuerySpec` - 79 edges
2. `QueryResult` - 64 edges
3. `BenchmarkQueryLogEntry` - 61 edges
4. `SqliteNativeConnection` - 51 edges
5. `BenchmarkDataSpec` - 36 edges
6. `BenchmarkRuntimeUI` - 36 edges
7. `BenchmarkBulkLoadLogEntry` - 34 edges
8. `RocksDbQueryEngine` - 32 edges
9. `DataShape` - 32 edges
10. `BenchmarkTestManager` - 32 edges

## Surprising Connections (you probably didn't know these)
- `SqliteNativeLoader` --implements--> `IDataLoader`  [EXTRACTED]
  Assets/01.Scripts/Bulk Loading/DataLoaders.cs → Assets/01.Scripts/Bulk Loading/BenchmarkRunner.cs
- `SqliteNativeQueryEngine` --implements--> `IQueryBenchmarkSession`  [EXTRACTED]
  Assets/01.Scripts/Query/QueryEngines/SqliteNativeQueryEngine.cs → Assets/01.Scripts/Query/Interface/IQueryEngine.cs
- `SqliteNativeQueryEngine` --implements--> `IQueryEngine`  [EXTRACTED]
  Assets/01.Scripts/Query/QueryEngines/SqliteNativeQueryEngine.cs → Assets/01.Scripts/Query/Interface/IQueryEngine.cs
- `SqliteNativeQueryEngine` --references--> `SqlCompilation`  [EXTRACTED]
  Assets/01.Scripts/Query/QueryEngines/SqliteNativeQueryEngine.cs → Assets/01.Scripts/Query/QuerySpec.cs
- `LiteDbQueryEngine` --implements--> `IQueryBenchmarkSession`  [EXTRACTED]
  Assets/01.Scripts/Query/QueryEngines/LiteDbQueryEngine.cs → Assets/01.Scripts/Query/Interface/IQueryEngine.cs

## Import Cycles
- None detected.

## Communities (96 total, 21 thin omitted)

### Community 0 - "Community 0"
Cohesion: 0.11
Nodes (7): SqliteNativeLoader, FormatName, SqliteNativeQueryEngine, FormatName, SqliteNativeConnection, IsOpen, LastError

### Community 1 - "Community 1"
Cohesion: 0.03
Nodes (58): BenchmarkQueryLogEntry, AllocatedBytesPerOp, AllocationMeasurementNote, AllocationMeasurementSupported, AverageMs, BaselineEngine, Complexity, ComplexityLevel (+50 more)

### Community 2 - "Community 2"
Cohesion: 0.09
Nodes (18): RawBinaryQueryEngine, BinaryCursor, Position, FormatName, TableIndex, QueryComparison, Equal, GreaterThan (+10 more)

### Community 3 - "Community 3"
Cohesion: 0.06
Nodes (24): IDataLoader, FormatName, FlatBuffersLoader, FormatName, FlatBuffersQueryLoader, FormatName, JsonFileLoader, FormatName (+16 more)

### Community 4 - "Community 4"
Cohesion: 0.09
Nodes (17): SqliteOrmQueryLoader, FormatName, IQueryBenchmarkSession, FormatName, IQueryEngine, FormatName, SqliteORMQueryEngine, FormatName (+9 more)

### Community 5 - "Community 5"
Cohesion: 0.06
Nodes (29): TargetComplexity, All, C1_Low, C2_Mid, C3_High, None, TargetScale, All (+21 more)

### Community 8 - "Community 8"
Cohesion: 0.08
Nodes (20): QueryJoin, Alias, IsLeftJoin, LeftExpression, RightExpression, Table, QueryOperation, PartialFieldAccess (+12 more)

### Community 9 - "Community 9"
Cohesion: 0.06
Nodes (32): BenchmarkBulkLoadLogEntry, AllocationMeasurementNote, AllocationMeasurementSupported, CollectionCount, CollectionCountGen0, CollectionCountGen1, CollectionCountGen2, Complexity (+24 more)

### Community 10 - "Community 10"
Cohesion: 0.06
Nodes (32): dependencies, depth, source, url, version, dependencies, depth, source (+24 more)

### Community 11 - "Community 11"
Cohesion: 0.07
Nodes (32): dependencies, depth, source, version, dependencies, depth, source, version (+24 more)

### Community 13 - "Community 13"
Cohesion: 0.07
Nodes (30): dependencies, depth, source, version, dependencies, depth, source, version (+22 more)

### Community 14 - "Community 14"
Cohesion: 0.09
Nodes (23): DocCharacter_C3, character_id, guild_id, inventories, name, DocDataSet_C3, users, DocEffect_C3 (+15 more)

### Community 15 - "Community 15"
Cohesion: 0.07
Nodes (26): com.cysharp.unitask@https://github.com/Cysharp/UniTask.gi..., com.github-glitchenzo.nugetforunity@https://github.com/GlitchEnzo/NuGetFo..., com.unity.ai.navigation@2.0.12, com.unity.collab-proxy@2.12.4, com.unity.modules.accessibility@1.0.0, com.unity.modules.unityanalytics@1.0.0, com.unity.modules.unitywebrequesttexture@1.0.0, com.unity.modules.unitywebrequestwww@1.0.0 (+18 more)

### Community 17 - "Community 17"
Cohesion: 0.09
Nodes (26): dependencies, depth, source, url, version, dependencies, depth, source (+18 more)

### Community 18 - "Community 18"
Cohesion: 0.08
Nodes (26): dependencies, depth, source, version, dependencies, depth, source, version (+18 more)

### Community 19 - "Community 19"
Cohesion: 0.10
Nodes (15): BenchmarkDataSpec, BaseFileName, Complexity, ComplexityStr, Count, MaxChildrenPerEntity, MinChildrenPerEntity, Scale (+7 more)

### Community 21 - "Community 21"
Cohesion: 0.08
Nodes (23): SqliteDocRelationC1Row, item_id, name, tag_name, SqliteDocRelationC2Row, character_id, instance_id, item_name (+15 more)

### Community 22 - "Community 22"
Cohesion: 0.09
Nodes (25): dependencies, com.unity.inputsystem@1.19.0, com.unity.modules.ai@1.0.0, com.unity.modules.screencapture@1.0.0, com.unity.modules.terrainphysics@1.0.0, com.unity.modules.tilemap@1.0.0, com.unity.modules.ui@1.0.0, com.unity.modules.umbra@1.0.0 (+17 more)

### Community 23 - "Community 23"
Cohesion: 0.08
Nodes (24): com.unity.modules.animation@1.0.0, com.unity.modules.imageconversion@1.0.0, com.unity.modules.imgui@1.0.0, com.unity.modules.jsonserialize@1.0.0, com.unity.modules.physics@1.0.0, com.unity.modules.physics2d@1.0.0, com.unity.modules.terrain@1.0.0, com.unity.modules.uielements@1.0.0 (+16 more)

### Community 24 - "Community 24"
Cohesion: 0.11
Nodes (22): RelDataSet_C3, RelItemEffectLink_C3, effect_id, item_id, RelMasterEffect_C3, effect_id, effect_type, value (+14 more)

### Community 25 - "Community 25"
Cohesion: 0.10
Nodes (22): depth, source, version, dependencies, depth, source, version, dependencies (+14 more)

### Community 26 - "Community 26"
Cohesion: 0.16
Nodes (15): DataShape, Document, Relational, Sparse, BulkLoadModuleBase, Shape, BulkLoadRegistry, DocumentBulkLoadModule (+7 more)

### Community 27 - "Community 27"
Cohesion: 0.10
Nodes (16): LiteDbQueryLoader, FormatName, QuerySpec, Alias, ComplexityLevel, Joins, Operation, OrderByDescending (+8 more)

### Community 28 - "Community 28"
Cohesion: 0.10
Nodes (21): dependencies, depth, source, version, dependencies, depth, source, version (+13 more)

### Community 29 - "Community 29"
Cohesion: 0.11
Nodes (10): FlatBuffersFormatBuilder, FormatName, JsonFormatBuilder, FormatName, IsLegacyFormat, MessagePackFormatBuilder, FormatName, IsLegacyFormat (+2 more)

### Community 30 - "Community 30"
Cohesion: 0.11
Nodes (17): SqliteDocCharC2Row, character_id, cur_hp, level, name, SqliteDocUserC3Row, account_name, created_at (+9 more)

### Community 32 - "Community 32"
Cohesion: 0.11
Nodes (18): dependencies, depth, source, url, version, dependencies, depth, dependencies (+10 more)

### Community 33 - "Community 33"
Cohesion: 0.21
Nodes (6): BenchmarkDataGenerator, IDataFormatBuilder, FormatName, IsLegacyFormat, IDataSetGenerator, Shape

### Community 34 - "Community 34"
Cohesion: 0.21
Nodes (5): BenchmarkProgress, ThreadSafeBenchmarkProgress, EngineCount, EngineIndex, EngineName

### Community 35 - "Community 35"
Cohesion: 0.14
Nodes (16): RelDataSet_C2, RelItemTag_C2, item_id, tag_name, RelRuntimeCharacter_C2, character_id, cur_hp, level (+8 more)

### Community 36 - "Community 36"
Cohesion: 0.14
Nodes (15): DocCharacter_C2, character_id, cur_hp, inventories, level, name, DocDataSet_C2, characters (+7 more)

### Community 37 - "Community 37"
Cohesion: 0.14
Nodes (15): RelDataSet_C1, RelMasterItem_C1, atk, item_id, item_type, name, price, rarity (+7 more)

### Community 38 - "Community 38"
Cohesion: 0.15
Nodes (13): TargetFormat, All, FlatBuffers, JSON, LiteDB, MessagePack, None, RawBinary (+5 more)

### Community 41 - "Community 41"
Cohesion: 0.13
Nodes (15): dependencies, depth, source, version, dependencies, depth, source, version (+7 more)

### Community 42 - "Community 42"
Cohesion: 0.13
Nodes (15): dependencies, depth, source, version, dependencies, depth, source, version (+7 more)

### Community 43 - "Community 43"
Cohesion: 0.14
Nodes (11): BenchmarkProgressStage, Canceled, Completed, Failed, Finalizing, Measurement, Preparing, Verification (+3 more)

### Community 45 - "Community 45"
Cohesion: 0.24
Nodes (5): SqliteFormatBuilder, FormatName, SqlDocItemTagRow_C1, item_id, tag_name

### Community 46 - "Community 46"
Cohesion: 0.15
Nodes (12): SqlSparseAttrRow, attr_key, attr_value, owner_id, SqlSparseEntityRow_C2, category, entity_id, name (+4 more)

### Community 47 - "Community 47"
Cohesion: 0.21
Nodes (3): BenchmarkLogger, LogFilePath, LogFolderPath

### Community 48 - "Community 48"
Cohesion: 0.20
Nodes (9): BulkLoadContext, BaseFileName, Complexity, ComplexityStr, Scale, ScaleStr, Shape, ShapeStr (+1 more)

### Community 49 - "Community 49"
Cohesion: 0.21
Nodes (8): DataSetGeneratorBase, Shape, DocumentDataSetGenerator, Shape, RelationalDataSetGenerator, Shape, SparseDataSetGenerator, Shape

### Community 50 - "Community 50"
Cohesion: 0.17
Nodes (12): dependencies, depth, source, version, dependencies, depth, source, url (+4 more)

### Community 51 - "Community 51"
Cohesion: 0.20
Nodes (4): DataComplexity, C1_Low, C2_Mid, C3_High

### Community 52 - "Community 52"
Cohesion: 0.20
Nodes (10): DocDataSet_C1, items, DocItem_C1, atk, item_id, item_type, name, price (+2 more)

### Community 53 - "Community 53"
Cohesion: 0.18
Nodes (11): dependencies, depth, source, url, version, dependencies, depth, source (+3 more)

### Community 54 - "Community 54"
Cohesion: 0.18
Nodes (11): dependencies, depth, source, version, dependencies, depth, source, version (+3 more)

### Community 55 - "Community 55"
Cohesion: 0.20
Nodes (9): SqlDocCharRow_C3, character_id, guild_id, name, user_id, SqlDocUserRow_C3, account_name, created_at (+1 more)

### Community 56 - "Community 56"
Cohesion: 0.20
Nodes (10): dependencies, depth, source, version, dependencies, depth, source, version (+2 more)

### Community 57 - "Community 57"
Cohesion: 0.20
Nodes (10): dependencies, depth, source, version, dependencies, depth, source, version (+2 more)

### Community 58 - "Community 58"
Cohesion: 0.22
Nodes (8): SqlDocCharRow_C2, character_id, cur_hp, level, name, SqlDocInvTagRow_C2, instance_id, tag_name

### Community 60 - "Community 60"
Cohesion: 0.25
Nodes (8): SparseDataSet_C2, entities, SparseEntity_C2, category, entity_id, metadata, name, stats

### Community 61 - "Community 61"
Cohesion: 0.25
Nodes (8): SparseDataSet_C3, events, SparseEventLog_C3, event_id, event_type, payload, timestamp, user_id

### Community 62 - "Community 62"
Cohesion: 0.22
Nodes (9): SqliteRelationC3Row, account_name, character_id, character_name, effect_type, instance_id, item_id, item_name (+1 more)

### Community 63 - "Community 63"
Cohesion: 0.29
Nodes (7): SparseDataSet_C1, items, SparseItem_C1, attributes, item_id, item_type, name

### Community 64 - "Community 64"
Cohesion: 0.25
Nodes (8): RelMasterItem_C2, base_atk, item_code, item_id, item_type, name, rarity, req_level

### Community 65 - "Community 65"
Cohesion: 0.36
Nodes (3): TableDescriptor, BinaryDecoder, KeyPrefix

### Community 66 - "Community 66"
Cohesion: 0.29
Nodes (7): SqlDocInvRow_C2, character_id, instance_id, item_id, item_name, quantity, rarity

### Community 67 - "Community 67"
Cohesion: 0.29
Nodes (7): SqlDocInvRow_C3, character_id, durability, instance_id, item_id, item_name, rarity

### Community 68 - "Community 68"
Cohesion: 0.29
Nodes (7): SqlDocItemRow_C1, atk, item_id, item_type, name, price, rarity

### Community 69 - "Community 69"
Cohesion: 0.29
Nodes (7): SqliteDocItemC1Row, atk, item_id, item_type, name, price, rarity

### Community 70 - "Community 70"
Cohesion: 0.29
Nodes (7): SqliteRelationC2Row, character_id, character_name, instance_id, item_id, item_name, quantity

### Community 71 - "Community 71"
Cohesion: 0.29
Nodes (7): dependencies, depth, source, url, version, com.unity.nuget.mono-cecil@1.11.6, com.unity.nuget.mono-cecil

### Community 72 - "Community 72"
Cohesion: 0.29
Nodes (7): dependencies, depth, source, url, version, com.unity.searcher, com.unity.searcher

### Community 73 - "Community 73"
Cohesion: 0.33
Nodes (5): DataScale, S100, S100K, S10K, S1K

### Community 75 - "Community 75"
Cohesion: 0.33
Nodes (6): SqliteSparseRelationRow, attr_key, attr_value, entity_id, item_id, name

### Community 76 - "Community 76"
Cohesion: 0.33
Nodes (6): dependencies, depth, hash, source, version, com.cysharp.unitask

### Community 77 - "Community 77"
Cohesion: 0.33
Nodes (6): dependencies, depth, hash, source, version, com.github-glitchenzo.nugetforunity

### Community 78 - "Community 78"
Cohesion: 0.33
Nodes (6): dependencies, depth, source, url, version, com.unity.collab-proxy

### Community 79 - "Community 79"
Cohesion: 0.33
Nodes (6): jillejr.newtonsoft.json-for-unity, dependencies, depth, hash, source, version

### Community 80 - "Community 80"
Cohesion: 0.40
Nodes (5): SqlDocEffRow_C3, effect_id, effect_type, instance_id, value

### Community 81 - "Community 81"
Cohesion: 0.40
Nodes (5): SqlSparseEventRow_C3, event_id, event_type, timestamp, user_id

### Community 82 - "Community 82"
Cohesion: 0.40
Nodes (5): SqliteSparseEventC3Row, event_id, event_type, timestamp, user_id

### Community 83 - "Community 83"
Cohesion: 0.50
Nodes (4): SqlSparseEventPayloadRow, event_id, payload_key, payload_value

### Community 84 - "Community 84"
Cohesion: 0.50
Nodes (4): SqlSparseItemRow_C1, item_id, item_type, name

### Community 85 - "Community 85"
Cohesion: 0.50
Nodes (4): RelSystemUser_C3, account_name, created_at, user_id

## Knowledge Gaps
- **479 isolated node(s):** `FormatName`, `FormatName`, `IsOpen`, `LastError`, `AllocatedBytesPerOp` (+474 more)
  These have ≤1 connection - possible missing edges. (Counts symbols only; 756 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **21 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `QuerySpec` connect `Community 27` to `Community 0`, `Community 33`, `Community 34`, `Community 3`, `Community 4`, `Community 2`, `Community 7`, `Community 8`, `Community 12`, `Community 47`, `Community 16`, `Community 20`, `Community 59`?**
  _High betweenness centrality (0.077) - this node is a cross-community bridge._
- **Are the 15 inferred relationships involving `QueryResult` (e.g. with `FlatBuffersQueryLoader.LoadData()` and `RawBinaryQueryLoader.LoadData()`) actually correct?**
  _`QueryResult` has 15 INFERRED edges - model-reasoned connections that need verification._
- **What connects `FormatName`, `FormatName`, `IsOpen` to the rest of the system?**
  _479 weakly-connected nodes found - possible missing edges._
- **Should `Community 0` be split into smaller, more focused modules?**
  _Cohesion score 0.10655737704918032 - nodes in this community are weakly interconnected._
- **Why does `SqliteFormatBuilder` connect `Community 45` to `Community 66`, `Community 67`, `Community 68`, `Community 46`, `Community 80`, `Community 81`, `Community 19`, `Community 51`, `Community 83`, `Community 84`, `Community 55`, `Community 58`, `Community 29`?**
  _High betweenness centrality (0.071) - this node is a cross-community bridge._
- **Are the 2 inferred relationships involving `BenchmarkQueryLogEntry` (e.g. with `BenchmarkTestManager.AppendQueryFailureLog()` and `BenchmarkTestManager.ExecuteSessionAndPrintAsync()`) actually correct?**
  _`BenchmarkQueryLogEntry` has 2 INFERRED edges - model-reasoned connections that need verification._
- **Should `Community 1` be split into smaller, more focused modules?**
  _Cohesion score 0.034482758620689655 - nodes in this community are weakly interconnected._