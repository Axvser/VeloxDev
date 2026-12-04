using Microsoft.VisualStudio.TestTools.UnitTesting;

// The smoke matrix shares static registries and a loaded netstandard2.0 assembly; keep results deterministic.
[assembly: DoNotParallelize]
