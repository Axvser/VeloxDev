using Microsoft.VisualStudio.TestTools.UnitTesting;

// The smoke matrix loads one Core asset and shares static registries; keep it deterministic.
[assembly: DoNotParallelize]
