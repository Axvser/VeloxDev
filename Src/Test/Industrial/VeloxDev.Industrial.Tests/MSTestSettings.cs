using Microsoft.VisualStudio.TestTools.UnitTesting;

// 压测共用一台机器：方法级并行会让两个工作负载互相抢 CPU / GC，读数与预算都失真。
// 这里的并发是测试内部的被测对象，不是测试之间的并行。
[assembly: DoNotParallelize]
