namespace Pennywise.Host.Tests;

// Tests that start a browser run one after another, and not beside the other tests: they need the machine.
[CollectionDefinition(nameof(BrowserTests), DisableParallelization = true)]
public sealed class BrowserTests;
