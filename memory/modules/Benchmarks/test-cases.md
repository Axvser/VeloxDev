# Benchmarks — 测试用例

| 测试类别 | 场景描述 | 符号 | 输入 | 预期 |
| --- | --- | --- | --- | --- |
| 性能预算 | 归档引擎按规模档序列化整树并记录耗时与分配 | Serialize | 100 / 1000 / 10000 / 30000 节点 | 写出文档且报告耗时与分配 |
| 性能预算 | 归档引擎按规模档反序列化整树 | Deserialize | 文档 + 规模档 | 还原树且报告耗时与分配 |
| 性能预算 | 对照基准中归档引擎序列化整树 | Archive_Serialize | 同一对象图 | 写出 `$id`/`$type` 文档 |
| 性能预算 | 对照基准中归档引擎反序列化整树 | Archive_Deserialize | 同一份归档文档 | 还原同一对象图 |
| 性能预算 | 对照基准中 System.Text.Json 反射配置序列化 | Stj_Serialize | 桥接配置 | 写出可比文档 |
| 性能预算 | 对照基准中 System.Text.Json 反射配置反序列化 | Stj_Deserialize | 桥接配置 | 还原对象图 |
| 性能预算 | 对照基准中 System.Text.Json 源生成配置序列化 | StjSourceGen_Serialize | 源生成元数据 | 写出可比文档 |
| 性能预算 | 对照基准中 Newtonsoft.Json 序列化 | Nst_Serialize | PreserveReferences + TypeNameHandling | 写出可比文档 |
| 性能预算 | 对照基准中 Newtonsoft.Json 反序列化 | Nst_Deserialize | 同一份文档 | 还原对象图 |
