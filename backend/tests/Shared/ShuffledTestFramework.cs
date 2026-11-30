using System.Reflection;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace HospitalManagement.Tests.Ordering;

/// <summary>
/// R-072, Q-044, Q-048: runs the tests of an assembly in an order chosen by <see cref="TestOrder.Seed"/>: the test
/// collections, the classes of each collection (xUnit 2 keeps them in one fixed order; all API classes share the
/// collection "api") and the tests of each class. Loaded only in a build with -p:ShuffleTests=true (TestOrder.props),
/// so pull requests (G2, G3) and Stryker (G9) run with xUnit's own framework. The seed and every order are written as
/// diagnostic messages: run with `-- xUnit.DiagnosticMessages=true` to see them.
/// </summary>
public sealed class ShuffledTestFramework : XunitTestFramework
{
    public ShuffledTestFramework(IMessageSink messageSink) : base(messageSink) =>
        messageSink.OnMessage(new DiagnosticMessage("Shuffled with {0}={1} ({2})", TestOrder.SeedVariable, TestOrder.Seed,
            TestOrder.SeedGenerated ? "generated" : "from the environment"));

    protected override ITestFrameworkExecutor CreateExecutor(AssemblyName assemblyName) =>
        new ShuffledExecutor(assemblyName, SourceInformationProvider, DiagnosticMessageSink);
}

public sealed class ShuffledExecutor(AssemblyName assemblyName, ISourceInformationProvider sourceInformationProvider,
    IMessageSink diagnosticMessageSink) : XunitTestFrameworkExecutor(assemblyName, sourceInformationProvider, diagnosticMessageSink)
{
    protected override async void RunTestCases(IEnumerable<IXunitTestCase> testCases, IMessageSink executionMessageSink,
        ITestFrameworkExecutionOptions executionOptions)
    {
        using var runner = new ShuffledAssemblyRunner(TestAssembly, testCases, DiagnosticMessageSink, executionMessageSink,
            executionOptions);
        await runner.RunAsync();
    }
}

/// <summary>
/// The tests of a class; xUnit 2 keeps the rows of one theory together, so this orders methods and rows. The order is
/// printed per class, so a failure that depends on it can be read off and repeated.
/// </summary>
public sealed class ShuffledTestCaseOrderer(IMessageSink diagnostics) : ITestCaseOrderer
{
    public IEnumerable<TTestCase> OrderTestCases<TTestCase>(IEnumerable<TTestCase> testCases) where TTestCase : ITestCase
    {
        var ordered = TestOrder.Shuffle(testCases, tc => tc.UniqueID, TestOrder.Seed);
        diagnostics.OnMessage(new DiagnosticMessage("Test order: {0}", string.Join(", ", ordered.Select(tc => tc.DisplayName))));
        return ordered;
    }
}

/// <summary>Collections by display name: the UniqueID of a per-class collection may change between runs.</summary>
public sealed class ShuffledTestCollectionOrderer(IMessageSink diagnostics) : ITestCollectionOrderer
{
    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> testCollections)
    {
        var ordered = TestOrder.Shuffle(testCollections, c => c.DisplayName, TestOrder.Seed);
        diagnostics.OnMessage(new DiagnosticMessage("Collection order: {0}", string.Join(", ", ordered.Select(c => c.DisplayName))));
        return ordered;
    }
}

public sealed class ShuffledAssemblyRunner(ITestAssembly testAssembly, IEnumerable<IXunitTestCase> testCases,
    IMessageSink diagnosticMessageSink, IMessageSink executionMessageSink, ITestFrameworkExecutionOptions executionOptions)
    : XunitTestAssemblyRunner(testAssembly, testCases, diagnosticMessageSink, executionMessageSink, executionOptions)
{
    protected override async Task AfterTestAssemblyStartingAsync()
    {
        await base.AfterTestAssemblyStartingAsync(); // sets the orderers from attributes (none in this repository)
        TestCaseOrderer = new ShuffledTestCaseOrderer(DiagnosticMessageSink);
        TestCollectionOrderer = new ShuffledTestCollectionOrderer(DiagnosticMessageSink);
    }

    protected override Task<RunSummary> RunTestCollectionAsync(IMessageBus messageBus, ITestCollection testCollection,
        IEnumerable<IXunitTestCase> testCases, CancellationTokenSource cancellationTokenSource) =>
        new ShuffledCollectionRunner(testCollection, testCases, DiagnosticMessageSink, messageBus, TestCaseOrderer,
            new ExceptionAggregator(Aggregator), cancellationTokenSource).RunAsync();
}

/// <summary>xUnit 2 runs the classes of a collection in a fixed order; this shuffles them.</summary>
public sealed class ShuffledCollectionRunner(ITestCollection testCollection, IEnumerable<IXunitTestCase> testCases,
    IMessageSink diagnosticMessageSink, IMessageBus messageBus, ITestCaseOrderer testCaseOrderer,
    ExceptionAggregator aggregator, CancellationTokenSource cancellationTokenSource)
    : XunitTestCollectionRunner(testCollection, testCases, diagnosticMessageSink, messageBus, testCaseOrderer, aggregator,
        cancellationTokenSource)
{
    protected override async Task<RunSummary> RunTestClassesAsync()
    {
        var classes = TestOrder.Shuffle(TestCases.GroupBy(tc => tc.TestMethod.TestClass, TestClassComparer.Instance),
            g => g.Key.Class.Name, TestOrder.Seed);
        DiagnosticMessageSink.OnMessage(new DiagnosticMessage("{0}: class order {1}", TestCollection.DisplayName,
            string.Join(", ", classes.Select(g => g.Key.Class.Name))));
        var summary = new RunSummary();
        foreach (var testClass in classes)
        {
            summary.Aggregate(await RunTestClassAsync(testClass.Key, (IReflectionTypeInfo)testClass.Key.Class, testClass));
            if (CancellationTokenSource.IsCancellationRequested) break;
        }
        return summary;
    }
}
