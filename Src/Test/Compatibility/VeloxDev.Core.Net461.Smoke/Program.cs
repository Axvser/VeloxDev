using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.Versioning;
using System.Threading;
using VeloxDev.Core.Timing.Tests;
using VeloxDev.Core.WorkflowSystem.CompilerEx;
using VeloxDev.MVVM;
using VeloxDev.Serialization;
using VeloxDev.TransitionSystem.Abstractions;

namespace VeloxDev.Core.Net461.Smoke
{
    /// <summary>
    /// Runs against the net461 Core asset on the installed .NET Framework 4.8 runtime. Exits nonzero on failure,
    /// so a CI step can use it without a test host.
    /// </summary>
    public static class Program
    {
        /// <summary>Entry point.</summary>
        public static int Main()
        {
            try
            {
                var assembly = typeof(VeloxCommand).Assembly;
                var framework = assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;
                Require(framework == ".NETFramework,Version=v4.6.1",
                    "Core was loaded as " + (framework ?? "<none>"));

                var exited = new ManualResetEventSlim();
                var command = new VeloxCommand(() => { });
                command.Exited += _ => exited.Set();
                command.ExecuteAsync(null).GetAwaiter().GetResult();
                Require(exited.Wait(TimeSpan.FromSeconds(5)), "Exited did not fire");
                Require(command.CanExecute(null), "CanExecute is false after execution");

                var valueTaskFactory = typeof(VeloxCommand).GetMethod(
                    "CreateTaskOnlyWithValueTaskParameter", BindingFlags.Public | BindingFlags.Static);
                Require(valueTaskFactory == null, "net461 must not expose the ValueTask command factory");

                var checkpoint = new ExecutionCheckpoint
                {
                    Attempt = 2,
                    Outputs = new Dictionary<string, object> { ["n1"] = "A" },
                    Shape = new List<string> { "n1" },
                };
                var json = VeloxJsonSerializer.Serialize(checkpoint);
                var restored = VeloxJsonSerializer.Deserialize<ExecutionCheckpoint>(json);
                Require(restored != null && restored.Attempt == 2, "checkpoint did not round-trip");
                Require(restored.Outputs["n1"] as string == "A", "checkpoint payload changed");

                Require(InterpolatorCore.TryGetInterpolator(typeof(double), out _), "double interpolator missing");
                Require(InterpolatorCore.TryGetInterpolator(typeof(Vector2), out _), "Vector2 interpolator missing");

                var animation = TimingFallbackProbe.RunAsync(60, 800, true).GetAwaiter().GetResult();
                Require(animation.Completed, "fallback animation did not complete");
                Require(Math.Abs(animation.FinalValue - 100d) < 0.001d, "fallback animation did not reach its target");
                Require(animation.Timestamps.Length >= 25, "fallback animation drew too few frames");
                var spanMs = (animation.Timestamps[animation.Timestamps.Length - 1] - animation.Timestamps[0]) * 1000.0 / Stopwatch.Frequency;
                var fps = (animation.Timestamps.Length - 1) * 1000.0 / spanMs;
                Require(fps >= 40 && fps <= 90, "fallback animation cadence out of range: " + fps);

                Console.WriteLine("net461 smoke passed: " + assembly.Location);
                return 0;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine("net461 smoke failed: " + exception);
                return 1;
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
