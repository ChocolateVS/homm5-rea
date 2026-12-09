using System.Collections.Concurrent;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace H5.TestSupport;

/// <summary>
/// On a <c>[CollectionDefinition]</c> class: the collection only hands out a shared, read-only fixture, so its test
/// classes may run in parallel with each other (xunit otherwise runs every class of one collection one after another,
/// which made the Adventure / Combat / Save assemblies single-threaded). The fixture type is then constructed once per
/// test class, so it must be a cheap view of process-wide data (a static <see cref="Lazy{T}"/>).
/// A test class that changes process-wide state (an engine static, the fixture's data) must NOT be in such a
/// collection: give it a <c>[CollectionDefinition(..., DisableParallelization = true)]</c> collection instead.
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ClassesRunInParallelAttribute : Attribute { }

/// <summary>
/// The test-collection factory of every test assembly (tests/Directory.Build.props): xunit's default collection per
/// class, plus one collection per class for the classes of a <see cref="ClassesRunInParallelAttribute"/> collection
/// (each keeps the collection's definition, hence its <c>ICollectionFixture</c> fixtures).
/// </summary>
public sealed class ParallelFixtureCollections(ITestAssembly assembly, IMessageSink diagnostics) : IXunitTestCollectionFactory
{
    readonly CollectionPerClassTestCollectionFactory _inner = new(assembly, diagnostics);
    readonly ConcurrentDictionary<string, ITestCollection> _perClass = new();

    public string DisplayName => "collection-per-class (parallel shared-fixture collections)";

    public ITestCollection Get(ITypeInfo testClass)
    {
        var c = _inner.Get(testClass);
        if (c.CollectionDefinition is not { } def) return c;
        if (!def.GetCustomAttributes(typeof(ClassesRunInParallelAttribute).AssemblyQualifiedName!).Any()) return c;
        return _perClass.GetOrAdd(testClass.Name, n => new TestCollection(assembly, def, $"{c.DisplayName}: {n}"));
    }
}
