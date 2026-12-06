using FanControl.Core.Diagnostics;
using Xunit;

namespace FanControl.Hardware.Tests;

/// <summary>
/// The tests that listen to <see cref="FanControlMetrics"/>. Its meter is shared by the whole process, so no other
/// test runs at the same time.
/// </summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class MetricsCollection;
