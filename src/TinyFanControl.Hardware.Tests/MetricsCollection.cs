using TinyFanControl.Core.Diagnostics;
using Xunit;

namespace TinyFanControl.Hardware.Tests;

/// <summary>
/// The tests that listen to <see cref="TinyFanControlMetrics"/>. Its meter is shared by the whole process, so no other
/// test runs at the same time.
/// </summary>
[CollectionDefinition(DisableParallelization = true)]
public sealed class MetricsCollection;
