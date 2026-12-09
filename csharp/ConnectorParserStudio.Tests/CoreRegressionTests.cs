using ParserCore.Tests;
using Xunit;

namespace ConnectorParserStudio.Tests;

/// <summary>Runs every ParserCore regression check as its own test case.</summary>
public sealed class CoreRegressionTests
{
    public static TheoryData<string> Names => [.. CoreSuite.Cases.Select(c => c.Name)];

    [Theory]
    [MemberData(nameof(Names))]
    public void Check(string name) => CoreSuite.Cases.Single(c => c.Name == name).Body();
}
