using Xunit;

// The tests that count native objects need the others not to make any meanwhile.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
